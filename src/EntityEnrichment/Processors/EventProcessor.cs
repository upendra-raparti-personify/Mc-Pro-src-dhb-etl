using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Processing;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.EntityEnrichment.Processors;

/// <summary>
/// Processor for enriching and pushing Event entities to DataHub.
/// </summary>
public class EventProcessor(
    IDataHubService dataHubService,
    IMigrationRepository repository,
    ILogger<EventProcessor> logger,
    IDataDogMetrics metrics,
    CommonHelper commonHelper) : IEntityProcessor
{
    public string EntityType => "Event";

    public async Task<EnrichedEntity?> EnrichAsync(
        MigrationRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation(
                "Enriching Event record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            var eventData = commonHelper.DeserializeEntity<EventDataHubModel>(record.RawData)
                ?? throw new InvalidOperationException(
                    $"Failed to deserialize Event data for record {record.RecordId}");
            if (string.IsNullOrEmpty(eventData.ExternalId)) eventData.ExternalId = record.ExternalId;
            if (eventData.MdpClientId == Guid.Empty) eventData.MdpClientId = record.MdpClientId;

            var existingEntityId = await commonHelper.GetDataHubIdAsync(
                EntityType,
                record.ExternalId,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(existingEntityId))
            {
                logger.LogInformation(
                    "Found existing Event in DataHub: {ExternalId} -> {DataHubId}",
                    record.ExternalId, existingEntityId);
                record.DataHubId = existingEntityId;
                await repository.UpdateRecordAsync(record, cancellationToken);
            }

            metrics.TrackRecordsEnriched(EntityType, 1);

            return new EnrichedEntity
            {
                RecordId = record.RecordId,
                ExternalId = record.ExternalId,
                ClientId = record.MdpClientId.ToString(),
                Data = eventData
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error enriching Event record: {RecordId}", record.RecordId);
            record.Status = RecordStatus.Failed;
            record.ErrorMessage = ex.Message;
            await repository.UpdateRecordAsync(record, cancellationToken);
            return null;
        }
    }

    public async Task ProcessAsync(
        MigrationRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation(
                "Processing Event record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            var eventData = commonHelper.DeserializeEntity<EventDataHubModel>(record.RawData)
                ?? throw new InvalidOperationException(
                    $"Failed to deserialize Event data for record {record.RecordId}");
            if (string.IsNullOrEmpty(eventData.ExternalId)) eventData.ExternalId = record.ExternalId;
            if (eventData.MdpClientId == Guid.Empty) eventData.MdpClientId = record.MdpClientId;

            var existingEntityId = await commonHelper.GetDataHubIdAsync(
                EntityType,
                record.ExternalId,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(existingEntityId))
            {
                logger.LogInformation(
                    "Found existing Event in DataHub: {ExternalId} -> {DataHubId}",
                    record.ExternalId, existingEntityId);
                record.DataHubId = existingEntityId;
            }

            var success = await dataHubService.PushEntityAsync(
                eventData,
                record.ExternalId,
                EntityType,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (success)
            {
                record.Status = RecordStatus.Completed;
                logger.LogInformation(
                    "Successfully processed and pushed Event record: {RecordId}",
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
            logger.LogError(ex, "Error processing Event record: {RecordId}", record.RecordId);
            record.Status = RecordStatus.Failed;
            record.ErrorMessage = ex.Message;
            await repository.UpdateRecordAsync(record, cancellationToken);
            throw;
        }
    }
}
