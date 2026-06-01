using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Extraction.Interfaces;
using MCProHistoryMigration.Extraction.Mappers;
using MCProHistoryMigration.Extraction.Models;
using MCProHistoryMigration.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace MCProHistoryMigration.Extraction.Extractors;

/// <summary>
/// Extracts Client (school) entities via GET /v1/client?startDate=...&amp;endDate=...&amp;pageNumber=N&amp;pageSize=N.
///
/// Unlike other entity extractors, the Client endpoint has no clientId query parameter —
/// it returns all clients visible to the authenticated principal. ExtractBatchAsync and
/// GetTotalCountAsync are overridden to call the no-clientId variants of ISourceApi.
///
/// Auth is Basic (username:password) configured under SourceApis:Username / SourceApis:Password
/// and injected at the HTTP client level in ServiceCollectionExtensions.AddSourceApiClient.
/// </summary>
public class ClientExtractor(
    ISourceApi sourceApi,
    ILogger<ClientExtractor> logger,
    IGenericDataExtractor paginationExtractor,
    IOptions<SourceApiOptions> sourceApiOptions)
    : ApiBasedExtractor<ClientDataHubModel, ClientDataHubModel>(sourceApi, logger, paginationExtractor, sourceApiOptions.Value)
{
    public override SourceEntity Entity => SourceEntity.Client;

    protected override ClientDataHubModel MapToDomain(ClientDataHubModel record, string clientId, Guid mdpClientId = default)
        => ClientApiMapper.MapToDomain(record, clientId, mdpClientId);

    /// <inheritdoc/>
    /// <remarks>
    /// Overrides the base implementation to call <see cref="ISourceApi.GetPagedNoClientAsync"/>
    /// because the /v1/client endpoint does not accept a clientId query parameter.
    /// </remarks>
    public override async Task<List<T>> ExtractBatchAsync<T>(
        int batchNumber,
        int batchSize,
        string clientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken = default)
    {
        Logger.LogDebug(
            "ClientExtractor: fetching batch {BatchNumber} via API (startDate={StartDate}, endDate={EndDate})",
            batchNumber, startDate.ToString(DateFormat), endDate.ToString(DateFormat));

        HttpResponseMessage response;
        try
        {
            response = await SourceApi.GetPagedNoClientAsync(
                EntityPath,
                startDate.ToString(DateFormat),
                endDate.ToString(DateFormat),
                batchNumber,
                batchSize,
                cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex,
                "ClientExtractor: API call failed for batch {BatchNumber}", batchNumber);
            throw;
        }

        var paged = await DeserializeAsync<SourceApiPagedResponse<ClientDataHubModel>>(response);
        var items = paged.Items.Select(r => ClientApiMapper.MapToDomain(r, clientId)).ToList();

        Logger.LogInformation(
            "ClientExtractor: batch {BatchNumber} — {Count} clients extracted",
            batchNumber, items.Count);

        return [.. items.Cast<T>()];
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Overrides the base implementation to omit X-MC-Service-Id — the /v1/client
    /// endpoint is not scoped per school, so sending that header causes a 400.
    /// </remarks>
    public override async Task<(int TotalCount, List<T> Items, string mdpClientId)> ExtractAllPagesAsync<T>(
        string externalClientId,
        DateTime startDate,
        DateTime endDate,
        int pageSize,
        CancellationToken cancellationToken = default) where T : class
    {
        var initialUrl = BuildPagedUrl(startDate, endDate, pageSize);

        // No X-MC-Service-Id — client list endpoint returns all visible clients regardless.
        var (totalCount, rawItems, mdpClientId) = await PaginationExtractor.ExtractAllAsync<ClientDataHubModel>(
            initialUrl, externalClientId, requestHeaders: null, cancellationToken);

        var mapped = rawItems.Select(r => ClientApiMapper.MapToDomain(r, externalClientId, mdpClientId)).ToList();

        Logger.LogInformation(
            "ClientExtractor: all pages fetched — {Total} clients total", mapped.Count);

        return (totalCount, [.. mapped.Cast<T>()], mdpClientId.ToString());
    }

    /// <summary>
    /// Fetches the raw <see cref="ClientDataHubModel"/> for a client by its source-system
    /// external ID (e.g. "10018").  Returns <c>null</c> when the API responds with 404.
    ///
    /// The by-ID endpoint requires <c>X-MC-Service-Id</c> (unlike the paged list which
    /// omits it), so this uses <see cref="ISourceApi.GetClientByIdAsync"/>.
    /// </summary>
    public async Task<ClientDataHubModel?> FetchRawByIdAsync(
        string externalId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(externalId))
            throw new ArgumentException("externalId must not be empty.", nameof(externalId));

        Logger.LogInformation("ClientExtractor: fetching client by externalId={ExternalId}", externalId);

        HttpResponseMessage response;
        try
        {
            response = await SourceApi.GetClientByIdAsync(
                EntityPath,
                externalId,
                clientId: externalId,
                cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "ClientExtractor: API call failed for externalId={ExternalId}", externalId);
            throw;
        }

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Logger.LogInformation("ClientExtractor: client not found for externalId={ExternalId}", externalId);
            return null;
        }

        var record = ClientApiMapper.MapToDomain(await DeserializeAsync<ClientDataHubModel>(response), externalId);

        Logger.LogInformation(
            "ClientExtractor: fetched client externalId={ExternalId} name={Name} isActive={IsActive}",
            externalId, record.Name, record.IsActive);

        return record;
    }

    /// <summary>
    /// Fetches a client by external ID and maps it to a <see cref="ClientDataHubModel"/> domain entity.
    /// Returns <c>null</c> when the API responds with 404.
    /// </summary>
    public async Task<ClientDataHubModel?> ExtractByIdAsync(
        string externalId,
        CancellationToken cancellationToken = default)
    {
        var record = await FetchRawByIdAsync(externalId, cancellationToken);
        if (record is null) return null;

        var client = ClientApiMapper.MapToDomain(record, externalId);

        Logger.LogInformation(
            "ClientExtractor: mapped client externalId={ExternalId} name={Name}",
            externalId, client.Name);

        return client;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Overrides the base implementation because the /v1/client/count endpoint
    /// does not accept a clientId query parameter.
    /// </remarks>
    public override async Task<int> GetTotalCountAsync(
        string clientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var countResponse = await SourceApi.GetCountNoClientAsync(
                EntityPath,
                startDate.ToString(DateFormat),
                endDate.ToString(DateFormat),
                cancellationToken);

            Logger.LogInformation(
                "ClientExtractor: total client count — {Total}", countResponse.TotalCount);

            return countResponse.TotalCount;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "ClientExtractor: failed to get total client count");
            throw;
        }
    }
}
