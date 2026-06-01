using System.Diagnostics;
using System.Text.Json;
using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Extraction.Models;

namespace MCProHistoryMigration.Extraction.Extractors;

/// <summary>
/// Iterative pagination crawler for any REST endpoint that emits a
/// <see cref="PaginatedResponse{T}"/> envelope.
///
/// Design decisions:
///   • Uses ResponseHeadersRead + DeserializeAsync to stream page bodies directly off the
///     socket, preventing large pages from landing on the Large Object Heap.
///   • Pre-allocates the result list from TotalCount on the first page to avoid repeated
///     array resizing across thousands of items.
///   • Relies on the "SourceApiPagination" named HttpClient (registered in
///     ServiceCollectionExtensions.AddSourceApiClient) so auth headers (Basic / X-Api-Key)
///     and the Polly resilience pipeline are inherited automatically.
///   • Guards against infinite-loop scenarios when a misconfigured API always returns a
///     non-null nextPageUrl by throwing once iterations exceed TotalPageCount + 5.
/// </summary>
public sealed class GenericDataExtractor(
    IHttpClientFactory httpClientFactory,
    CommonHelper _commonHelper,
    ILogger<GenericDataExtractor> logger) : IGenericDataExtractor
{
    private const string HttpClientName = "SourceApiPagination";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<(int TotalCount, List<T> Items, Guid mdpClientId)> ExtractAllAsync<T>(
        string initialUrl,
        string externalClientId,
        IReadOnlyDictionary<string, string>? requestHeaders = null,
        CancellationToken cancellationToken = default) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(initialUrl);

        var httpClient = httpClientFactory.CreateClient(HttpClientName);
        var allItems = new List<T>();
        var nextUrl = initialUrl;
        int pageNumber = 0;
        int maxPages = int.MaxValue; // tightened after first page
        int totalCount = 0;

        Guid mdpClientId = await _commonHelper.GetMdpClientGuidAsync(externalClientId, cancellationToken);

        // Wall-clock timer for the full extraction; per-page timers measure individual fetches.
        var totalSw = Stopwatch.StartNew();

        while (nextUrl is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            pageNumber++;

            if (pageNumber > maxPages)
                throw new InvalidOperationException(
                    $"GenericDataExtractor exceeded the maximum allowed page count ({maxPages}). " +
                    $"The endpoint at '{initialUrl}' may be returning an infinite nextPageUrl loop.");

            var pageSw = Stopwatch.StartNew();
            var page   = await FetchPageAsync<T>(httpClient, nextUrl, requestHeaders, cancellationToken);
            pageSw.Stop();

            // First page: capture the server-declared total, tighten the loop guard, pre-size list.
            if (pageNumber == 1)
            {
                totalCount = page.TotalCount;
                maxPages = page.TotalPageCount + 5;

                if (totalCount > 0)
                    allItems.Capacity = totalCount;

                logger.LogInformation(
                    "GenericDataExtractor: starting — totalCount={TotalCount}, totalPages={TotalPageCount}, url={Url}",
                    totalCount, page.TotalPageCount, initialUrl);
            }

            allItems.AddRange(page.Items);

            logger.LogDebug(
                "GenericDataExtractor: page {Page}/{Max} — {Count} items, fetchMs={FetchMs}, nextPageUrl={Next}",
                pageNumber, page.TotalPageCount, page.Items.Count, pageSw.ElapsedMilliseconds, page.NextPageUrl);

            // Every 10 pages emit a memory-pressure check.  A sustained heap above 512 MB
            // during pagination indicates large-object pinning — typically caused by
            // oversized page responses that bypass streaming deserialization.
            if (pageNumber % 10 == 0)
            {
                var memInfo    = GC.GetGCMemoryInfo();
                var heapMb     = memInfo.HeapSizeBytes / 1_048_576L;
                var elapsedSec = totalSw.Elapsed.TotalSeconds;
                var rps        = pageNumber > 0 && elapsedSec > 0
                    ? (long)(allItems.Count / elapsedSec)
                    : 0L;

                logger.LogInformation(
                    "GenericDataExtractor: checkpoint page {Page}/{Total} — {Items:N0} items, " +
                    "heap={HeapMb}MB, throughput={RPS:N0} records/sec, elapsed={ElapsedSec:F1}s",
                    pageNumber, page.TotalPageCount, allItems.Count, heapMb, rps, elapsedSec);

                if (heapMb > 512)
                    logger.LogWarning(
                        "GenericDataExtractor: HIGH HEAP PRESSURE — {HeapMb}MB at page {Page}/{Total}. " +
                        "Consider reducing page size (current: ~{PageSize} items) to lower per-page allocation.",
                        heapMb, pageNumber, page.TotalPageCount, page.Items.Count);
            }

            nextUrl = page.NextPageUrl;
        }

        totalSw.Stop();

        logger.LogInformation(
            "GenericDataExtractor: completed — {Total} items across {Pages} page(s), url={Url}",
            allItems.Count, pageNumber, initialUrl);

        return (totalCount, allItems, mdpClientId);
    }

    private static async Task<PaginatedResponse<T>> FetchPageAsync<T>(
        HttpClient httpClient,
        string url,
        IReadOnlyDictionary<string, string>? requestHeaders,
        CancellationToken cancellationToken)
    {
        // Decode any percent-encoding that arrived from the previous page's JSON field
        // before handing the URL back to HttpClient to avoid double-encoding.
        var decodedUrl = Uri.UnescapeDataString(url);

        using var request = new HttpRequestMessage(HttpMethod.Get, decodedUrl);

        if (requestHeaders is not null)
            foreach (var (name, value) in requestHeaders)
                request.Headers.TryAddWithoutValidation(name, value);

        using var response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var snippet = body.Length > 500 ? body[..500] + "…" : body;
            throw new HttpRequestException(
                $"GenericDataExtractor: HTTP {(int)response.StatusCode} ({response.StatusCode}) " +
                $"from {decodedUrl}. Body: {snippet}",
                inner: null,
                statusCode: response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var page = await JsonSerializer.DeserializeAsync<PaginatedResponse<T>>(
            stream, JsonOptions, cancellationToken);

        return page ?? throw new InvalidOperationException(
            $"GenericDataExtractor: null deserialization result from {decodedUrl}");
    }
}
