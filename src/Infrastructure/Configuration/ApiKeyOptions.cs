namespace MCProHistoryMigration.Infrastructure.Configuration
{
    public class ApiKeyOptions
    {
        public const string SectionName = "ApiKeys";

        public List<ApiKeyEntry> Keys { get; set; } = new();
    }

    public class ApiKeyEntry
    {
        public string Key { get; set; } = string.Empty;
        public List<string> Permissions { get; set; } = new();
        public string? Name { get; set; }
    }
}
