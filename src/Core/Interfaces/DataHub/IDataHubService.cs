using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Core.Models.Datahub.GraphQL;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.Core.Interfaces.DataHub;

/// <summary>
/// Service for interacting with DataHub API
/// /// </summary>
public interface IDataHubService
{
    /// <summary>
    /// Get entity from DataHub by external ID. Includes exponential-backoff retry on transient failures.
    /// This is the preferred method — use it for all entity lookups.
    /// </summary>
    Task<DataHubEntity?> GetEntityWithRetryAsync(string externalId, string entityType, string clientId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Get entity from DataHub by external ID
    /// </summary>
    Task<DataHubEntity?> GetEntityAsync(string externalId, string entityType, string clientId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Get entity from DataHub using query gateway with clientId in URL path
    /// Uses: /v1/entities/{entityType}/{productId}/{externalId}/{clientId}
    /// </summary>
    Task<DataHubEntity?> GetEntityByClientIdAsync(string externalId, string entityType, string clientId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Get entity from DataHub by entity ID only
    /// Uses: /v1/entities/{entityType}/{entityId}
    /// </summary>
    Task<DataHubEntity?> GetEntityByDataHubIdAsync(string entityType, Guid entityId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Push/Update entity to DataHub
    /// </summary>
    Task<bool> PushEntityAsync<T>(T data, string externalId, string entityType, string clientId, CancellationToken cancellationToken = default) where T : class;

    /// <summary>
    /// Push/Update entity to DataHub using query gateway with enhanced failure logging
    /// Provides detailed error information for troubleshooting
    /// </summary>
    Task<bool> PushEntityByClientIdAsync<T>(T data, string externalId, string entityType, string clientId, CancellationToken cancellationToken = default) where T : class;

    /// <summary>
    /// Push/Update entities in bulk to DataHub
    /// </summary>
    Task<bool> PushEntitiesBulkAsync(List<EnrichedEntity> enrichedEntities, Guid canonicalizerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Push/Update entities in bulk to DataHub with retry logic
    /// </summary>
    /// <param name="enrichedEntities">List of enriched entities to push</param>
    /// <param name="batch">Migration batch information</param>
    /// <param name="canonicalizerId">Canonicalizer identifier</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Bulk push response with detailed success/failure information</returns>
    Task<BulkDataHubResponse?> PushEntitiesBulkWithRetryAsync(List<EnrichedEntity> enrichedEntities, migration_batches batch, Guid canonicalizerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Bulk patch entities - update additionalDetails field with delta changes
    /// </summary>
    Task<BulkPatchResponse?> BulkPatchEntitiesAsync(BulkPatchRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Execute a GraphQL query against DataHub
    /// </summary>
    Task<GraphQLResponse<T>> ExecuteGraphQLQueryAsync<T>(GraphQLRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Search for persons using GraphQL with flexible filtering
    /// </summary>
    Task<PersonsV1Result?> SearchPersonsAsync(
        PersonV1Filter filter,
PersonV1SortField sortField = PersonV1SortField.FIRST_NAME,
      SortDirection sortDirection = SortDirection.ASC,
        bool includeTotalCount = true,
        int? maxResults = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Find person by external key and client ID using GraphQL
    /// </summary>
    Task<PersonV1Item?> FindPersonByExternalKeyAsync(
        PersonDataHubModel personDetails,
        string clientId,
        CancellationToken cancellationToken = default);


    /// <summary>
    /// get transaction details by transactionId key
    /// </summary>
    /// <param name="transactionId"></param>
    /// <returns></returns>
    Task<TransactionResponse?> GetTransactionByIdAsync(
        Guid transactionId,
        CancellationToken cancellationToken = default);

}
