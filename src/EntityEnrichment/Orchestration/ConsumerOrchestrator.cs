using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Interfaces.Messaging;
using MCProHistoryMigration.Core.Interfaces.Orchestration;
using MCProHistoryMigration.Core.Interfaces.Processing;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.EntityEnrichment.Orchestration;

/// <summary>
/// Orchestrator for consuming and processing migration batches
/// </summary>
public class ConsumerOrchestrator : IConsumerOrchestrator
{
    private readonly IMessageConsumer _messageConsumer;
    private readonly IServiceProvider _serviceProvider;
    private readonly ProductConfig _productConfig;
    private readonly MigrationOptions _migrationOptions;
    private readonly ILogger<ConsumerOrchestrator> _logger;
    private CancellationTokenSource? _cancellationTokenSource;

    public ConsumerOrchestrator(
        IMessageConsumer messageConsumer,
        IServiceProvider serviceProvider,
        IOptions<ProductConfig> productConfig,
        IOptions<MigrationOptions> migrationOptions,
        ILogger<ConsumerOrchestrator> logger)
    {
        _messageConsumer = messageConsumer;
        _serviceProvider = serviceProvider;
        _productConfig = productConfig.Value;
        _migrationOptions = migrationOptions.Value;
        _logger = logger;
    }

    public async Task StartProcessingAsync(CancellationToken cancellationToken = default)
    {
        _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        _logger.LogInformation("Starting consumer orchestrator");

        await _messageConsumer.StartConsumingAsync(ProcessBatchAsync, _cancellationTokenSource.Token);
    }

    public async Task StopProcessingAsync()
    {
        _logger.LogInformation("Stopping consumer orchestrator");

        _cancellationTokenSource?.Cancel();
        await _messageConsumer.StopConsumingAsync();
    }

