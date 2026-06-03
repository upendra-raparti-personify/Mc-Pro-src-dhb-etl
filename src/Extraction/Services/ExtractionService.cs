using Microsoft.Extensions.Options;
using System.Diagnostics;
using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Interfaces.Messaging;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.Extraction.Services;

/// <summary>
/// Service responsible for extracting entities and creating migration batches
/// Includes automatic duplicate detection for Person entities
/// </summary>
public class ExtractionService : IExtractionService
{
    private readonly IEnumerable<IEntityExtractor> _extractors;
    private readonly IMigrationRepository _migrationRepository;
    private readonly IMessagePublisher _messagePublisher;
    private readonly ILogger<ExtractionService> _logger;
    private readonly string _sourceConnectionString;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MigrationOptions _migrationOptions;
    private readonly DuplicatePersonDetectionService? _duplicateService;
    private readonly IDataDogMetrics _metrics;
    private readonly CommonHelper _commonHelper;
    private readonly int _apiMaxPageSize;

    public ExtractionService(
        IEnumerable<IEntityExtractor> extractors,
        IMigrationRepository migrationRepository,
        IMessagePublisher messagePublisher,
        ILogger<ExtractionService> logger,
        IConfiguration configuration,
        IServiceScopeFactory scopeFactory,
        IOptions<MigrationOptions> migrationOptions,
        IDataDogMetrics metrics,
        CommonHelper commonHelper,
        IOptions<SourceApiOptions>? sourceApiOptions = null,
        DuplicatePersonDetectionService? duplicateService = null)
    {
        _extractors = extractors;
        _migrationRepository = migrationRepository;
        _messagePublisher = messagePublisher;
        _logger = logger;
        _sourceConnectionString = configuration.GetConnectionString("MigrationDatabase") ?? string.Empty;
        _scopeFactory = scopeFactory;
        _migrationOptions = migrationOptions.Value;
        _duplicateService = duplicateService;
        _metrics = metrics;
        _commonHelper = commonHelper;
        _apiMaxPageSize = sourceApiOptions?.Value.MaxPageSize ?? 100;
    }

