using Refit;
using MCProHistoryMigration.Extraction.Models;

namespace MCProHistoryMigration.Extraction.Interfaces;

/// <summary>
/// Single Refit interface for the Aggregator API used by all entity extractors.
///
/// Client scoping is done via the X-MC-Service-Id request header (the school's external ID),
/// NOT as a query parameter. The URL only carries startDate, endDate, pageNumber, pageSize.
///
/// URL example:
///   GET  /datahub/v1/person?startDate=...&amp;endDate=...&amp;pageNumber=1&amp;pageSize=250
///   Headers: X-MC-Service-Id: {schoolExternalId}, Authorization: Basic ...
/// </summary>
public interface ISourceApi
{
    /// <summary>
    /// Fetches a page of records scoped to a specific client (school).
    /// The clientId is sent as the X-MC-Service-Id header, not as a query parameter.
    /// </summary>
    [Get("/datahub/v1/{entity}")]
    Task<HttpResponseMessage> GetPagedAsync(
        string entity,
        [Header("X-MC-Service-Id")] string clientId,
        [AliasAs("startDate")]      string startDate,
        [AliasAs("endDate")]        string endDate,
        [AliasAs("pageNumber")]     int pageNumber,
        [AliasAs("pageSize")]       int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Fetches a page of records for entities with no client scope (e.g. /v1/client).
    /// No X-MC-Service-Id header is sent.
    /// </summary>
    [Get("/datahub/v1/{entity}")]
    Task<HttpResponseMessage> GetPagedNoClientAsync(
        string entity,
        [AliasAs("startDate")]  string startDate,
        [AliasAs("endDate")]    string endDate,
        [AliasAs("pageNumber")] int pageNumber,
        [AliasAs("pageSize")]   int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the total record count for entities with no client scope.</summary>
    [Get("/datahub/v1/{entity}/count")]
    Task<SourceApiCountResponse> GetCountNoClientAsync(
        string entity,
        [AliasAs("startDate")] string startDate,
        [AliasAs("endDate")]   string endDate,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the total record count scoped to a specific client.</summary>
    [Get("/datahub/v1/{entity}/count")]
    Task<SourceApiCountResponse> GetCountAsync(
        string entity,
        [Header("X-MC-Service-Id")] string clientId,
        [AliasAs("startDate")]      string startDate,
        [AliasAs("endDate")]        string endDate,
        CancellationToken cancellationToken = default);

    /// <summary>Fetches a single record by its source ID.</summary>
    [Get("/datahub/v1/{entity}/{id}")]
    Task<HttpResponseMessage> GetByIdAsync(
        string entity,
        string id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Fetches a single client record by its external ID (school ID).
    /// Sends X-MC-Service-Id because the by-ID client endpoint requires it,
    /// unlike the paged list endpoint which omits the header.
    /// </summary>
    [Get("/datahub/v1/{entity}/{id}")]
    Task<HttpResponseMessage> GetClientByIdAsync(
        string entity,
        string id,
        [Header("X-MC-Service-Id")] string clientId,
        CancellationToken cancellationToken = default);

    /// <summary>Fetches multiple records by a list of source IDs (bulk lookup).</summary>
    [Post("/datahub/v1/{entity}/batch-by-ids")]
    Task<HttpResponseMessage> GetByIdsAsync(
        string entity,
        [Body] BatchByIdsRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the count of duplicate records for the given client and date range.</summary>
    [Get("/datahub/v1/{entity}/duplicates/count")]
    Task<int> GetDuplicateCountAsync(
        string entity,
        [Header("X-MC-Service-Id")] string clientId,
        [AliasAs("startDate")]      string startDate,
        [AliasAs("endDate")]        string endDate,
        CancellationToken cancellationToken = default);

    /// <summary>Returns duplicate records (RowNum &gt; 1, ordered by modified date desc).</summary>
    [Get("/datahub/v1/{entity}/duplicates")]
    Task<HttpResponseMessage> GetDuplicatesAsync(
        string entity,
        [Header("X-MC-Service-Id")] string clientId,
        [AliasAs("startDate")]      string startDate,
        [AliasAs("endDate")]        string endDate,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns pre-computed effective membership expiry per record.
    /// </summary>
    [Post("/datahub/v1/{entity}/effective-membership")]
    Task<HttpResponseMessage> GetEffectiveMembershipAsync(
        string entity,
        [Body] EffectiveMembershipRequest request,
        CancellationToken cancellationToken = default);
}
