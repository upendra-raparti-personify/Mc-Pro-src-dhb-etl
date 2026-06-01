using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Core.Models.Entities;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.EntityEnrichment.Processors;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Common;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.EntityEnrichment;

/// <summary>
/// Comprehensive unit tests for InvoiceProcessor
/// Tests enrichment logic, DataHub integration, error handling, and all code paths
/// </summary>
public class InvoiceProcessorTests
{
    private readonly Mock<IDataHubService> _mockDataHubService;
    private readonly Mock<IMigrationRepository> _mockRepository;
    private readonly Mock<ILogger<InvoiceProcessor>> _mockLogger;
    private readonly Mock<IDataDogMetrics> _mockMetrics;
    private readonly Mock<IOptions<DataHubOptions>> _mockDataHubOptions;
    private readonly Mock<CommonHelper> _mockCommonHelper;
    private readonly InvoiceProcessor _processor;

    public InvoiceProcessorTests()
    {
        _mockDataHubService = new Mock<IDataHubService>();
        _mockRepository = new Mock<IMigrationRepository>();
        _mockLogger = new Mock<ILogger<InvoiceProcessor>>();
        _mockMetrics = new Mock<IDataDogMetrics>();
        _mockDataHubOptions = new Mock<IOptions<DataHubOptions>>();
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

        // Setup DataHub options with default product ID
        _mockDataHubOptions.Setup(x => x.Value).Returns(new DataHubOptions
        {
            ProductId = "4588bf0a-6aaf-470b-89fb-668cf49a34c3"
        });

        _processor = new InvoiceProcessor(
            _mockDataHubService.Object,
            _mockRepository.Object,
            _mockLogger.Object,
            _mockMetrics.Object,
            _mockDataHubOptions.Object,
            _mockCommonHelper.Object);
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_WithValidDependencies_ShouldInitialize()
    {
        // Act & Assert
        _processor.Should().NotBeNull();
        _processor.EntityType.Should().Be("Invoice");
    }

    #endregion

    #region EntityType Tests

    [Fact]
    public void EntityType_ShouldReturnInvoice()
    {
        // Act
        var entityType = _processor.EntityType;

        // Assert
        entityType.Should().Be("Invoice");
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
    public async Task EnrichAsync_WithNoExistingEntity_ShouldStillReturnEnrichedEntity()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Invoice",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Person",
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Order",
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
    public async Task EnrichAsync_ShouldUseCorrectEntityType()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert - InvoiceProcessor calls commonHelper.GetDataHubIdAsync (not GetEntityWithRetryAsync directly)
        _mockCommonHelper.Verify(
            x => x.GetDataHubIdAsync(
                "Invoice",
                record.ExternalId,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EnrichAsync_WithPersonLinked_ShouldFetchPersonFromDataHub()
    {
        // Arrange
        var record = CreateValidMigrationRecordWithPerson();
        var personDataHubId = Guid.NewGuid();

        // InvoiceProcessor uses PersonMapper.GetPersonDataHubIdAsync which calls:
        // 1. repository.GetPersonDataHubIdAsync (cache lookup) -> returns null
        // 2. dataHubService.GetEntityWithRetryAsync("12345", "Person", ...) -> returns personDataHubId
        _mockRepository
            .Setup(r => r.GetPersonDataHubIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                "12345",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                "12345",
                "Person",
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataHubEntity { EntityRecordId = personDataHubId.ToString() });

        _mockRepository
            .Setup(r => r.GetPersonCountByDataHubIDAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        _mockRepository
            .Setup(r => r.UpsertPersonMappingAsync(
                It.IsAny<PersonDataHubIdMapping>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Invoice",
                record.ExternalId,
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
        // Verify PersonMapper called GetEntityWithRetryAsync with the person's CdbId
        _mockDataHubService.Verify(
            s => s.GetEntityWithRetryAsync(
                "12345",
                "Person",
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EnrichAsync_WithOrderLinked_ShouldFetchOrderFromDataHub()
    {
        // Arrange
        var record = CreateValidMigrationRecordWithOrder();
        var orderDataHubId = Guid.NewGuid().ToString();

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Order",
                "999",
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(orderDataHubId);

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(
                "Invoice",
                record.ExternalId,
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
        _mockCommonHelper.Verify(
            x => x.GetDataHubIdAsync(
                "Order",
                "999",
                It.IsAny<string>(),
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
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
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
        record.ErrorMessage.Should().Contain("Failed to deserialize Invoice data");
    }

    [Fact]
    public async Task EnrichAsync_WithInvalidJsonData_ShouldSetStatusToFailedAndReturnNull()
    {
        // Arrange
        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
            ExternalId = "1",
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

        _mockCommonHelper
            .Setup(x => x.GetDataHubIdAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error enriching Invoice record")),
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
                It.IsAny<TblInvoice>(),
                record.ExternalId,
                "Invoice",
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
                It.IsAny<TblInvoice>(),
                record.ExternalId,
                "Invoice",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        _mockDataHubService.Verify(
            s => s.PushEntityAsync(
                It.IsAny<TblInvoice>(),
                record.ExternalId,
                "Invoice",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_ShouldLogSuccessMessage()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<TblInvoice>(),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Successfully processed and pushed Invoice record")),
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
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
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
        record.ErrorMessage.Should().Contain("Failed to deserialize Invoice data");
    }

    [Fact]
    public async Task ProcessAsync_WhenPushEntityFails_ShouldThrowAndSetStatusToFailed()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<TblInvoice>(),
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
            .Setup(x => x.GetDataHubIdAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error processing Invoice record")),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Enriching Invoice record")),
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
                It.IsAny<TblInvoice>(),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Processing Invoice record")),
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
        var invoiceData = new TblInvoice
        {
            InvoiceGuid = Guid.NewGuid(),
            IntSchoolIdFk = 123,
            IntInvoiceNo = 1001,
            StrTrxType = "INV",
            DatInvoiceDate = DateTime.UtcNow,
            IntTermDays = 30
        };

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
            ExternalId = "1",
            RawData = JsonSerializer.Serialize(invoiceData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        SetupSuccessfulDataHubCalls();

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.Data.Should().BeOfType<TblInvoice>();
    }

    [Fact]
    public async Task EnrichAsync_WithObjectRawData_ShouldDeserializeCorrectly()
    {
        // Arrange
        var invoiceData = new TblInvoice
        {
            InvoiceGuid = Guid.NewGuid(),
            IntSchoolIdFk = 123,
            IntInvoiceNo = 1001,
            StrTrxType = "INV",
            DatInvoiceDate = DateTime.UtcNow,
            IntTermDays = 30
        };

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
            ExternalId = "1",
            RawData = invoiceData, // Object instead of string
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        SetupSuccessfulDataHubCalls();

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result!.Data.Should().BeOfType<TblInvoice>();
    }

    [Fact]
    public async Task ProcessAsync_WithPropertyNameCaseInsensitive_ShouldDeserializeCorrectly()
    {
        // Arrange - JSON with different casing
        var jsonWithDifferentCasing = @"{
            ""invoiceguid"": """ + Guid.NewGuid().ToString() + @""",
            ""intschoolidfk"": 123,
            ""intinvoiceno"": 1001,
            ""strtrxtype"": ""INV"",
            ""datinvoicedate"": """ + DateTime.UtcNow.ToString("o") + @""",
            ""inttermdays"": 30
        }";

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
            ExternalId = "1",
            RawData = jsonWithDifferentCasing,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<TblInvoice>(),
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

    [Fact]
    public async Task EnrichAsync_WithJsonException_ShouldHandleGracefully()
    {
        // Arrange - Completely malformed JSON
        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
            ExternalId = "1",
            RawData = "{ this is not valid json at all }",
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
    }

    #endregion

    #region Helper Methods

    private MigrationRecord CreateValidMigrationRecord()
    {
        var invoiceData = new TblInvoice
        {
            InvoiceGuid = Guid.NewGuid(),
            IntSchoolIdFk = 123,
            IntInvoiceNo = 1001,
            StrTrxType = "INV",
            DatInvoiceDate = DateTime.UtcNow,
            IntTermDays = 30,
            StrRefNo = "REF-001",
            IntPaymentOption = 1
        };

        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
            ExternalId = invoiceData.InvoiceGuid.ToString(),
            RawData = JsonSerializer.Serialize(invoiceData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private MigrationRecord CreateValidMigrationRecordWithPerson()
    {
        var invoiceData = new TblInvoice
        {
            InvoiceGuid = Guid.NewGuid(),
            IntSchoolIdFk = 123,
            IntInvoiceNo = 1001,
            StrTrxType = "INV",
            DatInvoiceDate = DateTime.UtcNow,
            IntTermDays = 30,
            IntCdbidFk = 12345,
            IntCdbidFkNavigation = new TblCdbPeople
            {
                CdbId = 12345,
                StrFirstName = "John",
                StrLastName = "Doe"
            }
        };

        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
            ExternalId = invoiceData.InvoiceGuid.ToString(),
            RawData = JsonSerializer.Serialize(invoiceData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private MigrationRecord CreateValidMigrationRecordWithOrder()
    {
        var invoiceData = new TblInvoice
        {
            InvoiceGuid = Guid.NewGuid(),
            IntSchoolIdFk = 123,
            IntInvoiceNo = 1001,
            StrTrxType = "INV",
            DatInvoiceDate = DateTime.UtcNow,
            IntTermDays = 30,
            TblCustomerOrders = new List<TblCustomerOrders>
            {
                new TblCustomerOrders
                {
                    AutOrderId = 999,
                    IntOrderStatus = 1,
                    DblOrderTotal = 100.00
                }
            }
        };

        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
            ExternalId = invoiceData.InvoiceGuid.ToString(),
            RawData = JsonSerializer.Serialize(invoiceData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private MigrationRecord CreateValidMigrationRecordWithPersonAndOrder()
    {
        var invoiceData = new TblInvoice
        {
            InvoiceGuid = Guid.NewGuid(),
            IntSchoolIdFk = 123,
            IntInvoiceNo = 1001,
            StrTrxType = "INV",
            DatInvoiceDate = DateTime.UtcNow,
            IntTermDays = 30,
            IntCdbidFk = 12345,
            IntCdbidFkNavigation = new TblCdbPeople
            {
                CdbId = 12345,
                StrFirstName = "John",
                StrLastName = "Doe"
            },
            TblCustomerOrders = new List<TblCustomerOrders>
            {
                new TblCustomerOrders
                {
                    AutOrderId = 999,
                    IntOrderStatus = 1,
                    DblOrderTotal = 100.00
                }
            }
        };

        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Invoice",
            ExternalId = invoiceData.InvoiceGuid.ToString(),
            RawData = JsonSerializer.Serialize(invoiceData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private void SetupSuccessfulDataHubCalls()
    {
        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((DataHubEntity?)null);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    #endregion
}
