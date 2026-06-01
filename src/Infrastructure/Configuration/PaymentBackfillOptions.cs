namespace MCProHistoryMigration.Infrastructure.Configuration;

/// <summary>
/// Configuration options for Payment Backfill Background Service
/// </summary>
public class PaymentBackfillOptions
{
    public const string SectionName = "PaymentBackfill";

    public bool Enabled { get; set; }
    public int IntervalMinutes { get; set; }
    public int MaxRecordsPerRun { get; set; }
    public int BatchSize { get; set; }
    public int LookupConcurrency { get; set; }
}
