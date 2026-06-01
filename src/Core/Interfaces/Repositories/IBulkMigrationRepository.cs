using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Core.Interfaces.Repositories;

/// <summary>
/// Repository for persisting and querying BulkMigrationRun records.
/// </summary>
public interface IBulkMigrationRepository
{
    Task CreateBulkRunAsync(BulkMigrationRun run, CancellationToken ct = default);

    Task<BulkMigrationRun?> GetRunAsync(Guid bulkRunId, CancellationToken ct = default);

    /// <summary>Returns all runs that are not yet Completed or Failed.</summary>
    Task<List<BulkMigrationRun>> GetActiveRunsAsync(CancellationToken ct = default);

    Task UpdateBulkRunAsync(BulkMigrationRun run, CancellationToken ct = default);

    /// <summary>
    /// Returns true when every migration_job linked to this bulk run + phase
    /// has a terminal status (Completed, Failed, PartiallyCompleted, Stopped).
    /// Returns true immediately if no jobs are linked yet (edge case guard).
    /// </summary>
    Task<bool> AreAllPhaseJobsCompleteAsync(Guid bulkRunId, int phase, CancellationToken ct = default);

    /// <summary>
    /// M2: Returns all Failed migration jobs belonging to the given bulk run.
    /// Used by the failures report and re-run endpoints.
    /// </summary>
    Task<List<Migration_Jobs>> GetFailedJobsByBulkRunAsync(Guid bulkRunId, CancellationToken ct = default);
}
