namespace MCProHistoryMigration.API.DTOs.Requests;

public class RetryMigrationRequest
{
    public Guid MigrationId { get; set; } = Guid.Empty;
    public List<Guid>? FailedRecordIds { get; set; } = null;
}
