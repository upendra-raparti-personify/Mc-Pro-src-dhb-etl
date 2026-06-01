namespace MCProHistoryMigration.Core.Models.Domain;

public enum MigrationStatus
{
    Pending,
    InProgress,
    Completed,
    Failed,
    Stopped,
    PartiallyCompleted
}
