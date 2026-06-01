namespace MCProHistoryMigration.Infrastructure.Configuration;

/// <summary>
/// Shared configuration for ALL Source / Aggregator API entity clients.
///
/// A single "SourceApis" block in appsettings covers every entity — no entity-specific
/// sub-keys needed. Adding a new entity (Event, Order, …) requires zero config changes;
/// only a new <c>services.AddSourceApiClient&lt;IEventSourceApi&gt;(configuration, "Event")</c>
/// call in code.
///
/// Config layout (appsettings.json):
/// <code>
/// "SourceApis": {
///   "BaseUrl":        "https://aggregator.api.example.com",
///   "ApiKey":         "your-api-key",
///   "TimeoutSeconds": 60
/// }
/// </code>
/// </summary>
public class SourceApiOptions
{
    public const string SectionName = "SourceApis";

    /// <summary>Base URL of the aggregator API gateway shared by all entity endpoints.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>API key sent as the X-Api-Key header on every request (used when Username is empty).</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Basic auth username. When set, Authorization: Basic header is used instead of X-Api-Key.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Basic auth password paired with Username.</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>Per-request HTTP timeout in seconds. Defaults to 60.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Maximum number of records per API page request.
    /// Must not exceed the source API's server-side page size limit.
    /// Defaults to 100. Keep this value independent of Kafka batch size.
    /// </summary>
    public int MaxPageSize { get; set; } = 100;

    /// <summary>
    /// Service identifier sent as the X-MC-Service-Id header.
    /// Required by certain entity endpoints (e.g. /v1/person) on the aggregator gateway.
    /// </summary>
    public string ServiceId { get; set; } = string.Empty;
}
