using Microsoft.EntityFrameworkCore;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.MigrationDatabase;

namespace MCProHistoryMigration.Infrastructure.Repositories;

public class BulkMigrationRepository : IBulkMigrationRepository
{
    private readonly MigrationDbContext _context;
    private readonly ILogger<BulkMigrationRepository> _logger;

    public BulkMigrationRepository(MigrationDbContext context, ILogger<BulkMigrationRepository> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task CreateBulkRunAsync(BulkMigrationRun run, CancellationToken ct = default)
    {
        _context.BulkMigrationRuns.Add(run);
        await _context.SaveChangesAsync(ct);
        _logger.LogInformation(
            "Created BulkRun {BulkRunId} for {ClientCount} clients, Phase 1",
            run.BulkRunId, run.ClientIds.Count);
    }

    public async Task<BulkMigrationRun?> GetRunAsync(Guid bulkRunId, CancellationToken ct = default)
        => await _context.BulkMigrationRuns.FindAsync([bulkRunId], ct);

    public async Task<List<BulkMigrationRun>> GetActiveRunsAsync(CancellationToken ct = default)
        => await _context.BulkMigrationRuns
            .Where(r => r.Status != BulkRunStatus.Completed && r.Status != BulkRunStatus.Failed)
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(ct);

    public async Task UpdateBulkRunAsync(BulkMigrationRun run, CancellationToken ct = default)
    {
        run.UpdatedAt = DateTime.UtcNow;
        _context.BulkMigrationRuns.Update(run);
        await _context.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A phase is complete when every migration_job for this bulk run + phase
    /// has a terminal status (Completed, Failed, PartiallyCompleted, Stopped).
    /// Returns false if no jobs have been published yet (avoids a premature advance).
    /// </summary>
    public async Task<bool> AreAllPhaseJobsCompleteAsync(Guid bulkRunId, int phase, CancellationToken ct = default)
    {
        var totalJobs = await _context.MigrationJobs
            .CountAsync(j => j.BulkRunId == bulkRunId && j.Phase == phase, ct);

        if (totalJobs == 0)
        {
            // Jobs not yet visible — too early to advance
            return false;
        }

        var activeJobs = await _context.MigrationJobs
            .CountAsync(j => j.BulkRunId == bulkRunId
                          && j.Phase == phase
                          && (j.Status == MigrationStatus.Pending || j.Status == MigrationStatus.InProgress),
                        ct);

        _logger.LogDebug(
            "BulkRun {BulkRunId} Phase {Phase}: {Active} active / {Total} total jobs",
            bulkRunId, phase, activeJobs, totalJobs);

        return activeJobs == 0;
    }

    /// <summary>
    /// M2: Returns all Failed jobs for the given bulk run, ordered by phase then client.
    /// </summary>
    public async Task<List<Migration_Jobs>> GetFailedJobsByBulkRunAsync(Guid bulkRunId, CancellationToken ct = default)
        => await _context.MigrationJobs
            .Where(j => j.BulkRunId == bulkRunId && j.Status == MigrationStatus.Failed)
            .OrderBy(j => j.Phase)
            .ThenBy(j => j.ClientId)
            .ToListAsync(ct);
}
