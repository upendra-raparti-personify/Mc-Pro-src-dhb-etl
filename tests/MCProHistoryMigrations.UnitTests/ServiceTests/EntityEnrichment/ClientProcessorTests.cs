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
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Core.Models.Entities;
using MCProHistoryMigration.EntityEnrichment.Processors;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Common;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.EntityEnrichment;

/// <summary>
/// Comprehensive unit tests for ClientProcessor
/// Tests enrichment logic, DataHub integration, error handling, and all code paths
/// </summary>
public class ClientProcessorTests
{
    private readonly Mock<IDataHubService> _mockDataHubService;
    private readonly Mock<IMigrationRepository> _mockRepository;
    private readonly Mock<ILogger<ClientProcessor>> _mockLogger;
    private readonly Mock<IDataDogMetrics> _mockMetrics;
    private readonly Mock<CommonHelper> _mockCommonHelper;
    private readonly ClientProcessor _processor;

    public ClientProcessorTests()
    {
        _mockDataHubService = new Mock<IDataHubService>();
        _mockRepository = new Mock<IMigrationRepository>();
        _mockLogger = new Mock<ILogger<ClientProcessor>>();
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
        ) { CallBase = true };

        _processor = new ClientProcessor(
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
        // Act & Assert
        _processor.Should().NotBeNull();
        _processor.EntityType.Should().Be("Client");
    }

    #endregion

    #region EntityType Tests

