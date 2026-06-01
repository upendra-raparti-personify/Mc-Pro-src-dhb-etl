using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.Datahub;

/// <summary>
/// Response from bulk entity push operation
/// </summary>
public class BulkDataHubResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("totalCount")]
    public int TotalCount { get; set; }

    [JsonPropertyName("successCount")]
    public int SuccessCount { get; set; }

    [JsonPropertyName("failureCount")]
    public int FailureCount { get; set; }

    [JsonPropertyName("mappingErrors")]
    public List<MappingError> MappingErrors { get; set; } = new();

    [JsonPropertyName("transactionId")]
    public string? TransactionId { get; set; }
}

/// <summary>
/// Individual mapping error with index and validation details
/// </summary>
public class MappingError
{
    [JsonPropertyName("index")]
    public int Index { get; set; }

    [JsonPropertyName("result")]
    public MappingResult Result { get; set; } = new();
}

/// <summary>
/// Result of a mapping operation
/// </summary>
public class MappingResult
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("validationErrors")]
    public List<ValidationError> ValidationErrors { get; set; } = new();

    /// <summary>
    /// Canonicalization error message when model deserialization fails
    /// Contains detailed error information including InnerMessage
    /// </summary>
    [JsonPropertyName("canonicalizationError")]
    public string? CanonicalizationError { get; set; }

    /// <summary>
    /// Check if this result has a canonicalization error
    /// </summary>
    [JsonIgnore]
    public bool HasCanonicalizationError => !string.IsNullOrWhiteSpace(CanonicalizationError);

    /// <summary>
    /// Check if this result has validation errors
    /// </summary>
    [JsonIgnore]
    public bool HasValidationErrors => ValidationErrors?.Any() == true;
}

/// <summary>
/// Validation error details
/// </summary>
public class ValidationError
{
    [JsonPropertyName("propertyName")]
    public string PropertyName { get; set; } = string.Empty;

    [JsonPropertyName("error")]
    public string Error { get; set; } = string.Empty;
}
