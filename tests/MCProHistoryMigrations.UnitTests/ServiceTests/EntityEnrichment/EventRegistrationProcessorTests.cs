using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.EntityEnrichment.Processors;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.EntityEnrichment;

/// <summary>
/// Unit tests for EventRegistrationProcessor using the API-based DataHub model.
/// RawData contains a serialized EventRegistrationDataHubModel (flat PascalCase format).
/// Note: CommonHelper.DeserializeEntity is not virtual — tests use real serialized RawData
/// rather than mocking it.
/// </summary>
public class EventRegistrationProcessorTests
{
    private readonly Mock<IDataHubService> _mockDataHubService;
    private readonly Mock<IMigrationRepository> _mockRepository;
    private readonly Mock<ILogger<EventRegistrationProcessor>> _mockLogger;
    private readonly Mock<IDataDogMetrics> _mockMetrics;
    private readonly Mock<CommonHelper> _mockCommonHelper;
    private readonly EventRegistrationProcessor _processor;

    // Canonical sample data matching the aggregator API response
    private static readonly Guid TestMdpClientId = Guid.NewGuid();
    private static readonly Guid TestEventId = Guid.Parse("b81ba229-7561-4980-9959-a38c53eef6d1");
    private static readonly Guid TestPersonId = Guid.Parse("1e283536-d4da-49b7-b3c6-1cf3ebf20e77");

    private static readonly EventRegistrationDataHubModel SampleModel = new()
    {
        ExternalId = "reg-external-001",
        MdpClientId = TestMdpClientId,
        Name = "Event 06/05",
        Status = "Approved",
        EventId = TestEventId,
        PersonId = TestPersonId,
        Quantity = 1,
        ManageUrl = "https://professional2.site-ym.com/events/register.aspx?id=2060085&itemid=064cc3c8-6ed3-4c5e-9840-c444c6cf1f43",
        Description = "",
        Fees = new EventRegistrationFees { RegQty = 1, Currency = "USD", AdditionalFee = 0, CancellationFee = 0 },
        Dates = new EventRegistrationDates { RegistrationDate = DateTime.Parse("2026-05-08T01:48:31.87") },
        Discount = new EventRegistrationDiscount { DiscountApplied = false },
        SessionDetails = [new EventRegistrationSessionDetail { SeatCount = 1 }]
    };

    private static readonly string SerializedSampleModel = JsonSerializer.Serialize(SampleModel);

    public EventRegistrationProcessorTests()
    {
        _mockDataHubService = new Mock<IDataHubService>();
        _mockRepository = new Mock<IMigrationRepository>();
        _mockLogger = new Mock<ILogger<EventRegistrationProcessor>>();
        _mockMetrics = new Mock<IDataDogMetrics>();

        var mockEntityMappingRepo = new Mock<IEntityMappingRepository>();
        var mockHelperLogger = new Mock<ILogger<CommonHelper>>();
        var mockCache = new Mock<IMemoryCache>();
        var mockConfig = new Mock<IConfiguration>();
        var mockConnStrSection = new Mock<IConfigurationSection>();
        mockConnStrSection.Setup(s => s["MigrationDatabase"]).Returns((string?)null);
        mockConfig.Setup(c => c.GetSection("ConnectionStrings")).Returns(mockConnStrSection.Object);

        _mockCommonHelper = new Mock<CommonHelper>(
            _mockDataHubService.Object,
            mockEntityMappingRepo.Object,
            mockHelperLogger.Object,
            mockCache.Object,
            mockConfig.Object);

        _processor = new EventRegistrationProcessor(
            _mockDataHubService.Object,
            _mockRepository.Object,
            _mockLogger.Object,
            _mockMetrics.Object,
            _mockCommonHelper.Object);
    }

    // ── Factory helpers ───────────────────────────────────────────────────────

    private static MigrationRecord BuildRecord(
        string externalId = "reg-external-001",
        string? rawData = null,
        Guid mdpClientId = default)
    {
        return new MigrationRecord
        {
            RecordId = Guid.NewGuid(),
            ExternalId = externalId,
            MdpClientId = mdpClientId == default ? TestMdpClientId : mdpClientId,
            RawData = rawData ?? SerializedSampleModel,
            Status = RecordStatus.Pending
        };
    }

    // ── EntityType ────────────────────────────────────────────────────────────

    [Fact]
    public void EntityType_ShouldReturn_EventRegistration()
    {
        _processor.EntityType.Should().Be("EventRegistration");
    }

    // ── EnrichAsync — happy path ──────────────────────────────────────────────

