namespace MCProHistoryMigration.Core.Models.Datahub;

/// <summary>
/// Model for DataHub request
/// </summary>
public class DataHubRequest
{
    public string EntityType { get; set; } = string.Empty;
    public string ExternalId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public object Data { get; set; } = new();
    public Dictionary<string, object> Metadata { get; set; } = new();
    public Dictionary<string, string> Provenance { get; set; } = new();
}
