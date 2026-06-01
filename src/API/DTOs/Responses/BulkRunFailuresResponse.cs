namespace MCProHistoryMigration.API.DTOs.Responses;

/// <summary>
/// M2: Summary of all failed migration jobs within a bulk run.
/// </summary>
public class BulkRunFailuresResponse
{
    public Guid BulkRunId { get; set; }
    public int TotalFailedJobs { get; set; }
    public List<FailedJobSummary> FailedJobs { get; set; } = [];
}

public class FailedJobSummary
{
    public Guid MigrationId { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public List<string> Entities { get; set; } = [];
    public int Phase { get; set; }
    public string? ErrorMessage { get; set; }
    public int FailedRecordCount { get; set; }
    public DateTime? FailedAt { get; set; }
}
