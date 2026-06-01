using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.EntityEnrichment.Processors;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Core.Models.Entities;
using MCProHistoryMigration.Common;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.EntityEnrichment;

/// <summary>
/// Comprehensive unit tests for PaymentProcessor
/// Tests enrichment logic, DataHub integration, error handling, and all code paths
/// </summary>
public class PaymentProcessorTests
{
    private readonly Mock<IDataHubService> _mockDataHubService;
    private readonly Mock<IMigrationRepository> _mockRepository;
    private readonly Mock<ILogger<PaymentProcessor>> _mockLogger;
    private readonly Mock<IDataDogMetrics> _mockMetrics;
    private readonly Mock<CommonHelper> _mockCommonHelper;
    private readonly PaymentProcessor _processor;

    public PaymentProcessorTests()
    {
        _mockDataHubService = new Mock<IDataHubService>();
        _mockRepository = new Mock<IMigrationRepository>();
        _mockLogger = new Mock<ILogger<PaymentProcessor>>();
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

        _processor = new PaymentProcessor(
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
        Assert.NotNull(_processor);
        Assert.Equal("Payment", _processor.EntityType);
    }

    #endregion

    #region EntityType Tests

    [Fact]
    public void EntityType_ShouldReturnPayment()
    {
        // Act
        var entityType = _processor.EntityType;

        // Assert
        Assert.Equal("Payment", entityType);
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
        Assert.NotNull(result);
        Assert.Equal(record.RecordId, result!.RecordId);
        Assert.Equal(record.ExternalId, result.ExternalId);
        Assert.Equal(record.MdpClientId.ToString(), result.ClientId);
        Assert.NotNull(result.Data);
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
    public async Task EnrichAsync_WithEmptyInvoiceGuid_ShouldReturnEnrichedEntityWithoutDataHubLookup()
    {
        // Arrange
        var record = CreateMigrationRecordWithEmptyInvoiceGuid();
        SetupSuccessfulDataHubCalls();

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(record.RecordId, result!.RecordId);
        Assert.Equal(record.ExternalId, result.ExternalId);
        Assert.Equal(record.MdpClientId.ToString(), result.ClientId);
        
        // Verify NO DataHub lookups were performed because InvoiceGuid is empty
        _mockDataHubService.Verify(
            s => s.GetEntityWithRetryAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task EnrichAsync_WithValidInvoiceGuid_ShouldLookupExistingPaymentInDataHub()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var invoiceGuid = Guid.NewGuid();
        var paymentData = CreatePaymentData(invoiceGuid);
        record.RawData = JsonSerializer.Serialize(paymentData);

        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert - Now verifies both Payment Record lookup and Invoice lookup
        _mockDataHubService.Verify(
            s => s.GetEntityWithRetryAsync(
                record.ExternalId,
                "Payment",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()),
            Times.Once);
            
        _mockDataHubService.Verify(
            s => s.GetEntityWithRetryAsync(
                invoiceGuid.ToString(),
                EntityTypeConstants.Invoice,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EnrichAsync_WhenExistingEntityFound_ShouldSetInvoiceIdAndUpdateRecord()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var invoiceGuid = Guid.NewGuid();
        var paymentData = CreatePaymentData(invoiceGuid);
        record.RawData = JsonSerializer.Serialize(paymentData);

        var existingInvoiceId = Guid.NewGuid().ToString();
        var existingEntity = new DataHubEntity { EntityRecordId = existingInvoiceId };

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                invoiceGuid.ToString(),
                EntityTypeConstants.Invoice,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingEntity);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        var enrichedData = result!.Data as TblInvoiceItemPayment;
        Assert.NotNull(enrichedData);
        Assert.Equal(existingInvoiceId, enrichedData!.InvoiceId);
        
        _mockRepository.Verify(
            r => r.UpdateRecordAsync(record, It.IsAny<CancellationToken>()),
            Times.AtLeast(2));
    }

    [Fact]
    public async Task EnrichAsync_WhenNoExistingEntityFound_ShouldStillReturnEnrichedEntity()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var invoiceGuid = Guid.NewGuid();
        var paymentData = CreatePaymentData(invoiceGuid);
        record.RawData = JsonSerializer.Serialize(paymentData);

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                It.IsAny<string>(),
                EntityTypeConstants.Invoice,
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((DataHubEntity?)null);

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.NotNull(result!.Data);
    }

    [Fact]
    public async Task EnrichAsync_ShouldTrackRecordsEnrichedMetric()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        _mockMetrics.Verify(
            m => m.TrackRecordsEnriched("Payment", 1),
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
            EntityType = "Payment",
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
        Assert.Null(result);
        Assert.Equal(RecordStatus.Failed, record.Status);
        Assert.Contains("Failed to deserialize Payment data", record.ErrorMessage);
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
            EntityType = "Payment",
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
        Assert.Null(result);
        Assert.Equal(RecordStatus.Failed, record.Status);
        Assert.NotNull(record.ErrorMessage);
        Assert.NotEmpty(record.ErrorMessage);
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
        Assert.Null(result);
        Assert.Equal(RecordStatus.Failed, record.Status);
        Assert.Equal("DataHub connection failed", record.ErrorMessage);
    }

    [Fact]
    public async Task EnrichAsync_WhenRepositoryThrowsException_ShouldSetStatusToFailedButExceptionPropagates()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Database error"));

        // Act & Assert
        await Assert.ThrowsAsync<Exception>(async () =>
            await _processor.EnrichAsync(record, CancellationToken.None));

        Assert.Equal(RecordStatus.Failed, record.Status);
        Assert.Equal("Database error", record.ErrorMessage);
    }

    [Fact]
    public async Task EnrichAsync_WithException_ShouldLogErrorBeforeUpdatingRecord()
    {
        // Arrange
        var record = CreateValidMigrationRecord();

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
        Assert.Null(result);

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error enriching Payment record")),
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
                It.IsAny<TblInvoiceItemPayment>(),
                record.ExternalId,
                "Payment",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        Assert.Equal(RecordStatus.Completed, record.Status);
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
                It.IsAny<TblInvoiceItemPayment>(),
                record.ExternalId,
                "Payment",
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        _mockDataHubService.Verify(
            s => s.PushEntityAsync(
                It.IsAny<TblInvoiceItemPayment>(),
                record.ExternalId,
                "Payment",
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
                It.IsAny<TblInvoiceItemPayment>(),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Successfully processed and pushed Payment record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_WithValidInvoiceGuid_ShouldLookupExistingPaymentInDataHub()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var invoiceGuid = Guid.NewGuid();
        var paymentData = CreatePaymentData(invoiceGuid);
        record.RawData = JsonSerializer.Serialize(paymentData);

        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<TblInvoiceItemPayment>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        _mockDataHubService.Verify(
            s => s.GetEntityWithRetryAsync(
                invoiceGuid.ToString(),
                EntityTypeConstants.Invoice,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_WhenExistingEntityFound_ShouldSetDataHubIdOnRecord()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var invoiceGuid = Guid.NewGuid();
        var paymentData = CreatePaymentData(invoiceGuid);
        record.RawData = JsonSerializer.Serialize(paymentData);

        var existingInvoiceId = Guid.NewGuid().ToString();
        var existingEntity = new DataHubEntity { EntityRecordId = existingInvoiceId };

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                invoiceGuid.ToString(),
                EntityTypeConstants.Invoice,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingEntity);

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<TblInvoiceItemPayment>(),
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
        Assert.Equal(existingInvoiceId, record.DataHubId);
    }

    #endregion

    #region ProcessAsync Tests - Error Scenarios

    [Fact]
    public async Task ProcessAsync_WithEmptyInvoiceGuid_ShouldSetStatusToFailedAndNotProcess()
    {
        // Arrange
        var record = CreateMigrationRecordWithEmptyInvoiceGuid();

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        Assert.Equal(RecordStatus.Failed, record.Status);
        Assert.Equal("No valid InvoiceGuid - cannot process payment without invoice reference", record.ErrorMessage);

        _mockDataHubService.Verify(
            s => s.PushEntityAsync(
                It.IsAny<TblInvoiceItemPayment>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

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
            EntityType = "Payment",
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

        Assert.Equal(RecordStatus.Failed, record.Status);
        Assert.Contains("Failed to deserialize Payment data", record.ErrorMessage);
    }

    [Fact]
    public async Task ProcessAsync_WhenPushEntityFails_ShouldThrowAndSetStatusToFailed()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<TblInvoiceItemPayment>(),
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

        Assert.Equal(RecordStatus.Failed, record.Status);
        Assert.Equal("Failed to push entity to DataHub", record.ErrorMessage);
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

        Assert.Equal(RecordStatus.Failed, record.Status);
        Assert.Equal("DataHub connection failed", record.ErrorMessage);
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Error processing Payment record")),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Enriching Payment record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task EnrichAsync_WithEmptyInvoiceGuid_ShouldLogWarning()
    {
        // Arrange
        var record = CreateMigrationRecordWithEmptyInvoiceGuid();
        SetupSuccessfulDataHubCalls();

        // Act
        await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("does not have an InvoiceGuid")),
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
                It.IsAny<TblInvoiceItemPayment>(),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Processing Payment record")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_WithEmptyInvoiceGuid_ShouldLogWarning()
    {
        // Arrange
        var record = CreateMigrationRecordWithEmptyInvoiceGuid();

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("No valid InvoiceGuid found")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task EnrichAsync_WhenExistingEntityFound_ShouldLogInformationWithDataHubId()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var invoiceGuid = Guid.NewGuid();
        var paymentData = CreatePaymentData(invoiceGuid);
        record.RawData = JsonSerializer.Serialize(paymentData);

        var existingInvoiceId = Guid.NewGuid().ToString();
        var existingEntity = new DataHubEntity { EntityRecordId = existingInvoiceId };

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                invoiceGuid.ToString(),
                EntityTypeConstants.Invoice,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingEntity);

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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Found existing Invoice Record in DataHub")),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_WhenExistingEntityFound_ShouldLogInformationWithDataHubId()
    {
        // Arrange
        var record = CreateValidMigrationRecord();
        var invoiceGuid = Guid.NewGuid();
        var paymentData = CreatePaymentData(invoiceGuid);
        record.RawData = JsonSerializer.Serialize(paymentData);

        var existingInvoiceId = Guid.NewGuid().ToString();
        var existingEntity = new DataHubEntity { EntityRecordId = existingInvoiceId };

        _mockDataHubService
            .Setup(s => s.GetEntityWithRetryAsync(
                invoiceGuid.ToString(),
                EntityTypeConstants.Invoice,
                record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingEntity);

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<TblInvoiceItemPayment>(),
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
                It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("Found existing Payment in DataHub")),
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

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await _processor.EnrichAsync(record, cts.Token));

        Assert.Equal(RecordStatus.Failed, record.Status);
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
        var paymentData = CreatePaymentData(Guid.NewGuid());

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Payment",
            ExternalId = "1",
            RawData = JsonSerializer.Serialize(paymentData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        SetupSuccessfulDataHubCalls();

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.IsType<TblInvoiceItemPayment>(result!.Data);
    }

    [Fact]
    public async Task EnrichAsync_WithObjectRawData_ShouldDeserializeCorrectly()
    {
        // Arrange
        var paymentData = CreatePaymentData(Guid.NewGuid());

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Payment",
            ExternalId = "1",
            RawData = paymentData,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        SetupSuccessfulDataHubCalls();

        // Act
        var result = await _processor.EnrichAsync(record, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.IsType<TblInvoiceItemPayment>(result!.Data);
    }

    [Fact]
    public async Task ProcessAsync_WithPropertyNameCaseInsensitive_ShouldDeserializeCorrectly()
    {
        // Arrange
        var invoiceGuid = Guid.NewGuid();
        var jsonWithDifferentCasing = @"{
            ""intitemidfk"": 123,
            ""payment_invoiceguid"": """ + invoiceGuid.ToString() + @""",
            ""invoiceid"": ""test-invoice-id"",
            ""datdatecreated"": """ + DateTime.UtcNow.ToString("o") + @""",
            ""dblamount"": 100.50,
            ""type"": ""Account"",
            ""currency"": ""USD"",
            ""status"": ""Completed""
        }";

        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Payment",
            ExternalId = "1",
            RawData = jsonWithDifferentCasing,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };

        SetupSuccessfulDataHubCalls();

        _mockDataHubService
            .Setup(s => s.PushEntityAsync(
                It.IsAny<TblInvoiceItemPayment>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record, CancellationToken.None);

        // Assert
        Assert.Equal(RecordStatus.Completed, record.Status);
    }

    [Fact]
    public async Task EnrichAsync_WithJsonException_ShouldHandleGracefully()
    {
        // Arrange
        var record = new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Payment",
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
        Assert.Null(result);
        Assert.Equal(RecordStatus.Failed, record.Status);
    }

    #endregion

    #region Helper Methods

    private MigrationRecord CreateValidMigrationRecord()
    {
        var paymentData = CreatePaymentData(Guid.NewGuid());

        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Payment",
            ExternalId = "1",
            RawData = JsonSerializer.Serialize(paymentData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private MigrationRecord CreateMigrationRecordWithEmptyInvoiceGuid()
    {
        var paymentData = new TblInvoiceItemPayment
        {
            IntItemIdFk = 123,
            Payment_InvoiceGuid = Guid.Empty,
            InvoiceId = "test-invoice-id",
            DatDateCreated = DateTime.UtcNow,
            DblAmount = 100.50m,
            Type = "Account",
            Currency = "USD",
            Status = "Completed"
        };

        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            MigrationId = Guid.NewGuid(),
            MdpClientId = Guid.NewGuid(),
            BatchId = Guid.NewGuid(),
            EntityType = "Payment",
            ExternalId = "1",
            RawData = JsonSerializer.Serialize(paymentData),
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow
        };
    }

    private TblInvoiceItemPayment CreatePaymentData(Guid invoiceGuid)
    {
        return new TblInvoiceItemPayment
        {
            IntItemIdFk = 123,
            Payment_InvoiceGuid = invoiceGuid,
            InvoiceId = "test-invoice-id",
            DatDateCreated = DateTime.UtcNow,
            DblAmount = 100.50m,
            Type = "Account",
            Currency = "USD",
            Status = "Completed",
            IntPaymentOption = 1,
            StrCcname = "John Doe",
            StrCctype = "Visa",
            StrRefNo = "REF-001"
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
