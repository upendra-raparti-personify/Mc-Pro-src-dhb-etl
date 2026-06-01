namespace MCProHistoryMigration.Core.Models.Domain;

/// <summary>
/// Tracks a single bulk migration run across a batch of clients in three dependency-ordered phases.
/// Phase 1: Person, Event, Product, Client, Article  (independent entities)
/// Phase 2: Invoice, Order, Membership, EventRegistration  (depend on Phase 1)
/// Phase 3: Payment  (depends on Phase 2)
/// </summary>
public class BulkMigrationRun
{
    public Guid BulkRunId { get; set; } = Guid.NewGuid();
    public int CurrentPhase { get; set; } = 1;
    public BulkRunStatus Status { get; set; } = BulkRunStatus.Phase1Running;

    /// <summary>Comma-separated MDP client IDs included in this run (stored as TEXT in PostgreSQL)</summary>
    public List<string> ClientIds { get; set; } = [];

    public DateTime FilterStartDate { get; set; }
    public DateTime FilterEndDate { get; set; }

    /// <summary>Number of migration jobs published for Phase 1</summary>
    public int Phase1JobCount { get; set; }

    /// <summary>Number of migration jobs published for Phase 2</summary>
    public int Phase2JobCount { get; set; }

    /// <summary>Number of migration jobs published for Phase 3</summary>
    public int Phase3JobCount { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public enum BulkRunStatus
{
    Phase1Running,
    Phase2Running,
    Phase3Running,
    Completed,
    Failed
}
