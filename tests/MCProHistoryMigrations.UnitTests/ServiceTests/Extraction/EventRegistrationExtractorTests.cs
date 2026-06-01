using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Extraction.Extractors;
using MCProHistoryMigration.Extraction.Interfaces;
using MCProHistoryMigration.Extraction.Models;
using MCProHistoryMigration.Infrastructure.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.Extraction;

/// <summary>
/// Unit tests for EventRegistrationExtractor — API-based extractor using
/// IGenericDataExtractor to paginate GET /datahub/v1/event-registration.
/// </summary>
public class EventRegistrationExtractorTests
{
    private const string TestBaseUrl = "http://test-aggregator-api";
    private const string TestClientId = "10018";

    private static readonly Guid TestEventId = Guid.Parse("b81ba229-7561-4980-9959-a38c53eef6d1");
    private static readonly Guid TestPersonId = Guid.Parse("1e283536-d4da-49b7-b3c6-1cf3ebf20e77");

    private readonly Mock<ISourceApi> _mockSourceApi;
    private readonly Mock<ILogger<EventRegistrationExtractor>> _mockLogger;
    private readonly Mock<IGenericDataExtractor> _mockPaginationExtractor;
    private readonly Mock<CommonHelper> _mockCommonHelper;
    private readonly EventRegistrationExtractor _extractor;

    // Canonical mock data from the aggregator API response
    private static readonly EventRegistrationDataHubModel MockApiModel = new()
    {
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

    public EventRegistrationExtractorTests()
    {
        _mockSourceApi = new Mock<ISourceApi>();
        _mockLogger = new Mock<ILogger<EventRegistrationExtractor>>();
        _mockPaginationExtractor = new Mock<IGenericDataExtractor>();

        var mockEntityMappingRepo = new Mock<IEntityMappingRepository>();
        var mockDataHub = new Mock<MCProHistoryMigration.Core.Interfaces.DataHub.IDataHubService>();
        var mockHelperLogger = new Mock<ILogger<CommonHelper>>();
        var mockCache = new Mock<IMemoryCache>();
        var mockConfig = new Mock<IConfiguration>();
        var mockConnStrSection = new Mock<IConfigurationSection>();
        mockConnStrSection.Setup(s => s["MigrationDatabase"]).Returns((string?)null);
        mockConfig.Setup(c => c.GetSection("ConnectionStrings")).Returns(mockConnStrSection.Object);

        _mockCommonHelper = new Mock<CommonHelper>(
            mockDataHub.Object,
            mockEntityMappingRepo.Object,
            mockHelperLogger.Object,
            mockCache.Object,
            mockConfig.Object);

        var sourceApiOptions = Options.Create(new SourceApiOptions
        {
            BaseUrl = TestBaseUrl,
            MaxPageSize = 100,
            TimeoutSeconds = 30
        });

        _extractor = new EventRegistrationExtractor(
            _mockSourceApi.Object,
            _mockLogger.Object,
            _mockCommonHelper.Object,
            _mockPaginationExtractor.Object,
            sourceApiOptions);
    }

    #region Entity Identity

    [Fact]
    public void Entity_ShouldBe_EventRegistration()
    {
        _extractor.Entity.Should().Be(SourceEntity.EventRegistration);
    }

    [Fact]
    public void EntityType_ShouldReturn_EventRegistration()
    {
        _extractor.EntityType.Should().Be("EventRegistration");
    }

    #endregion

    #region ExtractAllPagesAsync — happy path with mock data

    [Fact]
    public async Task ExtractAllPagesAsync_WithMockedApiResponse_ShouldReturnMappedModel()
    {
        // Arrange — aggregator returns 1 EventRegistration matching the canonical sample
        var mdpClientGuid = Guid.NewGuid();
        SetupPaginationExtractor(
            totalCount: 1,
            items: [new EventRegistrationDataHubModel
            {
                Name = MockApiModel.Name,
                Status = MockApiModel.Status,
                EventId = MockApiModel.EventId,
                PersonId = MockApiModel.PersonId,
                Quantity = MockApiModel.Quantity,
                ManageUrl = MockApiModel.ManageUrl,
                Description = MockApiModel.Description,
                Fees = MockApiModel.Fees,
                Dates = MockApiModel.Dates,
                Discount = MockApiModel.Discount,
                SessionDetails = MockApiModel.SessionDetails,
                ExternalId = null
            }],
            mdpClientId: mdpClientGuid);

        var startDate = new DateTime(2026, 1, 27);
        var endDate = new DateTime(2026, 5, 27);

        // Act
        var (totalCount, items, returnedClientId) =
            await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
                TestClientId, startDate, endDate, pageSize: 100);

        // Assert
        totalCount.Should().Be(1);
        returnedClientId.Should().Be(mdpClientGuid.ToString());
        items.Should().HaveCount(1);

        var result = items[0];
        result.Name.Should().Be("Event 06/05");
        result.Status.Should().Be("Approved");
        result.EventId.Should().Be(TestEventId);
        result.PersonId.Should().Be(TestPersonId);
        result.Quantity.Should().Be(1);
        result.Description.Should().Be(string.Empty);
    }

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldStampExternalId_WhenMissingFromApi()
    {
        // Arrange — API returns model without ExternalId; mapper should stamp clientId
        var modelWithNoExternalId = new EventRegistrationDataHubModel
        {
            Name = MockApiModel.Name,
            Status = MockApiModel.Status,
            EventId = MockApiModel.EventId,
            PersonId = MockApiModel.PersonId,
            Quantity = MockApiModel.Quantity,
            ManageUrl = MockApiModel.ManageUrl,
            Description = MockApiModel.Description,
            Fees = MockApiModel.Fees,
            Dates = MockApiModel.Dates,
            Discount = MockApiModel.Discount,
            SessionDetails = MockApiModel.SessionDetails,
            ExternalId = null
        };
        SetupPaginationExtractor(1, [modelWithNoExternalId], Guid.NewGuid());

        // Act
        var (_, items, _) = await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow, pageSize: 100);

