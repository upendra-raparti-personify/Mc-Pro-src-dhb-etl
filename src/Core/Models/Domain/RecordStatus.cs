namespace MCProHistoryMigration.Core.Models.Domain;

public enum RecordStatus
{
    Pending,
    Processing,
    Completed,
    Failed,
    Retrying
}
