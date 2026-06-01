namespace MCProHistoryMigration.Infrastructure.Configuration;

/// <summary>
/// Configuration options for person deduplication background service
/// </summary>
public class PersonDeduplicationOptions
{
    public const string SectionName = "PersonDeduplication";

    /// <summary>
    /// Enable or disable the person deduplication background service
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Interval in minutes between deduplication runs
    /// </summary>
    public int IntervalMinutes { get; set; } = 30;

    /// <summary>
    /// Maximum number of records to process in a single run
    /// </summary>
    public int MaxRecordsPerRun { get; set; } = 1000;

    /// <summary>
    /// Batch size for processing records
    /// </summary>
    public int BatchSize { get; set; } = 50;
}
