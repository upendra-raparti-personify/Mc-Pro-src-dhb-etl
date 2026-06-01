namespace MCProHistoryMigration.Core.Models.Domain;

/// <summary>
/// Message model for migration job requests in Kafka
/// </summary>
public class MigrationJobMessage
{
    public Guid MigrationId { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public List<string> Entities { get; set; } = new();
    public DateTime FilterStartDate { get; set; }
    public DateTime FilterEndDate { get; set; }
    public DateTime RequestedAt { get; set; }
}
