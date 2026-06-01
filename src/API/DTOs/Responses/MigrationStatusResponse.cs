namespace MCProHistoryMigration.API.DTOs.Responses;

public class MigrationStatusResponse
{
    public Guid MigrationId { get; set; }
    public int TotalRecords { get; set; }
    public int ProcessedRecords { get; set; }
    public int SuccessfulRecords { get; set; }
    public int FailedRecords { get; set; }
    public int PendingRecords { get; set; }
    public double ProgressPercentage { get; set; }
    public double SuccessRate { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public TimeSpan? Duration { get; set; }
}
