using MCProHistoryMigration.Core.Models;

namespace MCProHistoryMigration.Core.Interfaces;

public interface IClientMigrationService
{
    Task<ClientOperationResult> SyncAllClientsAsync(string env, CancellationToken ct);
    Task<ClientOperationResult> SyncClientByIdAsync(string env, int clientId, CancellationToken ct);
}