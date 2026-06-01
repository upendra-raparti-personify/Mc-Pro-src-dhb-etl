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
/// Processor for enriching and pushing Invoice entities to DataHub.
/// </summary>
public class InvoiceProcessor(
    IDataHubService dataHubService,
    IMigrationRepository repository,
    ILogger<InvoiceProcessor> logger,
    IDataDogMetrics metrics,
    CommonHelper commonHelper) : IEntityProcessor
{
    public string EntityType => "Invoice";

    public async Task<EnrichedEntity?> EnrichAsync(
        MigrationRecord record, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation(
                "Enriching Invoice record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            var invoiceData = commonHelper.DeserializeEntity<InvoiceDataHubModel>(record.RawData)
                ?? throw new InvalidOperationException(
                    $"Failed to deserialize Invoice data for record {record.RecordId}");

            if (string.IsNullOrEmpty(invoiceData.ExternalId)) invoiceData.ExternalId = record.ExternalId;
            if (invoiceData.MdpClientId == Guid.Empty) invoiceData.MdpClientId = record.MdpClientId;

            var existingEntityId = await commonHelper.GetDataHubIdAsync(
                EntityType,
                record.ExternalId,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(existingEntityId))
            {
                logger.LogInformation(
                    "Found existing Invoice in DataHub: {ExternalId} -> {DataHubId}",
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
                Data = invoiceData
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error enriching Invoice record: {RecordId}", record.RecordId);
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
                "Processing Invoice record: {RecordId} (ExternalId: {ExternalId})",
                record.RecordId, record.ExternalId);

            record.Status = RecordStatus.Processing;
            await repository.UpdateRecordAsync(record, cancellationToken);

            var invoiceData = commonHelper.DeserializeEntity<InvoiceDataHubModel>(record.RawData)
                ?? throw new InvalidOperationException(
                    $"Failed to deserialize Invoice data for record {record.RecordId}");

            if (string.IsNullOrEmpty(invoiceData.ExternalId)) invoiceData.ExternalId = record.ExternalId;
            if (invoiceData.MdpClientId == Guid.Empty) invoiceData.MdpClientId = record.MdpClientId;

            var existingEntityId = await commonHelper.GetDataHubIdAsync(
                EntityType,
                record.ExternalId,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(existingEntityId))
            {
                logger.LogInformation(
                    "Found existing Invoice in DataHub: {ExternalId} -> {DataHubId}",
                    record.ExternalId, existingEntityId);
                record.DataHubId = existingEntityId;
            }

            var success = await dataHubService.PushEntityAsync(
                invoiceData,
                record.ExternalId,
                EntityType,
                record.MdpClientId.ToString(),
                cancellationToken);

            if (success)
            {
                record.Status = RecordStatus.Completed;
                logger.LogInformation(
                    "Successfully processed and pushed Invoice record: {RecordId}",
                    record.RecordId);
            }
            else
            {
                throw new Exception("Failed to push Invoice entity to DataHub");
            }

            await repository.UpdateRecordAsync(record, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error processing Invoice record: {RecordId}", record.RecordId);
            record.Status = RecordStatus.Failed;
            record.ErrorMessage = ex.Message;
            await repository.UpdateRecordAsync(record, cancellationToken);
            throw;
        }
    }
}
