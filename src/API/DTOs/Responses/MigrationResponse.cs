using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.API.DTOs.Responses;

public class MigrationResponse
{
    public Guid MigrationId { get; set; }
    public string Message { get; set; } = string.Empty;
    public MigrationStatus Status { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
