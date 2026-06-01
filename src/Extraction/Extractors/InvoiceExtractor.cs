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
/// Extracts Invoice entities via GET /v1/invoice?startDate=...&amp;endDate=...&amp;pageNumber=N&amp;pageSize=N.
///
/// The endpoint is scoped per client — X-MC-Service-Id is sent with every request.
/// All pagination is handled by the base class via IGenericDataExtractor.
/// </summary>
public class InvoiceExtractor(
    ISourceApi sourceApi,
    ILogger<InvoiceExtractor> logger,
    CommonHelper commonHelper,
    IGenericDataExtractor paginationExtractor,
    IOptions<SourceApiOptions> sourceApiOptions)
    : ApiBasedExtractor<InvoiceDataHubModel, InvoiceDataHubModel>(
        sourceApi, logger, paginationExtractor, sourceApiOptions.Value)
{
    public override SourceEntity Entity => SourceEntity.Invoice;

    protected override InvoiceDataHubModel MapToDomain(InvoiceDataHubModel record, string clientId, Guid mdpClientId = default)
        => InvoiceApiMapper.MapToDomain(record, clientId, mdpClientId);

    public override async Task<List<T>> ExtractBatchAsync<T>(
        int batchNumber, int batchSize, string clientId,
        DateTime startDate, DateTime endDate,
        CancellationToken cancellationToken = default) where T : class
    {
        var mdpClientId = await commonHelper.GetMdpClientGuidAsync(clientId, cancellationToken);
        var items = await base.ExtractBatchAsync<InvoiceDataHubModel>(
            batchNumber, batchSize, clientId, startDate, endDate, cancellationToken);
        foreach (var item in items.Where(i => i.MdpClientId == Guid.Empty))
            item.MdpClientId = mdpClientId;
        return [.. items.Cast<T>()];
    }

    /// <summary>
    /// Fetches every invoice page for the given client, maps and returns the full set.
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

        var (totalCount, rawItems, mdpClientId) = await PaginationExtractor.ExtractAllAsync<InvoiceDataHubModel>(
            initialUrl, externalClientId, headers, cancellationToken);

        if (mdpClientId == Guid.Empty)
            mdpClientId = await commonHelper.GetMdpClientGuidAsync(externalClientId, cancellationToken);

        var mapped = rawItems.Select(r => InvoiceApiMapper.MapToDomain(r, externalClientId, mdpClientId)).ToList();

        Logger.LogInformation(
            "InvoiceExtractor: all pages fetched — {Total} invoices (clientId={ClientId})",
            mapped.Count, externalClientId);

        return (totalCount, [.. mapped.Cast<T>()], mdpClientId.ToString());
    }
}
