namespace MCProHistoryMigration.API.DTOs.Requests;

public class InitiateMigrationRequest
{
    public string ClientId { get; set; } = string.Empty;
    public List<string> Entities { get; set; } = new();
    public DateTime FilterStartDate { get; set; } = DateTime.UtcNow;
    public DateTime FilterEndDate { get; set; } = DateTime.UtcNow;
}
