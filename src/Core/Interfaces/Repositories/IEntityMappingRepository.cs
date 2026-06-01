using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.Core.Interfaces.Repositories;

/// <summary>
/// Repository for managing entity-to-DataHub ID mappings
/// Supports 30 entity types with duplicate detection for Person entities
/// </summary>
public interface IEntityMappingRepository
{
    Task<List<Guid>?> GetDistinctTransactionIdsAsync();

    /// <summary>
    /// Inserts or updates entity mapping
    /// </summary>
    Task InsertOrUpdateMappingAsync(string entityName, string externalId, Guid? dataHubId, Guid mdpClientGuid, Guid? transactionId);


    /// <summary>
    /// Checks if a given externalId exists in the database and returns the DataHub ID if found.
    /// </summary>
    /// <param name="externalId">The External Id to check</param>
    /// <param name="entityName">The entity name</param>
    /// <returns>DataHub ID if found, otherwise null</returns>
    Task<Guid?> GetDataHubIdAsync(string entityName, string externalId);

    /// <summary>
    /// Inserts or updates a mapping record in the database.
    /// </summary>
    /// <param name="externalId">The external ID</param>
    /// <param name="dataHubId">The DataHub ID</param>
    /// <param name="data">The person data model</param>
    /// <param name="isDuplicate">Whether this record is a duplicate</param>
    Task InsertOrUpdatePersonMappingAsync(string externalId, Guid? dataHubId, PersonDataHubModel data, Guid mdpClientGuid, bool isDuplicate = false);
}
