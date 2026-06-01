using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Extraction.Orchestration;
using MCProHistoryMigration.Extraction.Publisher;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigrations.UnitTests.ExtractionTests.Orchestration;

public class MigrationOrchestratorTests
{
    private readonly Mock<IExtractionService> _mockExtractionService;
    private readonly Mock<IMigrationRepository> _mockRepository;
    private readonly Mock<IMigrationJobPublisher> _mockJobPublisher;
    private readonly Mock<ILogger<MigrationOrchestrator>> _mockLogger;
    private readonly Mock<IDataDogMetrics> _mockMetrics;
    private readonly MigrationOptions _options;
    private readonly MigrationOrchestrator _orchestrator;

    public MigrationOrchestratorTests()
    {
        _mockExtractionService = new Mock<IExtractionService>();
        _mockRepository = new Mock<IMigrationRepository>();
        _mockJobPublisher = new Mock<IMigrationJobPublisher>();
        _mockLogger = new Mock<ILogger<MigrationOrchestrator>>();
        _mockMetrics = new Mock<IDataDogMetrics>();

        _options = new MigrationOptions
        {
            BatchSize = 1000,
            MaxConcurrency = 5,
            RetryAttempts = 3,
            RetryDelaySeconds = 5
        };

        _orchestrator = new MigrationOrchestrator(
            _mockExtractionService.Object,
            _mockRepository.Object,
            _mockJobPublisher.Object,
            Options.Create(_options),
            _mockLogger.Object,
            _mockMetrics.Object);
    }

    #region InitiateMigrationAsync Tests

