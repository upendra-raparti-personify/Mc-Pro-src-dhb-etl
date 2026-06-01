using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Processing;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.EntityEnrichment.Helpers;
using MCProHistoryMigration.Extraction.Mappers;
using MCProHistoryMigration.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace MCProHistoryMigration.EntityEnrichment.Processors;

/// <summary>
/// Processor for enriching and pushing Person entities to DataHub
/// Uses GraphQL for efficient lookups
/// </summary>
public class PersonProcessor(
    IDataHubService dataHubService,
    IMigrationRepository repository,
    ILogger<PersonProcessor> logger,
    IDataDogMetrics metrics,
    IOptions<DataHubOptions> dataHubOptions,
    PersonDeduplication? personDeduplication = null,
    CommonHelper? commonHelper = null) : IEntityProcessor
{
    private readonly Guid _productId = Guid.TryParse(dataHubOptions?.Value?.ProductId, out var pid) ? pid : Guid.Empty;

    public string EntityType => "Person";

    public async Task<EnrichedEntity?> EnrichAsync(MigrationRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation("Enriching Person record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            // Update status to processing
            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            // Deserialize raw data to PersonEntity
            var enrichmentData = commonHelper?.DeserializeEntity<PersonDataHubModel>(record.RawData) ?? throw new InvalidOperationException($"Failed to deserialize Person data for record {record.RecordId}");
            if (string.IsNullOrEmpty(enrichmentData.ExternalId)) enrichmentData.ExternalId = record.ExternalId;
            if (enrichmentData.MdpClientId == Guid.Empty) enrichmentData.MdpClientId = record.MdpClientId;
            // Re-resolve PrimaryEmail from ContactInformation in case it was not persisted in RawData.
            PersonApiMapper.MapToDomain(enrichmentData, record.ExternalId, record.MdpClientId);

            #region DataHub Syncing and Person Deduplication
            EnrichedEntity? result = null;
            if (commonHelper != null && personDeduplication != null)
            {
                var personId = await commonHelper.GetDataHubIdAsync(EntityTypeConstants.Person, enrichmentData.ExternalId.ToString(), record.MdpClientId.ToString(), cancellationToken).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(personId))
                {
                    result = await ProcessPersonDeduplicationAsync(enrichmentData, cancellationToken).ConfigureAwait(false);

                    if (result != null)
                        return result;
                }
            }
            #endregion

            // Person not found in DataHub - will be sent via bulk processing
            // Add to mapping table with null DataHubId for future deduplication
            await AddPersonMappingForBulkProcessingAsync(enrichmentData, record, cancellationToken);

            metrics.TrackRecordsEnriched(EntityType, 1);
            // Return enriched entity for bulk processing
            return new EnrichedEntity
            {
                RecordId = record.RecordId,
                ExternalId = record.ExternalId,
                ClientId = record.MdpClientId.ToString(),
                Data = enrichmentData
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error enriching Person record: {RecordId}", record.RecordId);
            record.Status = RecordStatus.Failed;
            record.ErrorMessage = ex.Message;
            await repository.UpdateRecordAsync(record, cancellationToken);
            return null;
        }
    }

    /// <summary>
    /// Add person mapping for records that will be sent via bulk processing
    /// Sets DataHubId as null initially - will be updated after bulk send completes
    /// </summary>
    private async Task AddPersonMappingForBulkProcessingAsync(
        PersonDataHubModel personData,
        MigrationRecord record,
        CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Upserting person mapping for bulk processing: ExternalKey={ExternalKey}, FirstName={FirstName}, LastName={LastName}, Email={Email}",
            record.ExternalId, personData.FirstName, personData.LastName, personData.PrimaryEmail);

        // Always upsert — the generic insert path (ConsumerOrchestrator) may have already created
        // the row without FirstName/LastName/Email. Upsert ensures those are populated even on update.
        await repository.UpsertPersonMappingAsync(
            new PersonDataHubIdMapping
            {
                DataHubId   = null,
                ProductId   = _productId,
                MdpClientId = record.MdpClientId,
                ExternalKey = record.ExternalId,
                EntityName  = EntityType,
                FirstName   = personData.FirstName,
                LastName    = personData.LastName,
                Email       = personData.PrimaryEmail,
                IsDuplicate = false,
                CreatedOn   = DateTime.UtcNow
            },
            cancellationToken);
    }


    public async Task ProcessAsync(MigrationRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation("Processing Person record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            // Update status to processing
            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            // Deserialize raw data to PersonEntity
            var personData = commonHelper?.DeserializeEntity<PersonDataHubModel>(record.RawData) ?? throw new InvalidOperationException($"Failed to deserialize Person data for record {record.RecordId}");
            if (string.IsNullOrEmpty(personData.ExternalId)) personData.ExternalId = record.ExternalId;
            if (personData.MdpClientId == Guid.Empty) personData.MdpClientId = record.MdpClientId;
            PersonApiMapper.MapToDomain(personData, record.ExternalId, record.MdpClientId);

            // Push enriched entity to DataHub
            var success = await dataHubService.PushEntityAsync(
                personData,
                record.ExternalId,
                EntityType,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (success)
            {
                record.Status = RecordStatus.Completed;
                logger.LogInformation(
                    "Successfully processed and pushed Person record: {RecordId}",
                    record.RecordId);

                // After successful push, add mapping with null DataHubId
                // The DataHub ID will be retrieved and updated by the background service
                await AddPersonMappingForBulkProcessingAsync(personData, record, cancellationToken);
            }
            else
            {
                record.Status = RecordStatus.Failed;
                logger.LogInformation("Failed to push Person entity to DataHub for record: {RecordId}",
                    record.RecordId);
            }

            await repository.UpdateRecordAsync(record, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error processing Person record: {RecordId}", record.RecordId);

            record.Status = RecordStatus.Failed;
            record.ErrorMessage = ex.Message;
            await repository.UpdateRecordAsync(record, cancellationToken);

            throw;
        }
    }

    #region Person deduplication helpers
    public async Task<EnrichedEntity?> ProcessPersonDeduplicationAsync(PersonDataHubModel entity, CancellationToken cancellationToken, bool isDuplicate = false)
    {
        if (commonHelper == null || personDeduplication == null)
        {
            logger.LogWarning("Deduplication dependencies not available for Person {PersonKey}", entity.ExternalId);
            return null;
        }

        try
        {
            var _mdpClientId = entity.MdpClientId != Guid.Empty
                ? entity.MdpClientId
                : await commonHelper.GetMdpClientGuidAsync(entity.ClientId.ToString());
            var duplicatePerson = await personDeduplication.FindPersonByNameAndEmailAsync(entity, _mdpClientId.ToString(), cancellationToken).ConfigureAwait(false);

            if (duplicatePerson == null || !Guid.TryParse(duplicatePerson.Id, out var duplicatePersonId))
            {
                return null;
            }

            await commonHelper.InsertOrUpdatePersonMappingAsync(entity.ExternalId.ToString(), duplicatePersonId, entity, isDuplicate).ConfigureAwait(false);

            if (duplicatePerson.Provenance?.ExternalKey != entity.ExternalId.ToString())
            {
                logger.LogInformation("Merging duplicate Person {SourceKey} into {TargetKey}", entity.ExternalId, duplicatePersonId);

                var fullEntity = await dataHubService.GetEntityByDataHubIdAsync(EntityTypeConstants.Person, duplicatePersonId, cancellationToken).ConfigureAwait(false);

                var result = await CalculateAndPatchDeltaAsync(duplicatePersonId.ToString(), entity, fullEntity?.SourceData, _mdpClientId.ToString(), cancellationToken).ConfigureAwait(false);

                if (result is { Success: true })
                {
                    logger.LogInformation("Successfully merged Person {SourceKey} into {TargetKey}", entity.ExternalId, duplicatePersonId);
                }
                else
                {
                    logger.LogWarning("Failed to merge Person {SourceKey} into {TargetKey}", entity.ExternalId, duplicatePersonId);
                }
                return new EnrichedEntity
                {
                    RecordAlreadyProcessed = true,
                };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Error during deduplication for Person {PersonKey} - {ExceptionType}", entity.ExternalId, ex.GetType().Name);
        }

        return null;
    }

    /// <summary>
    /// Calculate delta between source and DataHub model, then patch to additionalDetails.
    /// </summary>
    public async Task<BulkPatchResponse?> CalculateAndPatchDeltaAsync(string dataHubId, PersonDataHubModel personData, object? dataHubSourceData, string mdpClientId, CancellationToken cancellationToken)
    {
        if (dataHubSourceData == null)
        {
            logger.LogWarning("DataHub model is null for Person {PersonKey}", personData.ExternalId);
            return null;
        }

        // Create unique prefix for dictionary keys
        var dictionaryKeyPrefix = $"McPro_ExternalId_{personData.ExternalId}";

        // Calculate delta between source data and DataHub model
        var delta = PersonDeltaHelper.CreateDelta(dictionaryKeyPrefix, personData, dataHubSourceData);

        if (delta == null || delta.Count == 0)
        {
            logger.LogDebug("No delta found for Person {PersonKey} - data matches DataHub", personData.ExternalId);
            return null;
        }

        logger.LogInformation("Delta found for Person {PersonKey} - {DeltaCount} fields differ", personData.ExternalId, delta.Count);

        // Prepare bulk patch request to update additionalDetails
        var patchRequest = new BulkPatchRequest
        {
            EntityType = EntityTypeConstants.Person,
            Sources =
            [
                new BulkPatchSource
                {
                    EntityId = dataHubId,
                    Data = new BulkPatchData
                    {
                        AdditionalDetails = new Dictionary<string, object>
                        {
                            [dictionaryKeyPrefix] = delta
                        }
                    }
                }
            ]
        };

        // Execute bulk patch
        var patchResponse = await dataHubService.BulkPatchEntitiesAsync(patchRequest, cancellationToken).ConfigureAwait(false);

        if (patchResponse is { Success: true })
        {
            logger.LogInformation("Successfully patched additionalDetails for Person {PersonKey}", personData.ExternalId);
        }
        else
        {
            logger.LogWarning("Failed to patch additionalDetails for Person {PersonKey} - BulkPatch failed", personData.ExternalId);
        }

        return patchResponse;
    }
    #endregion
}
