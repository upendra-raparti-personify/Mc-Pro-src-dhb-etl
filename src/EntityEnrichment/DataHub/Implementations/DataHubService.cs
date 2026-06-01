using Microsoft.Extensions.Options;

using Polly;
using Polly.Retry;
using Refit;
using System.Text.Json;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Models.Datahub;
using MCProHistoryMigration.Core.Models.Datahub.GraphQL;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.EntityEnrichment.DataHub.GraphQL;
using MCProHistoryMigration.EntityEnrichment.DataHub.Interfaces;
using MCProHistoryMigration.Infrastructure.Configuration;
using HttpStatusCode = System.Net.HttpStatusCode;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.EntityEnrichment.DataHub.Implementations;

/// <summary>
/// Service for interacting with DataHub API
/// </summary>
public class DataHubService : IDataHubService
{
    private readonly IDataHubApi _dataHubApi;
    private readonly IDataHubQueryApi _dataHubQueryApi;  // Fixed: Changed from IDataHubApi to IDataHubQueryApi
    private readonly IDataHubRequestBuilder _requestBuilder;
    private readonly DataHubOptions _options;
    private readonly ILogger<DataHubService> _logger;
    private readonly AsyncRetryPolicy _retryPolicy;
    private readonly IOAuth2TokenService _tokenService;
    private readonly INotFoundEntityCache _notFoundCache;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new MergeStatusJsonConverter() }
    };

    // Token cache - avoids a round-trip to the token endpoint on every API call and every retry attempt.
    // Uses a 55-minute TTL (conservative for standard 60-minute OAuth2 tokens).
    // SemaphoreSlim(1,1) prevents stampede when many concurrent callers hit an expired token.
    private string? _cachedAuthHeader;
    private DateTime _tokenCacheExpiry = DateTime.MinValue;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    private async Task<string> GetCachedAuthHeaderAsync()
    {
        // Fast path - valid cached token, no lock needed
        if (_cachedAuthHeader != null && DateTime.UtcNow < _tokenCacheExpiry)
            return _cachedAuthHeader;

        await _tokenLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // Double-check after acquiring the lock (another thread may have refreshed already)
            if (_cachedAuthHeader != null && DateTime.UtcNow < _tokenCacheExpiry)
                return _cachedAuthHeader;

            var token = await _tokenService.GetAccessTokenAsync().ConfigureAwait(false);
            _cachedAuthHeader = token.AuthorizationHeaderValue;
            _tokenCacheExpiry = DateTime.UtcNow.AddMinutes(55);
            return _cachedAuthHeader;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    public DataHubService(
        IDataHubApi dataHubApi,
        IDataHubQueryApi dataHubQueryApi,
        IDataHubRequestBuilder requestBuilder,
        IOptions<DataHubOptions> options,
        ILogger<DataHubService> logger,
        IOAuth2TokenService tokenService,
        INotFoundEntityCache notFoundCache)
    {
        _dataHubApi = dataHubApi;
        _dataHubQueryApi = dataHubQueryApi;
        _requestBuilder = requestBuilder;
        _options = options.Value;
        _logger = logger;
        _tokenService = tokenService;
        _notFoundCache = notFoundCache;

        // Configure retry policy with exponential backoff
        // Don't retry on 404 - it just means the entity doesn't exist yet (expected for new migrations)
        _retryPolicy = Policy
            // Only handle transient exceptions (network failures, timeouts, 5xx, 429)
            .Handle<Exception>(ex => IsTransient(ex))
            .WaitAndRetryAsync(
                retryCount: _options.RetryAttempts,
                sleepDurationProvider: retryAttempt =>
                {
                    var delayIndex = Math.Min(retryAttempt - 1, _options.RetryDelays.Length - 1);
                    return TimeSpan.FromSeconds(_options.RetryDelays[delayIndex]);
                },
                onRetry: (exception, timespan, retryCount, context) =>
                {
                    var entityType = context.GetValueOrDefault("EntityType", "Unknown");
                    var batchId = context.GetValueOrDefault("BatchID", "Unknown");

                    _logger.LogWarning(exception,
                        "Retry attempt {RetryCount} for batch {BatchID} of type {EntityType}. Delaying {Delay}s",
                        retryCount, batchId, entityType, timespan.TotalSeconds);
                });
    }

    private static bool IsTransient(Exception ex)
    {
        if (ex is ApiException apiEx)
        {
            // Don't treat 4xx (except 429) as transient. Retry on 5xx and TooManyRequests.
            var status = apiEx.StatusCode;
            if (status == System.Net.HttpStatusCode.NotFound)
                return false;
            if (status == System.Net.HttpStatusCode.TooManyRequests)
                return true;
            if ((int)status >= 500)
                return true;
            return false;
        }

        // Network issues or timeouts
        if (ex is HttpRequestException)
            return true;
        if (ex is OperationCanceledException)
            return true;

        return false;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Now delegates to <see cref="GetEntityWithRetryAsync"/> so all callers automatically
    /// get exponential-backoff retry on transient failures. The separate no-retry code path
    /// has been removed to eliminate the silent-failure divergence between the two variants.
    /// </remarks>
    public Task<DataHubEntity?> GetEntityAsync(
        string externalId,
        string entityType,
        string clientId,
        CancellationToken cancellationToken = default)
        => GetEntityWithRetryAsync(externalId, entityType, clientId, cancellationToken);

    public async Task<DataHubEntity?> GetEntityWithRetryAsync(
        string externalId,
        string entityType,
        string clientId,
        CancellationToken cancellationToken = default)
    {
        // Fast-path: skip the HTTP round-trip if we already received a 404 for this key
        // within the last 5 minutes. Eliminates redundant GETs when multiple records in the
        // same batch reference the same parent (e.g. many Memberships ? same Product).
        if (_notFoundCache.IsNotFound(entityType, externalId, clientId))
        {
            _logger.LogDebug(
                "Not-found cache hit - skipping DataHub GET for {EntityType}/{ExternalId}",
                entityType, externalId);
            return null;
        }

        try
        {
            _logger.LogInformation(
                "Getting entity from DataHub with retry - Type: {EntityType}, ExternalId: {ExternalId}, ClientId: {ClientId}",
                entityType, externalId, clientId);

            var context = new Context($"{entityType}_{externalId}_{clientId}")
            {
                ["EntityType"] = entityType,
                ["ExternalId"] = externalId,
                ["ClientId"] = clientId
            };

            var result = await _retryPolicy.ExecuteAsync(async (ctx) =>
            {
                var authHeader = await GetCachedAuthHeaderAsync();

                // Use _dataHubQueryApi (query gateway) with authorization header
                return await _dataHubQueryApi.GetEntityAsync(
                    authHeader,      // Authorization header
                    entityType,
                    _options.ProductId,
                    externalId,
                    clientId,
                    cancellationToken);
            }, context);

            if (result != null)
            {
                _logger.LogInformation(
                    "Successfully retrieved entity from DataHub with retry - Type: {EntityType}, ExternalId: {ExternalId}",
                    entityType, externalId);
            }
            else
            {
                _logger.LogWarning(
                    "Entity not found in DataHub after retries - Type: {EntityType}, ExternalId: {ExternalId}",
                    entityType, externalId);
            }

            return result;
        }
        catch (ApiException apiEx) when (apiEx.StatusCode == HttpStatusCode.NotFound)
        {
            _notFoundCache.MarkNotFound(entityType, externalId, clientId);
            _logger.LogError(
                "{EntityType} with ExternalId {ExternalId} not found in DataHub (404) — will be created on push.",
                entityType, externalId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Error getting entity from DataHub with retry - Type: {EntityType}, ExternalId: {ExternalId}",
                entityType, externalId);
            return null;
        }
    }

    public async Task<bool> PushEntityAsync<T>(
        T data,
        string externalId,
        string entityType,
        string clientId,
        CancellationToken cancellationToken = default) where T : class
    {
        try
        {
            _logger.LogInformation(
                "Pushing entity to DataHub - Type: {EntityType}, ExternalId: {ExternalId}, ClientId: {ClientId}",
                entityType, externalId, clientId);

            var request = _requestBuilder.Build(clientId, externalId, entityType, data);

            var context = new Context($"push_{entityType}_{externalId}_{clientId}")
            {
                ["EntityType"] = entityType,
                ["ExternalId"] = externalId,
                ["ClientId"] = clientId
            };

            var response = await _retryPolicy.ExecuteAsync(async (ctx, ct) =>
            {
                var authHeader = await GetCachedAuthHeaderAsync();
                return await _dataHubApi.PushEntityAsync(authHeader, _options.EnvType, request, ct);
            }, context, cancellationToken);

            _logger.LogInformation(
                "DataHub API Response - StatusCode: {StatusCode}, IsSuccess: {IsSuccess}, ReasonPhrase: {ReasonPhrase}",
                (int)response.StatusCode,
                response.IsSuccessStatusCode,
                response.ReasonPhrase ?? "N/A");

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation(
                    "Successfully pushed entity to DataHub - Type: {EntityType}, ExternalId: {ExternalId}",
                    entityType, externalId);
                return true;
            }
            else
            {
                _logger.LogWarning(
                    "Failed to push entity to DataHub - Type: {EntityType}, ExternalId: {ExternalId}, StatusCode: {StatusCode}",
                    entityType, externalId, response.StatusCode);
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Error pushing entity to DataHub - Type: {EntityType}, ExternalId: {ExternalId}",
                entityType, externalId);
            return false;
        }
    }

    /// <summary>
    /// Push/Update entity to DataHub using query gateway with enhanced failure logging
    /// </summary>
    public async Task<bool> PushEntityByClientIdAsync<T>(
   T data,
        string externalId,
  string entityType,
        string clientId,
        CancellationToken cancellationToken = default) where T : class
    {
        // This method is an alias for PushEntityAsync with enhanced logging
        return await PushEntityAsync(data, externalId, entityType, clientId, cancellationToken);
    }

    public async Task<bool> PushEntitiesBulkAsync(
        List<EnrichedEntity> enrichedEntities,
        Guid canonicalizerId,
        CancellationToken cancellationToken = default)
    {
        if (enrichedEntities == null || enrichedEntities.Count == 0)
        {
            _logger.LogWarning("No entities to push in bulk request");
            return true;
        }

        try
        {
            _logger.LogInformation(
                "Pushing {Count} entities to DataHub in bulk - CanonicalizerId: {CanonicalizerId}",
                enrichedEntities.Count, canonicalizerId);

            var bulkRequest = new BulkDataHubRequest
            {
                CanonicalizerId = canonicalizerId,
                Sources = [.. enrichedEntities.Select(e => new BulkEntitySource
                {
                    ClientId = e.ClientId,
                    ExternalId = e.ExternalId,
                    Data = e.Data
                })]
            };

            var context = new Context($"push_bulk_{canonicalizerId}")
            {
                ["EntityType"] = "Bulk",
                ["ExternalId"] = canonicalizerId.ToString(),
                ["ClientId"] = enrichedEntities.FirstOrDefault()?.ClientId ?? "Unknown"
            };

            var response = await _retryPolicy.ExecuteAsync(async (ctx, ct) =>
            {
                var authHeader = await GetCachedAuthHeaderAsync();
                return await _dataHubApi.PushEntitiesBulkAsync(authHeader, _options.EnvType, bulkRequest, ct);
            }, context, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation(
                    "Successfully pushed {Count} entities to DataHub in bulk via Refit",
                    enrichedEntities.Count);
                return true;
            }
            else
            {
                _logger.LogWarning(
                    "Failed to push entities in bulk to DataHub - StatusCode: {StatusCode}",
                    response.StatusCode);
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Error pushing {Count} entities in bulk to DataHub",
                enrichedEntities.Count);
            return false;
        }
    }

    public async Task<BulkDataHubResponse?> PushEntitiesBulkWithRetryAsync(
        List<EnrichedEntity> enrichedEntities,
        migration_batches batch,
        Guid canonicalizerId,
        CancellationToken cancellationToken = default)
    {
        if (enrichedEntities == null || enrichedEntities.Count == 0)
        {
            _logger.LogWarning("No entities to push in bulk request with retry");
            return new BulkDataHubResponse { Success = true };
        }

        try
        {
            _logger.LogInformation(
                "Pushing {Count} entities to DataHub in bulk - CanonicalizerId: {CanonicalizerId}",
                enrichedEntities.Count, canonicalizerId);

            var context = new Context($"{batch.EntityType}_{batch.MdpClientId}_{batch.BatchId}")
            {
                ["EntityType"] = batch.EntityType,
                ["BatchID"] = batch.BatchId,
                ["ClientId"] = batch.MdpClientId
            };

            // TODO: Remove once DataHub supports EventRegistration without a required EventId
            if (batch.EntityType == nameof(EntityType.EventRegistration))
            {
                foreach (var entity in enrichedEntities)
                {
                    if (entity.Data is EventRegistrationDataHubModel eventReg && !eventReg.EventId.HasValue)
                        eventReg.EventId = new Guid("69a696f2-0ff6-4d74-a09e-183c230316b0");
                }
            }

            var bulkRequest = new BulkDataHubRequest
            {
                CanonicalizerId = canonicalizerId,
                Sources = enrichedEntities.Select(e => new BulkEntitySource
                {
                    ClientId = e.ClientId,
                    ExternalId = e.ExternalId,
                    Data = e.Data
                }).ToList()
            };

            var response = await _retryPolicy.ExecuteAsync(async (ctx) =>
            {
                var authHeader = await GetCachedAuthHeaderAsync();
                return await _dataHubApi.PushEntitiesBulkAsync(authHeader, _options.EnvType, bulkRequest, cancellationToken);
            }, context);

            BulkDataHubResponse? result = response.Content;

            // If Content is null but we have an error response, try to deserialize from Error
            if (result == null && response.Error != null)
            {
                try
                {
                    var rawErrorContent = response.Error.Content ?? string.Empty;
                    _logger.LogWarning(
                        "DataHub bulk push error response - StatusCode: {StatusCode}, RawBody: {RawBody}",
                        response.StatusCode, rawErrorContent);

                    result = JsonSerializer.Deserialize<BulkDataHubResponse>(
                        rawErrorContent,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }
                catch (JsonException jsonEx)
                {
                    _logger.LogError(jsonEx,
                        "Failed to deserialize error response. Raw content: {Content}",
                        response.Error.Content);
                }
            }

            // Handle response content
            if (result != null)
            {
                if (response.IsSuccessStatusCode)
                {
                    _logger.LogInformation(
                        "Bulk push completed - Success: {SuccessCount}/{TotalCount}, Failed: {FailureCount}",
                        result.SuccessCount, result.TotalCount, result.FailureCount);
                }
                else
                {
                    _logger.LogWarning(
                        "Bulk push returned non-success status - StatusCode: {StatusCode}, Success: {SuccessCount}/{TotalCount}, Failed: {FailureCount}",
                        response.StatusCode, result.SuccessCount, result.TotalCount, result.FailureCount);

                    // Log mapping errors for troubleshooting
                    if (result.MappingErrors != null && result.MappingErrors.Any())
                    {
                        foreach (var error in result.MappingErrors)
                        {
                            var validationErrors = string.Join("; ",
                                error.Result.ValidationErrors.Select(ve => $"{ve.PropertyName}: {ve.Error}"));
                            _logger.LogWarning(
                                "Mapping error at index {Index}: {ValidationErrors}",
                                error.Index, validationErrors);
                        }
                    }
                }

                return result;
            }

            // Fallback: if we still don't have result, create default error response
            _logger.LogError(
                "Bulk push failed - StatusCode: {StatusCode}, Content is null, Error: {Error}",
                response.StatusCode,
                response.Error?.Content ?? "N/A");

            return new BulkDataHubResponse
            {
                Success = false,
                TotalCount = enrichedEntities.Count,
                FailureCount = enrichedEntities.Count
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error pushing {Count} entities in bulk to DataHub", enrichedEntities.Count);
            return null;
        }
    }

    /// <summary>
    /// 
    /// </summary>
    /// <param name="transactionId"></param>
    /// <param name="authorization"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async Task<TransactionResponse?> GetTransactionByIdAsync(Guid transactionId, CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation(
       "Getting transaction details by TransactionId: {transactionId}",
            transactionId);

            var context = new Context($"get_by_transactionId_{transactionId}")
            {
                ["transactionId"] = transactionId
            };

            var response = await _retryPolicy.ExecuteAsync(async (ctx, ct) =>
            {
                var authHeader = await GetCachedAuthHeaderAsync();
                return await _dataHubApi.GetTransactionByIdAsync(transactionId, authHeader);
            }, context, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation(
             "Successfully retrieved transaction by TransactionId: {TransactionId}", transactionId);
            }
            else
            {
                _logger.LogWarning(
           "Failed to retrieve transaction by TransactionId: {TransactionId}, StatusCode: {StatusCode}",
                    transactionId, response.StatusCode);
            }

            using (response)
            {
                return await HandleGetResponseAsync<TransactionResponse>(response, string.Empty, string.Empty, string.Empty)
                   .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
          "Error getting transaction by TransactionId: {TransactionId}",
      transactionId);
            return null;
        }
    }

    #region Handle Response

    private async Task<T?> HandleGetResponseAsync<T>(
HttpResponseMessage response,
 string entityType,
      string productId,
    string externalId)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return default;
        }

        if (response.IsSuccessStatusCode)
        {
            try
            {
                return await response.Content
           .ReadFromJsonAsync<T>(SerializerOptions)
      .ConfigureAwait(false);
            }
            catch (JsonException ex)
            {
                _logger.LogError(ex,
                       "Failed to deserialize response for entity {ModelType}/{ProductId}/{ExternalId}",
               entityType, productId, externalId);
                return default;
            }
        }

        var errorMessage = GetErrorMessage(response.StatusCode);
        _logger.LogError(
                 "Failed to fetch entity {ModelType}/{ProductId}/{ExternalId}. Status: {StatusCode} ({ErrorMessage})",
         entityType, productId, externalId, response.StatusCode, errorMessage);

        return default;
    }

    private static string GetErrorMessage(HttpStatusCode? statusCode) => statusCode switch
    {
        HttpStatusCode.BadRequest => "Invalid request data",
        HttpStatusCode.Unauthorized => "Authentication failed",
        HttpStatusCode.Forbidden => "Access denied",
        HttpStatusCode.NotFound => "Endpoint not found",
        HttpStatusCode.Conflict => "Data conflict",
        HttpStatusCode.TooManyRequests => "Rate limit exceeded",
        HttpStatusCode.InternalServerError => "Server error",
        HttpStatusCode.ServiceUnavailable => "Service unavailable",
        _ => "Unknown error"
    };

    #endregion

    #region GraphQL Methods

    /// <summary>
    /// Execute a GraphQL query against DataHub
    /// </summary>
    public async Task<GraphQLResponse<T>> ExecuteGraphQLQueryAsync<T>(
      GraphQLRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation(
           "Executing GraphQL query - Operation: {OperationName}",
           request.OperationName ?? "Anonymous");

            var authHeader = await GetCachedAuthHeaderAsync();

            // Execute GraphQL query
            var response = await _dataHubQueryApi.ExecuteGraphQLAsync<T>(
                authHeader,
             request,
     cancellationToken);

            if (response.HasErrors)
            {
                _logger.LogWarning(
                 "GraphQL query returned errors - Operation: {OperationName}, Errors: {Errors}",
                 request.OperationName,
             string.Join("; ", response.Errors?.Select(e => e.Message) ?? Array.Empty<string>()));
            }
            else
            {
                _logger.LogInformation(
                    "Successfully executed GraphQL query - Operation: {OperationName}",
                  request.OperationName ?? "Anonymous");
            }

            return response;
        }
        catch (ApiException apiEx) when (apiEx.StatusCode == HttpStatusCode.NotFound)
        {
            _logger.LogError(
                "GraphQL query returned 404 Not Found - Operation: {OperationName}.",
                request.OperationName ?? "Anonymous");
            throw;
        }
        catch (ApiException apiEx)
        {
            _logger.LogError(
                "GraphQL query failed - StatusCode: {StatusCode}, Operation: {OperationName}, Content: {Content}",
                apiEx.StatusCode, request.OperationName ?? "Anonymous", apiEx.Content);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                       "Error executing GraphQL query - Operation: {OperationName}",
                 request.OperationName ?? "Anonymous");
            throw;
        }
    }

    /// <summary>
    /// Search for persons using GraphQL with flexible filtering
    /// </summary>
    public async Task<PersonsV1Result?> SearchPersonsAsync(
        PersonV1Filter filter,
   PersonV1SortField sortField = PersonV1SortField.FIRST_NAME,
  SortDirection sortDirection = SortDirection.ASC,
      bool includeTotalCount = true,
    int? maxResults = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation(
                         "Searching persons with GraphQL - FirstName: {FirstName}, LastName: {LastName}, Email: {Email}, ExternalKey: {ExternalKey}, ClientId: {ClientId}",
           filter.FirstNameContains, filter.LastNameContains, filter.EmailEq, filter.ExternalKey, filter.ClientId);

            var graphQLRequest = GraphQLQueryBuilder.BuildPersonsV1Query(
         filter,
            sortField,
        sortDirection,
           includeTotalCount,
   maxResults);

            var response = await ExecuteGraphQLQueryAsync<PersonsV1Response>(
                  graphQLRequest,
       cancellationToken);

            if (response.HasErrors)
            {
                _logger.LogError(
                 "GraphQL person search returned errors: {Errors}",
                   string.Join("; ", response.Errors?.Select(e => e.Message) ?? Array.Empty<string>()));
                return null;
            }

            var result = response.Data?.PersonsV1;
            if (result != null)
            {
                _logger.LogInformation(
              "Found {Count} persons (Total: {Total})",
                   result.Items.Count, result.TotalCount ?? 0);
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching persons with GraphQL");
            return null;
        }
    }

    /// <summary>
    /// Find person by external key and client ID using GraphQL
    /// </summary>
    public async Task<PersonV1Item?> FindPersonByExternalKeyAsync(
          PersonDataHubModel personDetails,
          string clientId,
       CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation(
                "Finding person by external key - ExternalKey: {ExternalKey}, ClientId: {ClientId}",
                 personDetails.ExternalId, clientId);

            var graphQLRequest = GraphQLQueryBuilder.BuildPersonLookupQuery(personDetails, clientId);

            var response = await ExecuteGraphQLQueryAsync<PersonsV1Response>(
                graphQLRequest,
                cancellationToken);

            if (response.HasErrors)
            {
                _logger.LogError(
                  "GraphQL person lookup returned errors: {Errors}",
                      string.Join("; ", response.Errors?.Select(e => e.Message) ?? Array.Empty<string>()));
                return null;
            }

            var person = response.Data?.PersonsV1?.Items.FirstOrDefault();
            if (person != null)
            {
                _logger.LogInformation(
            "Found person - Id: {Id}, Name: {FirstName} {LastName}",
                   person.Id, person.FirstName, person.LastName);
            }
            else
            {
                _logger.LogWarning(
            "Person not found - ExternalKey: {ExternalKey}, ClientId: {ClientId}",
            personDetails.ExternalId, clientId);
            }

            return person;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
       "Error finding person by external key - ExternalKey: {ExternalKey}",
        personDetails.ExternalId);
            return null;
        }
    }

    /// <summary>Thin alias - delegates directly to <see cref="GetEntityWithRetryAsync"/>.</summary>
    public Task<DataHubEntity?> GetEntityByClientIdAsync(
        string externalId,
        string entityType,
        string clientId,
        CancellationToken cancellationToken = default)
        => GetEntityWithRetryAsync(externalId, entityType, clientId, cancellationToken);

    /// <summary>
    /// Get entity from DataHub by entity ID only
    /// Uses: /v1/entities/{entityType}/{entityId}
    /// </summary>
    public async Task<DataHubEntity?> GetEntityByDataHubIdAsync(
        string entityType,
        Guid entityId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation(
          "Getting entity by ID from DataHub - Type: {EntityType}, EntityId: {EntityId}",
                entityType, entityId);

            var authHeader = await GetCachedAuthHeaderAsync();

            // Use query API to get entity by ID
            var result = await _dataHubQueryApi.GetEntityByDataHubIdAsync(
                 authHeader,
                 entityType,
                 entityId.ToString(),
                 cancellationToken);

            if (result != null)
            {
                _logger.LogInformation(
                  "Successfully retrieved entity by ID from DataHub - Type: {EntityType}, EntityId: {EntityId}",
              entityType, entityId);
            }
            else
            {
                _logger.LogWarning(
                     "Entity not found by ID in DataHub - Type: {EntityType}, EntityId: {EntityId}",
                      entityType, entityId);
            }

            return result;
        }
        catch (ApiException apiEx) when (apiEx.StatusCode == HttpStatusCode.NotFound)
        {
            _logger.LogError(
                "{EntityType} with DataHubId {EntityId} not found in DataHub (404).",
                entityType, entityId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                     "Error getting entity by ID from DataHub - Type: {EntityType}, EntityId: {EntityId}",
                     entityType, entityId);
            return null;
        }
    }

    /// <summary>
    /// Bulk patch entities - update additionalDetails field with delta changes
    /// </summary>
    public async Task<BulkPatchResponse?> BulkPatchEntitiesAsync(
        BulkPatchRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            _logger.LogInformation(
             "Bulk patching {Count} entities - EntityType: {EntityType}",
           request.Sources.Count, request.EntityType);

            var authHeader = await GetCachedAuthHeaderAsync();

            // Execute bulk patch
            var response = await _dataHubApi.BulkPatchEntitiesAsync(
                  authHeader,
                  _options.EnvType,
                  request,
                  cancellationToken);

            if (response.IsSuccessStatusCode && response.Content != null)
            {
                _logger.LogInformation(
                "Successfully bulk patched entities - Success: {SuccessCount}/{TotalCount}, Failed: {FailureCount}",
               response.Content.SuccessCount, response.Content.TotalCount, response.Content.FailureCount);

                // Log any failures
                if (response.Content.FailureCount > 0)
                {
                    foreach (var result in response.Content.Results.Where(r => !r.Success))
                    {
                        _logger.LogWarning(
                                   "Bulk patch failed for entity {EntityId}: {Error}",
                             result.EntityId, result.ErrorMessage);
                    }
                }

                return response.Content;
            }
            else
            {
                _logger.LogWarning("Bulk patch request failed - StatusCode: {StatusCode}",
                  response.StatusCode);
                return null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error bulk patching entities - EntityType: {EntityType}, Count: {Count}",
            request.EntityType, request.Sources.Count);
            return null;
        }
    }

    #endregion
}
