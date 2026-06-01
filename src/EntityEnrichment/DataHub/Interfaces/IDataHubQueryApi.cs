using Refit;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Datahub.GraphQL;

namespace MCProHistoryMigration.EntityEnrichment.DataHub.Interfaces;

/// <summary>
/// Refit interface for DataHub GET/Query API
/// Uses gatewayquery.useast1.dev.data.momentivesoftware.com
/// Separate from IDataHubApi which uses gatewayingest for POST operations
/// </summary>
public interface IDataHubQueryApi
{
    /// <summary>
    /// Get entity from DataHub using query gateway
    /// URL Format: /api/v1/entities/{entityType}/{productId}/{externalId}/{clientId}
    /// Example: /api/v1/entities/Person/4588bf0a-6aaf-470b-89fb-668cf49a34c3/3304218/808bd872-265f-48e5-b1cd-416d4b17df4c
    /// </summary>
    [Get("/api/v1/entities/{entityType}/{productId}/{externalId}/{clientId}")]
    Task<DataHubEntity?> GetEntityAsync(
      [Header("Authorization")] string authorization,
        string entityType,
        string productId,
  string externalId,
   string clientId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get entity by DataHub ID only
    /// URL Format: /api/v1/entities/{entityType}/{entityId}
    /// Example: /api/v1/entities/Person/f39b248f-7be1-462a-b59f-25f3452ba9ae
    /// </summary>
    [Get("/api/v1/entities/{entityType}/{entityId}")]
    Task<DataHubEntity?> GetEntityByDataHubIdAsync(
        [Header("Authorization")] string authorization,
        string entityType,
        string entityId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Execute GraphQL query against DataHub
    /// URL: /api/graphql
    /// </summary>
    [Post("/api/graphql")]
    Task<GraphQLResponse<T>> ExecuteGraphQLAsync<T>(
      [Header("Authorization")] string authorization,
    [Body] GraphQLRequest request,
        CancellationToken cancellationToken = default);
}
