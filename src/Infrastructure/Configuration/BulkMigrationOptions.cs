namespace MCProHistoryMigration.Infrastructure.Configuration;

public class BulkMigrationOptions
{
    public const string SectionName = "BulkMigration";

    /// <summary>
    /// How often (in minutes) the PhaseCoordinator checks whether all jobs
    /// in the current phase are complete before advancing to the next phase.
    /// </summary>
    public int PhaseCheckIntervalMinutes { get; set; } = 2;

    /// <summary>
    /// Max concurrent Kafka publish calls when fanning out jobs for a phase.
    /// e.g. 100 clients x 5 entities = 500 jobs published with this concurrency cap.
    /// </summary>
    public int PublishConcurrency { get; set; } = 50;

    /// <summary>Maximum number of client IDs allowed per bulk run request.</summary>
    public int MaxClientsPerBatch { get; set; } = 100;

    /// <summary>
    /// Entity types included in Phase 1.
    /// Must be configured in appsettings — no default is provided in code.
    /// </summary>
    public string[] Phase1Entities { get; set; } = [];

    /// <summary>
    /// Entity types included in Phase 2.
    /// Must be configured in appsettings — no default is provided in code.
    /// </summary>
    public string[] Phase2Entities { get; set; } = [];

    /// <summary>
    /// Entity types included in Phase 3.
    /// Must be configured in appsettings — no default is provided in code.
    /// </summary>
    public string[] Phase3Entities { get; set; } = [];
}
