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
/// Extracts Event entities via GET /datahub/v1/event?startDate=...&amp;endDate=...&amp;pageNumber=N&amp;pageSize=N.
///
/// The endpoint is scoped per client — X-MC-Service-Id is sent with every request.
/// All pagination is handled by the base class via IGenericDataExtractor.
/// </summary>
public class EventExtractor(
    ISourceApi sourceApi,
    ILogger<EventExtractor> logger,
    CommonHelper commonHelper,
    IGenericDataExtractor paginationExtractor,
    IOptions<SourceApiOptions> sourceApiOptions)
    : ApiBasedExtractor<EventDataHubModel, EventDataHubModel>(
        sourceApi, logger, paginationExtractor, sourceApiOptions.Value)
{
    public override SourceEntity Entity => SourceEntity.Event;

    protected override EventDataHubModel MapToDomain(EventDataHubModel record, string clientId, Guid mdpClientId = default)
        => EventApiMapper.MapToDomain(record, clientId, mdpClientId);

    public override async Task<List<T>> ExtractBatchAsync<T>(
        int batchNumber, int batchSize, string clientId,
        DateTime startDate, DateTime endDate,
        CancellationToken cancellationToken = default) where T : class
    {
        var mdpClientId = await commonHelper.GetMdpClientGuidAsync(clientId, cancellationToken);
        var items = await base.ExtractBatchAsync<EventDataHubModel>(
            batchNumber, batchSize, clientId, startDate, endDate, cancellationToken);
        foreach (var item in items.Where(e => e.MdpClientId == Guid.Empty))
            item.MdpClientId = mdpClientId;
        return [.. items.Cast<T>()];
    }
}
