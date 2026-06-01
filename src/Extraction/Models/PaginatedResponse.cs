namespace MCProHistoryMigration.Extraction.Models;

/// <summary>
/// Generic paged envelope used by <see cref="IGenericDataExtractor"/> when crawling
/// REST endpoints that are not routed through ISourceApi (e.g. external APIs or
/// client-supplied URLs without an aggregator path).
/// Field names match the SourceApiPagedResponse contract.
/// </summary>
public class PaginatedResponse<T>
{
    public int TotalCount { get; set; }
    public int Count { get; set; }
    public int PageNumber { get; set; }
    public int PageSize { get; set; }
    public int TotalPageCount { get; set; }
    public string? NextPageUrl { get; set; }
    public List<T> Items { get; set; } = [];
}
