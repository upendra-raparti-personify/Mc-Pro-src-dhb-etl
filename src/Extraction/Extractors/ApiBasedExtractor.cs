using System.Net;
using System.Text.Json;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Extraction.Interfaces;
using MCProHistoryMigration.Extraction.Models;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.Extraction.Extractors;

/// <summary>
/// Abstract base for all API-driven entity extractors.
///
/// Subclasses declare one thing: <c>public override SourceEntity Entity => SourceEntity.Person;</c>
/// Everything else — the API path, the EntityType string for logging and routing — is
/// derived automatically from <see cref="SourceEntityPaths.Map"/>.
///
/// To add a new entity extractor:
///   1. Add the entity value to <see cref="SourceEntity"/> and its path to <see cref="SourceEntityPaths.Map"/>.
///   2. Add API record models in Extraction/Models/.
///   3. Add a mapper in Extraction/Mappers/.
///   4. Subclass ApiBasedExtractor, set Entity, implement MapToDomain.
///   No new interface, no new config key, no new DI registration.
/// </summary>
public abstract class ApiBasedExtractor<TRecord, TDomain>(
    ISourceApi sourceApi,
    ILogger logger,
    IGenericDataExtractor paginationExtractor,
    SourceApiOptions sourceApiOptions) : IEntityExtractor
    where TRecord : class
{
    protected const string DateFormat = "MM/dd/yyyy";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    protected readonly ISourceApi SourceApi = sourceApi;
    protected readonly ILogger Logger = logger;

    /// <summary>Pagination crawler shared by ExtractAllPagesAsync and subclass overrides.</summary>
    protected readonly IGenericDataExtractor PaginationExtractor = paginationExtractor;

    /// <summary>Source API config; exposes BaseUrl and MaxPageSize to subclass overrides.</summary>
    protected readonly SourceApiOptions ApiSourceOptions = sourceApiOptions;

    /// <summary>
    /// The entity this extractor handles. Drives both the API path segment and the
    /// EntityType string — declare once, no other string literals needed.
    /// </summary>
    public abstract SourceEntity Entity { get; }

    /// <summary>
    /// Human-readable entity name used in logs and routing (e.g. "Person", "Membership").
    /// Derived from <see cref="Entity"/> — subclasses must not override this.
    /// </summary>
    public string EntityType => Entity.ToString();

    /// <summary>
    /// The /v1/{entity} path segment resolved from the central <see cref="SourceEntityPaths.Map"/>.
    /// Available to subclasses for direct API calls not covered by the base helpers.
    /// </summary>
    protected string EntityPath => SourceEntityPaths.GetPath(Entity);

    /// <summary>Maps a single API record DTO to the corresponding domain model.
    /// All three identity fields are stamped here when the API response leaves them empty:
    /// <paramref name="clientId"/> → ExternalId fallback and ClientId (int parse);
    /// <paramref name="mdpClientId"/> → MdpClientId when not already a non-empty Guid.</summary>
    protected abstract TDomain MapToDomain(TRecord record, string clientId, Guid mdpClientId = default);

    /// <summary>
    /// Called after all pages are fetched and mapped.  Override for entity-specific
    /// post-processing such as deduplication or admin-user injection.
    /// Default implementation is a no-op.
    /// </summary>
    protected virtual Task PostProcessBatchAsync(
        List<TDomain> items,
        int batchNumber,
        int batchSize,
        string mdpClientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public virtual async Task<List<T>> ExtractBatchAsync<T>(
        int batchNumber,
        int batchSize,
        string clientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken = default) where T : class
    {
        Logger.LogDebug(
            "{EntityType}: fetching batch {BatchNumber} via API (clientId={ClientId})",
            EntityType, batchNumber, clientId);

        HttpResponseMessage response;
        try
        {
            response = await SourceApi.GetPagedAsync(
                EntityPath,
                clientId,
                startDate.ToString(DateFormat),
                endDate.ToString(DateFormat),
                batchNumber,
                batchSize,
                cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex,
                "{EntityType}: API call failed for batch {BatchNumber} (clientId={ClientId})",
                EntityType, batchNumber, clientId);
            throw;
        }

        var paged = await DeserializeAsync<SourceApiPagedResponse<TRecord>>(response);
        var items = paged.Items.Select(r => MapToDomain(r, clientId, mdpClientId: default)).ToList();

        await PostProcessBatchAsync(items, batchNumber, batchSize, clientId, startDate, endDate, cancellationToken);

        return [.. items.Cast<T>()];
    }

    /// <inheritdoc/>
    public virtual async Task<int> GetTotalCountAsync(
        string clientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var countResponse = await SourceApi.GetCountAsync(
                EntityPath,
                clientId,
                startDate.ToString(DateFormat),
                endDate.ToString(DateFormat),
                cancellationToken);

            Logger.LogInformation(
                "{EntityType}: total count for clientId={ClientId} — {Total}",
                EntityType, clientId, countResponse.TotalCount);

            return countResponse.TotalCount;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex,
                "{EntityType}: failed to get total count for clientId={ClientId}",
                EntityType, clientId);
            throw;
        }
    }

    /// <summary>
    /// Fetches ALL pages for an entity by delegating to <see cref="IGenericDataExtractor"/>,
    /// which streams each page body directly from the socket and pre-allocates the result
    /// list from TotalCount on the first response.
    ///
    /// Returns <c>(totalCount, allItems)</c> where <c>totalCount</c> comes from the first-page
    /// metadata — no separate /count call required.  Post-processing (e.g. deduplication) runs
    /// once on the complete dataset rather than per-batch.
    /// </summary>
    public virtual async Task<(int TotalCount, List<T> Items, string mdpClientId)> ExtractAllPagesAsync<T>(
        string externalClientId,
        DateTime startDate,
        DateTime endDate,
        int pageSize,
        CancellationToken cancellationToken = default) where T : class
    {
        var initialUrl = BuildPagedUrl(startDate, endDate, pageSize);

        // X-MC-Service-Id is per-request — only add it when a clientId is present.
        IReadOnlyDictionary<string, string>? headers = null;
        if (!string.IsNullOrEmpty(externalClientId))
            headers = new Dictionary<string, string> { ["X-MC-Service-Id"] = externalClientId };

        var (totalCount, rawItems, mdpClientId) = await PaginationExtractor.ExtractAllAsync<TRecord>(
            initialUrl, externalClientId, headers, cancellationToken);

        var mapped = rawItems.Select(r => MapToDomain(r, externalClientId, mdpClientId: default)).ToList();

        await PostProcessBatchAsync(mapped, batchNumber: 1, batchSize: mapped.Count,
            externalClientId, startDate, endDate, cancellationToken);

        Logger.LogInformation(
            "{EntityType}: all pages fetched — {Total} records (clientId={ClientId})",
            EntityType, mapped.Count, externalClientId);

        return (totalCount, [.. mapped.Cast<T>()], mdpClientId.ToString());
    }

    // ─── Protected helpers available to all subclasses ────────────────────────

    /// <summary>
    /// Builds the first-page URL from <see cref="ApiSourceOptions"/>.
    /// Subclasses can call this instead of duplicating URL construction.
    /// </summary>
    protected string BuildPagedUrl(DateTime startDate, DateTime endDate, int pageSize)
    {
        if (string.IsNullOrWhiteSpace(ApiSourceOptions.BaseUrl))
            throw new InvalidOperationException(
                $"{EntityType}: SourceApis:BaseUrl is not configured. " +
                "Set the value in appsettings or environment variables.");

        var baseUrl = ApiSourceOptions.BaseUrl.TrimEnd('/');
        var start = Uri.EscapeDataString(startDate.ToString(DateFormat));
        var end = Uri.EscapeDataString(endDate.ToString(DateFormat));

        return $"{baseUrl}/datahub/v1/{EntityPath}" +
               $"?startDate={start}&endDate={end}&pageNumber=1&pageSize={pageSize}";
    }

    /// <summary>
    /// Reads the response body and deserializes it to <typeparamref name="TResult"/>.
    /// Throws on non-success status codes with full body detail in the exception message.
    /// </summary>
    protected async Task<TResult> DeserializeAsync<TResult>(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            ThrowForApiError(response, json);
        }
        return JsonSerializer.Deserialize<TResult>(json, JsonOptions)
            ?? throw new InvalidOperationException(
                $"{EntityType}: null deserialization result for entity '{EntityPath}'");
    }

    /// <summary>
    /// Logs the API error and throws an <see cref="HttpRequestException"/> whose message
    /// includes the HTTP status code, the request URL, and the full response body so that
    /// 400-level failures (e.g. invalid date range, unknown clientId) are immediately
    /// actionable without having to correlate log lines.
    /// </summary>
    private void ThrowForApiError(HttpResponseMessage response, string responseBody)
    {
        var status = (int)response.StatusCode;
        var url = response.RequestMessage?.RequestUri?.ToString() ?? "(unknown)";
        var snippet = responseBody.Length > 500 ? responseBody[..500] + "…" : responseBody;

        Logger.LogError(
            "{EntityType}: HTTP {Status} from {Url} — body: {Body}",
            EntityType, status, url, responseBody);

        throw new HttpRequestException(
            $"{EntityType}: API returned HTTP {status} ({response.StatusCode}) " +
            $"for {url}. Response body: {snippet}",
            inner: null,
            statusCode: response.StatusCode);
    }

    /// <summary>
    /// Fetches a single record by its source ID.
    /// Returns default when the API returns 404.
    /// </summary>
    protected async Task<TRecord?> FetchByIdAsync(string id, CancellationToken cancellationToken)
    {
        var response = await SourceApi.GetByIdAsync(EntityPath, id, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return default;
        return await DeserializeAsync<TRecord>(response);
    }

    /// <summary>Fetches multiple records by their integer source IDs in one batch call.</summary>
    protected async Task<List<TRecord>> FetchByIdsAsync(
        List<int> ids,
        CancellationToken cancellationToken)
    {
        var response = await SourceApi.GetByIdsAsync(
            EntityPath,
            new BatchByIdsRequest { Ids = ids },
            cancellationToken);
        return await DeserializeAsync<List<TRecord>>(response);
    }
}
