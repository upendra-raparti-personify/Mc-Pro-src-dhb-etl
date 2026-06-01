namespace MCProHistoryMigration.Extraction.Models;

// ─── Shared response models ───────────────────────────────────────────────────

/// <summary>
/// Generic paged envelope returned by GET /v1/{entity}.
/// TRecord is the entity-specific record type (e.g., PersonApiRecord).
/// Shared across all entity extractors — no per-entity variant needed.
/// </summary>
public class SourceApiPagedResponse<TRecord>
{
    public List<TRecord> Items { get; set; } = [];
    public int TotalCount { get; set; }
    public int Count { get; set; }
    public int PageNumber { get; set; }
    public int PageSize { get; set; }
    public int TotalPageCount { get; set; }
    public string? FirstPageUrl { get; set; }
    public string? PreviousPageUrl { get; set; }
    public string? NextPageUrl { get; set; }
    public string? LastPageUrl { get; set; }
    public int AdminCount { get; set; }
}

/// <summary>
/// Count response returned by GET /v1/{entity}/count.
/// TotalCount is the canonical value used for pagination; breakdowns are optional.
/// </summary>
public class SourceApiCountResponse
{
    public int TotalCount { get; set; }
    public int PersonCount { get; set; }
    public int AdminCount { get; set; }
}

// ─── Shared request models ────────────────────────────────────────────────────

/// <summary>Request body for POST /v1/{entity}/batch-by-ids.</summary>
public class BatchByIdsRequest
{
    public List<int> Ids { get; set; } = [];
}

/// <summary>Request body for POST /v1/{entity}/effective-membership.</summary>
public class EffectiveMembershipRequest
{
    public List<int> Ids { get; set; } = [];
    public string? ClientId { get; set; }
}
