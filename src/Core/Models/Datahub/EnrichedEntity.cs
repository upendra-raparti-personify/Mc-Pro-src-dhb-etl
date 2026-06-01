namespace MCProHistoryMigration.Core.Models.Datahub;

/// <summary>
/// Represents an enriched entity ready to be pushed to DataHub
/// </summary>
public class EnrichedEntity
{
    public string ExternalId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public object Data { get; set; } = new();
    public Guid RecordId { get; set; }

    /// <summary>
    /// this record has already been processed in DataHub or Patched to existing person record
    /// </summary>
    public bool RecordAlreadyProcessed { get; set; }
}
