namespace MCProHistoryMigration.Infrastructure.Configuration;

public static class ServiceConstants
{
    public const int OrderBackgroundIntervalMinutes = 30;
    public const int OrderBackgroundMaxRecordsPerRun = 1000;
    public const int OrderBackgroundBatchSize = 50;

    public const int PaymentBackfillIntervalMinutes = 60;
    public const int PaymentBackfillMaxRecordsPerRun = 1000;
    public const int PaymentBackfillBatchSize = 50;
    public const int PaymentBackfillLookupConcurrency = 8;
}
