namespace MCProHistoryMigration.Core.Models.Datahub;

/// <summary>
/// Model for bulk DataHub request
/// </summary>
public class BulkDataHubRequest
{
    public Guid CanonicalizerId { get; set; }
    public List<BulkEntitySource> Sources { get; set; } = new();
}

/// <summary>
/// Individual entity source in bulk request
/// </summary>
public class BulkEntitySource
{
    public string ClientId { get; set; } = string.Empty;
    public string ExternalId { get; set; } = string.Empty;
    public object Data { get; set; } = new();
}
