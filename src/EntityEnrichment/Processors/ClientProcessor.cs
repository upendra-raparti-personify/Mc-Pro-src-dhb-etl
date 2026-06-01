using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Processing;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.EntityEnrichment.Processors;

/// <summary>
/// Processor for enriching and pushing Client entities to DataHub
/// </summary>
public class ClientProcessor(
    IDataHubService dataHubService,
    IMigrationRepository repository,
    ILogger<ClientProcessor> logger,
    IDataDogMetrics metrics,
    CommonHelper commonHelper) : IEntityProcessor
{
    public string EntityType => "Client";

    public async Task<EnrichedEntity?> EnrichAsync(MigrationRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation("Enriching Client record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            // Update status to processing
            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            // Deserialize raw data to ClientEntity
            var clientData = commonHelper.DeserializeEntity<ClientDataHubModel>(record.RawData)
                ?? throw new InvalidOperationException($"Failed to deserialize Client data for record {record.RecordId}");
            if (string.IsNullOrEmpty(clientData.ExternalId)) clientData.ExternalId = record.ExternalId;
            if (clientData.MdpClientId == Guid.Empty) clientData.MdpClientId = record.MdpClientId;

            // Enrich: Get related entity IDs from DataHub if needed
            var existingEntityId = await commonHelper.GetDataHubIdAsync(
                EntityType,
                record.ExternalId,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(existingEntityId))
            {
                logger.LogInformation(
                    "Found existing Client in DataHub: {ExternalId} -> {DataHubId}",
                    record.ExternalId, existingEntityId);
                record.DataHubId = existingEntityId;
                await repository.UpdateRecordAsync(record, cancellationToken);
            }

            metrics.TrackRecordsEnriched(EntityType, 1);
            // Return enriched entity for bulk processing
            return new EnrichedEntity
            {
                RecordId = record.RecordId,
                ExternalId = record.ExternalId,
                ClientId = record.MdpClientId.ToString(),
                Data = clientData
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error enriching Client record: {RecordId}", record.RecordId);
            record.Status = RecordStatus.Failed;
            record.ErrorMessage = ex.Message;
            await repository.UpdateRecordAsync(record, cancellationToken);
            return null;
        }
    }

    public async Task ProcessAsync(MigrationRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation("Processing Client record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            // Update status to processing
            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            // Deserialize raw data to ClientEntity
            var clientData = commonHelper.DeserializeEntity<ClientDataHubModel>(record.RawData)
                ?? throw new InvalidOperationException($"Failed to deserialize Client data for record {record.RecordId}");
            if (string.IsNullOrEmpty(clientData.ExternalId)) clientData.ExternalId = record.ExternalId;
            if (clientData.MdpClientId == Guid.Empty) clientData.MdpClientId = record.MdpClientId;

            // Enrich: Get related entity IDs from DataHub if needed
            var existingEntityId = await commonHelper.GetDataHubIdAsync(
                EntityType,
                record.ExternalId,
                record.MdpClientId.ToString(), // Using MigrationId as clientId context
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(existingEntityId))
            {
                logger.LogInformation(
                    "Found existing Client in DataHub: {ExternalId} -> {DataHubId}",
                    record.ExternalId, existingEntityId);

                record.DataHubId = existingEntityId;
            }

            // Push enriched entity to DataHub
            var success = await dataHubService.PushEntityAsync(
                clientData,
                record.ExternalId,
                EntityType,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (success)
            {
                record.Status = RecordStatus.Completed;
                logger.LogInformation(
                    "Successfully processed and pushed Client record: {RecordId}",
                    record.RecordId);
            }
            else
            {
                throw new Exception("Failed to push entity to DataHub");
            }

            await repository.UpdateRecordAsync(record, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error processing Client record: {RecordId}", record.RecordId);

            record.Status = RecordStatus.Failed;
            record.ErrorMessage = ex.Message;
            await repository.UpdateRecordAsync(record, cancellationToken);

            throw;
        }
    }

}
