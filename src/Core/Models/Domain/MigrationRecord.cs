namespace MCProHistoryMigration.Core.Models.Domain;

public class MigrationRecord
{
    public Guid RecordId { get; set; }
    public Guid MigrationId { get; set; }
    public Guid MdpClientId { get; set; }
    public Guid BatchId { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public string ExternalId { get; set; } = string.Empty;
    public string? DataHubId { get; set; }
    public object? RawData { get; set; }
    public RecordStatus Status { get; set; }
    public string? ErrorMessage { get; set; }
    public int RetryCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
}
