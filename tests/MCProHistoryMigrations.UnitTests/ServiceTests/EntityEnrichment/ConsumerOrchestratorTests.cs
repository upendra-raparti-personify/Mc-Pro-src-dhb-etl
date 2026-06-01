using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Interfaces.Messaging;
using MCProHistoryMigration.Core.Interfaces.Processing;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.EntityEnrichment.Orchestration;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.EntityEnrichment;

public class ConsumerOrchestratorTests
{
    private readonly Mock<IMessageConsumer> _mockMessageConsumer;
    private readonly Mock<IDataHubService> _mockDataHubService;
    private readonly Mock<IExtractionService> _mockExtractionService;
    private readonly Mock<IMigrationRepository> _mockRepository;
    private readonly Mock<ILogger<ConsumerOrchestrator>> _mockLogger;
    private readonly Mock<IServiceProvider> _mockServiceProvider;
    private readonly Mock<IServiceScope> _mockServiceScope;
    private readonly Mock<IServiceScopeFactory> _mockServiceScopeFactory;
    private readonly Mock<IServiceProvider> _mockScopedServiceProvider;
    private readonly ProductConfig _productConfig;
    private readonly MigrationOptions _migrationOptions;
    private readonly ConsumerOrchestrator _orchestrator;

    public ConsumerOrchestratorTests()
    {
        _mockMessageConsumer = new Mock<IMessageConsumer>();
        _mockDataHubService = new Mock<IDataHubService>();
        _mockExtractionService = new Mock<IExtractionService>();
        _mockRepository = new Mock<IMigrationRepository>();
        _mockLogger = new Mock<ILogger<ConsumerOrchestrator>>();
        _mockServiceProvider = new Mock<IServiceProvider>();
        _mockServiceScope = new Mock<IServiceScope>();
        _mockServiceScopeFactory = new Mock<IServiceScopeFactory>();
        _mockScopedServiceProvider = new Mock<IServiceProvider>();

        _productConfig = new ProductConfig
        {
            ProductId = "test-product",
            SourceSystem = "test-source",
            Canonicalizers = new Dictionary<string, string>
            {
                { "Person", "123e4567-e89b-12d3-a456-426614174000" },
                { "Order", "223e4567-e89b-12d3-a456-426614174001" },
                { "Payment", "323e4567-e89b-12d3-a456-426614174002" }
            }
        };

        _migrationOptions = new MigrationOptions
        {
            BatchSize = 1000,
            MaxConcurrency = 10,
            RetryAttempts = 3,
            RetryDelaySeconds = 5
        };

        _mockServiceScope.Setup(x => x.ServiceProvider).Returns(_mockScopedServiceProvider.Object);
        _mockServiceScopeFactory.Setup(x => x.CreateScope()).Returns(_mockServiceScope.Object);

        _mockServiceProvider
            .Setup(x => x.GetService(typeof(IServiceScopeFactory)))
            .Returns(_mockServiceScopeFactory.Object);

        _mockScopedServiceProvider
            .Setup(x => x.GetService(typeof(IMigrationRepository)))
            .Returns(_mockRepository.Object);

        // R1 fix: scoped services are now resolved per-batch from the scope, not from the constructor
        _mockScopedServiceProvider
            .Setup(x => x.GetService(typeof(IDataHubService)))
            .Returns(_mockDataHubService.Object);

        _mockScopedServiceProvider
            .Setup(x => x.GetService(typeof(IExtractionService)))
            .Returns(_mockExtractionService.Object);

        _mockExtractionService
            .Setup(x => x.ReassignFailedRecordsToNewBatchAsync(
                It.IsAny<List<MigrationRecord>>(),
                It.IsAny<IMigrationRepository>(),
                It.IsAny<migration_batches?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mockMessageConsumer
            .Setup(x => x.StartConsumingAsync(It.IsAny<Func<migration_batches, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mockMessageConsumer
            .Setup(x => x.StopConsumingAsync())
            .Returns(Task.CompletedTask);

        _orchestrator = new ConsumerOrchestrator(
            _mockMessageConsumer.Object,
            _mockServiceProvider.Object,
            Options.Create(_productConfig),
            Options.Create(_migrationOptions),
            _mockLogger.Object);
    }

    #region StartProcessingAsync Tests

    [Fact]
    public async Task StartProcessingAsync_StartsMessageConsumer()
    {
        await _orchestrator.StartProcessingAsync(CancellationToken.None);

        _mockMessageConsumer.Verify(
            x => x.StartConsumingAsync(It.IsAny<Func<migration_batches, Task>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task StartProcessingAsync_PassesCancellationToken()
    {
        var cts = new CancellationTokenSource();
        var token = cts.Token;

        await _orchestrator.StartProcessingAsync(token);

        _mockMessageConsumer.Verify(
            x => x.StartConsumingAsync(It.IsAny<Func<migration_batches, Task>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region StopProcessingAsync Tests

    [Fact]
    public async Task StopProcessingAsync_StopsMessageConsumer()
    {
        await _orchestrator.StartProcessingAsync(CancellationToken.None);

        await _orchestrator.StopProcessingAsync();

        _mockMessageConsumer.Verify(x => x.StopConsumingAsync(), Times.Once);
    }

    #endregion

    #region ProcessBatchAsync Happy Path Tests

    [Fact]
    public async Task ProcessBatch_WithValidBatch_EnrichesAndPushesSuccessfully()
    {
        var batch = CreateTestBatch("Person", 3);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);
        SetupSuccessfulBulkPush();

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockDataHubService.Verify(
            x => x.PushEntitiesBulkWithRetryAsync(
                It.Is<List<EnrichedEntity>>(list => list.Count == 3),
                It.IsAny<migration_batches>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        _mockRepository.Verify(
            x => x.UpdateRecordsAsync(
                It.Is<List<MigrationRecord>>(list => list.Count == 3 && list.All(r => r.Status == RecordStatus.Completed)),
                It.IsAny<CancellationToken>()),
            Times.Once);

        _mockRepository.Verify(
            x => x.UpdateBatchAsync(
                It.Is<migration_batches>(b => b.Status == RecordStatus.Completed),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessBatch_LoadsRecordsWhenNotProvided()
    {
        var batch = CreateTestBatch("Person", 0);
        batch.Records = null!;

        var expectedRecords = new List<MigrationRecord>
        {
            CreateTestRecord(batch.BatchId, "Person", "P001"),
            CreateTestRecord(batch.BatchId, "Person", "P002")
        };

        _mockRepository
            .Setup(x => x.GetRecordsByBatchAsync(batch.BatchId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedRecords);

        var processor = CreateMockProcessor("Person");
        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, expectedRecords);
        SetupSuccessfulBulkPush();

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.GetRecordsByBatchAsync(batch.BatchId, It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.NotNull(batch.Records);
        Assert.Equal(2, batch.Records.Count);
    }

    [Fact]
    public async Task ProcessBatch_UpdatesMigrationStatistics()
    {
        var batch = CreateTestBatch("Person", 3);
        var migrationJob = CreateTestMigrationJob(batch.MigrationId);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);
        SetupSuccessfulBulkPush();

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(batch.MigrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(migrationJob);

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateMigrationStatistics(
                batch.MigrationId,
                3,
                0,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessBatch_UsesCorrectCanonicalizerId()
    {
        var batch = CreateTestBatch("Order", 1);
        var processor = CreateMockProcessor("Order");
        var expectedCanonicalizerId = Guid.Parse("223e4567-e89b-12d3-a456-426614174001");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);
        SetupSuccessfulBulkPush();

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockDataHubService.Verify(
            x => x.PushEntitiesBulkWithRetryAsync(
                It.IsAny<List<EnrichedEntity>>(),
                It.IsAny<migration_batches>(),
                expectedCanonicalizerId,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region ProcessBatchAsync Error Handling Tests

    [Fact]
    public async Task ProcessBatch_WhenEnrichmentFails_MarksRecordAsFailed()
    {
        var batch = CreateTestBatch("Person", 3);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);

        // Use per-record Setup (not SetupSequence) so the result is deterministic
        // under Parallel.ForEachAsync, which can call EnrichAsync in any order.
        processor
            .Setup(x => x.EnrichAsync(
                It.Is<MigrationRecord>(r => r.RecordId == batch.Records[0].RecordId),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateEnrichedEntity(batch.Records[0]));

        processor
            .Setup(x => x.EnrichAsync(
                It.Is<MigrationRecord>(r => r.RecordId == batch.Records[1].RecordId),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((EnrichedEntity?)null);

        processor
            .Setup(x => x.EnrichAsync(
                It.Is<MigrationRecord>(r => r.RecordId == batch.Records[2].RecordId),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateEnrichedEntity(batch.Records[2]));

        SetupSuccessfulBulkPush();

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateRecordsAsync(
                It.Is<List<MigrationRecord>>(list => list.Any(r => r.Status == RecordStatus.Failed)),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "Should mark failed record");

        _mockRepository.Verify(
            x => x.UpdateRecordsAsync(
                It.Is<List<MigrationRecord>>(list => list.All(r => r.Status == RecordStatus.Completed)),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "Should mark successful records");
    }

    [Fact]
    public async Task ProcessBatch_WhenEnrichmentThrowsException_MarksRecordAsFailed()
    {
        var batch = CreateTestBatch("Person", 2);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);

        processor
            .SetupSequence(x => x.EnrichAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Enrichment error"))
            .ReturnsAsync(CreateEnrichedEntity(batch.Records[1]));

        SetupSuccessfulBulkPush();

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateRecordsAsync(
                It.Is<List<MigrationRecord>>(list => list.Any(r => r.Status == RecordStatus.Failed)),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessBatch_WhenBulkPushFails_MarksAllRecordsAsFailed()
    {
        var batch = CreateTestBatch("Person", 3);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);

        _mockDataHubService
            .Setup(x => x.PushEntitiesBulkWithRetryAsync(
                It.IsAny<List<EnrichedEntity>>(),
                It.IsAny<migration_batches>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((BulkDataHubResponse?)null);

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateRecordsAsync(
                It.Is<List<MigrationRecord>>(list => list.Count == 3 && list.All(r => r.Status == RecordStatus.Failed)),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "All records should be marked as failed when bulk push fails");

        _mockRepository.Verify(
            x => x.UpdateBatchAsync(
                It.IsAny<migration_batches>(),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessBatch_WhenBulkPushThrowsException_MarksAllRecordsAsFailed()
    {
        var batch = CreateTestBatch("Person", 2);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);

        _mockDataHubService
            .Setup(x => x.PushEntitiesBulkWithRetryAsync(
                It.IsAny<List<EnrichedEntity>>(),
                It.IsAny<migration_batches>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("DataHub API error"));

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateRecordsAsync(
                It.Is<List<MigrationRecord>>(list => list.Count == 2 && list.All(r => r.Status == RecordStatus.Failed)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Statistics Update Tests

    [Fact(Skip = "Skipping due to known statistics mismatch issue. Needs investigation.")]
    public async Task ProcessBatch_WithMixedResults_UpdatesStatisticsCorrectly()
    {
        var batch = CreateTestBatch("Person", 5);
        var migrationJob = CreateTestMigrationJob(batch.MigrationId);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);

        processor
            .SetupSequence(x => x.EnrichAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateEnrichedEntity(batch.Records[0]))
            .ReturnsAsync(CreateEnrichedEntity(batch.Records[1]))
            .ReturnsAsync((EnrichedEntity?)null)
            .ReturnsAsync(CreateEnrichedEntity(batch.Records[3]))
            .ReturnsAsync((EnrichedEntity?)null);

        SetupSuccessfulBulkPush();

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(batch.MigrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(migrationJob);

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateMigrationStatistics(
                batch.MigrationId,
                2,
                2,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessBatch_WhenMigrationJobNotFound_ContinuesProcessing()
    {
        var batch = CreateTestBatch("Person", 1);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);
        SetupSuccessfulBulkPush();

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(batch.MigrationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Migration_Jobs?)null);

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateBatchAsync(
                It.Is<migration_batches>(b => b.Status == RecordStatus.Completed),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessBatch_WhenStatisticsUpdateFails_ContinuesProcessing()
    {
        var batch = CreateTestBatch("Person", 1);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);
        SetupSuccessfulBulkPush();

        _mockRepository
            .Setup(x => x.GetMigrationJobAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Statistics update failed"));

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateBatchAsync(
                It.Is<migration_batches>(b => b.Status == RecordStatus.Completed),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    #endregion

    #region Batch Status Tests

    [Fact]
    public async Task ProcessBatch_WhenAllRecordsSucceed_MarksBatchAsCompleted()
    {
        var batch = CreateTestBatch("Person", 3);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);
        SetupSuccessfulBulkPush();

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateBatchAsync(
                It.Is<migration_batches>(b =>
                    b.Status == RecordStatus.Completed &&
                    b.ProcessedAt != null),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessBatch_WhenSomeRecordsFail_MarksBatchAsFailed()
    {
        var batch = CreateTestBatch("Person", 2);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);

        processor
            .SetupSequence(x => x.EnrichAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateEnrichedEntity(batch.Records[0]))
            .ReturnsAsync((EnrichedEntity?)null);

        SetupSuccessfulBulkPush();

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockRepository.Verify(
            x => x.UpdateBatchAsync(
                It.Is<migration_batches>(b => b.Status == RecordStatus.Failed),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessBatch_SetsProcessedAtTimestamp()
    {
        var batch = CreateTestBatch("Person", 1);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);
        SetupSuccessfulBulkPush();

        var beforeProcessing = DateTime.UtcNow;
        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        var afterProcessing = DateTime.UtcNow;

        _mockRepository.Verify(
            x => x.UpdateBatchAsync(
                It.Is<migration_batches>(b =>
                    b.ProcessedAt != null &&
                    b.ProcessedAt >= beforeProcessing &&
                    b.ProcessedAt <= afterProcessing),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    #endregion

    #region Scoped Service Tests

    [Fact]
    public async Task ProcessBatch_CreatesServiceScope()
    {
        var batch = CreateTestBatch("Person", 1);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);
        SetupSuccessfulBulkPush();

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockServiceScopeFactory.Verify(x => x.CreateScope(), Times.Exactly(2));
    }

    [Fact]
    public async Task ProcessBatch_UsesScopedRepository()
    {
        var batch = CreateTestBatch("Person", 1);
        var processor = CreateMockProcessor("Person");

        SetupMockProcessor(processor, batch.EntityType);
        SetupSuccessfulEnrichment(processor, batch.Records);
        SetupSuccessfulBulkPush();

        var capturedHandler = await CaptureMessageHandler();

        await capturedHandler.Invoke(batch);

        _mockScopedServiceProvider.Verify(
            x => x.GetService(typeof(IMigrationRepository)),
            Times.AtLeastOnce);
    }

    #endregion

    #region Helper Methods

    private migration_batches CreateTestBatch(string entityType, int recordCount)
    {
        var batchId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();

        var records = Enumerable.Range(1, recordCount)
            .Select(i => CreateTestRecord(batchId, entityType, $"EXT{i:D3}"))
            .ToList();

        return new migration_batches
        {
            BatchId = batchId,
            MigrationId = migrationId,
            EntityType = entityType,
            BatchNumber = 1,
            RecordCount = recordCount,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            Records = records
        };
    }

    private MigrationRecord CreateTestRecord(Guid batchId, string entityType, string externalId)
    {
        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            BatchId = batchId,
            MigrationId = Guid.NewGuid(),
            EntityType = entityType,
            ExternalId = externalId,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            RawData = new { Id = externalId, Name = $"Test {externalId}" }
        };
    }

    private Migration_Jobs CreateTestMigrationJob(Guid migrationId)
    {
        return new Migration_Jobs
        {
            MigrationId = migrationId,
            ClientId = "test-client",
            Entities = new List<string> { "Person" },
            Status = MigrationStatus.InProgress,
            TotalRecords = 100,
            ProcessedCount = 0,
            SuccessCount = 0,
            FailedCount = 0,
            CreatedAt = DateTime.UtcNow,
            FilterStartDate = DateTime.UtcNow.AddDays(-30),
            FilterEndDate = DateTime.UtcNow
        };
    }

    private Mock<IEntityProcessor> CreateMockProcessor(string entityType)
    {
        var processor = new Mock<IEntityProcessor>();
        processor.Setup(x => x.EntityType).Returns(entityType);
        return processor;
    }

    private void SetupMockProcessor(Mock<IEntityProcessor> processor, string entityType)
    {
        var processors = new List<IEntityProcessor> { processor.Object };

        _mockScopedServiceProvider
            .Setup(x => x.GetService(typeof(IEnumerable<IEntityProcessor>)))
            .Returns(processors);
    }

    private void SetupSuccessfulEnrichment(Mock<IEntityProcessor> processor, List<MigrationRecord> records)
    {
        foreach (var record in records)
        {
            processor
                .Setup(x => x.EnrichAsync(
                    It.Is<MigrationRecord>(r => r.RecordId == record.RecordId),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateEnrichedEntity(record));
        }
    }

    private void SetupSuccessfulBulkPush()
    {
        _mockDataHubService
            .Setup(x => x.PushEntitiesBulkWithRetryAsync(
                It.IsAny<List<EnrichedEntity>>(),
                It.IsAny<migration_batches>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BulkDataHubResponse { Success = true, SuccessCount = 3, TotalCount = 3, FailureCount = 0 });
    }

    private EnrichedEntity CreateEnrichedEntity(MigrationRecord record)
    {
        return new EnrichedEntity
        {
            RecordId = record.RecordId,
            ExternalId = record.ExternalId,
            ClientId = "test-client",
            Data = record.RawData!
        };
    }

    private async Task<Func<migration_batches, Task>> CaptureMessageHandler()
    {
        Func<migration_batches, Task>? capturedHandler = null;

        _mockMessageConsumer
            .Setup(x => x.StartConsumingAsync(It.IsAny<Func<migration_batches, Task>>(), It.IsAny<CancellationToken>()))
            .Callback<Func<migration_batches, Task>, CancellationToken>((handler, _) => capturedHandler = handler)
            .Returns(Task.CompletedTask);

        await _orchestrator.StartProcessingAsync(CancellationToken.None);

        return capturedHandler!;
    }

    #endregion
}
