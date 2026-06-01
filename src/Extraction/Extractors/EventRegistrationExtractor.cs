using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Extraction.Interfaces;
using MCProHistoryMigration.Extraction.Mappers;
using MCProHistoryMigration.Extraction.Models;
using MCProHistoryMigration.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace MCProHistoryMigration.Extraction.Extractors;

/// <summary>
/// Extracts EventRegistration entities via GET /datahub/v1/event-registration?startDate=...&amp;endDate=...&amp;pageNumber=N&amp;pageSize=N.
///
/// The endpoint is scoped per client — X-MC-Service-Id is sent with every request.
/// All pagination is handled by the base class via IGenericDataExtractor.
/// </summary>
public class EventRegistrationExtractor(
    ISourceApi sourceApi,
    ILogger<EventRegistrationExtractor> logger,
    CommonHelper commonHelper,
    IGenericDataExtractor paginationExtractor,
    IOptions<SourceApiOptions> sourceApiOptions)
    : ApiBasedExtractor<EventRegistrationDataHubModel, EventRegistrationDataHubModel>(
        sourceApi, logger, paginationExtractor, sourceApiOptions.Value)
{
    public override SourceEntity Entity => SourceEntity.EventRegistration;

    protected override EventRegistrationDataHubModel MapToDomain(
        EventRegistrationDataHubModel record, string clientId, Guid mdpClientId = default)
        => EventRegistrationApiMapper.MapToDomain(record, clientId, mdpClientId);

    /// <summary>
    /// Fetches every event registration page for the given client, maps and returns the full set.
    /// X-MC-Service-Id is required and sent with every request.
    /// </summary>
    public override async Task<(int TotalCount, List<T> Items, string mdpClientId)> ExtractAllPagesAsync<T>(
        string externalClientId,
        DateTime startDate,
        DateTime endDate,
        int pageSize,
        CancellationToken cancellationToken = default) where T : class
    {
        var initialUrl = BuildPagedUrl(startDate, endDate, pageSize);
        var headers = new Dictionary<string, string> { ["X-MC-Service-Id"] = externalClientId };

        var (totalCount, rawItems, mdpClientId) = await PaginationExtractor.ExtractAllAsync<EventRegistrationDataHubModel>(
            initialUrl, externalClientId, headers, cancellationToken);

        if (mdpClientId == Guid.Empty)
            mdpClientId = await commonHelper.GetMdpClientGuidAsync(externalClientId, cancellationToken);

        var mapped = rawItems
            .Select(r => EventRegistrationApiMapper.MapToDomain(r, externalClientId, mdpClientId))
            .ToList();

        Logger.LogInformation(
            "EventRegistrationExtractor: all pages fetched — {Total} event registrations (clientId={ClientId})",
            mapped.Count, externalClientId);

        return (totalCount, [.. mapped.Cast<T>()], mdpClientId.ToString());
    }
}
