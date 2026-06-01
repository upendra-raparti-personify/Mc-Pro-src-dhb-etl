using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.EntityEnrichment.Processors;
using MCProHistoryMigration.Common;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.EntityEnrichment;

/// <summary>
/// Comprehensive unit tests for EventProcessor.
/// Tests enrichment logic, DataHub integration, error handling, and all code paths.
/// </summary>
public class EventProcessorTests
{
    private readonly Mock<IDataHubService> _mockDataHubService;
    private readonly Mock<IMigrationRepository> _mockRepository;
    private readonly Mock<ILogger<EventProcessor>> _mockLogger;
    private readonly Mock<IDataDogMetrics> _mockMetrics;
    private readonly Mock<CommonHelper> _mockCommonHelper;
    private readonly EventProcessor _processor;

    public EventProcessorTests()
    {
        _mockDataHubService = new Mock<IDataHubService>();
        _mockRepository = new Mock<IMigrationRepository>();
        _mockLogger = new Mock<ILogger<EventProcessor>>();
        _mockMetrics = new Mock<IDataDogMetrics>();

        var mockEntityMappingRepo = new Mock<IEntityMappingRepository>();
        var mockCommonHelperLogger = new Mock<ILogger<CommonHelper>>();
        var mockMemoryCache = new Mock<IMemoryCache>();
        var mockConfiguration = new Mock<IConfiguration>();
        var mockConnStrSection = new Mock<IConfigurationSection>();
        mockConnStrSection.Setup(s => s["SourceDatabaseReader"]).Returns("Server=.;Database=Test;");
        mockConfiguration.Setup(c => c.GetSection("ConnectionStrings")).Returns(mockConnStrSection.Object);

        _mockCommonHelper = new Mock<CommonHelper>(
            _mockDataHubService.Object,
            mockEntityMappingRepo.Object,
            mockCommonHelperLogger.Object,
            mockMemoryCache.Object,
            mockConfiguration.Object
        );

        _processor = new EventProcessor(
            _mockDataHubService.Object,
            _mockRepository.Object,
            _mockLogger.Object,
            _mockMetrics.Object,
            _mockCommonHelper.Object);
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_WithValidDependencies_ShouldInitialize()
    {
        _processor.Should().NotBeNull();
        _processor.EntityType.Should().Be("Event");
    }

    #endregion

    #region EntityType Tests

    [Fact]
    public void EntityType_ShouldReturnEvent()
    {
        _processor.EntityType.Should().Be("Event");
    }

    #endregion

    #region EnrichAsync Tests - Success Scenarios

    [Fact]
    public async Task EnrichAsync_WithValidRecord_ShouldReturnEnrichedEntity()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.RecordId.Should().Be(record.RecordId);
        result.ExternalId.Should().Be(record.ExternalId);
        result.ClientId.Should().Be(record.MdpClientId.ToString());
        result.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task EnrichAsync_WithValidRecord_ShouldUpdateRecordStatusToProcessing()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        _mockRepository.Verify(
            r => r.UpdateRecordAsync(
                It.Is<MigrationRecord>(mr => mr.Status == RecordStatus.Processing),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task EnrichAsync_WithExistingEventInDataHub_ShouldUpdateDataHubId()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var existingDataHubId = Guid.NewGuid().ToString();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Event",
                record.ExternalId,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingDataHubId);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        record.DataHubId.Should().Be(existingDataHubId);
        _mockRepository.Verify(
            r => r.UpdateRecordAsync(
                It.Is<MigrationRecord>(mr => mr.DataHubId == existingDataHubId),
                It.IsAny<CancellationToken>()),
            Times.AtLeast(2)); // Once for Processing, once for DataHubId update
    }

    [Fact]
    public async Task EnrichAsync_WithNoExistingEntity_ShouldStillReturnEnrichedEntity()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Event",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.Data.Should().NotBeNull();
    }

