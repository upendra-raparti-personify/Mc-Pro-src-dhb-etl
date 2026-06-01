namespace MCProHistoryMigration.Core.Models.Domain;

public class MigrationStatistics
{
    public Guid MigrationId { get; set; }
    public int TotalRecords { get; set; }
    public int ProcessedRecords { get; set; }
    public int SuccessfulRecords { get; set; }
    public int FailedRecords { get; set; }
    public int PendingRecords { get; set; }
    public double ProgressPercentage => TotalRecords > 0 ? ProcessedRecords * 100.0 / TotalRecords : 0;
    public double SuccessRate => ProcessedRecords > 0 ? SuccessfulRecords * 100.0 / ProcessedRecords : 0;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public TimeSpan? Duration => CompletedAt.HasValue && StartedAt.HasValue 
        ? CompletedAt.Value - StartedAt.Value 
        : null;
}