    [Fact]
    public void EntityType_ShouldReturnClient()
    {
        // Act
        var entityType = _processor.EntityType;

        // Assert
        entityType.Should().Be("Client");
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
    public async Task EnrichAsync_WithExistingClientInDataHub_ShouldUpdateDataHubId()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var existingDataHubId = Guid.NewGuid().ToString();

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                record.ExternalId,
                "Client",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = existingDataHubId });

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

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                It.IsAny<string>(),
                "Client",
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((DataHubEntity?)null);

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
    public async Task EnrichAsync_ShouldUseCorrectEntityType()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        _mockDataHubService.Verify(
            s => s.GetEntityWithRetryAsync(
                record.ExternalId,
                "Client",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()),
            Times.Once);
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
            EntityType = "Client",
            ExternalId = "49095",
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
        record.ErrorMessage.Should().Contain("Failed to deserialize Client data");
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
            EntityType = "Client",
            ExternalId = "49095",
            RawData = "{ invalid json }", // Invalid JSON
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

        // Mock GetDataHubIdAsync directly — GetDataHubIdAsync internally swallows exceptions
        // from GetEntityWithRetryAsync, so we must throw at the GetDataHubIdAsync level.
        _mockCommonHelper
            .Setup(h => h.GetDataHubIdAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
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

        // First call throws, then in catch block it throws again
        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        // Act & Assert - Exception propagates from the catch block's UpdateRecordAsync
        await Assert.ThrowsAsync<Exception>(async () =>
            await _processor.EnrichAsync(record, CancellationToken.None));

        // The record status was set to Failed before the second exception
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Be("Database error");
    }

    [Fact]
    public async Task EnrichAsync_WithException_ShouldLogErrorBeforeUpdatingRecord()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        // Setup to throw on first update (setting Processing status), succeed on catch block update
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

        // Verify error was logged
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error enriching Client record")),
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
                It.IsAny<SchoolConfigInfo>(),
                record.ExternalId,
                "Client",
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
                It.IsAny<SchoolConfigInfo>(),
                record.ExternalId,
                "Client",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        _mockDataHubService.Verify(
            s => s.PushEntityAsync(
                It.IsAny<SchoolConfigInfo>(),
                record.ExternalId,
                "Client",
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

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                record.ExternalId,
                "Client",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = existingDataHubId });

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<SchoolConfigInfo>(),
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

    [Fact]
    public async Task ProcessAsync_ShouldLogSuccessMessage()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<SchoolConfigInfo>(),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Successfully processed and pushed Client record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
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
            EntityType = "Client",
            ExternalId = "49095",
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
        record.ErrorMessage.Should().Contain("Failed to deserialize Client data");
    }

    [Fact]
    public async Task ProcessAsync_WhenPushEntityFails_ShouldThrowAndSetStatusToFailed()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<SchoolConfigInfo>(),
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

        // Mock GetDataHubIdAsync directly — GetDataHubIdAsync internally swallows exceptions
        // from GetEntityWithRetryAsync, so we must throw at the GetDataHubIdAsync level.
        _mockCommonHelper
            .Setup(h => h.GetDataHubIdAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error processing Client record")),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Enriching Client record")),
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
                It.IsAny<SchoolConfigInfo>(),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Processing Client record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task EnrichAsync_WithExistingClient_ShouldLogDataHubIdFound()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var existingDataHubId = Guid.NewGuid().ToString();

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                record.ExternalId,
                "Client",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = existingDataHubId });

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Found existing Client in DataHub")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_WithExistingClient_ShouldLogDataHubIdFound()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var existingDataHubId = Guid.NewGuid().ToString();

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                record.ExternalId,
                "Client",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = existingDataHubId });

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<SchoolConfigInfo>(),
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
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Found existing Client in DataHub")),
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

        // Act & Assert - Exception propagates from catch block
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

    #region Data Deserialization Tests

    [Fact]
    public async Task EnrichAsync_WithStringRawData_ShouldDeserializeCorrectly()
    {
        // Arrange
        var clientData = new SchoolConfigInfo
        {
            AutSchoolId = 123,
            ClientGuid = Guid.NewGuid(),
            TxtSchoolName = "Test School",
            TxtSiteName = "Test Site",
            TxtSiteUrl = "https://test.example.com",
            TxtLocaleCode = "en-US",
            DblGmtOffset = -5.0,
            DatCreated = DateTime.UtcNow,
            BlnActive = 1
        };

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Client",
            ExternalId = "123",
            RawData = JsonSerializer.Serialize(clientData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        SetupSuccessfulDataHubCalls();

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.Data.Should().BeOfType<SchoolConfigInfo>();
    }

    [Fact]
    public async Task EnrichAsync_WithObjectRawData_ShouldDeserializeCorrectly()
    {
        // Arrange
        var clientData = new SchoolConfigInfo
        {
            AutSchoolId = 123,
            ClientGuid = Guid.NewGuid(),
            TxtSchoolName = "Test School",
            TxtSiteName = "Test Site",
            TxtSiteUrl = "https://test.example.com",
            TxtLocaleCode = "en-US",
            DblGmtOffset = -5.0,
            DatCreated = DateTime.UtcNow,
            BlnActive = 1
        };

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Client",
            ExternalId = "123",
            RawData = clientData, // Object instead of string
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        SetupSuccessfulDataHubCalls();

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.Data.Should().BeOfType<SchoolConfigInfo>();
    }

    [Fact]
    public async Task ProcessAsync_WithPropertyNameCaseInsensitive_ShouldDeserializeCorrectly()
    {
        // Arrange - JSON with different casing
        var jsonWithDifferentCasing = @"{
            ""autSchoolId"": 123,
            ""clientguid"": """ + Guid.NewGuid().ToString() + @""",
            ""txtschoolname"": ""Test School"",
            ""txtsitename"": ""Test Site"",
            ""txtsiteurl"": ""https://test.example.com""
        }";

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Client",
            ExternalId = "123",
            RawData = jsonWithDifferentCasing,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<SchoolConfigInfo>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        record.Status.Should().Be(RecordStatus.Completed);
    }

    #endregion

    #region Helper Methods

    private MigrationRecord CreateValidMigrationRecord()
    {
        var clientData = new SchoolConfigInfo
        {
            AutSchoolId = 123,
            ClientGuid = Guid.NewGuid(),
            TxtSchoolName = "Test School",
            TxtSiteName = "Test Site",
            TxtSiteUrl = "https://test.example.com",
            TxtLocaleCode = "en-US",
            DblGmtOffset = -5.0,
            DatCreated = DateTime.UtcNow,
            BlnActive = 1,
            TxtYasubdomain = "test",
            TblMdpclientConfig = new TblMdpclientConfig
            {
                IntClientIdFk = 123,
                StrMdpclientId = "MDP-123",
                BlnHistoryRecordLoaded = false,
                BlnLiveIntegration = true,
                BlnMemberPortalIntegration = true
            },
            SchoolInfo = new SchoolInfo
            {
                AutId = 1,
                IntSchoolId = 123,
                TxtSchoolName = "Test School",
                TxtSchoolPhone = "555-1234",
                TxtSchoolContactEmail = "test@example.com",
                TxtSchoolAddress1 = "123 Main St",
                TxtSchoolCity = "Test City",
                TxtSchoolState = "TS",
                TxtSchoolZip = "12345",
                TxtSchoolCountry = "USA"
            }
        };

        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Client",
            ExternalId = "123",
            RawData = JsonSerializer.Serialize(clientData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private void SetupSuccessfulDataHubCalls()
    {
        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                It.IsAny<string>(),
                "Client",
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((DataHubEntity?)null);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    #endregion
}


