using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Extraction.Interfaces;
using MCProHistoryMigration.Extraction.Mappers;
using MCProHistoryMigration.Extraction.Models;
using MCProHistoryMigration.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace MCProHistoryMigration.Extraction.Extractors;

/// <summary>
/// Extracts Person entities by calling the Aggregator API (/v1/person) via ISourceApi.
///
/// All public method signatures are identical to the previous implementation so callers
/// (ExtractionService, DuplicatePersonDetectionService, etc.) require no changes.
/// </summary>
public class PersonExtractor(
    ISourceApi sourceApi,
    ILogger<PersonExtractor> logger,
    IEntityMappingRepository mappingRepository,
    CommonHelper commonHelper,
    IGenericDataExtractor paginationExtractor,
    IOptions<SourceApiOptions> sourceApiOptions)
    : ApiBasedExtractor<PersonDataHubModel, PersonDataHubModel>(sourceApi, logger, paginationExtractor, sourceApiOptions.Value)
{
    public override SourceEntity Entity => SourceEntity.Person;

    protected override PersonDataHubModel MapToDomain(PersonDataHubModel record, string clientId, Guid mdpClientId = default)
    {
        // mdpClientId is Guid.Empty when called from ExtractBatchAsync (base class passes default).
        // Promote it from the already-deserialized record first (cheapest path).
        if (mdpClientId == Guid.Empty && record.MdpClientId != Guid.Empty)
            mdpClientId = record.MdpClientId;

        return PersonApiMapper.MapToDomain(record, clientId, mdpClientId);
    }

    /// <summary>
    /// Overrides the base batch extraction to resolve mdpClientId once per batch,
    /// so every person record is stamped with the correct GUID before being stored
    /// in DHB_Map_Person_Entity.
    /// </summary>
    public override async Task<List<T>> ExtractBatchAsync<T>(
        int batchNumber,
        int batchSize,
        string clientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken = default) where T : class
    {
        var mdpClientId = await commonHelper.GetMdpClientGuidAsync(clientId, cancellationToken);
        var items = await base.ExtractBatchAsync<PersonDataHubModel>(
            batchNumber, batchSize, clientId, startDate, endDate, cancellationToken);

        // Stamp any records that came back with Guid.Empty (base class passes default to MapToDomain).
        foreach (var item in items.Where(p => p.MdpClientId == Guid.Empty))
            item.MdpClientId = mdpClientId;

        return [.. items.Cast<T>()];
    }

    /// <summary>
    /// After mapping: detects duplicates across the full dataset and stores them.
    /// </summary>
    protected override async Task PostProcessBatchAsync(
        List<PersonDataHubModel> persons,
        int batchNumber,
        int batchSize,
        string mdpClientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken)
    {
        // mdpClientId may be an external client string (e.g. "10018") when called from the
        // base ExtractBatchAsync — resolve the GUID if what we received is not one.
        Guid resolvedGuid;
        if (!Guid.TryParse(mdpClientId, out resolvedGuid) || resolvedGuid == Guid.Empty)
            resolvedGuid = await commonHelper.GetMdpClientGuidAsync(mdpClientId, cancellationToken);

        await HandleInBatchDuplicatesAsync(persons, batchNumber, resolvedGuid.ToString(), cancellationToken);

        Logger.LogInformation(
            "PersonExtractor: batch {BatchNumber} — {PersonCount} persons extracted",
            batchNumber, persons.Count);
    }

    // ─── Full-dataset extraction ──────────────────────────────────────────────

    /// <summary>
    /// Fetches every person page for the given client by delegating directly to
    /// <see cref="IGenericDataExtractor"/>, then maps and deduplicates the full set in one pass.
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

        var (totalCount, rawItems, mdpClientId) = await PaginationExtractor.ExtractAllAsync<PersonDataHubModel>(
            initialUrl, externalClientId, headers, cancellationToken);

        if (mdpClientId == Guid.Empty)
            mdpClientId = await commonHelper.GetMdpClientGuidAsync(externalClientId, cancellationToken);

        var mapped = rawItems.Select(r => PersonApiMapper.MapToDomain(r, externalClientId, mdpClientId)).ToList();

        await PostProcessBatchAsync(mapped, batchNumber: 1, batchSize: mapped.Count,
            mdpClientId.ToString(), startDate, endDate, cancellationToken);

        return (totalCount, [.. mapped.Cast<T>()], mdpClientId.ToString());
    }

    // ─── Extended methods (used by DuplicatePersonDetectionService) ───────────

    /// <summary>Returns the count of duplicate persons from the API.</summary>
    public async Task<int> GetDuplicateCountAsync(
        string clientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var count = await SourceApi.GetDuplicateCountAsync(
                EntityPath,
                clientId,
                startDate.ToString(DateFormat),
                endDate.ToString(DateFormat),
                cancellationToken);

            if (count > 0)
                Logger.LogWarning(
                    "PersonExtractor: {DuplicateCount} duplicate persons found for clientId={ClientId}",
                    count, clientId);
            else
                Logger.LogInformation(
                    "PersonExtractor: no duplicate persons found for clientId={ClientId}", clientId);

            return count;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex,
                "PersonExtractor: failed to get duplicate count for clientId={ClientId}", clientId);
            throw;
        }
    }

    /// <summary>Returns duplicate person records (RowNum &gt; 1) from the API.</summary>
    public async Task<List<PersonDataHubModel>> GetDuplicatePersonRecordsAsync(
        string clientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SourceApi.GetDuplicatesAsync(
                EntityPath,
                clientId,
                startDate.ToString(DateFormat),
                endDate.ToString(DateFormat),
                cancellationToken);

            var records = await DeserializeAsync<List<PersonDataHubModel>>(response);
            var result = records.Select(r => PersonApiMapper.MapToDomain(r, clientId, mdpClientId: default)).ToList();

            Logger.LogInformation(
                "PersonExtractor: fetched {Count} duplicate person records for clientId={ClientId}",
                result.Count, clientId);

            return result;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex,
                "PersonExtractor: failed to fetch duplicate records for clientId={ClientId}", clientId);
            throw;
        }
    }

    /// <summary>
    /// Fetches persons by a list of external keys from the API.
    /// Returns a dictionary keyed by ExternalId string for O(1) lookup by callers.
    /// </summary>
    public async Task<Dictionary<string, PersonDataHubModel>> ExtractBatchByIdsAsync(
        IReadOnlyList<string> externalKeys,
        CancellationToken cancellationToken = default)
    {
        if (externalKeys.Count == 0)
            return [];

        var externalIdInts = externalKeys
            .Select(k => int.TryParse(k, out var id) ? id : -1)
            .Where(id => id > 0)
            .ToList();

        if (externalIdInts.Count == 0)
            return [];

        try
        {
            var records = await FetchByIdsAsync(externalIdInts, cancellationToken);
            return records
                .Select(r => PersonApiMapper.MapToDomain(r, externalClientId: null))
                .ToDictionary(p => p.ExternalId.ToString());
        }
        catch (Exception ex)
        {
            Logger.LogError(ex,
                "PersonExtractor: failed to fetch batch of {Count} persons by ID", externalIdInts.Count);
            throw;
        }
    }

    /// <summary>
    /// Fetches a single person by external ID from the API.
    /// Returns null when not found.
    /// </summary>
    public async Task<T?> ExtractAsync<T>(
        string externalId,
        CancellationToken cancellationToken = default) where T : class
    {
        try
        {
            var person = await FetchByIdAsync(externalId, cancellationToken);
            if (person is null)
            {
                Logger.LogInformation("PersonExtractor: person {ExternalId} not found via API", externalId);
                return default;
            }

            return person as T;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex,
                "PersonExtractor: failed to fetch person {ExternalId} via API", externalId);
            throw;
        }
    }

    // ─── Private helpers ──────────────────────────────────────────────────────

    private async Task HandleInBatchDuplicatesAsync(
        List<PersonDataHubModel> persons,
        int batchNumber,
        string mdpClientId,
        CancellationToken cancellationToken)
    {
        var duplicates = persons
            .GroupBy(p => new
            {
                First = (p.FirstName ?? string.Empty).Trim().ToLowerInvariant(),
                Last = (p.LastName ?? string.Empty).Trim().ToLowerInvariant(),
                Email = (p.PrimaryEmail ?? string.Empty).Trim().ToLowerInvariant()
            })
            .Where(g => g.Count() > 1)
            .SelectMany(g => g
                .OrderByDescending(p => p.CreatedOn)
                .Skip(1)
                .Select(p => new { p.ExternalId, p.FirstName, p.LastName, p.PrimaryEmail }))
            .ToList();

        if (duplicates.Count == 0)
            return;

        Logger.LogWarning(
            "PersonExtractor: {DuplicateCount} in-batch duplicates in batch {BatchNumber} — marking for deduplication",
            duplicates.Count, batchNumber);

        try
        {
            var storeTasks = duplicates.Select(async d =>
            {
                try
                {
                    await mappingRepository.InsertOrUpdatePersonMappingAsync(
                        d.ExternalId.ToString(),
                        null,
                        new PersonDataHubModel
                        {
                            FirstName = d.FirstName,
                            LastName = d.LastName,
                            PrimaryEmail = d.PrimaryEmail ?? string.Empty
                        },
                        Guid.Parse(mdpClientId),
                        true).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex,
                        "PersonExtractor: failed to store duplicate mapping for ExternalId={ExternalId}", d.ExternalId);
                }
            });

            await Task.WhenAll(storeTasks).ConfigureAwait(false);

            Logger.LogInformation(
                "PersonExtractor: stored {Count} duplicate mappings for batch {BatchNumber}",
                duplicates.Count, batchNumber);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex,
                "PersonExtractor: error storing in-batch duplicates for batch {BatchNumber}", batchNumber);
        }

        var duplicateIds = duplicates.Select(d => d.ExternalId).ToHashSet();
        persons.RemoveAll(p => duplicateIds.Contains(p.ExternalId));

        Logger.LogInformation(
            "PersonExtractor: after deduplication — {Count} persons remain in batch {BatchNumber}",
            persons.Count, batchNumber);
    }
}
