namespace MCProHistoryMigration.API.DTOs.Responses;

public class RetryResponse
{
    public Guid MigrationId { get; set; }
    public int RecordsToRetry { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
