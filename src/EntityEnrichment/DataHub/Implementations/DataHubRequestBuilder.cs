using MCProHistoryMigration.Core.Models.Datahub;

namespace MCProHistoryMigration.EntityEnrichment.DataHub.Implementations;

/// <summary>
/// Builder for constructing DataHub requests
/// </summary>
public interface IDataHubRequestBuilder
{
    /// <summary>
    /// Build a DataHub request from entity data
    /// </summary>
    DataHubRequest Build<T>(string clientId, string externalId, string entityType, T data) where T : class;
}

public class DataHubRequestBuilder : IDataHubRequestBuilder
{
    private readonly string _productId;

    public DataHubRequestBuilder(string productId)
    {
        _productId = productId;
    }

    public DataHubRequest Build<T>(string clientId, string externalId, string entityType, T data) where T : class
    {
        return new DataHubRequest
        {
            EntityType = entityType,
            ExternalId = externalId,
            ClientId = clientId,
            ProductId = _productId,
            Data = data,
            Metadata = new Dictionary<string, object>
            {
                { "source", "dhbhistorypub" },
                { "migrationTimestamp", DateTime.UtcNow },
                { "entityType", entityType }
            },
            Provenance = new Dictionary<string, string>
            {
                { "system", "dhbhistorypub" },
                { "version", "1.0" },
                { "timestamp", DateTime.UtcNow.ToString("O") }
            }
        };
    }
}
