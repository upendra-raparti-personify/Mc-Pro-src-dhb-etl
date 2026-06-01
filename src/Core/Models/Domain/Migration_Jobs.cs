namespace MCProHistoryMigration.Core.Models.Domain;

public class Migration_Jobs
{
    public Guid MigrationId { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public List<string> Entities { get; set; } = new();
    public DateTime FilterStartDate { get; set; }
    public DateTime FilterEndDate { get; set; }
    public MigrationStatus Status { get; set; }
    public int TotalRecords { get; set; }
    public int ProcessedCount { get; set; }
    public int SuccessCount { get; set; }
    public int FailedCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Set when this job belongs to a BulkMigrationRun.
    /// Null for single-client jobs triggered directly via the /migrations/initiate endpoint.
    /// </summary>
    public Guid? BulkRunId { get; set; }

    /// <summary>
    /// Dependency phase within the bulk run (1, 2, or 3).
    /// Null for single-client jobs.
    /// </summary>
    public int? Phase { get; set; }
}
