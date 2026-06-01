using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.Datahub;

/// <summary>
/// Model representing DataHub entity response from query gateway
/// Matches the actual structure returned by the DataHub API
/// </summary>
public class DataHubEntity
{
    [JsonPropertyName("id")]
    public string EntityRecordId { get; set;} = string.Empty;

    /// <summary>
    /// The canonical model data
    /// </summary>
    [JsonPropertyName("model")]
    public object? Model { get; set; }

    /// <summary>
    /// The original source data
    /// </summary>
    [JsonPropertyName("sourceData")]
    public object? SourceData { get; set; }

    [JsonPropertyName("provenance")]
    public Provenance Provenance { get; set; } = new();
    public string ExternalId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;

    public Dictionary<string, object> Metadata { get; set; } = new();
    [JsonIgnore]
    public string EntityType => Metadata?.TryGetValue("modelType", out var modelType) == true ? modelType?.ToString() ?? string.Empty : string.Empty;

}

public class Provenance
{
    [JsonPropertyName("productId")]
    public Guid ProductId { get; set; }

    [JsonPropertyName("externalKey")]
    public string ExternalKey { get; set; } = string.Empty;

    [JsonPropertyName("clientId")]
    public Guid ClientId { get; set; }

    [JsonPropertyName("entityId")]
    public string EntityId { get; set; } = string.Empty;

    [JsonPropertyName("data")]
    public object Data { get; set; } = new();

    [JsonPropertyName("externalId")]
    public string ExternalId { get; set; } = string.Empty;
}
public class BulkData
{
    [JsonPropertyName("additionalDetails")]
    public Dictionary<string, object> AdditionalDetails { get; set; } = new();
}