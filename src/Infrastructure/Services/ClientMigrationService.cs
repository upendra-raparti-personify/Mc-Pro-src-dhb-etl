using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using System.Data;
using MySqlConnector;
using Dapper;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.EntityEnrichment.DataHub.Interfaces;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Extraction.Extractors;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
namespace MCProHistoryMigration.Infrastructure.Services;

public class ClientMigrationService : IClientMigrationService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOAuth2TokenService _tokenService;
    private readonly ClientOptions _options;
    private readonly ILogger<ClientMigrationService> _logger;
    private readonly string _migrationDBConnectionString;
    private readonly ProductConfig _productConfig;
    private readonly ClientExtractor _clientExtractor;

    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public ClientMigrationService(
        IHttpClientFactory httpClientFactory,
        IOAuth2TokenService tokenService,
        IOptions<ClientOptions> options,
        IConfiguration configuration,
        ILogger<ClientMigrationService> logger,
        ProductConfig productConfig,
        ClientExtractor clientExtractor)
    {
        _httpClientFactory = httpClientFactory;
        _tokenService = tokenService;
        _options = options.Value;
        _logger = logger;
        _migrationDBConnectionString = configuration.GetConnectionString("MigrationDatabase")!;
        _productConfig = productConfig;
        _clientExtractor = clientExtractor;
    }

    public async Task<string?> GetClientIdByName(string name, string env, CancellationToken ct)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("ClientsApi");
            if (client.BaseAddress == null && !string.IsNullOrWhiteSpace(_options.BaseUrl))
            {
                client.BaseAddress = new Uri(_options.BaseUrl.TrimEnd('/') + "/");
            }

            var token = await _tokenService.GetAccessTokenAsync(forClientService: true);
            client.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(token.AuthorizationHeaderValue);
            client.DefaultRequestHeaders.Remove("X-Env-Type");
            var envHeader = string.IsNullOrWhiteSpace(env) ? _options.EnvType : env;
            if (!string.IsNullOrWhiteSpace(envHeader))
            {
                client.DefaultRequestHeaders.Add("X-Env-Type", envHeader);
            }

            var baseAddr = client.BaseAddress ?? new Uri(_options.BaseUrl.TrimEnd('/') + "/");
            var uri = new Uri(baseAddr, $"v1/clients?size=10&name={Uri.EscapeDataString(name)}");
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using var res = await client.SendAsync(req, ct);
            res.EnsureSuccessStatusCode();

            using var stream = await res.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array && content.GetArrayLength() > 0)
            {
                var first = content[0];
                if (first.TryGetProperty("id", out var idProp))
                {
                    var id = idProp.GetString();
                    _logger.LogInformation("GET clients found existing id for {Name}: {Id}", name, id);
                    return id;
                }
            }
            _logger.LogInformation("GET clients missed for {Name}", name);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error calling ClientsApi GET for {Name}", name);
            throw;
        }
    }

    public async Task<string?> CreateClientAsync(string name, string env, IEnumerable<string> additionalUniqueIds, CancellationToken ct)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("ClientsApi");
            if (client.BaseAddress == null && !string.IsNullOrWhiteSpace(_options.BaseUrl))
            {
                client.BaseAddress = new Uri(_options.BaseUrl.TrimEnd('/') + "/");
            }
            var token = await _tokenService.GetAccessTokenAsync(forClientService: true);
            client.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(token.AuthorizationHeaderValue);
            client.DefaultRequestHeaders.Remove("X-Env-Type");
            var envHeader = string.IsNullOrWhiteSpace(env) ? _options.EnvType : env;
            if (!string.IsNullOrWhiteSpace(envHeader))
            {
                client.DefaultRequestHeaders.Add("X-Env-Type", envHeader);
            }

            var body = new
            {
                name,
                additionalUniqueIds = additionalUniqueIds.ToArray(),
                active = true,
                environmentType = envHeader,
                metadata = new { }
            };

            var json = JsonSerializer.Serialize(body, _jsonOptions);
            var baseAddr = client.BaseAddress ?? new Uri(_options.BaseUrl.TrimEnd('/') + "/");
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddr, "v1/clients"))
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

            using var res = await client.SendAsync(req, ct);
            if (res.StatusCode == HttpStatusCode.OK || res.StatusCode == HttpStatusCode.Created)
            {
                using var stream = await res.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (doc.RootElement.TryGetProperty("id", out var idProp))
                {
                    var id = idProp.GetString();
                    _logger.LogInformation("POST clients created id for {Name}: {Id}", name, id);
                    return id;
                }
            }
            res.EnsureSuccessStatusCode();
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error calling ClientsApi POST for {Name}", name);
            throw;
        }
    }

    public async Task<ClientOperationResult> SyncAllClientsAsync(string env, CancellationToken ct)
    {
        try
        {
            using var conn = new MySqlConnection(_migrationDBConnectionString);
            await conn.OpenAsync(ct);
            var concurrency = 6;
            var semaphore = new SemaphoreSlim(concurrency);
            var running = new List<Task>(capacity: concurrency * 2);

            _logger.LogInformation("Starting client migrate (streaming) for clients");

            int processed = 0, failed = 0, created = 0, existing = 0, skipped = 0;

            var sql = "SELECT int_clientID AS IntclientId, txt_clientName AS TxtclientName " +
                "FROM dbo.client_info WITH (NOLOCK) ORDER BY int_clientID";
            var clients = await conn.QueryAsync<(int IntclientId, string? TxtclientName)>(
                new CommandDefinition(
                    sql,
                    cancellationToken: ct));
            foreach (var s in clients)
            {
                await semaphore.WaitAsync(ct);
                var task = Task.Run(async () =>
                {
                    try
                    {
                        var clientId = s.IntclientId;
                        var name = s.TxtclientName ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            _logger.LogWarning("Skipping client {clientId} with empty name", clientId);
                            Interlocked.Increment(ref skipped);
                            return;
                        }

                        Interlocked.Increment(ref processed);
                        var id = await GetClientIdByName(name, env, ct);
                        if (id == null)
                        {
                            id = await CreateClientAsync(name, env, new[] { clientId.ToString() }, ct);
                            if (id != null)
                            {
                                Interlocked.Increment(ref created);
                            }
                        }
                        else
                        {
                            Interlocked.Increment(ref existing);
                        }

                        if (id != null)
                        {
                            await UpsertClientConfigAsync(conn, clientId, id, ct);
                        }
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref failed);
                        _logger.LogError(ex, "Error migrating client for client {clientId}", s.IntclientId);
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                }, ct);

                running.Add(task);

                if (running.Count >= concurrency * 2)
                {
                    var completed = await Task.WhenAny(running);
                    running.Remove(completed);
                }
            }
            await Task.WhenAll(running);
            _logger.LogInformation("Completed client migrate for all clients");

            return new ClientOperationResult
            {
                Success = failed == 0,
                StatusCode = failed == 0 ? (int)System.Net.HttpStatusCode.OK : (int)System.Net.HttpStatusCode.PartialContent,
                ProcessedCount = processed,
                FailureCount = failed,
                CreatedCount = created,
                ExistingCount = existing,
                SkippedCount = skipped
            };
        }
        catch (MySqlException ex)
        {
            _logger.LogError(ex, "Database error during bulk client migration");
            return ClientOperationResult.Failure(System.Net.HttpStatusCode.InternalServerError, "Database error while migrating clients.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error during bulk client migration");
            return ClientOperationResult.Failure(System.Net.HttpStatusCode.InternalServerError, "Unhandled error while migrating clients.");
        }
    }

    public async Task<ClientOperationResult> SyncClientByIdAsync(string env, int clientExternalId, CancellationToken ct)
    {
        _logger.LogInformation("Starting client migrate for single Client {clientExternalId}", clientExternalId);

        // Fetch client details from the aggregator API: GET /datahub/v1/client/{id}
        // with X-MC-Service-Id: {clientExternalId} header.
        ClientDataHubModel? apiRecord;
        try
        {
            apiRecord = await _clientExtractor.FetchRawByIdAsync(clientExternalId.ToString(), ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Aggregator API error fetching client for Client {clientExternalId}", clientExternalId);
            return ClientOperationResult.Failure(HttpStatusCode.BadGateway, "Aggregator API error fetching client details.");
        }

        if (apiRecord == null)
        {
            _logger.LogWarning("No client found in aggregator API for externalId={clientExternalId}", clientExternalId);
            return ClientOperationResult.NotFound($"No client found for id {clientExternalId}.");
        }

        // Read fields directly from the API response shape:
        // { clientId, externalId, data: { name, subdomain, url, isActive, createdOn, updatedOn, contactPersons } }
        var name = apiRecord?.Name;
        var subdomain = apiRecord?.Subdomain;
        var isActive = apiRecord?.IsActive ?? false;
        var externalId = clientExternalId.ToString();

        _logger.LogInformation(
            "Aggregator client: externalId={ExternalId} name={Name} subdomain={Subdomain} isActive={IsActive}",
            externalId, name, subdomain, isActive);

        if (string.IsNullOrWhiteSpace(name))
        {
            _logger.LogWarning("Skipping Client {clientExternalId} — name is empty in aggregator response", clientExternalId);
            return ClientOperationResult.BadRequest($"Client {clientExternalId} has empty name.");
        }

        try
        {
            var id = await GetClientIdByName(name, env, ct);
            var created = false;
            if (id == null)
            {
                id = await CreateClientAsync(name, env, [clientExternalId.ToString()], ct);
                created = id != null;
            }

            if (id == null)
            {
                _logger.LogError("Client id null after create for client {clientId}", clientExternalId);
                return ClientOperationResult.Failure(HttpStatusCode.BadGateway, "Client service returned no id.");
            }

            _logger.LogInformation("Checking integration for client {ClientId}", id);
            var integrationId = await SearchIntegrationAsync(id, env, ct);
            if (integrationId == null)
            {
                _logger.LogInformation("Creating integration for client {ClientId}", id);
                integrationId = await CreateIntegrationAsync(id, env, ct);
                if (integrationId == null)
                {
                    _logger.LogError("Failed to create integration for client {ClientId}", id);
                    return ClientOperationResult.Failure(HttpStatusCode.BadGateway, "Failed to create integration.");
                }
                _logger.LogInformation("Successfully created integration {IntegrationId} for client {ClientId}", integrationId, id);
            }
            else
            {
                _logger.LogInformation("Integration already exists for client {ClientId}: {IntegrationId}", id, integrationId);
            }

            try
            {
                using var conn = new MySqlConnection(_migrationDBConnectionString);
                await conn.OpenAsync(ct);
                await UpsertClientConfigAsync(conn, clientExternalId, id, ct);
            }
            catch (Exception dbEx)
            {
                _logger.LogError(dbEx, "Error upserting client config for client {clientId}", clientExternalId);
                return ClientOperationResult.Failure(HttpStatusCode.InternalServerError, "Database error while linking client id.");
            }

            _logger.LogInformation("Completed client migrate for client {clientId}", clientExternalId);
            return created ? ClientOperationResult.Created(id) : ClientOperationResult.Ok(id);
        }
        catch (Exception apiEx)
        {
            _logger.LogError(apiEx, "Error calling DataHub client API for client {clientId}", clientExternalId);
            return ClientOperationResult.Failure(HttpStatusCode.BadGateway, "Client API error.");
        }
    }

    private async Task UpsertClientConfigAsync(IDbConnection conn, int clientId, string mdpClientId, CancellationToken ct)
    {
        try
        {
            // MySQL upsert — requires a UNIQUE constraint on intClientID_fk.
            // On insert: set all columns with sensible defaults.
            // On duplicate: update only the fields that can change after initial creation.
            const string sql = @"
                INSERT INTO tblMDPClientConfig (
                    intClientID_fk,
                    strMDPClientId,
                    blnHistoryRecordLoaded,
                    blnLiveIntegration,
                    blnMemberPortalIntegration,
                    blnEnabled,
                    datCreated,
                    datModified,
                    CreatedBy,
                    ModifiedBy
                ) VALUES (
                    @intClientId,
                    @strMdpClientId,
                    0,
                    0,
                    0,
                    1,
                    UTC_TIMESTAMP(),
                    UTC_TIMESTAMP(),
                    @ServiceName,
                    @ServiceName
                )
                ON DUPLICATE KEY UPDATE
                    strMDPClientId = IF(strMDPClientId = @strMdpClientId, strMDPClientId, @strMdpClientId),
                    blnEnabled     = 1,
                    datModified    = UTC_TIMESTAMP(),
                    ModifiedBy     = @ServiceName";

            await conn.ExecuteAsync(new CommandDefinition(
                sql,
                new { intClientId = clientId, strMdpClientId = mdpClientId, ServiceName = "ClientMigrationService" },
                cancellationToken: ct));

            _logger.LogInformation("Upserted TblMDPClientConfig for client {clientId} -> {ClientId}", clientId, mdpClientId);
        }
        catch (MySqlException ex)
        {
            _logger.LogError(ex, "SQL error upserting TblMDPClientConfig for client {clientId} and MDP client {ClientId}", clientId, mdpClientId);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error upserting TblMDPClientConfig for client {clientId} and MDP client {ClientId}", clientId, mdpClientId);
            throw;
        }
    }

    public async Task<string?> SearchIntegrationAsync(string clientId, string env, CancellationToken ct)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("ClientsApi");
            if (client.BaseAddress == null && !string.IsNullOrWhiteSpace(_options.BaseUrl))
            {
                client.BaseAddress = new Uri(_options.BaseUrl.TrimEnd('/') + "/");
            }

            var token = await _tokenService.GetAccessTokenAsync(forClientService: true);
            client.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(token.AuthorizationHeaderValue);
            client.DefaultRequestHeaders.Remove("X-Env-Type");
            var envHeader = string.IsNullOrWhiteSpace(env) ? _options.EnvType : env;
            if (!string.IsNullOrWhiteSpace(envHeader))
            {
                client.DefaultRequestHeaders.Add("X-Env-Type", envHeader);
            }

            var searchPayload = new
            {
                clientId,
                productId = _productConfig.ProductId,
                includeInactive = false,
                page = 0,
                size = 1
            };

            var json = JsonSerializer.Serialize(searchPayload, _jsonOptions);
            var baseAddr = client.BaseAddress ?? new Uri(_options.BaseUrl.TrimEnd('/') + "/");
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddr, "v1/integrations/search"))
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

            using var res = await client.SendAsync(req, ct);
            res.EnsureSuccessStatusCode();

            using var stream = await res.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array && content.GetArrayLength() > 0)
            {
                var first = content[0];
                if (first.TryGetProperty("id", out var idProp))
                {
                    var id = idProp.GetString();
                    _logger.LogInformation("Found existing integration for client {ClientId}, product {ProductId}: {IntegrationId}",
                        clientId, _productConfig.ProductId, id);
                    return id;
                }
            }
            _logger.LogInformation("No integration found for client {ClientId}, product {ProductId}", clientId, _productConfig.ProductId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching integration for client {ClientId}, product {ProductId}", clientId, _productConfig.ProductId);
            throw;
        }
    }

    public async Task<string?> CreateIntegrationAsync(string clientId, string env, CancellationToken ct)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("ClientsApi");
            if (client.BaseAddress == null && !string.IsNullOrWhiteSpace(_options.BaseUrl))
            {
                client.BaseAddress = new Uri(_options.BaseUrl.TrimEnd('/') + "/");
            }

            var token = await _tokenService.GetAccessTokenAsync(forClientService: true);
            client.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(token.AuthorizationHeaderValue);
            client.DefaultRequestHeaders.Remove("X-Env-Type");
            var envHeader = string.IsNullOrWhiteSpace(env) ? _options.EnvType : env;
            if (!string.IsNullOrWhiteSpace(envHeader))
            {
                client.DefaultRequestHeaders.Add("X-Env-Type", envHeader);
            }

            var integrationPayload = new
            {
                clientId,
                productId = _productConfig.ProductId,
                active = true,
                metadata = new
                {
                    created_by = "Client Migration Service"
                }
            };

            var json = JsonSerializer.Serialize(integrationPayload, _jsonOptions);
            var baseAddr = client.BaseAddress ?? new Uri(_options.BaseUrl.TrimEnd('/') + "/");
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(baseAddr, "v1/integrations"))
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

            using var res = await client.SendAsync(req, ct);
            if (res.StatusCode == HttpStatusCode.OK || res.StatusCode == HttpStatusCode.Created)
            {
                using var stream = await res.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (doc.RootElement.TryGetProperty("id", out var idProp))
                {
                    var id = idProp.GetString();
                    _logger.LogInformation("Created integration for client {ClientId}, product {ProductId}: {IntegrationId}",
                        clientId, _productConfig.ProductId, id);
                    return id;
                }
            }
            res.EnsureSuccessStatusCode();
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating integration for client {ClientId}, product {ProductId}", clientId, _productConfig.ProductId);
            throw;
        }
    }
}