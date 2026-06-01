namespace MCProHistoryMigration.Infrastructure.Configuration;

public class ProductConfig
{
    public string ProductId { get; set; } = string.Empty;
    public string SourceSystem { get; set; } = string.Empty;
    public Dictionary<string, string> Canonicalizers { get; set; } = new();
}