        // Assert
        items[0].ExternalId.Should().Be(TestClientId);
    }

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldStampClientId_WhenMissingFromApi()
    {
        // Arrange — API returns model without ClientId; mapper parses it from externalClientId
        var modelWithNoClientId = new EventRegistrationDataHubModel
        {
            Name = MockApiModel.Name,
            Status = MockApiModel.Status,
            EventId = MockApiModel.EventId,
            PersonId = MockApiModel.PersonId,
            Quantity = MockApiModel.Quantity,
            ManageUrl = MockApiModel.ManageUrl,
            Description = MockApiModel.Description,
            Fees = MockApiModel.Fees,
            Dates = MockApiModel.Dates,
            Discount = MockApiModel.Discount,
            SessionDetails = MockApiModel.SessionDetails,
            ClientId = null
        };
        SetupPaginationExtractor(1, [modelWithNoClientId], Guid.NewGuid());

        // Act
        var (_, items, _) = await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow, pageSize: 100);

        // Assert — "10018" parses to int 10018
        items[0].ClientId.Should().Be(10018);
    }

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldCallGetMdpClientGuid_WhenReturnedGuidIsEmpty()
    {
        // Arrange — pagination extractor returns Guid.Empty; extractor must resolve via CommonHelper
        var expectedMdpGuid = Guid.NewGuid();
        SetupPaginationExtractor(1, [MockApiModel], mdpClientId: Guid.Empty);

        _mockCommonHelper
            .Setup(h => h.GetMdpClientGuidAsync(TestClientId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedMdpGuid);

        // Act
        var (_, _, returnedClientId) = await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow, pageSize: 100);

        // Assert
        returnedClientId.Should().Be(expectedMdpGuid.ToString());
        _mockCommonHelper.Verify(h => h.GetMdpClientGuidAsync(TestClientId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldReturnEmptyList_WhenNoRecordsFound()
    {
        // Arrange
        SetupPaginationExtractor(totalCount: 0, items: [], Guid.NewGuid());

        // Act
        var (totalCount, items, _) = await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow, pageSize: 100);

        // Assert
        totalCount.Should().Be(0);
        items.Should().BeEmpty();
    }

    #endregion

    #region URL construction

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldBuildCorrectUrl_WithEventRegistrationPath()
    {
        // Arrange
        var startDate = new DateTime(2026, 1, 27);
        var endDate = new DateTime(2026, 5, 27);
        SetupPaginationExtractor(1, [MockApiModel], Guid.NewGuid());

        string? capturedUrl = null;
        _mockPaginationExtractor
            .Setup(x => x.ExtractAllAsync<EventRegistrationDataHubModel>(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<IReadOnlyDictionary<string, string>>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, string, IReadOnlyDictionary<string, string>?, CancellationToken>(
                (url, _, _, _) => capturedUrl = url)
            .ReturnsAsync((1, new List<EventRegistrationDataHubModel> { MockApiModel }, Guid.NewGuid()));

        // Act
        await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, startDate, endDate, pageSize: 100);

        // Assert — URL must include /datahub/v1/event-registration
        capturedUrl.Should().NotBeNull();
        capturedUrl.Should().Contain("/datahub/v1/event-registration");
        capturedUrl.Should().Contain("pageNumber=1");
        capturedUrl.Should().Contain("pageSize=100");
    }

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldSendServiceIdHeader()
    {
        // Arrange
        SetupPaginationExtractor(1, [MockApiModel], Guid.NewGuid());

        IReadOnlyDictionary<string, string>? capturedHeaders = null;
        _mockPaginationExtractor
            .Setup(x => x.ExtractAllAsync<EventRegistrationDataHubModel>(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<IReadOnlyDictionary<string, string>>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, string, IReadOnlyDictionary<string, string>?, CancellationToken>(
                (_, _, headers, _) => capturedHeaders = headers)
            .ReturnsAsync((1, new List<EventRegistrationDataHubModel> { MockApiModel }, Guid.NewGuid()));

        // Act
        await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow, pageSize: 100);

        // Assert
        capturedHeaders.Should().ContainKey("X-MC-Service-Id");
        capturedHeaders!["X-MC-Service-Id"].Should().Be(TestClientId);
    }

    #endregion

    #region Fees, Dates, Discount, SessionDetails mapping

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldMapFees_Correctly()
    {
        SetupPaginationExtractor(1, [MockApiModel], Guid.NewGuid());

        var (_, items, _) = await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow, pageSize: 100);

        var fees = items[0].Fees;
        fees.Should().NotBeNull();
        fees!.RegQty.Should().Be(1);
        fees.Currency.Should().Be("USD");
        fees.AdditionalFee.Should().Be(0);
        fees.CancellationFee.Should().Be(0);
    }

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldMapDates_Correctly()
    {
        SetupPaginationExtractor(1, [MockApiModel], Guid.NewGuid());

        var (_, items, _) = await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow, pageSize: 100);

        items[0].Dates.Should().NotBeNull();
        items[0].Dates!.RegistrationDate.Should().Be(DateTime.Parse("2026-05-08T01:48:31.87"));
    }

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldMapDiscount_Correctly()
    {
        SetupPaginationExtractor(1, [MockApiModel], Guid.NewGuid());

        var (_, items, _) = await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow, pageSize: 100);

        items[0].Discount.Should().NotBeNull();
        items[0].Discount!.DiscountApplied.Should().BeFalse();
    }

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldMapSessionDetails_Correctly()
    {
        SetupPaginationExtractor(1, [MockApiModel], Guid.NewGuid());

        var (_, items, _) = await _extractor.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
            TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow, pageSize: 100);

        items[0].SessionDetails.Should().HaveCount(1);
        items[0].SessionDetails![0].SeatCount.Should().Be(1);
    }

    #endregion

    #region Cancellation

    [Fact]
    public async Task ExtractAllPagesAsync_WithCancelledToken_ShouldPropagateCancellation()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        _mockPaginationExtractor
            .Setup(x => x.ExtractAllAsync<EventRegistrationDataHubModel>(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<IReadOnlyDictionary<string, string>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act & Assert
        await _extractor
            .Invoking(e => e.ExtractAllPagesAsync<EventRegistrationDataHubModel>(
                TestClientId, DateTime.UtcNow.AddMonths(-4), DateTime.UtcNow,
                pageSize: 100, cancellationToken: cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    #endregion

    // ── Helpers ─────────────────────────────────────────────────────────────────

    private void SetupPaginationExtractor(
        int totalCount,
        List<EventRegistrationDataHubModel> items,
        Guid mdpClientId)
    {
        _mockPaginationExtractor
            .Setup(x => x.ExtractAllAsync<EventRegistrationDataHubModel>(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<IReadOnlyDictionary<string, string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((totalCount, items, mdpClientId));
    }
}
