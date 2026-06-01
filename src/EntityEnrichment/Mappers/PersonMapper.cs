using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.EntityEnrichment.Mappers;

/// <summary>
/// Mapper for transforming PersonDataHubModel to PersonV1 DataHub format.
/// Handles field mappings including ProfileImageUrl, ViewProfileUrl, Address.IsPrimary, and DataHub ID caching.
/// </summary>
public static class PersonMapper
{
    /// <summary>
    /// Retrieves person DataHub ID from cache or fetches from DataHub API with automatic duplicate detection.
    /// </summary>
    /// <param name="repository">Migration repository for database access</param>
    /// <param name="dataHubService">DataHub service for API calls</param>
    /// <param name="productId">Product ID (GUID)</param>
    /// <param name="mdpClientId">MDP Client ID (GUID)</param>
    /// <param name="externalKey">External key (e.g., ExternalId as string)</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>DataHub ID if found; otherwise null</returns>
    /// <remarks>
    /// Flow: Cache lookup -> API fetch -> Duplicate detection -> Database upsert.
    /// Sets IsDuplicate=true if the DataHub ID already exists for a different external key.
    /// </remarks>
    public static async Task<Guid?> GetPersonDataHubIdAsync(
        IMigrationRepository repository,
        IDataHubService dataHubService,
        Guid productId,
        Guid mdpClientId,
        string externalKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(dataHubService);

        if (string.IsNullOrWhiteSpace(externalKey))
            return null;

        // Check cache for existing mapping
        var cachedDataHubId = await repository.GetPersonDataHubIdAsync(
            productId,
            mdpClientId,
            externalKey,
            cancellationToken);

        if (cachedDataHubId.HasValue)
            return cachedDataHubId.Value;

        // Fetch from DataHub API
        var entity = await dataHubService.GetEntityWithRetryAsync(
            externalKey,
            EntityTypeConstants.Person,
            mdpClientId.ToString(),
            cancellationToken);

        if (entity == null || !Guid.TryParse(entity.EntityRecordId, out var fetchedDataHubId))
            return null;

        // Detect duplicates and persist mapping
        var isDuplicate = await IsDuplicateDataHubIdAsync(
            repository,
            productId,
            mdpClientId,
            fetchedDataHubId,
            cancellationToken);

        await PersistPersonMappingAsync(
            repository,
            productId,
            mdpClientId,
            externalKey,
            fetchedDataHubId,
            isDuplicate,
            cancellationToken);

        return fetchedDataHubId;
    }



    #region Private Helper Methods

    /// <summary>
    /// Checks if the DataHub ID already exists for a different external key (duplicate detection).
    /// </summary>
    private static async Task<bool> IsDuplicateDataHubIdAsync(
        IMigrationRepository repository,
        Guid productId,
        Guid mdpClientId,
        Guid dataHubId,
        CancellationToken cancellationToken)
    {
        var existingMappingCount = await repository.GetPersonCountByDataHubIDAsync(
            productId,
            dataHubId,
            cancellationToken);

        return existingMappingCount > 0;
    }

    /// <summary>
    /// Persists person mapping to database with duplicate flag.
    /// </summary>
    private static async Task PersistPersonMappingAsync(
        IMigrationRepository repository,
        Guid productId,
        Guid mdpClientId,
        string externalKey,
        Guid dataHubId,
        bool isDuplicate,
        CancellationToken cancellationToken)
    {
        var mapping = new PersonDataHubIdMapping
        {
            DataHubId = dataHubId,
            ProductId = productId,
            MdpClientId = mdpClientId,
            ExternalKey = externalKey,
            IsDuplicate = isDuplicate,
            CreatedOn = DateTime.UtcNow
        };

        await repository.UpsertPersonMappingAsync(mapping, cancellationToken);
    }

    #endregion
}
