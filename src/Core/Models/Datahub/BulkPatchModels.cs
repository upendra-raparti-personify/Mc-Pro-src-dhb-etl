using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.Datahub;

/// <summary>
/// Request model for bulk patch operations to DataHub
/// </summary>
public class BulkPatchRequest
{
    public Guid CanonicalizerId { get; set; }

    [JsonPropertyName("entityType")]
    public string EntityType { get; set; } = string.Empty;

    [JsonPropertyName("sources")]
    public List<BulkPatchSource> Sources { get; set; } = new();
}

/// <summary>
/// Source entity data for bulk patch
/// </summary>
public class BulkPatchSource
{
    [JsonPropertyName("entityId")]
    public string EntityId { get; set; } = string.Empty;

    [JsonPropertyName("data")]
    public BulkPatchData Data { get; set; } = new();
}

/// <summary>
/// Data container for patch operations
/// </summary>
public class BulkPatchData
{
    [JsonPropertyName("additionalDetails")]
    public Dictionary<string, object> AdditionalDetails { get; set; } = new();
}

/// <summary>
/// Response from bulk patch operation
/// </summary>
public class BulkPatchResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("transactionId")]
    public string? TransactionId { get; set; }

    [JsonPropertyName("messageId")]
    public string? MessageId { get; set; }

    [JsonPropertyName("totalCount")]
    public int TotalCount { get; set; }

    [JsonPropertyName("successCount")]
    public int SuccessCount { get; set; }

    [JsonPropertyName("failureCount")]
    public int FailureCount { get; set; }

    [JsonPropertyName("results")]
    public List<BulkPatchResult> Results { get; set; } = new();
}

/// <summary>
/// Individual result from bulk patch
/// </summary>
public class BulkPatchResult
{
    [JsonPropertyName("entityId")]
    public string? EntityId { get; set; }

    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; set; }
}