    [Fact]
    public async Task EnrichAsync_ShouldTrackMetrics()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        _mockMetrics.Verify(m => m.TrackRecordsEnriched("Event", 1), Times.Once);
    }

    #endregion

    #region EnrichAsync Tests - Error Scenarios

    [Fact]
    public async Task EnrichAsync_WithNullRawData_ShouldSetStatusToFailedAndReturnNull()
    {
        // Arrange
        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Event",
            ExternalId = "1",
            RawData = null,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().BeNull();
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Contain("Failed to deserialize Event data");
    }

    [Fact]
    public async Task EnrichAsync_WithInvalidJsonData_ShouldSetStatusToFailedAndReturnNull()
    {
        // Arrange
        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Event",
            ExternalId = "1",
            RawData = "{ invalid json }",
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().BeNull();
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task EnrichAsync_WhenDataHubThrowsException_ShouldSetStatusToFailedAndReturnNull()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("DataHub connection failed"));

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().BeNull();
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Be("DataHub connection failed");
    }

    [Fact]
    public async Task EnrichAsync_WhenRepositoryThrowsException_ShouldSetStatusToFailedButExceptionPropagates()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        // Act & Assert — exception propagates from the catch block's UpdateRecordAsync
        await Assert.ThrowsAsync<Exception>(async () =>
            await _processor.EnrichAsync(record, CancellationToken.None));

        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Be("Database error");
    }

    [Fact]
    public async Task EnrichAsync_WithException_ShouldLogErrorBeforeUpdatingRecord()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        // First UpdateRecordAsync call throws; second (in catch) succeeds.
        var callCount = 0;
        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                callCount++;
                if (callCount == 1)
                    throw new Exception("Test error");
            })
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().BeNull();
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error enriching Event record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    #endregion

    #region ProcessAsync Tests - Success Scenarios

    [Fact]
    public async Task ProcessAsync_WithValidRecord_ShouldCompleteSuccessfully()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<EventDataHubModel>(),
                record.ExternalId,
                "Event",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        record.Status.Should().Be(RecordStatus.Completed);
        _mockRepository.Verify(
            r => r.UpdateRecordAsync(
                It.Is<MigrationRecord>(mr => mr.Status == RecordStatus.Completed),
                It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ProcessAsync_WithValidRecord_ShouldCallPushEntityAsync()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<EventDataHubModel>(),
                record.ExternalId,
                "Event",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        _mockDataHubService.Verify(
            s => s.PushEntityAsync(
                It.IsAny<EventDataHubModel>(),
                record.ExternalId,
                "Event",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_WithExistingEntity_ShouldUpdateDataHubId()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var existingDataHubId = Guid.NewGuid().ToString();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Event",
                record.ExternalId,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingDataHubId);

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<EventDataHubModel>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        record.DataHubId.Should().Be(existingDataHubId);
    }

    #endregion

    #region ProcessAsync Tests - Error Scenarios

    [Fact]
    public async Task ProcessAsync_WithNullRawData_ShouldThrowAndSetStatusToFailed()
    {
        // Arrange
        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Event",
            ExternalId = "1",
            RawData = null,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _processor.ProcessAsync(record, CancellationToken.None));

        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Contain("Failed to deserialize Event data");
    }

    [Fact]
    public async Task ProcessAsync_WhenPushEntityFails_ShouldThrowAndSetStatusToFailed()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<EventDataHubModel>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(async () =>
            await _processor.ProcessAsync(record, CancellationToken.None));

        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Be("Failed to push entity to DataHub");
    }

    [Fact]
    public async Task ProcessAsync_WhenDataHubThrowsException_ShouldSetStatusToFailedAndRethrow()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("DataHub connection failed"));

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(async () =>
            await _processor.ProcessAsync(record, CancellationToken.None));

        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Be("DataHub connection failed");
    }

    [Fact]
    public async Task ProcessAsync_WithException_ShouldLogError()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Test error"));

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(async () =>
            await _processor.ProcessAsync(record, CancellationToken.None));

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error processing Event record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    #endregion

    #region Logging Tests

    [Fact]
    public async Task EnrichAsync_ShouldLogInformationMessages()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Enriching Event record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_ShouldLogInformationMessages()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<EventDataHubModel>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Processing Event record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Successfully processed and pushed Event record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    #endregion

    #region CancellationToken Tests

    [Fact]
    public async Task EnrichAsync_WithCancelledToken_ExceptionPropagatesFromCatchBlock()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act & Assert — exception propagates from catch block
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await _processor.EnrichAsync(record, cts.Token));

        record.Status.Should().Be(RecordStatus.Failed);
    }

    [Fact]
    public async Task ProcessAsync_WithCancelledToken_ShouldRespectCancellation()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var cts = new CancellationTokenSource();
        cts.Cancel();

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await _processor.ProcessAsync(record, cts.Token));
    }

    #endregion

    #region Helper Methods

    private static MigrationRecord CreateValidMigrationRecord()
    {
        var eventData = new EventDataHubModel
        {
            Name = "Annual Conference 2024",
            Description = "<p>Join us for our annual conference.</p>",
            StartDate = "2024-06-15T09:00:00",
            IsActive = true,
            Registration = new EventRegistrationDetails
            {
                Url = "https://example.com/register",
                StartDate = "2024-01-01T00:00:00",
                EndDate = "2024-06-10T00:00:00"
            }
        };

        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Event",
            ExternalId = "event-001",
            RawData = JsonSerializer.Serialize(eventData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private void SetupSuccessfulDataHubCalls()
    {
        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Event",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    #endregion
}
