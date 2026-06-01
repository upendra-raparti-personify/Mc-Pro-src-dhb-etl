namespace MCProHistoryMigration.Core.Models.Domain;

public class migration_batches
{
    public Guid BatchId { get; set; }

    /// <summary>
    /// MDP Client ID from tblMDPClientConfig.strMDPClientId
    /// Maps to database column 'Client_Id' via DbContext fluent API
    /// </summary>
    public Guid MdpClientId { get; set; }

    public Guid MigrationId { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public int BatchNumber { get; set; }
    public int RecordCount { get; set; }
    public RecordStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public List<MigrationRecord> Records { get; set; } = new();
}
