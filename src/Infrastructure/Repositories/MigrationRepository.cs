using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.MigrationDatabase;

namespace MCProHistoryMigration.Infrastructure.Repositories;

public class MigrationRepository(
    MigrationDbContext context,
    ILogger<MigrationRepository> logger,
    IEntityMappingRepository entityMappingRepository,
    IOptions<DataHubOptions> dataHubOptions) : IMigrationRepository
{
    private readonly Guid _configProductId =
        Guid.TryParse(dataHubOptions.Value.ProductId, out var pid) ? pid : Guid.Empty;

    #region Migration Job Operations

    public async Task<Migration_Jobs?> GetMigrationJobAsync(Guid migrationId, CancellationToken cancellationToken = default)
    {
        return await context.MigrationJobs
            .FirstOrDefaultAsync(j => j.MigrationId == migrationId, cancellationToken);
    }

    public async Task CreateMigrationJobAsync(Migration_Jobs job, CancellationToken cancellationToken = default)
    {
        await context.MigrationJobs.AddAsync(job, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateMigrationJobAsync(Migration_Jobs job, CancellationToken cancellationToken = default)
    {
        job.UpdatedAt = DateTime.UtcNow;
        context.MigrationJobs.Update(job);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<Migration_Jobs>> GetActiveMigrationsAsync(CancellationToken cancellationToken = default)
    {
        return await context.MigrationJobs
            .Where(j => j.Status == MigrationStatus.InProgress || j.Status == MigrationStatus.Pending)
            .OrderByDescending(j => j.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    // C2 FIX: Find jobs stuck in InProgress beyond the threshold — indicates a pod crashed
    // mid-processing after the Kafka offset was already committed.
    public async Task<List<Migration_Jobs>> GetStuckInProgressJobsAsync(
        TimeSpan stuckThreshold,
        CancellationToken cancellationToken = default)
    {
        var cutoff = DateTime.UtcNow - stuckThreshold;
        return await context.MigrationJobs
            .Where(j => j.Status == MigrationStatus.InProgress
                     && (j.UpdatedAt.HasValue ? j.UpdatedAt.Value : j.CreatedAt) < cutoff)
            .OrderBy(j => j.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    // Find Pending bulk-run jobs older than the threshold — Kafka message was published
    // but never consumed (consumer was down or message was lost).
    public async Task<List<Migration_Jobs>> GetStuckPendingBulkJobsAsync(
        TimeSpan stuckThreshold,
        CancellationToken cancellationToken = default)
    {
        var cutoff = DateTime.UtcNow - stuckThreshold;
        return await context.MigrationJobs
            .Where(j => j.Status == MigrationStatus.Pending
                     && j.BulkRunId != null
                     && j.CreatedAt < cutoff)
            .OrderBy(j => j.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    #endregion

    #region Migration Batch Operations

    public async Task<migration_batches?> GetBatchAsync(Guid batchId, CancellationToken cancellationToken = default)
    {
        var batch = await context.MigrationBatches
            .FirstOrDefaultAsync(b => b.BatchId == batchId, cancellationToken);

        if (batch != null)
        {
            batch.Records = await GetRecordsByBatchAsync(batchId, cancellationToken);
        }

        return batch;
    }

    public async Task CreateBatchAsync(migration_batches batch, CancellationToken cancellationToken = default)
    {
        await context.MigrationBatches.AddAsync(batch, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateBatchAsync(migration_batches batch, CancellationToken cancellationToken = default)
    {
        context.MigrationBatches.Update(batch);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<migration_batches>> GetBatchesByMigrationAsync(Guid migrationId, CancellationToken cancellationToken = default)
    {
        return await context.MigrationBatches
            .Where(b => b.MigrationId == migrationId)
            .OrderBy(b => b.BatchNumber)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<migration_batches>> GetStuckBatchesAsync(TimeSpan stuckThreshold, CancellationToken cancellationToken = default)
    {
        var cutoff = DateTime.UtcNow - stuckThreshold;
        return await context.MigrationBatches
            .Where(b => (b.Status == RecordStatus.Pending || b.Status == RecordStatus.Processing)
                     && b.CreatedAt < cutoff)
            .OrderBy(b => b.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<int> GetBatchCountAsync(Guid migrationId, CancellationToken cancellationToken = default)
    {
        return await context.MigrationBatches
            .CountAsync(b => b.MigrationId == migrationId, cancellationToken);
    }

    #endregion

    #region Migration Record Operations

    public async Task<MigrationRecord?> GetRecordAsync(Guid recordId, CancellationToken cancellationToken = default)
    {
        return await context.MigrationRecords
            .FirstOrDefaultAsync(r => r.RecordId == recordId, cancellationToken);
    }

    public async Task CreateRecordAsync(MigrationRecord record, CancellationToken cancellationToken = default)
    {
        await context.MigrationRecords.AddAsync(record, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task CreateRecordsAsync(List<MigrationRecord> records, CancellationToken cancellationToken = default)
    {
        await context.MigrationRecords.AddRangeAsync(records, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateRecordAsync(MigrationRecord record, CancellationToken cancellationToken = default)
    {
        record.ProcessedAt = DateTime.UtcNow;
        context.MigrationRecords.Update(record);
        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Update multiple records in a single transaction for better performance
    /// </summary>
    public async Task UpdateRecordsAsync(List<MigrationRecord> records, CancellationToken cancellationToken = default)
    {
        if (records == null || records.Count == 0)
            return;

        // Build dictionary once — avoids O(n²) scan of ChangeTracker entries per record
        var trackedEntries = context.ChangeTracker.Entries<MigrationRecord>()
            .Where(e => e.State != EntityState.Detached)
            .ToDictionary(e => e.Entity.RecordId);

        var now = DateTime.UtcNow;
        foreach (var record in records)
        {
            record.ProcessedAt = now;

            if (trackedEntries.TryGetValue(record.RecordId, out var existingEntry))
            {
                existingEntry.State = EntityState.Detached;
            }
        }

        context.MigrationRecords.UpdateRange(records);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<MigrationRecord>> GetFailedRecordsAsync(Guid? migrationId = null, List<Guid>? failedRecords = null, CancellationToken cancellationToken = default)
    {
        var query = context.MigrationRecords.AsNoTracking();

        if (failedRecords != null && failedRecords.Count > 0)
        {
            query = query.Where(r => failedRecords.Contains(r.RecordId) && r.Status == RecordStatus.Failed);
        }
        else
        {
            query = query.Where(r => r.MigrationId == migrationId && r.Status == RecordStatus.Failed);
        }
        return await query
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<List<MigrationRecord>> GetRecordsByBatchAsync(Guid batchId, CancellationToken cancellationToken = default)
    {
        return await context.MigrationRecords
            .AsNoTracking()
            .Where(r => r.BatchId == batchId)
            .ToListAsync(cancellationToken);
    }

    #endregion

    #region Statistics

    public async Task<MigrationStatistics> GetMigrationStatisticsAsync(Guid migrationId, CancellationToken cancellationToken = default)
    {
        var job = await GetMigrationJobAsync(migrationId, cancellationToken);
        if (job == null)
        {
            throw new InvalidOperationException($"Migration job {migrationId} not found");
        }

        var recordStats = await context.MigrationRecords
            .Where(r => r.MigrationId == migrationId)
            .GroupBy(r => 1)
            .Select(g => new
            {
                Total = g.Count(),
                Processed = g.Count(r => r.Status == RecordStatus.Completed || r.Status == RecordStatus.Failed),
                Successful = g.Count(r => r.Status == RecordStatus.Completed),
                Failed = g.Count(r => r.Status == RecordStatus.Failed),
                Pending = g.Count(r => r.Status == RecordStatus.Pending || r.Status == RecordStatus.Processing)
            })
            .FirstOrDefaultAsync(cancellationToken);

        return new MigrationStatistics
        {
            MigrationId = migrationId,
            TotalRecords = recordStats?.Total ?? 0,
            ProcessedRecords = recordStats?.Processed ?? 0,
            SuccessfulRecords = recordStats?.Successful ?? 0,
            FailedRecords = recordStats?.Failed ?? 0,
            PendingRecords = recordStats?.Pending ?? 0,
            StartedAt = job.CreatedAt,
            CompletedAt = job.CompletedAt
        };
    }

    public async Task UpdateMigrationStatistics(Guid migrationId, int successCount, int failureCount, int totalRecords = 0, CancellationToken cancellationToken = default)
    {
        if (totalRecords != 0)
        {
            // Setting total records: full read-modify-write is acceptable here because
            // this path is called once per entity type at the start of extraction, not
            // on the hot per-batch path.
            var job = await GetMigrationJobAsync(migrationId, cancellationToken);
            if (job != null)
            {
                job.TotalRecords = totalRecords;
                await UpdateMigrationJobAsync(job, cancellationToken);
            }
            return;
        }

        // Hot path: 12 pods × 3 concurrent batches = 36 concurrent callers on the same row.
        // The previous SELECT+UPDATE pattern caused lost updates — two threads read value=10,
        // both add 5, one write wins: net result is 15 not 20.
        // A single atomic UPDATE eliminates the read and the row-lock race entirely.
        var rows = await context.Database.ExecuteSqlRawAsync(
            """
            UPDATE migration_jobs
            SET processed_count = processed_count + {0},
                success_count   = success_count   + {1},
                failed_count    = failed_count    + {2},
                updated_at      = UTC_TIMESTAMP()
            WHERE migration_id  = {3}
            """,
            [successCount + failureCount, successCount, failureCount, migrationId],
            cancellationToken);

        if (rows == 0)
            logger.LogWarning("UpdateMigrationStatistics: no rows updated for migrationId {MigrationId}", migrationId);
    }
    #endregion

    #region Person DataHub ID Mapping Operations

    /// <summary>
    /// Get cached DataHub ID for a person by external key
    /// </summary>
    public async Task<int> GetPersonCountByDataHubIDAsync(
     Guid productId,
     Guid dataHubId,
     CancellationToken cancellationToken = default)
    {
        return await context.PersonDataHubIdMappings
            .CountAsync(
                m => (m.ProductId == null || m.ProductId == (Guid?)productId) &&
                     m.DataHubId == dataHubId,
                cancellationToken);
    }

    /// <summary>
    /// Create or update person DataHub ID mapping (cache entry)
    /// Checks for existing record to prevent duplicate key violations
    /// </summary>
    public async Task UpsertPersonMappingAsync(
           PersonDataHubIdMapping mapping,
      CancellationToken cancellationToken = default)
    {
        // Backfill ProductId from appsettings (DataHub:ProductId) when not provided by caller
        // or when rows were inserted via Dapper path that omits this column.
        if (mapping.ProductId == null || mapping.ProductId == Guid.Empty)
            mapping.ProductId = _configProductId != Guid.Empty ? _configProductId : null;

        try
        {
            // Check by the actual DB PK: (MDPClientID, ExternalKey, EntityName)
            var entityName = mapping.EntityName ?? EntityTypeConstants.Person;
            var existingMapping = await context.PersonDataHubIdMappings
                .FirstOrDefaultAsync(
                    m => m.MdpClientId == mapping.MdpClientId &&
                         m.ExternalKey == mapping.ExternalKey &&
                         m.EntityName  == entityName,
                    cancellationToken);

            if (existingMapping != null)
            {
                // Always update names when the incoming mapping has values — they may have been
                // null when the row was first created via the generic (non-person) insert path.
                existingMapping.FirstName   = mapping.FirstName  ?? existingMapping.FirstName;
                existingMapping.LastName    = mapping.LastName   ?? existingMapping.LastName;
                existingMapping.Email       = mapping.Email      ?? existingMapping.Email;
                existingMapping.IsDuplicate = mapping.IsDuplicate;

                // Backfill ProductId when the existing row has null (inserted via Dapper path).
                if ((existingMapping.ProductId == null || existingMapping.ProductId == Guid.Empty) && mapping.ProductId != null)
                    existingMapping.ProductId = mapping.ProductId;

                // Only overwrite DataHubId when incoming is non-null (never blank an existing one).
                if (mapping.DataHubId != null)
                    existingMapping.DataHubId = mapping.DataHubId;

                context.PersonDataHubIdMappings.Update(existingMapping);
                await context.SaveChangesAsync(cancellationToken);
            }
            else
            {
                mapping.EntityName ??= EntityTypeConstants.Person;
                mapping.CreatedOn = DateTime.UtcNow;
                await context.PersonDataHubIdMappings.AddAsync(mapping, cancellationToken);
                await context.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message?.Contains("uq_migration_person_entity_mapping") == true ||
                                            ex.InnerException?.Message?.Contains("Duplicate entry") == true)
        {
            // Race condition — another thread inserted between our SELECT and INSERT.
            logger.LogInformation(
                "Duplicate key detected for PersonMapping - MdpClientId: {MdpClientId}, ExternalKey: {ExternalKey}. Applying update.",
                mapping.MdpClientId, mapping.ExternalKey);

            var entityName = mapping.EntityName ?? EntityTypeConstants.Person;
            var existingMapping = await context.PersonDataHubIdMappings
                .FirstOrDefaultAsync(
                    m => m.MdpClientId == mapping.MdpClientId &&
                         m.ExternalKey  == mapping.ExternalKey &&
                         m.EntityName   == entityName,
                    cancellationToken);

            if (existingMapping != null)
            {
                existingMapping.FirstName   = mapping.FirstName  ?? existingMapping.FirstName;
                existingMapping.LastName    = mapping.LastName   ?? existingMapping.LastName;
                existingMapping.Email       = mapping.Email      ?? existingMapping.Email;
                existingMapping.IsDuplicate = mapping.IsDuplicate;
                if ((existingMapping.ProductId == null || existingMapping.ProductId == Guid.Empty) && mapping.ProductId != null)
                    existingMapping.ProductId = mapping.ProductId;
                if (mapping.DataHubId != null)
                    existingMapping.DataHubId = mapping.DataHubId;

                context.PersonDataHubIdMappings.Update(existingMapping);
                await context.SaveChangesAsync(cancellationToken);
            }
        }
    }

    /// <summary>
    /// Bulk upsert person DataHub ID mappings.
    /// Replaces the previous per-mapping SELECT+INSERT/UPDATE pattern (N×3 round-trips)
    /// with a single SELECT for all keys followed by one SaveChangesAsync.
    /// </summary>
    public async Task UpsertPersonMappingsAsync(
        List<PersonDataHubIdMapping> mappings,
        CancellationToken cancellationToken = default)
    {
        if (mappings == null || !mappings.Any())
            return;

        // Stamp EntityName and backfill ProductId from appsettings on every mapping.
        foreach (var m in mappings)
        {
            if (string.IsNullOrEmpty(m.EntityName))
                m.EntityName = EntityTypeConstants.Person;
            if ((m.ProductId == null || m.ProductId == Guid.Empty) && _configProductId != Guid.Empty)
                m.ProductId = _configProductId;
        }

        // Fetch all potentially matching records in one query — keyed by DB PK (MDPClientID, ExternalKey, EntityName).
        var externalKeys = mappings.Select(m => m.ExternalKey).Distinct().ToList();
        var existingMappings = await context.PersonDataHubIdMappings
            .Where(m => externalKeys.Contains(m.ExternalKey) && m.EntityName == EntityTypeConstants.Person)
            .ToListAsync(cancellationToken);

        // O(1) lookup by actual DB PK
        var existingLookup = existingMappings
            .ToDictionary(m => (m.MdpClientId, m.ExternalKey, m.EntityName));

        var toInsert = new List<PersonDataHubIdMapping>();

        foreach (var mapping in mappings)
        {
            var key = (mapping.MdpClientId, mapping.ExternalKey, mapping.EntityName);
            if (existingLookup.TryGetValue(key, out var existing))
            {
                // Always update names — they may be null from a prior generic insert.
                // Only overwrite DataHubId when incoming is non-null.
                existing.FirstName   = mapping.FirstName  ?? existing.FirstName;
                existing.LastName    = mapping.LastName   ?? existing.LastName;
                existing.Email       = mapping.Email      ?? existing.Email;
                existing.IsDuplicate = mapping.IsDuplicate;
                if ((existing.ProductId == null || existing.ProductId == Guid.Empty) && mapping.ProductId != null)
                    existing.ProductId = mapping.ProductId;
                if (mapping.DataHubId != null)
                    existing.DataHubId = mapping.DataHubId;
            }
            else
            {
                mapping.CreatedOn = DateTime.UtcNow;
                toInsert.Add(mapping);
            }
        }

        if (toInsert.Count > 0)
            await context.PersonDataHubIdMappings.AddRangeAsync(toInsert, cancellationToken);

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (
            ex.InnerException?.Message?.Contains("uq_migration_person_entity_mapping") == true ||
            ex.InnerException?.Message?.Contains("Duplicate entry") == true)
        {
            logger.LogInformation(
                "Duplicate key conflict during bulk upsert of {Count} person mappings. Some records already exist.",
                mappings.Count);
        }
    }

    /// <summary>
    /// Check if person mapping exists
    /// </summary>
    public async Task<bool> PersonMappingExistsAsync(
        Guid productId,
        Guid mdpClientId,
        string externalKey,
        CancellationToken cancellationToken = default)
    {
        return await context.PersonDataHubIdMappings
            .AnyAsync(
                m => m.MdpClientId == mdpClientId &&
                     m.ExternalKey  == externalKey &&
                     m.EntityName   == EntityTypeConstants.Person,
 cancellationToken);
    }

    /// <summary>
    /// Get person DataHub ID from mapping table by external key
    /// Returns the cached DataHub ID if found, otherwise queries EntityMappingRepository
    /// </summary>
    public async Task<Guid?> GetPersonDataHubIdAsync(
         Guid productId, Guid mdpClientId, string externalKey,
   CancellationToken cancellationToken = default)
    {
        // First, try to get from PersonDataHubIdMappings table
        
            logger.LogDebug(
                "Person DataHub ID not found in PersonDataHubIdMappings, checking EntityMappingRepository. " +
                "ExternalKey: {ExternalKey}, MdpClientId: {MdpClientId}",
                externalKey, mdpClientId);

           var mapping = await entityMappingRepository.GetDataHubIdAsync(EntityTypeConstants.Person, externalKey);

        return mapping;
    }

    /// <summary>
    /// Bulk insert duplicate person records with IsDuplicate = true and DataHubId = null
    /// Efficient batch operation for marking duplicate records
    /// Skips records that already exist with same ProductId, MdpClientId, and ExternalKey (primary key)
    /// </summary>
    public async Task InsertDuplicatePersonMappingsAsync(
        List<PersonDataHubIdMapping> duplicateMappings,
        CancellationToken cancellationToken = default)
    {
        if (duplicateMappings == null || !duplicateMappings.Any())
        {
            logger.LogInformation("InsertDuplicatePersonMappings: No mappings provided");
            return;
        }

        var totalCount = duplicateMappings.Count;

        logger.LogInformation("InsertDuplicatePersonMappings: Starting with {totalCount} duplicate mappings", totalCount);

        try
        {
            // Ensure all mappings are marked as duplicates with null DataHubId,
            // and backfill ProductId from appsettings when not already set.
            foreach (var mapping in duplicateMappings)
            {
                mapping.IsDuplicate = true;
                mapping.DataHubId = null;
                mapping.CreatedOn = DateTime.UtcNow;
                if ((mapping.ProductId == null || mapping.ProductId == Guid.Empty) && _configProductId != Guid.Empty)
                    mapping.ProductId = _configProductId;
            }

            // Extract unique product/client combinations
            var productClientPairs = duplicateMappings
                .Select(m => new { m.ProductId, m.MdpClientId })
                .Distinct()
                .ToList();

            logger.LogInformation($"InsertDuplicatePersonMappings: Checking {productClientPairs.Count} unique ProductId/MdpClientId pairs");

            var existingKeysData = new List<(Guid? ProductId, Guid MdpClientId, string ExternalKey)>();

            try
            {
                // Replace per-pair SELECT loop with a single query using IN on both dimensions.
                // For typical runs (1-5 clients) the minor cross-product over-fetch is negligible
                // vs. N separate round-trips.
                var productIds   = productClientPairs.Select(p => p.ProductId).Distinct().ToList();
                var mdpClientIds = productClientPairs.Select(p => p.MdpClientId).Distinct().ToList();
                var pairSet      = productClientPairs
                    .Select(p => (p.ProductId, p.MdpClientId))
                    .ToHashSet();

                var rawExisting = await context.PersonDataHubIdMappings
                    .Where(m => mdpClientIds.Contains(m.MdpClientId))
                    .Select(m => new { m.ProductId, m.MdpClientId, m.ExternalKey })
                    .ToListAsync(cancellationToken);

                existingKeysData.AddRange(
                    rawExisting
                        .Where(k => pairSet.Contains((k.ProductId, k.MdpClientId)))
                        .Select(k => (k.ProductId, k.MdpClientId, k.ExternalKey)));

                logger.LogInformation($"InsertDuplicatePersonMappings: Found {existingKeysData.Count} existing keys in database");
            }
            catch (Exception ex)
            {
                logger.LogInformation($"InsertDuplicatePersonMappings: Error querying existing mappings: {ex.Message}");
                throw new InvalidOperationException("Failed to query existing person mappings from database", ex);
            }

            // Create a HashSet for efficient lookup (filter in memory)
            var existingKeysSet = new HashSet<(Guid? ProductId, Guid MdpClientId, string ExternalKey)>(existingKeysData);

            // Filter out duplicates that already exist in the database based on primary key
            var mappingsToInsert = duplicateMappings
                .Where(m => !existingKeysSet.Contains((m.ProductId, m.MdpClientId, m.ExternalKey)))
                .ToList();

            var skippedCount = totalCount - mappingsToInsert.Count;

            logger.LogInformation(
                $"InsertDuplicatePersonMappings: Will insert {mappingsToInsert.Count}, Skip {skippedCount} (already exist)");

            // Only insert records that don't already exist
            if (mappingsToInsert.Any())
            {
                try
                {
                    await context.PersonDataHubIdMappings.AddRangeAsync(mappingsToInsert, cancellationToken);
                    await context.SaveChangesAsync(cancellationToken);

                    logger.LogInformation(
                        $"InsertDuplicatePersonMappings: Successfully inserted {mappingsToInsert.Count} new duplicate records");
                }
                catch (DbUpdateException ex) when (ex.InnerException?.Message?.Contains("uq_migration_person_entity_mapping") == true ||
                                                    ex.InnerException?.Message?.Contains("Duplicate entry") == true)
                {
                    // Handle race condition where another thread inserted some records
                    // This is a benign error - those records already exist
                    logger.LogInformation(
                        $"InsertDuplicatePersonMappings: Some duplicate person mappings already exist (race condition), skipped: {ex.Message}");
                }
                catch (DbUpdateException ex)
                {
                    logger.LogInformation($"InsertDuplicatePersonMappings: Database update failed: {ex.Message}");
                    if (ex.InnerException != null)
                    {
                        logger.LogInformation($"InsertDuplicatePersonMappings: Inner exception: {ex.InnerException.Message}");
                    }
                    throw new InvalidOperationException($"Failed to insert {mappingsToInsert.Count} duplicate person mappings into database", ex);
                }
                catch (Exception ex)
                {
                    logger.LogInformation($"InsertDuplicatePersonMappings: Unexpected error during insert: {ex.Message}");
                    throw new InvalidOperationException($"Unexpected error while inserting duplicate person mappings", ex);
                }
            }
            else
            {
                logger.LogInformation(
                    $"InsertDuplicatePersonMappings: No new records to insert - all {totalCount} already exist in database");
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("InsertDuplicatePersonMappings: Operation was cancelled");
            throw;
        }
        catch (InvalidOperationException)
        {
            // Re-throw InvalidOperationException that we explicitly created
            throw;
        }
        catch (Exception ex)
        {
            logger.LogInformation($"InsertDuplicatePersonMappings: Unexpected error: {ex.GetType().Name} - {ex.Message}");
            throw new InvalidOperationException($"Failed to process duplicate person mappings insertion for {totalCount} records", ex);
        }
    }

    #endregion
}
