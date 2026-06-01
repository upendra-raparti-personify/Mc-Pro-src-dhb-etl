using Refit;
using MCProHistoryMigration.Core.Models.Datahub;

namespace MCProHistoryMigration.EntityEnrichment.DataHub.Interfaces;

/// <summary>
/// Refit interface for DataHub Ingest/POST API
/// Uses gatewayingest.useast1.dev.data.momentivesoftware.com
/// </summary>
public interface IDataHubApi
{
    /// <summary>
    /// Push/Update entity to DataHub
    /// </summary>
    [Post("/api/v1/entities")]
    Task<ApiResponse<DataHubEntity>> PushEntityAsync(
        [Header("Authorization")] string authorization,
        [Header("X-Env-Type")] string clientEnv,
        [Body] DataHubRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Push/Update entities in bulk to DataHub
    /// </summary>
    [Post("/api/v1/entities/bulk")]
    Task<ApiResponse<BulkDataHubResponse>> PushEntitiesBulkAsync(
        [Header("Authorization")] string authorization,
        [Header("X-Env-Type")] string clientEnv,
        [Body] BulkDataHubRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bulk patch entities - update additionalDetails field
    /// URL: /api/v1/entities/bulk/patch
    /// </summary>
    [Post("/api/v1/entities/bulk/patch")]
    Task<ApiResponse<BulkPatchResponse>> BulkPatchEntitiesAsync(
        [Header("Authorization")] string authorization,
        [Header("X-Env-Type")] string clientEnv,
        [Body] BulkPatchRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// get transaction details by transactionId key
    /// </summary>
    /// <param name="transactionId"></param>
    /// <returns></returns>
    [Get("/api/v1/transactions/{transactionId}")]
    Task<HttpResponseMessage> GetTransactionByIdAsync(
        Guid transactionId,
        [Header("Authorization")] string authorization);
}
