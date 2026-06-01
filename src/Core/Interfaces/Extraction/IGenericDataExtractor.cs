namespace MCProHistoryMigration.Core.Interfaces.Extraction;

/// <summary>
/// Type-agnostic pagination crawler for arbitrary REST endpoints that return a
/// <c>nextPageUrl</c>-based envelope.  Used internally by <c>ApiBasedExtractor</c>
/// for all entity extraction, and available for injection wherever a flat list is needed.
/// </summary>
public interface IGenericDataExtractor
{
    /// <summary>
    /// Fetches all pages starting from <paramref name="initialUrl"/> and returns every
    /// item across all pages together with the <c>TotalCount</c> from the first page.
    /// </summary>
    /// <typeparam name="T">Type to deserialize each element of the <c>items</c> array into.</typeparam>
    /// <param name="initialUrl">
    /// Absolute URL of the first page.  Query-string parameters (page size, filters, etc.)
    /// must already be embedded in this URL.
    /// </param>
    /// <param name="requestHeaders">
    /// Optional per-request headers applied to every page fetch (e.g. X-MC-Service-Id for
    /// client-scoped endpoints).  Auth headers are already baked into the named HttpClient
    /// and should not be repeated here.
    /// </param>
    /// <param name="cancellationToken">Propagates cooperative cancellation.</param>
    /// <returns>
    /// A tuple of the declared server-side total record count (from page 1 metadata) and
    /// the flat list of all deserialized items across every page.
    /// </returns>
    Task<(int TotalCount, List<T> Items, Guid mdpClientId)> ExtractAllAsync<T>(
        string initialUrl,
        string externalClientId,
        IReadOnlyDictionary<string, string>? requestHeaders = null,
        CancellationToken cancellationToken = default) where T : class;
}