    [Fact]
    public async Task EnrichAsync_WithValidData_ShouldReturnEnrichedEntity()
    {
        // Arrange — RawData is real serialized model; DeserializeEntity runs the real implementation
        var record = BuildRecord();
        SetupNoExistingDataHubId();

        // Act
        var result = await _processor.EnrichAsync(record);

        // Assert
        result.Should().NotBeNull();
        result!.RecordId.Should().Be(record.RecordId);
        result.ExternalId.Should().Be(record.ExternalId);
        result.ClientId.Should().Be(TestMdpClientId.ToString());
        result.Data.Should().BeAssignableTo<EventRegistrationDataHubModel>();

        var data = (EventRegistrationDataHubModel)result.Data!;
        data.Name.Should().Be("Event 06/05");
        data.Status.Should().Be("Approved");
        data.EventId.Should().Be(TestEventId);
        data.PersonId.Should().Be(TestPersonId);
        data.Quantity.Should().Be(1);
        data.Fees!.Currency.Should().Be("USD");
        data.Dates!.RegistrationDate.Should().Be(DateTime.Parse("2026-05-08T01:48:31.87"));
        data.Discount!.DiscountApplied.Should().BeFalse();
        data.SessionDetails.Should().HaveCount(1);
        data.SessionDetails![0].SeatCount.Should().Be(1);
    }

