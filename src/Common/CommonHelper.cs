using Dapper;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using Microsoft.Extensions.Caching.Memory;
using MySqlConnector;

namespace MCProHistoryMigration.Common
{
    /// <summary>
    /// Helper class for retrieving DataHub IDs with caching and fallback to DataHub API
    /// </summary>
    public class CommonHelper
    {
        private readonly IEntityMappingRepository _entityMappingRepository;
        private readonly ILogger<CommonHelper> _logger;
        private readonly IDataHubService _dataHubService;
        private readonly IMemoryCache _cache;
        private readonly string? _sourceConnectionString;
        private static readonly TimeSpan MdpClientCacheDuration = TimeSpan.FromHours(24);

        protected CommonHelper() { } // For mocking/testing

        public CommonHelper(
            IDataHubService dataHubService,
            IEntityMappingRepository entityMappingRepository,
            ILogger<CommonHelper> logger,
            IMemoryCache cache,
            IConfiguration configuration)
        {
            _dataHubService = dataHubService ?? throw new ArgumentNullException(nameof(dataHubService));
            _entityMappingRepository = entityMappingRepository ?? throw new ArgumentNullException(nameof(entityMappingRepository));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
            // MigrationDatabase is optional — source data is now fetched via API.
            // When not configured, GetMdpClientGuidAsync returns Guid.Empty (same as a DB miss).
            _sourceConnectionString = configuration.GetConnectionString("MigrationDatabase");
        }

        /// <summary>
        /// Get list of distinct transaction IDs from the local cache/database. This is used to determine which transaction data needs to be processed and migrated.
        /// </summary>
        /// <returns></returns>
        public virtual async Task<List<Guid>?> GetDistinctTransactionIdsAsync()
        {
            try
            {
                _logger.LogDebug(
                    "Getting list of transaction IDs to process get the datahub Ids");

                // First check local cache/database
                return await _entityMappingRepository.GetDistinctTransactionIdsAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "SQL error while getting list of distinct transaction id from database"
                    );
                return null;
            }
        }

