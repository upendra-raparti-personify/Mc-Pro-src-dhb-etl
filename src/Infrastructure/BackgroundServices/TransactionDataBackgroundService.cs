using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;

namespace MCProHistoryMigration.Infrastructure.BackgroundServices
{
    public class TransactionDataBackgroundService : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IDataDogMetrics _metrics;
        private readonly ILogger<TransactionDataBackgroundService> _logger;

        public TransactionDataBackgroundService(
        IServiceProvider serviceProvider,
        IDataDogMetrics metrics,
        ILogger<TransactionDataBackgroundService> logger)
        {
            _serviceProvider = serviceProvider;
            _metrics = metrics;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Wait for application to fully start
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ProcessTransactionDataByIdAsync(stoppingToken);

                    _logger.LogInformation("Transaction data processing completed.");

                    await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("Transaction data background service is stopping");
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in transaction data background service");

                    // Wait before retrying on error
                    await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
                }
            }
        }

        private async Task ProcessTransactionDataByIdAsync(CancellationToken stoppingToken)
        {
            using var scope = _serviceProvider.CreateScope();
            var dataHubService = scope.ServiceProvider.GetRequiredService<IDataHubService>();
            var commonHelper = scope.ServiceProvider.GetRequiredService<CommonHelper>();

            _logger.LogInformation("Starting transaction data processing");

            // Get list of distinct transaction ids
            var listTransactionIds = await commonHelper.GetDistinctTransactionIdsAsync() ?? new List<Guid>();

            if (!listTransactionIds.Any())
            {
                _logger.LogDebug("No pending transaction IDs found to process");
                return;
            }

            _logger.LogInformation("Found {Count} transaction IDs to process", listTransactionIds.Count);

            foreach (var transactionId in listTransactionIds)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    _logger.LogInformation("Cancellation requested, stopping transaction processing");
                    break;
                }

                try
                {
                    await ProcessSingleTransactionAsync(dataHubService, transactionId, stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error processing transaction {TransactionId}", transactionId);
                    // Continue with next transaction
                }
            }
        }

        private async Task ProcessSingleTransactionAsync(
            IDataHubService dataHubService,
            Guid transactionId,
            CancellationToken stoppingToken)
        {
            var transaction = await dataHubService.GetTransactionByIdAsync(transactionId);

            if (transaction == null)
            {
                _logger.LogWarning("Transaction {TransactionId} not found in DataHub", transactionId);
                return;
            }

            if (transaction.Entities == null || !transaction.Entities.Any())
            {
                _logger.LogDebug("Transaction {TransactionId} has no entities to process", transactionId);
                return;
            }

            _logger.LogInformation(
 "Processing transaction {TransactionId} with {EntityCount} entities",
transactionId, transaction.Entities.Count());

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = 5,
                CancellationToken = stoppingToken
            };

            var successCount = 0;
            var failureCount = 0;

            await Parallel.ForEachAsync(transaction.Entities, options, async (entity, token) =>
            {
                try
                {
                    // Create a new scope for each parallel operation to avoid DbContext issues
                    using var innerScope = _serviceProvider.CreateScope();
                    var entityMappingRepository = innerScope.ServiceProvider.GetRequiredService<IEntityMappingRepository>();

                    // Validate entity data before processing
                    if (string.IsNullOrWhiteSpace(entity.EntityType))
                    {
                        _logger.LogWarning("Entity has null/empty EntityType, skipping. EntityId: {EntityId}", entity.EntityId);
                        Interlocked.Increment(ref failureCount);
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(entity.ExternalKey))
                    {
                        _logger.LogWarning("Entity has null/empty ExternalKey, skipping. EntityId: {EntityId}", entity.EntityId);
                        Interlocked.Increment(ref failureCount);
                        return;
                    }

                    if (entity.ClientId == Guid.Empty)
                    {
                        _logger.LogWarning("Entity has empty ClientId, skipping. EntityId: {EntityId}, ExternalKey: {ExternalKey}", entity.EntityId, entity.ExternalKey);
                        Interlocked.Increment(ref failureCount);
                        return;
                    }

                    await entityMappingRepository.InsertOrUpdateMappingAsync(
                             entity.EntityType,
                             entity.ExternalKey,
                             entity.EntityId,
                             entity.ClientId,
                             transaction.TransactionId);

                    Interlocked.Increment(ref successCount);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failureCount);
                    _logger.LogWarning(ex,
 "Failed to update mapping for Entity {EntityId} (ExternalKey: {ExternalKey}, EntityType: {EntityType})",
   entity.EntityId, entity.ExternalKey, entity.EntityType);
                }
            });

            _logger.LogInformation(
     "Completed processing transaction {TransactionId}: {SuccessCount} succeeded, {FailureCount} failed",
           transaction.TransactionId, successCount, failureCount);

            if (successCount > 0) _metrics.TrackRecordsEnriched("EntityMapping", successCount);
            if (failureCount > 0) _metrics.TrackRecordsFailed("EntityMapping", failureCount, "MappingUpdateFailed");
        }
    }
}
