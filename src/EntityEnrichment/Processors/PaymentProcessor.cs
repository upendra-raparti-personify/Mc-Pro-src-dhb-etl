using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Processing;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.EntityEnrichment.Processors;

/// <summary>
/// Processor for enriching and pushing Payment entities to DataHub.
/// </summary>
public class PaymentProcessor(
    IDataHubService dataHubService,
    IMigrationRepository repository,
    ILogger<PaymentProcessor> logger,
    IDataDogMetrics metrics,
    CommonHelper commonHelper) : IEntityProcessor
{
    public string EntityType => "Payment";

    public async Task<EnrichedEntity?> EnrichAsync(
        MigrationRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation(
                "Enriching Payment record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            var paymentData = commonHelper.DeserializeEntity<PaymentDataHubModelV2>(record.RawData)
                ?? throw new InvalidOperationException(
                    $"Failed to deserialize Payment data for record {record.RecordId}");

            if (string.IsNullOrEmpty(paymentData.ExternalId)) paymentData.ExternalId = record.ExternalId;
            if (paymentData.MdpClientId == Guid.Empty) paymentData.MdpClientId = record.MdpClientId;

            var existingEntityId = await commonHelper.GetDataHubIdAsync(
                EntityType,
                record.ExternalId,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(existingEntityId))
            {
                logger.LogInformation(
                    "Found existing Payment in DataHub: {ExternalId} -> {DataHubId}",
                    record.ExternalId, existingEntityId);
                record.DataHubId = existingEntityId;
                await repository.UpdateRecordAsync(record, cancellationToken);
            }

            metrics.TrackRecordsEnriched(EntityType, 1);

            return new EnrichedEntity
            {
                RecordId   = record.RecordId,
                ExternalId = record.ExternalId,
                ClientId   = record.MdpClientId.ToString(),
                Data       = paymentData
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error enriching Payment record: {RecordId}", record.RecordId);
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
                "Processing Payment record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            var paymentData = commonHelper.DeserializeEntity<PaymentDataHubModelV2>(record.RawData)
                ?? throw new InvalidOperationException(
                    $"Failed to deserialize Payment data for record {record.RecordId}");

            if (string.IsNullOrEmpty(paymentData.ExternalId)) paymentData.ExternalId = record.ExternalId;
            if (paymentData.MdpClientId == Guid.Empty) paymentData.MdpClientId = record.MdpClientId;

            var existingEntityId = await commonHelper.GetDataHubIdAsync(
                EntityType,
                record.ExternalId,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(existingEntityId))
            {
                logger.LogInformation(
                    "Found existing Payment in DataHub: {ExternalId} -> {DataHubId}",
                    record.ExternalId, existingEntityId);
                record.DataHubId = existingEntityId;
            }

            var success = await dataHubService.PushEntityAsync(
                paymentData,
                record.ExternalId,
                EntityType,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (success)
            {
                record.Status = RecordStatus.Completed;
                logger.LogInformation(
                    "Successfully processed and pushed Payment record: {RecordId}",
                    record.RecordId);
            }
            else
            {
                throw new Exception("Failed to push Payment entity to DataHub");
            }

            await repository.UpdateRecordAsync(record, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error processing Payment record: {RecordId}", record.RecordId);
            record.Status = RecordStatus.Failed;
            record.ErrorMessage = ex.Message;
            await repository.UpdateRecordAsync(record, cancellationToken);
            throw;
        }
    }
}
