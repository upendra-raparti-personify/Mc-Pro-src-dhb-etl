using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Extraction.Extractors;
using MCProHistoryMigration.Extraction.Interfaces;
using MCProHistoryMigration.Extraction.Models;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigrations.UnitTests.ServiceTests.Extraction;

/// <summary>
/// Unit tests for EventExtractor.
/// Validates API-based extraction, EntityType routing, and error handling.
/// </summary>
public class EventExtractorTests
{
    private readonly Mock<ISourceApi> _mockSourceApi;
    private readonly Mock<ILogger<EventExtractor>> _mockLogger;
    private readonly Mock<CommonHelper> _mockCommonHelper;
    private readonly Mock<IGenericDataExtractor> _mockPaginationExtractor;
    private readonly Mock<IOptions<SourceApiOptions>> _mockOptions;
    private readonly EventExtractor _extractor;

    public EventExtractorTests()
    {
        _mockSourceApi = new Mock<ISourceApi>();
        _mockLogger = new Mock<ILogger<EventExtractor>>();
        _mockCommonHelper = new Mock<CommonHelper>();
        _mockPaginationExtractor = new Mock<IGenericDataExtractor>();
        _mockOptions = new Mock<IOptions<SourceApiOptions>>();

        _mockOptions.Setup(o => o.Value).Returns(new SourceApiOptions
        {
            BaseUrl = "https://test.aggregator.example.com",
            MaxPageSize = 100
        });

        _extractor = new EventExtractor(
            _mockSourceApi.Object,
            _mockLogger.Object,
            _mockCommonHelper.Object,
            _mockPaginationExtractor.Object,
            _mockOptions.Object);
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_WithValidDependencies_ShouldInitialize()
    {
        _extractor.Should().NotBeNull();
        _extractor.EntityType.Should().Be("Event");
    }

    #endregion

    #region EntityType Tests

    [Fact]
    public void EntityType_ShouldReturnEvent()
    {
        _extractor.EntityType.Should().Be("Event");
    }

    #endregion

    #region ExtractBatchAsync Tests

    [Fact]
    public async Task ExtractBatchAsync_WithValidParameters_ShouldCallSourceApi()
    {
        // Arrange
        var batchNumber = 1;
        var batchSize = 10;
        var clientId = "123";
        var startDate = new DateTime(2024, 1, 1);
        var endDate = new DateTime(2024, 1, 31);

        var payload = new
        {
            totalCount = 1,
            count = 1,
            pageNumber = 1,
            pageSize = 10,
            totalPageCount = 1,
            items = new[]
            {
                new { name = "Annual Conference", startDate = "2024-06-01T00:00:00", isActive = true }
            }
        };
        var httpResponse = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        _mockSourceApi
            .Setup(s => s.GetPagedAsync(
                "event", clientId,
                It.IsAny<string>(), It.IsAny<string>(),
                batchNumber, batchSize,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(httpResponse);

        // Act
        var result = await _extractor.ExtractBatchAsync<EventDataHubModel>(
            batchNumber, batchSize, clientId, startDate, endDate, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Should().HaveCount(1);
        result[0].Name.Should().Be("Annual Conference");

        _mockSourceApi.Verify(s => s.GetPagedAsync(
            "event", clientId,
            It.IsAny<string>(), It.IsAny<string>(),
            batchNumber, batchSize,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExtractBatchAsync_WhenApiReturnsError_ShouldLogAndRethrow()
    {
        // Arrange
        _mockSourceApi
            .Setup(s => s.GetPagedAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Connection refused"));

        // Act & Assert
        var act = async () => await _extractor.ExtractBatchAsync<EventDataHubModel>(
            1, 10, "123", DateTime.UtcNow, DateTime.UtcNow.AddDays(1), CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>();

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task ExtractBatchAsync_WithCancelledToken_ShouldRespectCancellation()
    {
        // Arrange
        var cts = new CancellationTokenSource();
        cts.Cancel();

        _mockSourceApi
            .Setup(s => s.GetPagedAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act & Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _extractor.ExtractBatchAsync<EventDataHubModel>(
                1, 100, "789", new DateTime(2024, 1, 1), new DateTime(2024, 1, 31), cts.Token));
    }

    [Theory]
    [InlineData(1, 50)]
    [InlineData(2, 100)]
    [InlineData(5, 25)]
    public async Task ExtractBatchAsync_WithVariousBatchNumbers_ShouldPassCorrectPageNumber(
        int batchNumber, int batchSize)
    {
        // Arrange
        var payload = new { totalCount = 0, count = 0, pageNumber = batchNumber, pageSize = batchSize, totalPageCount = 0, items = Array.Empty<object>() };
        var httpResponse = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        _mockSourceApi
            .Setup(s => s.GetPagedAsync(
                "event", It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                batchNumber, batchSize,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(httpResponse);

        // Act
        var result = await _extractor.ExtractBatchAsync<EventDataHubModel>(
            batchNumber, batchSize, "123", new DateTime(2024, 1, 1), new DateTime(2024, 1, 31),
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        _mockSourceApi.Verify(s => s.GetPagedAsync(
            "event", It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string>(),
            batchNumber, batchSize,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    #endregion

    #region GetTotalCountAsync Tests

    [Fact]
    public async Task GetTotalCountAsync_WithValidParameters_ShouldReturnCount()
    {
        // Arrange
        var clientId = "123";
        var startDate = new DateTime(2024, 1, 1);
        var endDate = new DateTime(2024, 1, 31);

        _mockSourceApi
            .Setup(s => s.GetCountAsync(
                "event", clientId,
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SourceApiCountResponse { TotalCount = 42 });

        // Act
        var count = await _extractor.GetTotalCountAsync(clientId, startDate, endDate, CancellationToken.None);

        // Assert
        count.Should().Be(42);
    }

    [Fact]
    public async Task GetTotalCountAsync_WhenApiThrows_ShouldLogErrorAndRethrow()
    {
        // Arrange
        _mockSourceApi
            .Setup(s => s.GetCountAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("API error"));

        // Act & Assert
        var act = async () => await _extractor.GetTotalCountAsync(
            "123", DateTime.UtcNow, DateTime.UtcNow.AddDays(1), CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>();

        _mockLogger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task GetTotalCountAsync_WithCancelledToken_ShouldRespectCancellation()
    {
        // Arrange
        var cts = new CancellationTokenSource();
        cts.Cancel();

        _mockSourceApi
            .Setup(s => s.GetCountAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        // Act & Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await _extractor.GetTotalCountAsync(
                "789", new DateTime(2024, 1, 1), new DateTime(2024, 1, 31), cts.Token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("808bd872-265f-48e5-b1cd-416d4b17df4c")]
    [InlineData("999999")]
    public async Task GetTotalCountAsync_WithVariousClientIds_ShouldPassClientIdToApi(string clientId)
    {
        // Arrange
        _mockSourceApi
            .Setup(s => s.GetCountAsync(
                "event", clientId,
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SourceApiCountResponse { TotalCount = 0 });

        // Act
        var count = await _extractor.GetTotalCountAsync(
            clientId, new DateTime(2024, 1, 1), new DateTime(2024, 1, 31), CancellationToken.None);

        // Assert
        count.Should().Be(0);
        _mockSourceApi.Verify(s => s.GetCountAsync(
            "event", clientId,
            It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    #endregion

    #region ExtractAllPagesAsync Tests

    [Fact]
    public async Task ExtractAllPagesAsync_WithValidParameters_ShouldReturnMappedItems()
    {
        // Arrange
        var clientId = "123";
        var mdpClientId = Guid.NewGuid();
        var startDate = new DateTime(2024, 1, 1);
        var endDate = new DateTime(2024, 1, 31);

        var rawItems = new List<EventDataHubModel>
        {
            new() { Name = "Spring Conference", IsActive = true },
            new() { Name = "Annual Gala", IsActive = false }
        };

        _mockPaginationExtractor
            .Setup(p => p.ExtractAllAsync<EventDataHubModel>(
                It.IsAny<string>(), clientId,
                It.IsAny<IReadOnlyDictionary<string, string>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((10, rawItems, mdpClientId));

        // Act
        var (totalCount, items, returnedClientId) = await _extractor.ExtractAllPagesAsync<EventDataHubModel>(
            clientId, startDate, endDate, 100, CancellationToken.None);

        // Assert
        totalCount.Should().Be(10);
        items.Should().HaveCount(2);
        items[0].Name.Should().Be("Spring Conference");
        items[1].Name.Should().Be("Annual Gala");
    }

    [Fact]
    public async Task ExtractAllPagesAsync_ShouldStampClientIdOnRecordsWithMissingExternalId()
    {
        // Arrange
        var clientId = "456";
        var mdpClientId = Guid.NewGuid();

        var rawItems = new List<EventDataHubModel>
        {
            new() { Name = "Test Event" }  // ExternalId not set
        };

        _mockPaginationExtractor
            .Setup(p => p.ExtractAllAsync<EventDataHubModel>(
                It.IsAny<string>(), clientId,
                It.IsAny<IReadOnlyDictionary<string, string>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((1, rawItems, mdpClientId));

        // Act
        var (_, items, _) = await _extractor.ExtractAllPagesAsync<EventDataHubModel>(
            clientId, DateTime.UtcNow, DateTime.UtcNow.AddDays(1), 100, CancellationToken.None);

        // Assert - EventApiMapper stamps ExternalId from clientId when missing
        items[0].ExternalId.Should().Be(clientId);
    }

    #endregion
}
