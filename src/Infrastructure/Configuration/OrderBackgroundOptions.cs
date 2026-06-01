namespace MCProHistoryMigration.Infrastructure.Configuration;

/// <summary>
/// Configuration options for Order Background Service
/// </summary>
public class OrderBackgroundOptions
{
    public const string SectionName = "OrderBackground";

    public bool Enabled { get; set; } 
    public int IntervalMinutes { get; set; }
    public int MaxRecordsPerRun { get; set; } 
    public int BatchSize { get; set; } 
}
