namespace MCProHistoryMigration.API.DTOs.Requests;

/// <summary>
/// Request to start a phased bulk migration for a batch of McPro clients.
/// Provide up to 100 MDP client IDs and the shared date range for all clients.
/// </summary>
public class BulkInitiateRequest
{
    /// <summary>
    /// List of MDP client IDs to migrate in this batch.
    /// Maximum 100 per request; call the endpoint multiple times for larger sets.
    /// </summary>
    public List<string> ClientIds { get; set; } = [];

    /// <summary>Start of the historical data window to extract (inclusive).</summary>
    public DateTime FilterStartDate { get; set; }

    /// <summary>End of the historical data window to extract (inclusive).</summary>
    public DateTime FilterEndDate { get; set; }
}
