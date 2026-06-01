namespace MCProHistoryMigration.Infrastructure.Configuration;

public class DataHubOptions
{
    public string BaseUrl { get; set; } = string.Empty;

    public string BaseGetUrl { get; set; } = string.Empty;

    public string TokenUrl { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public string ProductId { get; set; } = string.Empty;
    public string SourceSystem { get; set; } = string.Empty;
    public string EnvType { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 40;
    public int RetryAttempts { get; set; } = 3;
    public int[] RetryDelays { get; set; } = new[] { 2, 7, 12 };
}

/// <summary>
/// Helper extension methods for DataHubOptions
/// </summary>
public static class DataHubOptionsExtensions
{
    /// <summary>
    /// Get the canonicalizer ID for an entity type from ProductConfig
    /// </summary>
    public static Guid GetCanonicalizerId(this ProductConfig config, string entityType)
    {
        if (config.Canonicalizers.TryGetValue(entityType, out var canonicalizerId))
        {
            return Guid.Parse(canonicalizerId);
        }

        throw new ArgumentException($"No canonicalizer configured for entity type: {entityType}");
    }
}
