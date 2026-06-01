namespace MCProHistoryMigration.Infrastructure.Configuration;

public class ClientOptions
{
    public const string SectionName = "Client";

    public string BaseUrl { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 30;
    public string TokenUrl { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public string EnvType { get; set; } = string.Empty;
}