    [Fact]
    public async Task EnrichAsync_ShouldSetStatus_ToProcessing()
    {
        var record = BuildRecord();
        SetupNoExistingDataHubId();

        await _processor.EnrichAsync(record);

        _mockRepository.Verify(r => r.UpdateRecordAsync(
            It.Is<MigrationRecord>(m => m.Status == RecordStatus.Processing),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task EnrichAsync_ShouldTrackMetric()
    {
        var record = BuildRecord();
        SetupNoExistingDataHubId();

        await _processor.EnrichAsync(record);

        _mockMetrics.Verify(m => m.TrackRecordsEnriched("EventRegistration", 1), Times.Once);
    }

    [Fact]
    public async Task EnrichAsync_ShouldStampExternalId_WhenMissingOnModel()
    {
        // Arrange — model serialized without ExternalId so the processor stamps it from record
        var modelWithoutExternalId = new EventRegistrationDataHubModel
        {
            ExternalId = null,
            MdpClientId = Guid.Empty,
            Name = SampleModel.Name,
            Status = SampleModel.Status,
            EventId = SampleModel.EventId,
            PersonId = SampleModel.PersonId,
            Quantity = SampleModel.Quantity
        };
        var rawData = JsonSerializer.Serialize(modelWithoutExternalId);
        var record = BuildRecord(rawData: rawData);
        SetupNoExistingDataHubId();

        // Act
        var result = await _processor.EnrichAsync(record);

        // Assert
        var data = (EventRegistrationDataHubModel)result!.Data!;
        data.ExternalId.Should().Be(record.ExternalId);
        data.MdpClientId.Should().Be(record.MdpClientId);
    }

    // ── EnrichAsync — existing DataHub ID ────────────────────────────────────

    [Fact]
    public async Task EnrichAsync_WhenEntityAlreadyExistsInDataHub_ShouldSetDataHubId()
    {
        // Arrange
        const string existingDataHubId = "existing-datahub-id-123";
        var record = BuildRecord();

        _mockCommonHelper
            .Setup(h => h.GetDataHubIdAsync(
                "EventRegistration", record.ExternalId, record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingDataHubId);

        // Act
        var result = await _processor.EnrichAsync(record);

        // Assert
        result.Should().NotBeNull();
        record.DataHubId.Should().Be(existingDataHubId);
        _mockRepository.Verify(r => r.UpdateRecordAsync(
            It.Is<MigrationRecord>(m => m.DataHubId == existingDataHubId),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    // ── EnrichAsync — error paths ─────────────────────────────────────────────

    [Fact]
    public async Task EnrichAsync_WhenDeserializationReturnsNull_ShouldReturnNull_AndSetFailed()
    {
        // Arrange — empty string triggers a JSON parse failure inside DeserializeEntity → returns null
        // → processor throws InvalidOperationException → caught → returns null + Failed
        var record = BuildRecord(rawData: "");

        // Act
        var result = await _processor.EnrichAsync(record);

        // Assert
        result.Should().BeNull();
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task EnrichAsync_WhenExceptionThrown_ShouldReturnNull_AndSetFailed()
    {
        // Arrange — GetDataHubIdAsync (virtual) throws after successful deserialization,
        // simulating an unexpected runtime failure during enrichment
        var record = BuildRecord();
        _mockCommonHelper
            .Setup(h => h.GetDataHubIdAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Unexpected error"));

        // Act
        var result = await _processor.EnrichAsync(record);

        // Assert
        result.Should().BeNull();
        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Contain("Unexpected error");
    }

    // ── ProcessAsync — happy path ─────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_WithValidData_ShouldPushToDataHub_AndSetCompleted()
    {
        // Arrange
        var record = BuildRecord();
        SetupNoExistingDataHubId();
        SetupPushSuccess();

        // Act
        await _processor.ProcessAsync(record);

        // Assert
        record.Status.Should().Be(RecordStatus.Completed);
        _mockDataHubService.Verify(d => d.PushEntityAsync(
            It.IsAny<EventRegistrationDataHubModel>(),
            record.ExternalId,
            "EventRegistration",
            record.MdpClientId.ToString(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_ShouldPushCorrectModelFields()
    {
        // Arrange
        var record = BuildRecord();
        SetupNoExistingDataHubId();

        EventRegistrationDataHubModel? pushedModel = null;
        _mockDataHubService
            .Setup(d => d.PushEntityAsync(
                It.IsAny<EventRegistrationDataHubModel>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Callback<EventRegistrationDataHubModel, string, string, string, CancellationToken>(
                (model, _, _, _, _) => pushedModel = model)
            .ReturnsAsync(true);

        // Act
        await _processor.ProcessAsync(record);

        // Assert — verify canonical model fields are intact
        pushedModel.Should().NotBeNull();
        pushedModel!.Name.Should().Be("Event 06/05");
        pushedModel.Status.Should().Be("Approved");
        pushedModel.EventId.Should().Be(TestEventId);
        pushedModel.PersonId.Should().Be(TestPersonId);
        pushedModel.Quantity.Should().Be(1);
        pushedModel.Fees!.RegQty.Should().Be(1);
        pushedModel.Fees.Currency.Should().Be("USD");
        pushedModel.Dates!.RegistrationDate.Should().Be(DateTime.Parse("2026-05-08T01:48:31.87"));
        pushedModel.Discount!.DiscountApplied.Should().BeFalse();
        pushedModel.SessionDetails.Should().HaveCount(1);
        pushedModel.SessionDetails![0].SeatCount.Should().Be(1);
    }

    [Fact]
    public async Task ProcessAsync_WhenEntityExistsInDataHub_ShouldUpdateDataHubId_BeforePush()
    {
        // Arrange
        const string existingDataHubId = "existing-datahub-guid-456";
        var record = BuildRecord();

        _mockCommonHelper
            .Setup(h => h.GetDataHubIdAsync(
                "EventRegistration", record.ExternalId, record.MdpClientId.ToString(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingDataHubId);

        SetupPushSuccess();

        // Act
        await _processor.ProcessAsync(record);

        // Assert
        record.DataHubId.Should().Be(existingDataHubId);
        record.Status.Should().Be(RecordStatus.Completed);
    }

    // ── ProcessAsync — error paths ────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_WhenPushReturnsFalse_ShouldThrow_AndSetFailed()
    {
        // Arrange
        var record = BuildRecord();
        SetupNoExistingDataHubId();
        _mockDataHubService
            .Setup(d => d.PushEntityAsync(
                It.IsAny<EventRegistrationDataHubModel>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        // Act & Assert
        await _processor
            .Invoking(p => p.ProcessAsync(record))
            .Should().ThrowAsync<Exception>()
            .WithMessage("*Failed to push EventRegistration entity to DataHub*");

        record.Status.Should().Be(RecordStatus.Failed);
    }

    [Fact]
    public async Task ProcessAsync_WhenDeserializationReturnsNull_ShouldThrow_AndSetFailed()
    {
        // Arrange — empty string causes DeserializeEntity to return null → InvalidOperationException thrown + rethrown
        var record = BuildRecord(rawData: "");

        // Act & Assert
        await _processor
            .Invoking(p => p.ProcessAsync(record))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Failed to deserialize EventRegistration data*");

        record.Status.Should().Be(RecordStatus.Failed);
    }

    [Fact]
    public async Task ProcessAsync_WhenDataHubThrows_ShouldRethrow_AndSetFailed()
    {
        // Arrange
        var record = BuildRecord();
        SetupNoExistingDataHubId();
        _mockDataHubService
            .Setup(d => d.PushEntityAsync(
                It.IsAny<EventRegistrationDataHubModel>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("DataHub unavailable"));

        // Act & Assert
        await _processor
            .Invoking(p => p.ProcessAsync(record))
            .Should().ThrowAsync<HttpRequestException>();

        record.Status.Should().Be(RecordStatus.Failed);
        record.ErrorMessage.Should().Contain("DataHub unavailable");
    }

    // ── Cancellation ──────────────────────────────────────────────────────────

    [Fact]
    public async Task EnrichAsync_WithCancelledToken_ShouldPropagateCancellation()
    {
        // Arrange — the repository throws on the first UpdateRecordAsync call.
        // The processor's catch block also calls UpdateRecordAsync with the same cancelled
        // token, which throws again, so the exception propagates out of EnrichAsync.
        using var cts = new CancellationTokenSource();
        var record = BuildRecord();

        _mockRepository
            .Setup(r => r.UpdateRecordAsync(It.IsAny<MigrationRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        cts.Cancel();

        // Act & Assert — cancellation propagates rather than being swallowed
        await _processor
            .Invoking(p => p.EnrichAsync(record, cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Setup helpers ─────────────────────────────────────────────────────────

    private void SetupNoExistingDataHubId()
    {
        _mockCommonHelper
            .Setup(h => h.GetDataHubIdAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
    }

    private void SetupPushSuccess()
    {
        _mockDataHubService
            .Setup(d => d.PushEntityAsync(
                It.IsAny<EventRegistrationDataHubModel>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }
}