    private async Task ProcessBatchAsync(migration_batches batch)
    {
        _logger.LogInformation(
            "Processing batch {BatchId} with {RecordCount} records for entity type {EntityType}",
            batch.BatchId, batch.RecordCount, batch.EntityType);

        // Create a scope that will live for the entire batch processing operation.
        // Scoped dependencies (DbContext, DataHubService, etc.) are resolved here so
        // they are never held as long-lived captive fields on this background service.
        using var scope = _serviceProvider.CreateScope();
        var scopedRepository = scope.ServiceProvider.GetRequiredService<IMigrationRepository>();
        var scopedDataHubService = scope.ServiceProvider.GetRequiredService<IDataHubService>();
        var scopedExtractionService = scope.ServiceProvider.GetRequiredService<IExtractionService>();

        try
        {
            // Update batch status
            batch.Status = RecordStatus.Processing;
            await scopedRepository.UpdateBatchAsync(batch);

            // Load records for this batch if not already loaded
            if (batch.Records == null || !batch.Records.Any())
            {
                batch.Records = await scopedRepository.GetRecordsByBatchAsync(batch.BatchId);
            }

            // Guard: if records are still empty after the DB load, the batch is corrupt or was
            // created in a race condition. Mark it failed rather than silently completing with 0.
            if (batch.Records == null || batch.Records.Count == 0)
            {
                _logger.LogWarning(
                    "Batch {BatchId} (MigrationId={MigrationId}, EntityType={EntityType}) has no records " +
                    "after loading from repository — marking as Failed to prevent silent no-op",
                    batch.BatchId, batch.MigrationId, batch.EntityType);
                batch.Status = RecordStatus.Failed;
                await scopedRepository.UpdateBatchAsync(batch);
                return;
            }

            // Get the appropriate processor from the scoped service provider
            var processor = GetProcessor(scope.ServiceProvider, batch.EntityType);
            if (processor == null)
            {
                _logger.LogError("No processor registered for entity type: {EntityType}", batch.EntityType);
                batch.Status = RecordStatus.Failed;
                await scopedRepository.UpdateBatchAsync(batch);
                return;
            }

            // Enrich all records in the batch in parallel with bounded concurrency.
            // Each EnrichAsync call makes 2 sequential DataHub GETs (~370ms each), so running
            // them serially over 18+ records creates 13+ seconds of avoidable latency.
            // IMPORTANT: DbContext is NOT thread-safe. Each parallel task gets its own child
            // scope so it has an isolated DbContext and processor instance.
            var enrichedEntitiesBag = new ConcurrentBag<EnrichedEntity>();
            var enrichFailedRecordIdsBag = new ConcurrentBag<Guid>();
            // Concurrency ceiling: MaxConcurrency per batch × ConcurrentBatchLimit batches per pod.
            // At 12 pods: 12 × ConcurrentBatchLimit × enrichConcurrency = total concurrent DataHub calls.
            // Default (MaxConcurrency=10, ConcurrentBatchLimit=3, 12 pods) = 360 concurrent calls.
            // Cap at 5 per batch to keep the per-pod ceiling at 15 and the cluster ceiling at 180.
            // Tune Migration:MaxConcurrency in appsettings if DataHub rate limits are hit.
            var enrichConcurrency = _migrationOptions.MaxConcurrency > 0 ? Math.Min(5, _migrationOptions.MaxConcurrency) : 5;

            _logger.LogInformation(
                "Enriching {RecordCount} records with parallelism={Concurrency}",
                batch.Records.Count, enrichConcurrency);

            await Parallel.ForEachAsync(
                batch.Records,
                new ParallelOptions { MaxDegreeOfParallelism = enrichConcurrency },
                async (record, _) =>
                {
                    // Child scope per record — each gets its own DbContext and processor
                    using var recordScope = _serviceProvider.CreateScope();
                    var recordProcessor = GetProcessor(recordScope.ServiceProvider, batch.EntityType);
                    if (recordProcessor == null)
                    {
                        enrichFailedRecordIdsBag.Add(record.RecordId);
                        _logger.LogError("No processor found for entity type {EntityType} in record scope", batch.EntityType);
                        return;
                    }

                    try
                    {
                        var enrichedEntity = await recordProcessor.EnrichAsync(record);
                        if (enrichedEntity != null)
                        {
                            if (enrichedEntity.RecordAlreadyProcessed)
                            {
                                _logger.LogInformation("Record {RecordId} was sent to patched existing data", record.RecordId);
                                return;
                            }
                            enrichedEntitiesBag.Add(enrichedEntity);
                            _logger.LogDebug(
                                "Successfully enriched record {RecordId} ({EnrichedCount}/{TotalCount})",
                                record.RecordId, enrichedEntitiesBag.Count, batch.Records.Count);
                        }
                        else
                        {
                            enrichFailedRecordIdsBag.Add(record.RecordId);
                            _logger.LogWarning("Failed to enrich record {RecordId}", record.RecordId);
                        }
                    }
                    catch (Exception ex)
                    {
                        enrichFailedRecordIdsBag.Add(record.RecordId);
                        _logger.LogError(ex, "Error enriching record {RecordId}", record.RecordId);
                    }
                });

            // Convert to List — order doesn't matter for the bulk push
            var enrichedEntities = enrichedEntitiesBag.ToList();
            var enrichFailedRecordIds = enrichFailedRecordIdsBag.ToList();

            // Push enriched entities in bulk to DataHub
            if (enrichedEntities.Any())
            {
                try
                {
                    var canonicalizerId = _productConfig.GetCanonicalizerId(batch.EntityType);

                    _logger.LogInformation(
                        "Pushing {Count} enriched {EntityType} entities to DataHub in bulk using canonicalizer {CanonicalizerId}",
                        enrichedEntities.Count, batch.EntityType, canonicalizerId);

                    var response = await scopedDataHubService.PushEntitiesBulkWithRetryAsync(enrichedEntities, batch, canonicalizerId);

                    // Process response and update records
                    await ProcessBulkPushResponseAsync(
                        response,
                        enrichedEntities,
                        batch,
                        enrichFailedRecordIds,
                        scope,
                        scopedRepository,
                        scopedDataHubService,
                        canonicalizerId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error pushing entities in bulk to DataHub");
                    enrichFailedRecordIds.AddRange(enrichedEntities.Select(e => e.RecordId));

                    // Build O(1) lookup and collect all records — single batch update instead of per-record saves
                    var bulkFailLookup = batch.Records.ToDictionary(r => r.RecordId);
                    var bulkFailedRecords = enrichedEntities.Select(e =>
                    {
                        var record = bulkFailLookup[e.RecordId];
                        record.Status = RecordStatus.Failed;
                        record.ErrorMessage = $"Exception during bulk push: {ex.Message}";
                        record.RetryCount++;
                        return record;
                    }).ToList();
                    await scopedRepository.UpdateRecordsAsync(bulkFailedRecords);
                }
            }

            // Update failed records that were not part of enrichment
            var failedRecordsToUpdate = enrichFailedRecordIds
                .Select(recordId => batch.Records.FirstOrDefault(r => r.RecordId == recordId))
                .Where(record => record != null)
                .Cast<MigrationRecord>()
                .ToList();

            // Collect all enrichment-failed records, then save in one batch call
            var enrichmentFailedToUpdate = failedRecordsToUpdate
                .Where(r => r.Status != RecordStatus.Failed)
                .ToList();
            foreach (var record in enrichmentFailedToUpdate)
            {
                record.Status = RecordStatus.Failed;
                if (string.IsNullOrEmpty(record.ErrorMessage))
                {
                    record.ErrorMessage = "Failed during enrichment";
                }
                record.RetryCount++;
            }
            if (enrichmentFailedToUpdate.Count > 0)
                await scopedRepository.UpdateRecordsAsync(enrichmentFailedToUpdate);

            // Calculate final counts
            var successCount = enrichedEntities.Count - enrichFailedRecordIds.Count(id => enrichedEntities.Any(e => e.RecordId == id));
            var failureCount = enrichFailedRecordIds.Distinct().Count();

            // Update batch status
            batch.Status = failureCount == 0 ? RecordStatus.Completed : RecordStatus.Failed;
            batch.ProcessedAt = DateTime.UtcNow;
            await scopedRepository.UpdateBatchAsync(batch);

            // Update migration job statistics
            try
            {
                await scopedRepository.UpdateMigrationStatistics(batch.MigrationId, successCount, failureCount);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update migration statistics for {MigrationId}", batch.MigrationId);
            }

            _logger.LogInformation(
                "Completed processing batch {BatchId}: {SuccessCount} succeeded, {FailureCount} failed",
                batch.BatchId, successCount, failureCount);

            // Retry ALL failed records (both enrichment and bulk push failures)
            if (failedRecordsToUpdate.Any())
            {
                // Filter records that haven't exceeded max retries
                var recordsToRetry = failedRecordsToUpdate.Where(r => r.RetryCount < _migrationOptions.RetryAttempts).ToList();
                var recordsExceedingRetries = failedRecordsToUpdate.Where(r => r.RetryCount >= _migrationOptions.RetryAttempts).ToList();

                if (recordsExceedingRetries.Any())
                {
                    _logger.LogWarning(
                        "{Count} records exceeded max retry attempts ({MaxRetries}) and will not be retried",
                        recordsExceedingRetries.Count,
                        _migrationOptions.RetryAttempts);
                }

                if (recordsToRetry.Any())
                {
                    _logger.LogInformation(
                        "Reassigning {Count} failed records to new batch for retry (attempt {RetryCount}/{MaxRetries})",
                        recordsToRetry.Count,
                        recordsToRetry.First().RetryCount,
                        _migrationOptions.RetryAttempts);

                    await scopedExtractionService.ReassignFailedRecordsToNewBatchAsync(recordsToRetry, scopedRepository, batch);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing batch {BatchId}", batch.BatchId);

            batch.Status = RecordStatus.Failed;
            await scopedRepository.UpdateBatchAsync(batch);
        }
    }

    /// <summary>
    /// Process the bulk push response and update records accordingly.
    /// Handles both successful and failed responses, checking individual record status via failedIndices.
    /// The <paramref name="depth"/> guard prevents unbounded recursion when a batch fails but all
    /// individual records pass validation (max 1 re-push attempt after the initial push).
    /// </summary>
    private async Task ProcessBulkPushResponseAsync(
        BulkDataHubResponse? response,
        List<EnrichedEntity> enrichedEntities,
        migration_batches batch,
        List<Guid> failedRecordIds,
        IServiceScope scope,
        IMigrationRepository scopedRepository,
        IDataHubService dataHubService,
        Guid canonicalizerId,
        int depth = 0)
    {
        if (depth >= 2)
        {
            _logger.LogWarning(
                "ProcessBulkPushResponseAsync reached max recursion depth for batch {BatchId}; marking remaining {Count} records as failed",
                batch.BatchId, enrichedEntities.Count);
            foreach (var entity in enrichedEntities)
            {
                var rec = batch.Records.First(r => r.RecordId == entity.RecordId);
                rec.Status = RecordStatus.Failed;
                rec.ErrorMessage = "Max re-push attempts reached after batch failure";
                rec.RetryCount++;
                await scopedRepository.UpdateRecordAsync(rec);
            }
            return;
        }
        if (response != null)
        {
            var listOfValidationPassedRecords = new List<EnrichedEntity>();
            // Get failed indices from mappingErrors (applies to both Success=true and Success=false)
            var failedIndices = response.MappingErrors?.Select(me => me.Index).ToHashSet() ?? new HashSet<int>();

            // Build O(1) lookup once to avoid O(n²) scan of batch.Records per entity
            var recordLookup = batch.Records.ToDictionary(r => r.RecordId);
            var recordsToUpdate = new List<MigrationRecord>();

            // Process each record - check failedIndices regardless of response.Success
            for (int entityIndex = 0; entityIndex < enrichedEntities.Count; entityIndex++)
            {
                var record = recordLookup[enrichedEntities[entityIndex].RecordId];

                if (failedIndices.Contains(entityIndex))
                {
                    // This record FAILED - get detailed error message
                    await HandleFailedRecordAsync(
                        response,
                        entityIndex,
                        record,
                        enrichedEntities[entityIndex],
                        failedRecordIds,
                        scopedRepository);
                }
                else if (!response.Success)
                {
                    // Batch failed but this record had no individual mapping error — requeue for retry
                    record.Status = RecordStatus.Failed;
                    record.ErrorMessage = "Batch failed; no individual error for this record — queued for reprocess";
                    record.RetryCount++;
                    listOfValidationPassedRecords.Add(enrichedEntities[entityIndex]);
                }
                else
                {
                    // This record SUCCEEDED - add to mapping table
                    await HandleSuccessfulRecordAsync(
                        response,
                        record,
                        enrichedEntities[entityIndex],
                        scope);
                }

                record.RawData = enrichedEntities[entityIndex].Data;
                recordsToUpdate.Add(record);
            }

            // Single batch update instead of per-record saves inside the loop above
            if (recordsToUpdate.Count > 0)
                await scopedRepository.UpdateRecordsAsync(recordsToUpdate);

            _logger.LogInformation(
                "Bulk push completed: {SuccessCount} succeeded, {FailureCount} failed (Response.Success={ResponseSuccess})",
                response.SuccessCount, response.FailureCount, response.Success);

            if (!response.Success && listOfValidationPassedRecords.Count > 0)
            {
                _logger.LogInformation(
                   "Reprocessing {Count} validation-passed records that were in failed batch",
                    listOfValidationPassedRecords.Count);

                var reprocessEntityResponse = await dataHubService.PushEntitiesBulkWithRetryAsync(
                    listOfValidationPassedRecords, // Only reprocess validation-passed records
                    batch,
                    canonicalizerId);

                // Re-process response and update ONLY the reprocessed records (depth + 1 caps recursion at 1 retry)
                await ProcessBulkPushResponseAsync(
                    reprocessEntityResponse,
                    listOfValidationPassedRecords,
                    batch,
                    new List<Guid>(),
                    scope,
                    scopedRepository,
                    dataHubService,
                    canonicalizerId,
                    depth + 1);
            }
        }
        else
        {
            // Null response — mark all as failed in one batch update
            var nullRespLookup = batch.Records.ToDictionary(r => r.RecordId);
            var nullFailedRecords = enrichedEntities.Select(e =>
            {
                var record = nullRespLookup[e.RecordId];
                record.Status = RecordStatus.Failed;
                record.ErrorMessage = "Bulk push operation returned null response";
                record.RetryCount++;
                return record;
            }).ToList();
            await scopedRepository.UpdateRecordsAsync(nullFailedRecords);
        }
    }

    /// <summary>
    /// Handle a failed record by extracting detailed error message and updating status
    /// </summary>
    private async Task HandleFailedRecordAsync(
        BulkDataHubResponse response,
        int index,
        MigrationRecord record,
        EnrichedEntity enrichedEntity,
        List<Guid> failedRecordIds,
        IMigrationRepository scopedRepository)
    {
        var error = response.MappingErrors?.FirstOrDefault(me => me.Index == index);
        record.Status = RecordStatus.Failed;
        record.ErrorMessage = BuildErrorMessage(error);
        record.RetryCount++;
        failedRecordIds.Add(record.RecordId);

        _logger.LogWarning(
            "Record {RecordId} (ExternalId: {ExternalId}) failed during bulk push: {ErrorMessage}",
            record.RecordId, record.ExternalId, record.ErrorMessage);
    }

    /// <summary>
    /// Handle a successful record by setting status and adding to mapping table
    /// </summary>
    private async Task HandleSuccessfulRecordAsync(
        BulkDataHubResponse response,
        MigrationRecord record,
        EnrichedEntity enrichedEntity,
        IServiceScope scope)
    {
        record.Status = RecordStatus.Completed;
        record.ErrorMessage = null;

        try
        {
            var entityMappingRepository = scope.ServiceProvider.GetRequiredService<IEntityMappingRepository>();

            Guid? dataHubId = null;
            if (!string.IsNullOrWhiteSpace(record.DataHubId) &&
                Guid.TryParse(record.DataHubId, out var parsedDataHubId))
            {
                dataHubId = parsedDataHubId;
            }

            Guid? transactionId = null;
            if (!string.IsNullOrWhiteSpace(response.TransactionId) &&
                Guid.TryParse(response.TransactionId, out var parsedTransactionId))
            {
                transactionId = parsedTransactionId;
            }

            // For Person entities, upsert via the person-specific path so FirstName/LastName/Email
            // are written. The generic path only writes EntityType/ExternalKey/DataHubID/TransactionId.
            if (record.EntityType == EntityTypeConstants.Person)
            {
                var migrationRepository = scope.ServiceProvider.GetRequiredService<IMigrationRepository>();

                PersonDataHubModel? personData = null;
                if (enrichedEntity.Data is PersonDataHubModel pdm)
                    personData = pdm;
                else
                    _logger.LogWarning(
                        "Person record {ExternalId} enrichedEntity.Data is not PersonDataHubModel (was {Type}); names will not be set.",
                        record.ExternalId, enrichedEntity.Data?.GetType().Name ?? "null");

                await migrationRepository.UpsertPersonMappingAsync(
                    new PersonDataHubIdMapping
                    {
                        DataHubId   = dataHubId,
                        MdpClientId = record.MdpClientId,
                        ExternalKey = record.ExternalId,
                        EntityName  = EntityTypeConstants.Person,
                        FirstName   = personData?.FirstName,
                        LastName    = personData?.LastName,
                        Email       = personData?.PrimaryEmail,
                        IsDuplicate = false,
                        CreatedOn   = DateTime.UtcNow
                    },
                    CancellationToken.None);
            }
            else
            {
                await entityMappingRepository.InsertOrUpdateMappingAsync(
                    record.EntityType,
                    record.ExternalId,
                    dataHubId,
                    record.MdpClientId,
                    transactionId);
            }

            _logger.LogInformation(
                "Added mapping for {EntityType} - ExternalId: {ExternalId}, TransactionId: {TransactionId}",
                record.EntityType, record.ExternalId, transactionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to update mapping for Entity {ExternalId}. DataHubId: {DataHubId}, TransactionId: {TransactionId}",
                record.ExternalId,
                record.DataHubId ?? "NULL",
                response.TransactionId ?? "NULL");
        }
    }

    private IEntityProcessor? GetProcessor(IServiceProvider scopedServiceProvider, string entityType)
    {
        var processors = scopedServiceProvider.GetServices<IEntityProcessor>();
        return processors.FirstOrDefault(p => p.EntityType == entityType);
    }

    /// <summary>
    /// Build a user-friendly error message from mapping errors
    /// Handles both validation errors and canonicalization errors
    /// </summary>
    private static string BuildErrorMessage(MappingError? error)
    {
        if (error?.Result == null)
            return "Failed during bulk processing";

        var result = error.Result;
        var errorMessages = new List<string>();

        // Handle validation errors (Sample 1)
        if (result.HasValidationErrors)
        {
            var validationMessages = result.ValidationErrors
           .Select(ve => $"{ve.PropertyName}: {ve.Error}");
            errorMessages.Add($"Validation failed - {string.Join("; ", validationMessages)}");
        }

        // Handle canonicalization errors (Sample 2 & 3)
        if (result.HasCanonicalizationError)
        {
            var canonError = result.CanonicalizationError!;
            var friendlyMessage = ParseCanonicalizationError(canonError);
            errorMessages.Add(friendlyMessage);
        }

        return errorMessages.Any()
                 ? string.Join(" | ", errorMessages)
              : "Failed during bulk processing";
    }

    /// <summary>
    /// Parse canonicalization error to extract meaningful information
    /// Extracts the InnerMessage for better understanding of the issue
    /// </summary>
    private static string ParseCanonicalizationError(string canonicalizationError)
    {
        // Extract the InnerMessage if present for a clearer error
        const string innerMessageMarker = "InnerMessage:";
        var innerMessageIndex = canonicalizationError.IndexOf(innerMessageMarker, StringComparison.OrdinalIgnoreCase);

        if (innerMessageIndex >= 0)
        {
            var innerMessage = canonicalizationError
     .Substring(innerMessageIndex + innerMessageMarker.Length)
          .Trim();

            // Try to extract the specific issue (e.g., type conversion failure)
            if (innerMessage.Contains("could not be converted to", StringComparison.OrdinalIgnoreCase))
            {
                // Extract the path/property that failed
                var pathIndex = innerMessage.IndexOf("Path:", StringComparison.OrdinalIgnoreCase);
                var propertyPath = pathIndex >= 0
           ? innerMessage.Substring(pathIndex + 5).Split('|')[0].Trim()
  : "unknown property";

                // Extract what type it couldn't convert to
                var toIndex = innerMessage.IndexOf(" to ", StringComparison.OrdinalIgnoreCase);
                var periodIndex = innerMessage.IndexOf(".", toIndex > 0 ? toIndex : 0);
                var targetType = toIndex >= 0 && periodIndex > toIndex
                             ? innerMessage.Substring(toIndex + 4, periodIndex - toIndex - 4).Split('.').Last()
                  : "expected type";

                return $"Data mapping failed: Invalid value for '{propertyPath}'. Expected type: {targetType}. Details: {innerMessage}";
            }

            return $"Data mapping failed: {innerMessage}";
        }

        // If no InnerMessage, provide a generic but informative message
        if (canonicalizationError.Contains("Failed to deserialize", StringComparison.OrdinalIgnoreCase))
        {
            return $"Data mapping failed: Unable to convert source data to canonical model format. Check data types and required fields. Original error: {canonicalizationError}";
        }

        return $"Canonicalization error: {canonicalizationError}";
    }
}