    [Fact]
    public async Task InitiateMigrationAsync_WithValidParameters_CreatesJobAndPublishesToKafka()
    {
        // Arrange
        var clientId = "test-client";
        var entities = new List<string> { "Person", "Order" };
        var startDate = DateTime.UtcNow.AddDays(-30);
        var endDate = DateTime.UtcNow;

        _mockRepository
            .Setup(x => x.CreateMigrationJobAsync(It.IsAny<Migration_Jobs>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mockJobPublisher
            .Setup(x => x.PublishMigrationJobAsync(It.IsAny<MigrationJobMessage>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var migrationId = await _orchestrator.InitiateMigrationAsync(
            clientId,
            entities,
            startDate,
            endDate,
            cancellationToken: CancellationToken.None);

        // Assert
        Assert.NotEqual(Guid.Empty, migrationId);

        _mockRepository.Verify(
            x => x.CreateMigrationJobAsync(
                It.Is<Migration_Jobs>(j =>
                    j.MigrationId == migrationId &&
                    j.ClientId == clientId &&
                    j.Entities.SequenceEqual(entities) &&
                    j.FilterStartDate == startDate &&
                    j.FilterEndDate == endDate &&
                    j.Status == MigrationStatus.Pending &&
                    j.TotalRecords == 0 &&
                    j.ProcessedCount == 0 &&
                    j.SuccessCount == 0 &&
                    j.FailedCount == 0),
                It.IsAny<CancellationToken>()),
            Times.Once);

        _mockJobPublisher.Verify(
            x => x.PublishMigrationJobAsync(
                It.Is<MigrationJobMessage>(m =>
                    m.MigrationId == migrationId &&
                    m.ClientId == clientId &&
                    m.Entities.SequenceEqual(entities) &&
                    m.FilterStartDate == startDate &&
                    m.FilterEndDate == endDate),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task InitiateMigrationAsync_ReturnsUniqueMigrationId()
    {
        // Arrange
        var clientId = "test-client";
        var entities = new List<string> { "Person" };
        var startDate = DateTime.UtcNow.AddDays(-30);
        var endDate = DateTime.UtcNow;

        // Act
        var migrationId1 = await _orchestrator.InitiateMigrationAsync(
            clientId, entities, startDate, endDate, cancellationToken: CancellationToken.None);

        var migrationId2 = await _orchestrator.InitiateMigrationAsync(
            clientId, entities, startDate, endDate, cancellationToken: CancellationToken.None);

        // Assert
        Assert.NotEqual(Guid.Empty, migrationId1);
        Assert.NotEqual(Guid.Empty, migrationId2);
        Assert.NotEqual(migrationId1, migrationId2);
    }

    [Fact]
    public async Task InitiateMigrationAsync_SetsCreatedAtToUtcNow()
    {
        // Arrange
        var clientId = "test-client";
        var entities = new List<string> { "Person" };
        var startDate = DateTime.UtcNow.AddDays(-30);
        var endDate = DateTime.UtcNow;
        var beforeExecution = DateTime.UtcNow;

        // Act
        await _orchestrator.InitiateMigrationAsync(
            clientId, entities, startDate, endDate, cancellationToken: CancellationToken.None);

        var afterExecution = DateTime.UtcNow;

        // Assert
        _mockRepository.Verify(
            x => x.CreateMigrationJobAsync(
                It.Is<Migration_Jobs>(j =>
                    j.CreatedAt >= beforeExecution &&
                    j.CreatedAt <= afterExecution),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task InitiateMigrationAsync_WhenRepositoryThrows_PropagatesException()
    {
        // Arrange
        var clientId = "test-client";
        var entities = new List<string> { "Person" };
        var startDate = DateTime.UtcNow.AddDays(-30);
        var endDate = DateTime.UtcNow;

        _mockRepository
            .Setup(x => x.CreateMigrationJobAsync(It.IsAny<Migration_Jobs>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(async () =>
            await _orchestrator.InitiateMigrationAsync(
                clientId, entities, startDate, endDate, cancellationToken: CancellationToken.None));
    }

    [Fact]
    public async Task InitiateMigrationAsync_WhenPublisherThrows_PropagatesException()
    {
        // Arrange
        var clientId = "test-client";
        var entities = new List<string> { "Person" };
        var startDate = DateTime.UtcNow.AddDays(-30);
        var endDate = DateTime.UtcNow;

        _mockJobPublisher
            .Setup(x => x.PublishMigrationJobAsync(It.IsAny<MigrationJobMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Kafka error"));

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(async () =>
            await _orchestrator.InitiateMigrationAsync(
                clientId, entities, startDate, endDate, cancellationToken: CancellationToken.None));
    }

    [Fact]
    public async Task InitiateMigrationAsync_WithMultipleEntities_CreatesJobWithAllEntities()
    {
        // Arrange
        var clientId = "test-client";
        var entities = new List<string> { "Person", "Order", "Payment" };
        var startDate = DateTime.UtcNow.AddDays(-30);
        var endDate = DateTime.UtcNow;

        // Act
        await _orchestrator.InitiateMigrationAsync(
            clientId, entities, startDate, endDate, cancellationToken: CancellationToken.None);

        // Assert
        _mockRepository.Verify(
            x => x.CreateMigrationJobAsync(
                It.Is<Migration_Jobs>(j => j.Entities.Count == 3 &&
                    j.Entities.Contains("Person") &&
                    j.Entities.Contains("Order") &&
                    j.Entities.Contains("Payment")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region StopMigrationAsync Tests

    [Fact]
    public async Task StopMigrationAsync_WithValidInProgressMigration_StopsSuccessfully()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var job = new Migration_Jobs
        {
            MigrationId = migrationId,
            ClientId = "test-client",
            Entities = new List<string> { "Person" },
            Status = MigrationStatus.InProgress,
            CreatedAt = DateTime.UtcNow
        };

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(job);

        _mockRepository
            .Setup(x => x.UpdateMigrationJobAsync(It.IsAny<Migration_Jobs>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _orchestrator.StopMigrationAsync(migrationId, CancellationToken.None);

        // Assert
        _mockRepository.Verify(
            x => x.UpdateMigrationJobAsync(
                It.Is<Migration_Jobs>(j =>
                    j.MigrationId == migrationId &&
                    j.Status == MigrationStatus.Stopped &&
                    j.CompletedAt != null),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task StopMigrationAsync_WithNonExistentMigration_ThrowsInvalidOperationException()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Migration_Jobs?)null);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _orchestrator.StopMigrationAsync(migrationId, CancellationToken.None));

        Assert.Equal($"Migration {migrationId} not found", exception.Message);
    }

    [Fact]
    public async Task StopMigrationAsync_WithCompletedMigration_ThrowsInvalidOperationException()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var job = new Migration_Jobs
        {
            MigrationId = migrationId,
            Status = MigrationStatus.Completed
        };

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(job);

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _orchestrator.StopMigrationAsync(migrationId, CancellationToken.None));

        Assert.Equal($"Cannot stop migration {migrationId} with status {MigrationStatus.Completed}", exception.Message);
    }

    [Theory]
    [InlineData(MigrationStatus.Pending)]
    [InlineData(MigrationStatus.Completed)]
    [InlineData(MigrationStatus.Failed)]
    [InlineData(MigrationStatus.Stopped)]
    public async Task StopMigrationAsync_WithNonInProgressStatus_ThrowsInvalidOperationException(MigrationStatus status)
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var job = new Migration_Jobs
        {
            MigrationId = migrationId,
            Status = status
        };

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(job);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _orchestrator.StopMigrationAsync(migrationId, CancellationToken.None));
    }

    [Fact]
    public async Task StopMigrationAsync_SetsCompletedAtToUtcNow()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var job = new Migration_Jobs
        {
            MigrationId = migrationId,
            Entities = new List<string> { "Person" },
            Status = MigrationStatus.InProgress
        };

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(job);

        var beforeExecution = DateTime.UtcNow;

        // Act
        await _orchestrator.StopMigrationAsync(migrationId, CancellationToken.None);

        var afterExecution = DateTime.UtcNow;

        // Assert
        _mockRepository.Verify(
            x => x.UpdateMigrationJobAsync(
                It.Is<Migration_Jobs>(j =>
                    j.CompletedAt != null &&
                    j.CompletedAt >= beforeExecution &&
                    j.CompletedAt <= afterExecution),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region RetryFailedRecordsAsync Tests

    [Fact]
    public async Task RetryFailedRecordsAsync_WithValidMigration_CallsReassignForEachEntity()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        var failedRecords = new List<MigrationRecord>
        {
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 0, Status = RecordStatus.Failed },
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 1, Status = RecordStatus.Failed },
            new() { RecordId = Guid.NewGuid(), EntityType = "Order", RetryCount = 0, Status = RecordStatus.Failed }
        };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(failedRecords);

        _mockExtractionService
            .Setup(x => x.ReassignFailedRecordsToNewBatchAsync(
                It.IsAny<List<MigrationRecord>>(),
                It.IsAny<IMigrationRepository>(),
                null,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _orchestrator.RetryFailedRecordsAsync(migrationId, null, CancellationToken.None);

        // Assert - Should call ReassignFailedRecordsToNewBatch for each entity type
        _mockExtractionService.Verify(
            x => x.ReassignFailedRecordsToNewBatchAsync(
                It.Is<List<MigrationRecord>>(list => list.Count == 2 && list.All(r => r.EntityType == "Person")),
                It.IsAny<IMigrationRepository>(),
                null,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        _mockExtractionService.Verify(
            x => x.ReassignFailedRecordsToNewBatchAsync(
                It.Is<List<MigrationRecord>>(list => list.Count == 1 && list.All(r => r.EntityType == "Order")),
                It.IsAny<IMigrationRepository>(),
                null,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RetryFailedRecordsAsync_IncrementsRetryCount()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        var failedRecords = new List<MigrationRecord>
        {
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 0, Status = RecordStatus.Failed },
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 1, Status = RecordStatus.Failed },
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 2, Status = RecordStatus.Failed }
        };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(failedRecords);

        // Act
        await _orchestrator.RetryFailedRecordsAsync(migrationId, null, CancellationToken.None);

        // Assert - Verify records have incremented retry counts before being passed to ReassignFailedRecordsToNewBatch
        _mockExtractionService.Verify(
            x => x.ReassignFailedRecordsToNewBatchAsync(
                It.Is<List<MigrationRecord>>(list =>
                    list.Count == 3 &&
                    list.Any(r => r.RetryCount == 1) &&
                    list.Any(r => r.RetryCount == 2) &&
                    list.Any(r => r.RetryCount == 3)),
                It.IsAny<IMigrationRepository>(),
                null,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RetryFailedRecordsAsync_SkipsRecordsExceedingMaxRetries()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        var failedRecords = new List<MigrationRecord>
        {
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 0, Status = RecordStatus.Failed },
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 3, Status = RecordStatus.Failed }, // At max
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 5, Status = RecordStatus.Failed }, // Exceeded
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 1, Status = RecordStatus.Failed }
        };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(failedRecords);

        // Act
        await _orchestrator.RetryFailedRecordsAsync(migrationId, null, CancellationToken.None);

        // Assert - Only 2 records should be retried (0 and 1 retry count)
        _mockExtractionService.Verify(
            x => x.ReassignFailedRecordsToNewBatchAsync(
                It.Is<List<MigrationRecord>>(list => list.Count == 2),
                It.IsAny<IMigrationRepository>(),
                null,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RetryFailedRecordsAsync_WithNoFailedRecords_DoesNotCallReassign()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());

        // Act
        await _orchestrator.RetryFailedRecordsAsync(migrationId, null, CancellationToken.None);

        // Assert
        _mockRepository.Verify(
            x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()),
            Times.Once);

        _mockExtractionService.Verify(
            x => x.ReassignFailedRecordsToNewBatchAsync(
                It.IsAny<List<MigrationRecord>>(),
                It.IsAny<IMigrationRepository>(),
                It.IsAny<migration_batches?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task RetryFailedRecordsAsync_SetsStatusToRetrying()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        var failedRecords = new List<MigrationRecord>
        {
            new() { RecordId = Guid.NewGuid(), EntityType = "Person", RetryCount = 0, Status = RecordStatus.Failed }
        };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(failedRecords);

        // Act
        await _orchestrator.RetryFailedRecordsAsync(migrationId, null, CancellationToken.None);

        // Assert
        _mockExtractionService.Verify(
            x => x.ReassignFailedRecordsToNewBatchAsync(
                It.Is<List<MigrationRecord>>(list =>
                    list.All(r => r.Status == RecordStatus.Retrying)),
                It.IsAny<IMigrationRepository>(),
                null,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RetryFailedRecordsAsync_CallsGetFailedRecordsOnce()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());

        // Act
        await _orchestrator.RetryFailedRecordsAsync(migrationId, null, CancellationToken.None);

        // Assert
        _mockRepository.Verify(
            x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RetryFailedRecordsAsync_WithFailedRecordIds_CallsReassignCorrectly()
    {
        // Arrange
        var recordIds = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };

        var failedRecords = new List<MigrationRecord>
        {
            new() { RecordId = recordIds[0], EntityType = "Person", RetryCount = 0, Status = RecordStatus.Failed },
            new() { RecordId = recordIds[1], EntityType = "Person", RetryCount = 1, Status = RecordStatus.Failed }
        };

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(Guid.Empty, recordIds, It.IsAny<CancellationToken>()))
            .ReturnsAsync(failedRecords);

        // Act
        await _orchestrator.RetryFailedRecordsAsync(Guid.Empty, recordIds, CancellationToken.None);

        // Assert
        _mockExtractionService.Verify(
            x => x.ReassignFailedRecordsToNewBatchAsync(
                It.Is<List<MigrationRecord>>(list => list.Count == 2),
                It.IsAny<IMigrationRepository>(),
                null,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task RetryFailedRecordsAsync_WithMultipleEntityTypes_ProcessesInBatches()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        // Create records that will split into multiple batches based on BatchSize
        var failedRecords = new List<MigrationRecord>();
        for (int i = 0; i < 2500; i++)
        {
            failedRecords.Add(new MigrationRecord
            {
                RecordId = Guid.NewGuid(),
                EntityType = "Person",
                RetryCount = 0,
                Status = RecordStatus.Failed
            });
        }

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(failedRecords);

        // Act
        await _orchestrator.RetryFailedRecordsAsync(migrationId, null, CancellationToken.None);

        // Assert - With BatchSize = 1000, should process 3 batches (1000, 1000, 500)
        _mockExtractionService.Verify(
            x => x.ReassignFailedRecordsToNewBatchAsync(
                It.IsAny<List<MigrationRecord>>(),
                It.IsAny<IMigrationRepository>(),
                null,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(3));
    }

    #endregion

    #region GetMigrationStatusAsync Tests

    [Fact]
    public async Task GetMigrationStatusAsync_WithValidMigrationId_ReturnsStatistics()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var expectedStatistics = new MigrationStatistics
        {
            MigrationId = migrationId,
            TotalRecords = 100,
            ProcessedRecords = 75,
            SuccessfulRecords = 70,
            FailedRecords = 5,
            PendingRecords = 25,
            StartedAt = DateTime.UtcNow.AddHours(-2),
            CompletedAt = null
        };

        _mockRepository
            .Setup(x => x.GetMigrationStatisticsAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedStatistics);

        // Act
        var result = await _orchestrator.GetMigrationStatusAsync(migrationId, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(migrationId, result.MigrationId);
        Assert.Equal(100, result.TotalRecords);
        Assert.Equal(75, result.ProcessedRecords);
        Assert.Equal(70, result.SuccessfulRecords);
        Assert.Equal(5, result.FailedRecords);
        Assert.Equal(25, result.PendingRecords);
    }

    [Fact]
    public async Task GetMigrationStatusAsync_CallsRepositoryOnce()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var statistics = new MigrationStatistics { MigrationId = migrationId };

        _mockRepository
            .Setup(x => x.GetMigrationStatisticsAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(statistics);

        // Act
        await _orchestrator.GetMigrationStatusAsync(migrationId, CancellationToken.None);

        // Assert
        _mockRepository.Verify(
            x => x.GetMigrationStatisticsAsync(migrationId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task GetMigrationStatusAsync_WhenRepositoryThrows_PropagatesException()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        _mockRepository
            .Setup(x => x.GetMigrationStatisticsAsync(migrationId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Migration not found"));

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _orchestrator.GetMigrationStatusAsync(migrationId, CancellationToken.None));
    }

    #endregion

    #region CancellationToken Tests

    [Fact]
    public async Task InitiateMigrationAsync_PassesCancellationTokenToRepository()
    {
        // Arrange
        var cts = new CancellationTokenSource();
        var token = cts.Token;

        // Act
        await _orchestrator.InitiateMigrationAsync(
            "client", new List<string> { "Person" },
            DateTime.UtcNow.AddDays(-1), DateTime.UtcNow, cancellationToken: token);

        // Assert
        _mockRepository.Verify(
            x => x.CreateMigrationJobAsync(It.IsAny<Migration_Jobs>(), token),
            Times.Once);
    }

    [Fact]
    public async Task StopMigrationAsync_PassesCancellationTokenToRepository()
    {
        // Arrange
        var migrationId = Guid.NewGuid();
        var job = new Migration_Jobs
        {
            MigrationId = migrationId,
            Entities = new List<string> { "Person" },
            Status = MigrationStatus.InProgress
        };

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(migrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(job);

        var cts = new CancellationTokenSource();
        var token = cts.Token;

        // Act
        await _orchestrator.StopMigrationAsync(migrationId, token);

        // Assert
        _mockRepository.Verify(
            x => x.UpdateMigrationJobAsync(It.IsAny<Migration_Jobs>(), token),
            Times.Once);
    }

    [Fact]
    public async Task RetryFailedRecordsAsync_PassesCancellationTokenToRepository()
    {
        // Arrange
        var migrationId = Guid.NewGuid();

        _mockRepository
            .Setup(x => x.GetFailedRecordsAsync(migrationId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<MigrationRecord>());

        var cts = new CancellationTokenSource();
        var token = cts.Token;

        // Act
        await _orchestrator.RetryFailedRecordsAsync(migrationId, null, token);

        // Assert
        _mockRepository.Verify(
            x => x.GetFailedRecordsAsync(migrationId, null, token),
            Times.Once);
    }

    #endregion
}
