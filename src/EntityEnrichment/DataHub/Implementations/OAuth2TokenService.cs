using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.EntityEnrichment.DataHub.Interfaces;

namespace MCProHistoryMigration.EntityEnrichment.DataHub.Implementations;

internal class OAuth2TokenService : IOAuth2TokenService
{
    private readonly HttpClient _httpClient;
    private readonly DataHubOptions _config;
    private readonly ClientOptions _clientOptions;
    private readonly ILogger<OAuth2TokenService> _logger;
    private AuthToken? _cachedToken;
    private readonly SemaphoreSlim _tokenSemaphore = new(1, 1);

    public OAuth2TokenService(
    HttpClient httpClient,
    IOptions<DataHubOptions> config,
    IOptions<ClientOptions> clientOptions,
    ILogger<OAuth2TokenService> logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _config = config?.Value ?? throw new ArgumentNullException(nameof(config));
        _clientOptions = clientOptions?.Value ?? new ClientOptions();
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<AuthToken> GetAccessTokenAsync(bool forClientService = false)
    {
        if (!forClientService && _cachedToken != null && !_cachedToken.IsExpired)
        {
            _logger.LogDebug("Using cached OAuth2 token, expires at {ExpiresAt}", _cachedToken.ExpiresAt);
            return _cachedToken;
        }

        await _tokenSemaphore.WaitAsync();
        try
        {
            if (!forClientService && _cachedToken != null && !_cachedToken.IsExpired)
            {
                _logger.LogDebug("Using cached OAuth2 token (from another thread), expires at {ExpiresAt}", _cachedToken.ExpiresAt);
                return _cachedToken;
            }

            // Choose configuration based on target service
            var tokenUrl = forClientService ? _clientOptions.TokenUrl : _config.TokenUrl;
            var clientId = forClientService ? _clientOptions.ClientId : _config.ClientId;
            var clientSecret = forClientService ? _clientOptions.ClientSecret : _config.ClientSecret;
            var scope = forClientService ? _clientOptions.Scope : _config.Scope;

            if (string.IsNullOrWhiteSpace(tokenUrl) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            {
                var errorMessage = "OAuth2 configuration is incomplete. TokenUrl, ClientId, and ClientSecret are required.";
                _logger.LogError(errorMessage);
                throw new InvalidOperationException(errorMessage);
            }

            _logger.LogInformation("Requesting new OAuth2 access token from {TokenEndpoint}", tokenUrl);

            var formParameters = new List<KeyValuePair<string, string>>
                          {
                          new("grant_type", "client_credentials"),
                          new("client_id", clientId),
                          new("client_secret", clientSecret)
                          };

            if (!string.IsNullOrWhiteSpace(scope))
            {
                formParameters.Add(new("scope", scope));
            }

            var content = new FormUrlEncodedContent(formParameters);
            var response = await _httpClient.PostAsync(tokenUrl, content);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync();
                _logger.LogError("Failed to obtain OAuth2 token. Status: {StatusCode}, Response: {Response}", response.StatusCode, errorContent);
                throw new HttpRequestException($"Failed to obtain OAuth2 token. Status: {response.StatusCode}");
            }

            var responseContent = await response.Content.ReadAsStringAsync();
            var tokenResponse = JsonSerializer.Deserialize<TokenResponse>(responseContent, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (tokenResponse == null || string.IsNullOrEmpty(tokenResponse.AccessToken))
            {
                _logger.LogError("Invalid token response received - no access token");
                throw new InvalidOperationException("Invalid token response received");
            }

            _cachedToken = new AuthToken
            {
                AccessToken = tokenResponse.AccessToken,
                TokenType = tokenResponse.TokenType ?? "Bearer",
                ExpiresAt = DateTime.UtcNow.AddSeconds(tokenResponse.ExpiresIn)
            };

            _logger.LogInformation("Successfully obtained OAuth2 access token, expires at {ExpiresAt}", _cachedToken.ExpiresAt);
            return _cachedToken;
        }
        finally
        {
            _tokenSemaphore.Release();
        }
    }

    private class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("token_type")]
        public string? TokenType { get; set; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
    }
}
