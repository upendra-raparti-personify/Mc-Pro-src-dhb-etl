using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.Datahub.GraphQL;

/// <summary>
/// GraphQL request wrapper
/// </summary>
public class GraphQLRequest
{
    [JsonPropertyName("query")]
    public string Query { get; set; } = string.Empty;

    [JsonPropertyName("variables")]
    public Dictionary<string, object>? Variables { get; set; }

    [JsonPropertyName("operationName")]
    public string? OperationName { get; set; }
}

/// <summary>
/// GraphQL response wrapper
/// </summary>
/// <typeparam name="T">Type of data returned</typeparam>
public class GraphQLResponse<T>
{
    [JsonPropertyName("data")]
    public T? Data { get; set; }

    [JsonPropertyName("errors")]
    public List<GraphQLError>? Errors { get; set; }

    [JsonIgnore]
    public bool HasErrors => Errors != null && Errors.Any();
}

/// <summary>
/// GraphQL error details
/// </summary>
public class GraphQLError
{
    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("locations")]
    public List<GraphQLErrorLocation>? Locations { get; set; }

    [JsonPropertyName("path")]
    public List<string>? Path { get; set; }

    [JsonPropertyName("extensions")]
    public Dictionary<string, object>? Extensions { get; set; }
}

/// <summary>
/// GraphQL error location
/// </summary>
public class GraphQLErrorLocation
{
    [JsonPropertyName("line")]
    public int Line { get; set; }

    [JsonPropertyName("column")]
    public int Column { get; set; }
}