    public async Task ExtractAndBatchAsync(
        Guid migrationId,
        string clientId,
        string entityType,
        DateTime startDate,
        DateTime endDate,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        // Validate inputs
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new ArgumentException("clientId must be provided", nameof(clientId));
        }
        if (batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), "batchSize must be greater than zero");
        }
        if (startDate > endDate)
        {
            throw new ArgumentException("startDate must be less than or equal to endDate");
        }

        // Parse entity type once (case-insensitive)
        if (!Enum.TryParse<EntityType>(entityType, ignoreCase: true, out var entityName))
        {
            throw new InvalidOperationException($"Unsupported entity type: {entityType}");
        }

        // Resolve extractor once (case-insensitive match)
        var extractor = _extractors.FirstOrDefault(e => string.Equals(e.EntityType, entityType, StringComparison.OrdinalIgnoreCase));
        if (extractor == null)
        {
            throw new InvalidOperationException($"No extractor found for entity type: {entityType}");
        }

        _logger.LogInformation(
            "Starting extraction for {EntityType} in migration {MigrationId}. Client {ClientId}. Range {StartDate} - {EndDate}",
            entityName, migrationId, clientId, startDate, endDate);

        // ? FOR PERSON ENTITIES: Detect and store duplicates BEFORE getting total count
        //if (entityName == EntityType.Person && _duplicateService != null)
        //{
        //    try
        //    {
        //        _logger.LogInformation("Detecting duplicate Person records before extraction...");
        //        var duplicateCount = await _duplicateService.DetectAndStoreDuplicatesAsync(
        //            clientId,
        //            startDate,
        //            endDate,
        //            cancellationToken);

        //        if (duplicateCount > 0)
        //        {
        //            _logger.LogInformation(
        //                "Detected and stored {DuplicateCount} duplicate Person records for audit. These will be excluded from extraction.",
        //                duplicateCount);
        //        }
        //        else
        //        {
        //            _logger.LogInformation("No duplicate Person records found.");
        //        }
        //    }
        //    catch (Exception ex)
        //    {
        //        // Log error but don't fail the migration - duplicate detection is for audit/reporting
        //        _logger.LogError(ex, "Failed to detect duplicates for Person entities. Continuing with extraction...");
        //    }
        //}

        // API page size is capped by SourceApis:MaxPageSize (default 100) to avoid HTTP 400.
        // batchSize controls Kafka message chunking and is intentionally separate.
        var apiPageSize = Math.Min(batchSize, _apiMaxPageSize);

        // Streaming extraction: get total count first (one API call), then fetch page-by-page
        // and publish each Kafka batch as soon as a full batchSize of records accumulates.
        // Previously: ExtractAllPagesAsync fetched ALL pages into one List<object> before any
        // batch was written — for 50K records this meant 500 MB in-process and enrichment pods
        // sat idle for the entire extraction window. Now the first batch reaches Kafka after
        // the first batchSize records are fetched; enrichment starts immediately.
        var totalCount = await extractor.GetTotalCountAsync(clientId, startDate, endDate, cancellationToken);

        _logger.LogInformation("Total {EntityType} records to extract: {Count}", entityName, totalCount);
        await _migrationRepository.UpdateMigrationStatistics(migrationId, 0, 0, totalCount, cancellationToken);
        _metrics.TrackRecordsExtracted(entityType, totalCount);

        if (totalCount == 0)
        {
            _logger.LogWarning("No records found for {EntityType}. Client {ClientId}. Range {StartDate} - {EndDate}", entityName, clientId, startDate, endDate);
            return;
        }

        var totalApiPages = (int)Math.Ceiling((double)totalCount / apiPageSize);
        var buffer = new List<object>(batchSize);
        var batchNumber = 0;

        for (int pageNumber = 1; pageNumber <= totalApiPages; pageNumber++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Extraction cancelled for {EntityType} at page {Page}/{Total}", entityType, pageNumber, totalApiPages);
                break;
            }

            // Fetch one page from the source API
            var pageItems = await ExtractEntitiesByTypeAsync(
                entityName, extractor, pageNumber, apiPageSize, clientId, startDate, endDate, cancellationToken);

            buffer.AddRange(pageItems);

            // Publish a Kafka batch whenever the buffer reaches batchSize, or on the last page
            // when residual records remain. This bounds memory to batchSize records (not totalCount).
            while (buffer.Count >= batchSize || (pageNumber == totalApiPages && buffer.Count > 0))
            {
                var take = Math.Min(batchSize, buffer.Count);
                var batchEntities = buffer.GetRange(0, take);
                buffer.RemoveRange(0, take);

                batchNumber++;
                await ProcessBatchFromEntitiesAsync(
                    migrationId, clientId, entityName, batchEntities, batchNumber, cancellationToken);

                if (buffer.Count < batchSize && pageNumber < totalApiPages)
                    break; // Need more pages to fill the next batch
            }
        }

        _logger.LogInformation("Completed extraction for {EntityType} in migration {MigrationId}", entityName, migrationId);
    }

    public async Task ExtractAndBatchParallelByMonthAsync(
        Guid migrationId,
        string clientId,
        string entityType,
        DateTime startDate,
        DateTime endDate,
        int batchSize,
        int maxDegreeOfParallelism = 4,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new ArgumentException("clientId must be provided", nameof(clientId));
        }
        if (batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), "batchSize must be greater than zero");
        }
        if (startDate > endDate)
        {
            throw new ArgumentException("startDate must be less than or equal to endDate");
        }
        if (maxDegreeOfParallelism <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism), "maxDegreeOfParallelism must be greater than zero");
        }

        if (!Enum.TryParse<EntityType>(entityType, ignoreCase: true, out var entityName))
        {
            throw new InvalidOperationException($"Unsupported entity type: {entityType}");
        }

        var extractor = _extractors.FirstOrDefault(e => string.Equals(e.EntityType, entityType, StringComparison.OrdinalIgnoreCase));
        if (extractor == null)
        {
            throw new InvalidOperationException($"No extractor found for entity type: {entityType}");
        }

        _logger.LogInformation(
            "Starting PARALLEL (6-month chunks) extraction for {EntityType} in migration {MigrationId}. Client {ClientId}. Range {StartDate} - {EndDate} (DOP={DOP})",
            entityName, migrationId, clientId, startDate, endDate, maxDegreeOfParallelism);

        // ? FOR PERSON ENTITIES: Detect and store duplicates BEFORE parallel extraction
        if (entityName == EntityType.Person && _duplicateService != null)
        {
            try
            {
                _logger.LogInformation("Detecting duplicate Person records before parallel extraction...");
                var duplicateCount = await _duplicateService.DetectAndStoreDuplicatesAsync(
                    clientId,
                    startDate,
                    endDate,
                    cancellationToken);

                if (duplicateCount > 0)
                {
                    _logger.LogInformation(
                        "Detected and stored {DuplicateCount} duplicate Person records for audit. These will be excluded from extraction.",
                        duplicateCount);
                }
                else
                {
                    _logger.LogInformation("No duplicate Person records found.");
                }
            }
            catch (Exception ex)
            {
                // Log error but don't fail the migration - duplicate detection is for audit/reporting
                _logger.LogError(ex, "Failed to detect duplicates for Person entities. Continuing with extraction...");
            }
        }

        var overallCount = await extractor.GetTotalCountAsync(clientId, startDate, endDate, cancellationToken);
        var daysSpan = (endDate.Date - startDate.Date).TotalDays + 1;

        List<(DateTime Start, DateTime End)> partitions;
        bool fitsSingleBatch = overallCount <= batchSize;
        var thresholdDays = _migrationOptions.TimePartitionThresholdDays > 0
            ? _migrationOptions.TimePartitionThresholdDays
            : 180;
        var multiplier = _migrationOptions.LargePayloadBatchMultiplier > 0
            ? _migrationOptions.LargePayloadBatchMultiplier
            : 2;
        bool largeDateSpan = daysSpan > thresholdDays;
        bool largePayload = overallCount > batchSize * multiplier; // requires multiple batches

        if (!fitsSingleBatch)
        {
            if (largeDateSpan && largePayload)
            {
                partitions = BuildSixMonthPartitions(startDate, endDate).ToList();
            }
            else
            {
                partitions = new List<(DateTime, DateTime)> { (startDate, endDate) };
            }
        }
        else
        {
            partitions = new List<(DateTime, DateTime)> { (startDate, endDate) };
        }
        var effectiveDop = maxDegreeOfParallelism > 0 ? maxDegreeOfParallelism : _migrationOptions.MaxConcurrency;
        using var semaphore = new SemaphoreSlim(effectiveDop);
        var tasks = new List<Task>();

        foreach (var (pStart, pEnd) in partitions)
        {
            await semaphore.WaitAsync(cancellationToken);
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var scopedRepo = scope.ServiceProvider.GetRequiredService<IMigrationRepository>();
                    var scopedPublisher = scope.ServiceProvider.GetRequiredService<IMessagePublisher>();

                    // Determine total count for this partition
                    var totalCount = await extractor.GetTotalCountAsync(clientId, pStart, pEnd, cancellationToken);
                    if (totalCount == 0)
                    {
                        _logger.LogInformation("Partition {Start} - {End}: No records for {EntityType}", pStart, pEnd, entityName);
                        return;
                    }

                    var totalBatches = (int)(totalCount > batchSize ? ((long)totalCount + batchSize - 1) / batchSize : 1);
                    _logger.LogInformation("Partition {Start} - {End}: {TotalBatches} batches for {EntityType}", pStart, pEnd, totalBatches, entityName);

                    for (int batchNumber = 1; batchNumber <= totalBatches; batchNumber++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await ProcessBatchAsyncWithOverrides(scopedRepo, scopedPublisher, migrationId, clientId, entityName, extractor, batchNumber, batchSize, pStart, pEnd, cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning("Partition {Start} - {End}: Extraction cancelled for {EntityType}", pStart, pEnd, entityName);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Partition {Start} - {End}: Error during extraction for {EntityType}", pStart, pEnd, entityName);
                    throw;
                }
                finally
                {
                    semaphore.Release();
                }
            }, cancellationToken));
        }

        await Task.WhenAll(tasks);

        _logger.LogInformation("Completed PARALLEL (6-month chunks) extraction for {EntityType} in migration {MigrationId}", entityName, migrationId);
    }

    private static IEnumerable<(DateTime Start, DateTime End)> BuildSixMonthPartitions(DateTime startDate, DateTime endDate)
    {
        var partitions = new List<(DateTime, DateTime)>();
        var cursor = startDate;

        while (cursor <= endDate)
        {
            var partitionStart = cursor;
            // Do NOT subtract a tick here: cursor advances by exactly AddMonths(6) on the next
            // iteration, so subtracting a tick creates a 1-tick dead zone that drops boundary records.
            var partitionEnd = cursor.AddMonths(6);

            if (partitionEnd > endDate)
            {
                partitionEnd = endDate;
            }

            partitions.Add((partitionStart, partitionEnd));
            cursor = cursor.AddMonths(6);
        }

        return partitions;
    }


    /// <summary>
    /// Persists and publishes a batch built from an already-extracted list of entities.
    /// Used by the nextPageUrl-following extraction path where all pages are fetched upfront.
    /// </summary>
    private async Task ProcessBatchFromEntitiesAsync(
        Guid migrationId,
        string clientId,
        EntityType entityName,
        List<object> entities,
        int batchNumber,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Processing batch {BatchNumber} for {EntityType} ({Count} records)", batchNumber, entityName, entities.Count);

        var sw = Stopwatch.StartNew();
        _metrics.TrackRecordsExtracted(entityName.ToString(), entities.Count);

        var mdpClientId = await _commonHelper.GetMdpClientGuidAsync(clientId, cancellationToken);
        if (mdpClientId == Guid.Empty)
        {
            _logger.LogError(
                "MDP Client GUID not found for ClientId {ClientId} — cannot create batch for {EntityType}. Ensure VPN is active and tblMDPClientConfig has a record for this client.",
                clientId, entityName);
        }

        var batch = new migration_batches
        {
            BatchId = Guid.NewGuid(),
            MigrationId = migrationId,
            MdpClientId = mdpClientId,
            EntityType = entityName.ToString(),
            BatchNumber = batchNumber,
            RecordCount = entities.Count,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            Records = new List<MigrationRecord>()
        };

        foreach (var entity in entities)
        {
            batch.Records.Add(new MigrationRecord
            {
                RecordId = Guid.NewGuid(),
                MigrationId = migrationId,
                MdpClientId = mdpClientId,
                BatchId = batch.BatchId,
                EntityType = entityName.ToString(),
                ExternalId = GetExternalId(entity),
                RawData = entity,
                Status = RecordStatus.Pending,
                RetryCount = 0,
                CreatedAt = DateTime.UtcNow
            });
        }

        await _migrationRepository.CreateBatchAsync(batch, cancellationToken);
        await _migrationRepository.CreateRecordsAsync(batch.Records, cancellationToken);

        _logger.LogInformation("Created batch {BatchId} with {RecordCount} records for {EntityType}", batch.BatchId, batch.RecordCount, entityName);

        try
        {
            await _messagePublisher.PublishBatchAsync(batch, cancellationToken);
            _logger.LogInformation("Published batch {BatchId} to Kafka for {EntityType}", batch.BatchId, entityName);
            batch.Records.Clear();
            sw.Stop();
            _metrics.TrackBatchProcessed(batch.BatchId, entityName.ToString(), batch.RecordCount, sw.Elapsed, success: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish batch {BatchId} to Kafka for {EntityType}. Client {ClientId}", batch.BatchId, entityName, clientId);
            batch.Status = RecordStatus.Failed;
            await _migrationRepository.UpdateBatchAsync(batch, cancellationToken);
            sw.Stop();
            _metrics.TrackBatchProcessed(batch.BatchId, entityName.ToString(), batch.RecordCount, sw.Elapsed, success: false);
            throw;
        }
    }

    private async Task ProcessBatchAsync(
        Guid migrationId,
        string clientId,
        EntityType entityName,
        IEntityExtractor extractor,
        int batchNumber,
        int batchSize,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Extracting batch {BatchNumber} for {EntityType}", batchNumber, entityName);

        var sw = Stopwatch.StartNew();

        // Extract entities based on entity type
        List<object> entities = await ExtractEntitiesByTypeAsync(entityName, extractor, batchNumber, batchSize, clientId, startDate, endDate, cancellationToken);

        if (!entities.Any())
        {
            _logger.LogInformation("No entities found in batch {BatchNumber} for {EntityType}", batchNumber, entityName);
            return;
        }

        // Per-batch extracted count
        _metrics.TrackRecordsExtracted(entityName.ToString(), entities.Count);

        var batch = new migration_batches
        {
            BatchId = Guid.NewGuid(),
            MigrationId = migrationId,
            EntityType = entityName.ToString(),
            BatchNumber = batchNumber,
            RecordCount = entities.Count,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            Records = new List<MigrationRecord>()
        };

        var mdpClientId = await _commonHelper.GetMdpClientGuidAsync(clientId, cancellationToken);
        if (mdpClientId == Guid.Empty)
        {
            _logger.LogError(
                "MDP Client GUID not found for ClientId {ClientId} — cannot create batch for {EntityType}. Ensure VPN is active and tblMDPClientConfig has a record for this client.",
                clientId, entityName);
        }
        batch.MdpClientId = mdpClientId;

        // Create migration records
        foreach (var entity in entities)
        {
            var externalId = GetExternalId(entity);

            var record = new MigrationRecord
            {
                RecordId = Guid.NewGuid(),
                MigrationId = migrationId,
                MdpClientId = batch.MdpClientId,
                BatchId = batch.BatchId,
                EntityType = entityName.ToString(),
                ExternalId = externalId,
                RawData = entity,
                Status = RecordStatus.Pending,
                RetryCount = 0,
                CreatedAt = DateTime.UtcNow
            };

            batch.Records.Add(record);
        }

        await _migrationRepository.CreateBatchAsync(batch, cancellationToken);
        await _migrationRepository.CreateRecordsAsync(batch.Records, cancellationToken);

        _logger.LogInformation("Created batch {BatchId} with {RecordCount} records for {EntityType}",
            batch.BatchId, batch.RecordCount, entityName);

        try
        {
            await _messagePublisher.PublishBatchAsync(batch, cancellationToken);
            _logger.LogInformation("Published batch {BatchId} to Kafka for {EntityType}", batch.BatchId, entityName);

            // C3 FIX: records are persisted to DB and serialized into the Kafka message above;
            // clear the list so the GC can reclaim raw entity objects without waiting for the
            // next collection cycle. batch.BatchId / RecordCount are still valid for metrics below.
            batch.Records.Clear();

            sw.Stop();
            // Batch processed (success)
            _metrics.TrackBatchProcessed(batch.BatchId, entityName.ToString(), batch.RecordCount, sw.Elapsed, success: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish batch {BatchId} to Kafka for {EntityType}. Client {ClientId}", batch.BatchId, entityName, clientId);
            batch.Status = RecordStatus.Failed;
            await _migrationRepository.UpdateBatchAsync(batch, cancellationToken);

            sw.Stop();
            // Batch processed (failure)
            _metrics.TrackBatchProcessed(batch.BatchId, entityName.ToString(), batch.RecordCount, sw.Elapsed, success: false);

            throw;
        }
    }

    private async Task ProcessBatchAsyncWithOverrides(
        IMigrationRepository repository,
        IMessagePublisher publisher,
        Guid migrationId,
        string clientId,
        EntityType entityName,
        IEntityExtractor extractor,
        int batchNumber,
        int batchSize,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Extracting batch {BatchNumber} for {EntityType}", batchNumber, entityName);

        var sw = Stopwatch.StartNew();
        List<object> entities = await ExtractEntitiesByTypeAsync(entityName, extractor, batchNumber, batchSize, clientId, startDate, endDate, cancellationToken);

        if (!entities.Any())
        {
            _logger.LogInformation("No entities found in batch {BatchNumber} for {EntityType}", batchNumber, entityName);
            return;
        }

        // Per-batch extracted count
        _metrics.TrackRecordsExtracted(entityName.ToString(), entities.Count);

        var mdpClientId = await _commonHelper.GetMdpClientGuidAsync(clientId, cancellationToken);
        if (mdpClientId == Guid.Empty)
        {
            _logger.LogError(
                "MDP Client GUID not found for ClientId {ClientId} — cannot create batch for {EntityType}. Ensure VPN is active and tblMDPClientConfig has a record for this client.",
                clientId, entityName);
        }

        var batch = new migration_batches
        {
            BatchId = Guid.NewGuid(),
            MigrationId = migrationId,
            MdpClientId = mdpClientId,
            EntityType = entityName.ToString(),
            BatchNumber = batchNumber,
            RecordCount = entities.Count,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            Records = new List<MigrationRecord>()
        };

        foreach (var entity in entities)
        {
            var externalId = GetExternalId(entity);
            var record = new MigrationRecord
            {
                RecordId = Guid.NewGuid(),
                MigrationId = migrationId,
                MdpClientId = mdpClientId,
                BatchId = batch.BatchId,
                EntityType = entityName.ToString(),
                ExternalId = externalId,
                RawData = entity,
                Status = RecordStatus.Pending,
                RetryCount = 0,
                CreatedAt = DateTime.UtcNow
            };
            batch.Records.Add(record);
        }

        await repository.CreateBatchAsync(batch, cancellationToken);
        await repository.CreateRecordsAsync(batch.Records, cancellationToken);

        _logger.LogInformation("Created batch {BatchId} with {RecordCount} records for {EntityType}", batch.BatchId, batch.RecordCount, entityName);

        try
        {
            await publisher.PublishBatchAsync(batch, cancellationToken);
            _logger.LogInformation("Published batch {BatchId} to Kafka for {EntityType}", batch.BatchId, entityName);

            // C3 FIX: same as ProcessBatchAsync � release raw entity objects after publish.
            batch.Records.Clear();

            sw.Stop();
            // Batch processed (success)
            _metrics.TrackBatchProcessed(batch.BatchId, entityName.ToString(), batch.RecordCount, sw.Elapsed, success: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish batch {BatchId} to Kafka for {EntityType}. Client {ClientId}", batch.BatchId, entityName, clientId);
            batch.Status = RecordStatus.Failed;
            await repository.UpdateBatchAsync(batch, cancellationToken);

            sw.Stop();
            // Batch processed (failure)
            _metrics.TrackBatchProcessed(batch.BatchId, entityName.ToString(), batch.RecordCount, sw.Elapsed, success: false);

            throw;
        }
    }

    private static async Task<List<object>> ExtractEntitiesByTypeAsync(
        EntityType entityName,
        IEntityExtractor extractor,
        int batchNumber,
        int batchSize,
        string clientId,
        DateTime startDate,
        DateTime endDate,
        CancellationToken cancellationToken)
    {
        return entityName switch
        {
            EntityType.Person => (await extractor.ExtractBatchAsync<PersonDataHubModel>(
                batchNumber, batchSize, clientId, startDate, endDate, cancellationToken))
                .Cast<object>()
                .ToList(),
            EntityType.Membership => (await extractor.ExtractBatchAsync<MembershipDataHubModel>(
                batchNumber, batchSize, clientId, startDate, endDate, cancellationToken))
                .Cast<object>()
                .ToList(),
            EntityType.Invoice => (await extractor.ExtractBatchAsync<InvoiceDataHubModel>(
                batchNumber, batchSize, clientId, startDate, endDate, cancellationToken))
                .Cast<object>()
                .ToList(),
            EntityType.Payment => (await extractor.ExtractBatchAsync<PaymentDataHubModelV2>(
                batchNumber, batchSize, clientId, startDate, endDate, cancellationToken))
                .Cast<object>()
                .ToList(),
            EntityType.Event => (await extractor.ExtractBatchAsync<EventDataHubModel>(
                batchNumber, batchSize, clientId, startDate, endDate, cancellationToken))
                .Cast<object>()
                .ToList(),
            EntityType.EventRegistration => (await extractor.ExtractBatchAsync<EventRegistrationDataHubModel>(
                batchNumber, batchSize, clientId, startDate, endDate, cancellationToken))
                .Cast<object>()
                .ToList(),
            _ => throw new InvalidOperationException($"Unsupported entity type: {entityName}")
        };
    }

    private static string GetExternalId(object entity)
    {
        return entity switch
        {
            PersonDataHubModel person => person.ExternalId.ToString(),
            MembershipDataHubModel membership => membership.ExternalId.ToString(),
            InvoiceDataHubModel invoice => invoice.ExternalId.ToString(),
            PaymentDataHubModelV2 payment => payment.ExternalId.ToString(),
            EventDataHubModel evt => evt.ExternalId.ToString(),
            EventRegistrationDataHubModel eventReg => eventReg.ExternalId.ToString(),
            _ => throw new InvalidOperationException($"Unknown entity type: {entity.GetType().Name}")
        };
    }

    public async Task ReassignFailedRecordsToNewBatchAsync(List<MigrationRecord> failedRecords, IMigrationRepository repository, migration_batches? originalBatch = null, int batchNumber = 0, CancellationToken cancellationToken = default)
    {
        if (failedRecords.Count == 0)
            return;

        var retryableRecords = failedRecords
            .Where(r => r.RetryCount < _migrationOptions.RetryAttempts)
            .ToList();

        var excludedCount = failedRecords.Count - retryableRecords.Count;

        if (excludedCount > 0)
        {
            _logger.LogWarning(
                "Excluded {ExcludedCount} records from retry batch as they exceeded max retry attempts ({MaxRetries})",
                excludedCount,
                _migrationOptions.RetryAttempts);
        }

        if (retryableRecords.Count == 0)
        {
            _logger.LogWarning("No records eligible for retry. All {Count} records have exceeded max retry attempts", failedRecords.Count);
            return;
        }

        var firstRecord = retryableRecords[0];
        var resolvedBatchNumber = originalBatch != null
            ? await repository.GetBatchCountAsync(originalBatch.MigrationId, cancellationToken) + 1
            : batchNumber;

        var batchId = Guid.NewGuid();
        var retryBatch = new migration_batches
        {
            BatchId = batchId,
            MigrationId = originalBatch?.MigrationId ?? firstRecord.MigrationId,
            EntityType = originalBatch?.EntityType ?? firstRecord.EntityType,
            RecordCount = retryableRecords.Count,
            BatchNumber = resolvedBatchNumber,
            Status = RecordStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            MdpClientId = originalBatch?.MdpClientId ?? firstRecord.MdpClientId
        };

        try
        {
            await repository.CreateBatchAsync(retryBatch, cancellationToken);

            var updatedRecords = new System.Collections.Concurrent.ConcurrentBag<MigrationRecord>();
            var maxParallelism = _migrationOptions.MaxConcurrency > 0
                ? _migrationOptions.MaxConcurrency
                : 4;

            Parallel.ForEach(
                retryableRecords,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = maxParallelism,
                    CancellationToken = cancellationToken
                },
                record =>
                {
                    record.MigrationId = retryBatch.MigrationId;
                    record.BatchId = batchId;
                    record.Status = RecordStatus.Retrying;
                    record.ErrorMessage = null;
                    // RetryCount was already incremented when the failure was recorded;
                    // do NOT increment again here to avoid double-counting.
                    updatedRecords.Add(record);
                });

            await repository.UpdateRecordsAsync([.. updatedRecords], cancellationToken);
            await _messagePublisher.PublishBatchAsync(retryBatch, cancellationToken);

            _logger.LogInformation("Reassigned {Count} failed records to new batch ID: {batchId} and published to Kafka Queue \n", retryableRecords.Count, batchId);

            _metrics.TrackBatchProcessed(retryBatch.BatchId, retryBatch.EntityType, retryableRecords.Count, TimeSpan.Zero, success: true);
        }
        catch (Exception ex)
        {
            var batchIdContext = originalBatch != null
                ? $"from original batch ID: {originalBatch.BatchId}"
                : "for failed records";

            _logger.LogError(ex, "Error creating new batch {Context} \n", batchIdContext);

            _metrics.TrackBatchProcessed(
                (originalBatch ?? retryBatch).BatchId,
                retryBatch.EntityType,
                retryableRecords.Count,
                TimeSpan.Zero,
                success: false);
        }
    }
}
