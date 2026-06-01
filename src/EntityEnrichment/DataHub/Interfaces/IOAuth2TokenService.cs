using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.EntityEnrichment.DataHub.Interfaces;

public interface IOAuth2TokenService
{
    Task<AuthToken> GetAccessTokenAsync(bool forClientService = false);
}
