namespace MCProHistoryMigration.API.DTOs.Responses;

/// <summary>
/// Status snapshot for a bulk migration run covering a batch of clients across three phases.
/// </summary>
public class BulkRunStatusResponse
{
    public Guid BulkRunId { get; set; }

    /// <summary>e.g. Phase1Running, Phase2Running, Phase3Running, Completed, Failed</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Current active phase (1, 2, or 3).</summary>
    public int CurrentPhase { get; set; }

    public int TotalClients { get; set; }

    /// <summary>Total migration jobs published in Phase 1 (clients × Phase1 entity types).</summary>
    public int Phase1JobCount { get; set; }

    /// <summary>Total migration jobs published in Phase 2 (clients × Phase2 entity types).</summary>
    public int Phase2JobCount { get; set; }

    /// <summary>Total migration jobs published in Phase 3 (clients × Phase3 entity types).</summary>
    public int Phase3JobCount { get; set; }

    public int TotalJobCount => Phase1JobCount + Phase2JobCount + Phase3JobCount;

    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public string Message { get; set; } = string.Empty;
}
