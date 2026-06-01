using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Core.Interfaces.Processing;

/// <summary>
/// Interface for processing and enriching entities
/// </summary>
public interface IEntityProcessor
{
    /// <summary>
    /// The entity type this processor handles
    /// </summary>
    string EntityType { get; }

    /// <summary>
    /// Process and enrich a migration record (legacy method - pushes to DataHub individually)
    /// </summary>
    Task ProcessAsync(MigrationRecord record, CancellationToken cancellationToken = default);

    /// <summary>
    /// Process and enrich a migration record, returning the enriched data for bulk processing
    /// </summary>
    Task<EnrichedEntity?> EnrichAsync(MigrationRecord record, CancellationToken cancellationToken = default);
}
