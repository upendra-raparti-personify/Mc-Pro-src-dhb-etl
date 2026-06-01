namespace MCProHistoryMigration.Core.Interfaces.Extraction;

/// <summary>
/// Interface for extracting entities from the source database
/// Pattern based on MCProETL extraction approach
/// </summary>
public interface IEntityExtractor
{
    /// <summary>
    /// The entity type this extractor handles
    /// </summary>
    string EntityType { get; }

    /// <summary>
    /// Extract entities in batches from source database
    /// </summary>
    Task<List<T>> ExtractBatchAsync<T>(int batchNumber, int batchSize, string clientId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken = default) where T : class;

    /// <summary>
    /// Get total count of entities matching the filter
    /// </summary>
    Task<int> GetTotalCountAsync(string clientId, DateTime startDate, DateTime endDate, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fetches all pages by following nextPageUrl links from the API response.
    /// Returns (totalCount, allItems) — totalCount comes from the first-page response,
    /// no separate /count call is needed.
    /// Implemented by ApiBasedExtractor; legacy DB-backed extractors fall back to
    /// GetTotalCountAsync + ExtractBatchAsync.
    /// </summary>
    Task<(int TotalCount, List<T> Items, string mdpClientId)> ExtractAllPagesAsync<T>(
        string clientId,
        DateTime startDate,
        DateTime endDate,
        int pageSize,
        CancellationToken cancellationToken = default) where T : class
        => throw new NotSupportedException($"{GetType().Name} does not support ExtractAllPagesAsync.");
}