        /// <summary>
        /// Gets DataHub ID for a given external ID. First checks local cache, then queries DataHub API
        /// </summary>
        /// <param name="entityType">The entity type (Person, Invoice, Order, etc.)</param>
        /// <param name="externalId">The external ID from source system</param>
        /// <param name="clientId">The client ID</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>DataHub ID if found, otherwise Guid.Empty</returns>
        public virtual async Task<string?> GetDataHubIdAsync(
            string entityType,
            string externalId,
            string clientId,
            CancellationToken cancellationToken = default)
        {
            try
            {
                _logger.LogDebug(
                    "Getting DataHub ID for {EntityType} - ExternalId: {ExternalId}, ClientId: {ClientId}",
                    entityType, externalId, clientId);

                // First check local cache/database
                var cachedDataHubId = await _entityMappingRepository.GetDataHubIdAsync(entityType, externalId);
                if (cachedDataHubId.HasValue && cachedDataHubId.Value != Guid.Empty)
                {
                    _logger.LogDebug(
                        "Found cached DataHub ID for {EntityType} - ExternalId: {ExternalId} -> DataHubId: {DataHubId}",
                        entityType, externalId, cachedDataHubId.Value);
                    return cachedDataHubId.Value.ToString();
                }

                // If not in cache, query DataHub API
                _logger.LogDebug(
                    "DataHub ID not found in cache, querying DataHub API for {EntityType} - ExternalId: {ExternalId}",
                    entityType, externalId);

                var entity = await _dataHubService.GetEntityWithRetryAsync(
                    externalId.ToString(),
                    entityType,
                    clientId,
                    cancellationToken);

                if (entity != null && !string.IsNullOrWhiteSpace(entity.EntityRecordId))
                {
                    _logger.LogInformation(
                        "Found entity in DataHub for {EntityType} - ExternalId: {ExternalId} -> DataHubId: {DataHubId}",
                        entityType, externalId, entity.EntityRecordId);

                    // Cache the mapping for future use
                    if (!Guid.TryParse(clientId, out var clientGuid) || clientGuid == Guid.Empty)
                    {
                        _logger.LogWarning(
                            "GetDataHubIdAsync: clientId '{ClientId}' is not a valid GUID — mapping cache update skipped for {EntityType}/{ExternalId}",
                            clientId, entityType, externalId);
                    }
                    else
                    {
                        await _entityMappingRepository.InsertOrUpdateMappingAsync(
                            entityType,
                            externalId,
                            Guid.Parse(entity.EntityRecordId),
                            clientGuid,
                            transactionId: null);
                    }

                    return entity.EntityRecordId;
                }

                _logger.LogWarning(
                    "DataHub ID not found for {EntityType} - ExternalId: {ExternalId}",
                    entityType, externalId);

                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Error getting DataHub ID for {EntityType} - ExternalId: {ExternalId}",
                    entityType, externalId);
                return null;
            }
        }

        /// <summary>
        /// Get MDP Client GUID from cache or database by Client ID
        /// Uses MigrationDatabase connection string (SQL Server)
        /// Results are cached for 24 hours to avoid repeated database calls
        /// </summary>
        /// <param name="clientId">Client ID (intClientID_fk)</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>MDP Client GUID if found, otherwise Guid.Empty</returns>
        public virtual async Task<Guid> GetMdpClientGuidAsync(string clientId, CancellationToken cancellationToken = default)
        {
            try
            {
                // Check cache first
                var cacheKey = $"MdpClient_{clientId}";
                if (_cache.TryGetValue(cacheKey, out Guid cachedGuid))
                {
                    _logger.LogDebug(
                        "Retrieved MDP Client GUID from cache for ClientId: {ClientId} -> {MdpClientGuid}",
                        clientId, cachedGuid);
                    return cachedGuid;
                }

                // Query database if not in cache
                if (string.IsNullOrEmpty(_sourceConnectionString))
                {
                    _logger.LogDebug("MigrationDatabase not configured; returning Guid.Empty for ClientId: {ClientId}", clientId);
                    return Guid.Empty;
                }

                _logger.LogDebug("Cache miss for MDP Client GUID. Querying database for ClientId: {ClientId}", clientId);

                using var connection = new MySqlConnection(_sourceConnectionString);
                await connection.OpenAsync(cancellationToken);

                var sql = @"SELECT strMDPClientId FROM tblMDPClientConfig
                            WHERE CAST(intClientID_fk AS CHAR) = @ClientId";

                var mdpClientIdStr = await connection.QueryFirstOrDefaultAsync<string?>(
                    sql,
                    new { ClientId = clientId });

                if (!string.IsNullOrEmpty(mdpClientIdStr) && Guid.TryParse(mdpClientIdStr, out var guid))
                {
                    // Store in cache for 24 hours
                    var cacheOptions = new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = MdpClientCacheDuration,
                        Priority = CacheItemPriority.Normal
                    };

                    _cache.Set(cacheKey, guid, cacheOptions);

                    _logger.LogInformation(
                        "Retrieved and cached MDP Client GUID for ClientId: {ClientId} -> {MdpClientGuid}",
                        clientId, guid);

                    return guid;
                }

                _logger.LogWarning(
                    "MDP Client ID not found or invalid for ClientId: {ClientId}",
                    clientId);

                return Guid.Empty;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching MDP Client GUID for ClientId: {ClientId}", clientId);
                return Guid.Empty;
            }
        }

        public virtual async Task InsertOrUpdatePersonMappingAsync(string externalId, Guid? deDupPersonDataHubId, PersonDataHubModel entity, bool isDuplicate = false)
        {
            // Prefer MdpClientId (already a resolved Guid) — fall back to ClientId lookup only if needed.
            Guid mdpClientId = entity.MdpClientId != Guid.Empty ? entity.MdpClientId
                             : await GetMdpClientGuidAsync(entity.ClientId?.ToString() ?? string.Empty);

            if (mdpClientId == Guid.Empty)
            {
                _logger.LogWarning(
                    "InsertOrUpdatePersonMappingAsync: MDP Client GUID could not be resolved for ClientId '{ClientId}' — skipping mapping insert for ExternalId {ExternalId}",
                    entity.ClientId, externalId);
                return;
            }
            await _entityMappingRepository.InsertOrUpdatePersonMappingAsync(externalId, deDupPersonDataHubId, entity, mdpClientId, isDuplicate);
        }

        /// <summary>
        /// Deserializes raw entity data (string or boxed object) into the requested type.
        /// Uses case-insensitive property matching so JSON from both API responses and
        /// stored RawData round-trips correctly regardless of casing.
        /// Returns null and logs a warning on failure instead of throwing.
        /// </summary>
        public T? DeserializeEntity<T>(object? rawData) where T : class
        {
            if (rawData == null) return null;

            try
            {
                var json = rawData is string str
                    ? str
                    : System.Text.Json.JsonSerializer.Serialize(rawData, _jsonOptions);

                return System.Text.Json.JsonSerializer.Deserialize<T>(json, _jsonOptions);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to deserialize {Type} from raw data", typeof(T).Name);
                return null;
            }
        }

        private static readonly System.Text.Json.JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };
    }
}
