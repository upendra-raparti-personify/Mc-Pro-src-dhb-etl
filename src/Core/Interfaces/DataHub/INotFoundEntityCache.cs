namespace MCProHistoryMigration.Core.Interfaces.DataHub;

/// <summary>
/// Batch-scoped cache for DataHub 404 responses.
/// Prevents redundant HTTP GETs when the same (entityType, externalId, clientId) triple
/// is looked up multiple times within the same batch run (e.g. multiple Membership records
/// all resolving the same Product parent).
/// </summary>
public interface INotFoundEntityCache
{
    /// <summary>Returns true if a recent 404 response is cached for this key.</summary>
    bool IsNotFound(string entityType, string externalId, string clientId);

    /// <summary>Records a 404 for this key so future lookups can skip the HTTP call.</summary>
    void MarkNotFound(string entityType, string externalId, string clientId);
}
