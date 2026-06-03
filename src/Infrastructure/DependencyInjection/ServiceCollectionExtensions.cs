using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MySqlConnector;
using Refit;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using MCProHistoryMigration.Infrastructure.Http;
using MCProHistoryMigration.Common;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Infrastructure.Observability;
using MCProHistoryMigration.Core.Interfaces.Extraction;
using MCProHistoryMigration.Core.Interfaces.Messaging;
using MCProHistoryMigration.Core.Interfaces.Orchestration;
using MCProHistoryMigration.Core.Interfaces.Processing;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.EntityEnrichment.Consumer;
using MCProHistoryMigration.EntityEnrichment.DataHub.Implementations;
using MCProHistoryMigration.EntityEnrichment.DataHub.Interfaces;
using MCProHistoryMigration.EntityEnrichment.Orchestration;
using MCProHistoryMigration.EntityEnrichment.Processors;
using MCProHistoryMigration.Extraction.Consumer;
using MCProHistoryMigration.Extraction.Extractors;
using MCProHistoryMigration.Extraction.Interfaces;
using MCProHistoryMigration.Extraction.Orchestration;
using MCProHistoryMigration.Extraction.Publisher;
using MCProHistoryMigration.Extraction.Services;
using MCProHistoryMigration.Infrastructure.BackgroundServices;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.Database; // Add this import
using MCProHistoryMigration.Infrastructure.MigrationDatabase;
using MCProHistoryMigration.Infrastructure.Repositories;
using MCProHistoryMigration.Infrastructure.Services;


namespace MCProHistoryMigration.Infrastructure.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMigrationServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Configure options
        services.Configure<KafkaOptions>(configuration.GetSection("Kafka"));
        // Production topology options — validated at startup via IValidateOptions
        services.AddOptions<KafkaTopologyOptions>()
            .Bind(configuration.GetSection("KafkaTopology"))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.Configure<MigrationOptions>(configuration.GetSection("Migration"));
        services.Configure<DataHubOptions>(configuration.GetSection("DataHub"));
        services.Configure<ProductConfig>(configuration.GetSection("ProductConfig"));
        services.Configure<ClientOptions>(configuration.GetSection(ClientOptions.SectionName));
        services.Configure<PersonDeduplicationOptions>(configuration.GetSection(PersonDeduplicationOptions.SectionName));
        services.Configure<OrderBackgroundOptions>(configuration.GetSection(OrderBackgroundOptions.SectionName));
        services.Configure<PaymentBackfillOptions>(configuration.GetSection(PaymentBackfillOptions.SectionName));

        // Register ProductConfig as singleton for direct injection
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<ProductConfig>>().Value);

        // Add Memory Cache for CommonHelper
        services.AddMemoryCache();

        // Add Database Initializer
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();

        // Add Database Contexts
        // Migration Tracking Database - MySQL 8.0+
        // Pool is capped at 30 per pod to leave headroom for API requests and background services.
        services.AddDbContext<MigrationDbContext>((sp, options) =>
        {
            var rawConnectionString = configuration.GetConnectionString("MigrationDatabase")!;
            var builder = new MySqlConnectionStringBuilder(rawConnectionString)
            {
                MaximumPoolSize = 10,   // reduced from 30 — shared RDS has a hard server-side limit
                MinimumPoolSize = 1,
                ConnectionIdleTimeout = 180,
                ConnectionLifeTime = 300,   // recycle connections every 5 min to avoid stale ones
                DefaultCommandTimeout = 60
            };
            // Pin to MySQL 8.0 to avoid a live connection attempt during DbContext factory setup.
            var serverVersion = new MySqlServerVersion(new Version(8, 0, 0));
            options.UseMySql(builder.ConnectionString, serverVersion, mySqlOptions =>
            {
                mySqlOptions.CommandTimeout(60);
                mySqlOptions.EnableRetryOnFailure(
                    maxRetryCount: 5,
                    maxRetryDelay: TimeSpan.FromSeconds(30),
                    errorNumbersToAdd: null);  // null = use default transient error list
            });
        });

        // Configure BulkMigration options
        services.Configure<BulkMigrationOptions>(configuration.GetSection(BulkMigrationOptions.SectionName));

        // Add Repositories
        services.AddScoped<IMigrationRepository, MigrationRepository>();
        services.AddScoped<IEntityMappingRepository, EntityMappingRepository>();
        services.AddScoped<IBulkMigrationRepository, BulkMigrationRepository>();

        // Register CommonHelper
        services.AddScoped<CommonHelper>();

        // Add Observability Services
        services.AddSingleton<IDataDogMetrics, DataDogMetrics>();
        // OpenTelemetry Kafka metrics (Prometheus export) — additive alongside DataDog
        services.AddSingleton<IKafkaMetrics, KafkaMetricsCollector>();
        services.AddSingleton<INotFoundEntityCache, NotFoundEntityCache>();

        // Section 1: Extraction Services
        // C3 FIX: Each extractor registered exactly once.
        // Previously EventExtractor was registered twice (lines 104 and 110), causing
        // ExtractionService to receive two EventExtractor instances from IEnumerable<IEntityExtractor>
        // and silently extract + push Event data twice per migration job.
        services.AddScoped<IEntityExtractor, PersonExtractor>();
        services.AddScoped<IEntityExtractor, MembershipExtractor>();
        services.AddScoped<IEntityExtractor, InvoiceExtractor>();
        services.AddScoped<IEntityExtractor, PaymentExtractor>();
        services.AddScoped<IEntityExtractor, EventExtractor>();
        services.AddScoped<IEntityExtractor, EventRegistrationExtractor>();

        services.AddScoped<IExtractionService, ExtractionService>();
        services.AddScoped<IGenericDataExtractor, GenericDataExtractor>();
        services.AddScoped<IMigrationOrchestrator, MigrationOrchestrator>();
        services.AddScoped<IBulkMigrationOrchestrator, BulkMigrationOrchestrator>();

        // Duplicate Detection Services
        services.AddScoped<PersonExtractor>(); // Register PersonExtractor for DuplicatePersonDetectionService
        services.AddScoped<ClientExtractor>(); // Register ClientExtractor for ClientMigrationService
        services.AddScoped<DuplicatePersonDetectionService>();

        // Section 3a: Entity Processors
        // C3 FIX: Each processor registered exactly once.
        // Previously EventProcessor was registered twice (original + "// Add Event processor" comment line),
        // causing ConsumerOrchestrator to process Event batches twice per message.

        // Migration Job Queue Services (Backpressure Management)
        services.AddSingleton<IMigrationJobPublisher, MigrationJobPublisher>();
        services.AddScoped<IMigrationJobProcessor, MigrationJobProcessor>();
        services.AddScoped<IMigrationJobConsumer, MigrationJobConsumer>();

        // Section 2: Messaging Services
        // EntityMessagePublisher is Singleton: the Kafka producer holds a persistent TCP connection
        // to the broker — creating one per request scope wastes connections and defeats connection
        // reuse. IMigrationRepository (Scoped) is injected per-call via IServiceScopeFactory inside
        // the publisher rather than captured as a constructor dependency.
        services.AddSingleton<IMessagePublisher, EntityMessagePublisher>();
        services.AddSingleton<IMessageConsumer, EntityMessageConsumer>();

        // Section 3: Enrichment Consumer Services
        services.AddScoped<IEntityProcessor, PersonProcessor>();
        services.AddScoped<IEntityProcessor, ClientProcessor>();
        services.AddScoped<IEntityProcessor, MembershipProcessor>();
        services.AddScoped<IEntityProcessor, InvoiceProcessor>();
        services.AddScoped<IEntityProcessor, PaymentProcessor>();
        services.AddScoped<IEntityProcessor, EventProcessor>();
        services.AddScoped<IEntityProcessor, EventRegistrationProcessor>();


        services.AddScoped<IConsumerOrchestrator, ConsumerOrchestrator>();

        // DataHub Services
        var dataHubOptions = configuration.GetSection("DataHub").Get<DataHubOptions>();
        if (dataHubOptions != null && !string.IsNullOrEmpty(dataHubOptions.BaseUrl))
        {
            // H2 FIX: Register resilience handler (transient — one per HttpClient pipeline)
            services.AddTransient<DataHubResilienceHandler>();

            // Register OAuth2 Token Service with HttpClient
            // Dev environments sometimes have self-signed/mismatched TLS certs on the identity server.
            // ConfigurePrimaryHttpMessageHandler bypasses cert validation only when explicitly opted in
            // via DataHub:BypassSslValidation = true — never set this in production.
            var bypassSsl = configuration.GetValue<bool>("DataHub:BypassSslValidation");
            services.AddHttpClient<IOAuth2TokenService, OAuth2TokenService>(client =>
            {
                client.Timeout = TimeSpan.FromSeconds(dataHubOptions.TimeoutSeconds);
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = bypassSsl
                    ? HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
                    : null
            });

            // Configure Refit with proper JSON serialization settings.
            // Outgoing request bodies use PascalCase (PropertyNamingPolicy = null) because
            // the DataHub API expects PascalCase — confirmed by HttpClient diagnostic.
            // PropertyNameCaseInsensitive = true applies only to deserialization so responses
            // are matched correctly regardless of casing (camelCase vs PascalCase).
            var refitSettings = new RefitSettings
            {
                ContentSerializer = new SystemTextJsonContentSerializer(
                    new JsonSerializerOptions
                    {
                        PropertyNamingPolicy = null,
                        PropertyNameCaseInsensitive = true,
                        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                        WriteIndented = false
                    })
            };

            // Register Query API client (for GET operations) - uses gatewayquery
            services.AddRefitClient<IDataHubQueryApi>(refitSettings)
                .ConfigureHttpClient(c =>
                {
                    // Use BaseGetUrl for query operations, fallback to BaseUrl if not configured
                    var baseGetUrl = dataHubOptions.BaseGetUrl ?? dataHubOptions.BaseUrl;
                    c.BaseAddress = new Uri(baseGetUrl.TrimEnd('/') + "/");
                    c.Timeout = TimeSpan.FromSeconds(dataHubOptions.TimeoutSeconds);

                    // Set proper Accept header
                    c.DefaultRequestHeaders.Accept.Clear();
                    c.DefaultRequestHeaders.Accept.Add(
                        new MediaTypeWithQualityHeaderValue("application/json"));

                    // DataHub requires X-Env-Type on all requests for environment validation
                    if (!string.IsNullOrEmpty(dataHubOptions.EnvType))
                        c.DefaultRequestHeaders.Add("X-Env-Type", dataHubOptions.EnvType);
                })
                .AddHttpMessageHandler<DataHubResilienceHandler>(); // H2 FIX: retry + circuit breaker

            // Register Ingest API client (for POST operations) - uses gatewayingest
            services.AddRefitClient<IDataHubApi>(refitSettings)
                .ConfigureHttpClient(c =>
                {
                    // Ensure clean URL construction - trim trailing slash and add one back
                    c.BaseAddress = new Uri(dataHubOptions.BaseUrl.TrimEnd('/') + "/");
                    c.Timeout = TimeSpan.FromSeconds(dataHubOptions.TimeoutSeconds);

                    // Set proper Accept header
                    c.DefaultRequestHeaders.Accept.Clear();
                    c.DefaultRequestHeaders.Accept.Add(
                        new MediaTypeWithQualityHeaderValue("application/json"));

                    // DataHub requires X-Env-Type on all requests for environment validation
                    if (!string.IsNullOrEmpty(dataHubOptions.EnvType))
                        c.DefaultRequestHeaders.Add("X-Env-Type", dataHubOptions.EnvType);
                })
                .AddHttpMessageHandler<DataHubResilienceHandler>(); // H2 FIX: retry + circuit breaker

            services.AddSingleton<IDataHubRequestBuilder>(sp =>
                new DataHubRequestBuilder(dataHubOptions.ProductId));

            services.AddScoped<IDataHubService, DataHubService>();
        }

        // ── Source / Aggregator API client ───────────────────────────────────────────────
        // One ISourceApi instance shared by all entity extractors.
        // All entities use the same base URL — only the path segment (/v1/person, /v1/membership)
        // changes per entity, passed at call time via ApiBasedExtractor.EntityPath.
        services.AddSourceApiClient<ISourceApi>(configuration, "Source");

        // Client Services (register regardless of BaseUrl to avoid DI activation failures)
        var clientOptions = configuration.GetSection(ClientOptions.SectionName).Get<ClientOptions>() ?? new ClientOptions();

        services.AddHttpClient("ClientMigrationService", client =>
        {
            // Only set BaseAddress if configured; otherwise, ClientService will validate before use
            if (!string.IsNullOrWhiteSpace(clientOptions.BaseUrl))
            {
                client.BaseAddress = new Uri(clientOptions.BaseUrl.TrimEnd('/') + "/");
            }
            client.Timeout = TimeSpan.FromSeconds(clientOptions.TimeoutSeconds);
            client.DefaultRequestHeaders.Accept.Clear();
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        });

        // Optional named client for Clients API orchestration helpers
        services.AddHttpClient("ClientsApi", client =>
        {
            if (!string.IsNullOrWhiteSpace(clientOptions.BaseUrl))
            {
                client.BaseAddress = new Uri(clientOptions.BaseUrl.TrimEnd('/') + "/");
            }
            client.Timeout = TimeSpan.FromSeconds(clientOptions.TimeoutSeconds);
            client.DefaultRequestHeaders.Accept.Clear();
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        });

        services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        services.AddScoped<ClientMigrationService>();
        services.AddScoped<IClientMigrationService, ClientMigrationService>();

        // Kafka Admin Service
        services.AddSingleton<IKafkaAdminService, KafkaAdminService>();

        return services;
    }

    public static IServiceCollection AddConsumerBackgroundService(this IServiceCollection services)
    {
        services.AddHostedService<ConsumerBackgroundService>();
        return services;
    }

    public static IServiceCollection AddMigrationJobConsumerBackgroundService(this IServiceCollection services)
    {
        services.AddHostedService<MigrationJobConsumerBackgroundService>();
        return services;
    }

    public static IServiceCollection AddPersonDeduplicationService(this IServiceCollection services)
    {
        services.AddHostedService<BackgroundServices.PersonDeduplicationBackgroundService>();
        return services;
    }



    public static IServiceCollection AddTransactionDataBackgroundService(this IServiceCollection services)
    {
        services.AddHostedService<TransactionDataBackgroundService>();
        return services;
    }

    public static IServiceCollection AddMigrationPhaseCoordinatorService(this IServiceCollection services)
    {
        services.AddHostedService<MigrationPhaseCoordinatorService>();
        return services;
    }

    /// <summary>
    /// Registers a Refit HTTP client for the Aggregator Source API.
    ///
    /// All entity extractors share one <see cref="ISourceApi"/> instance — the entity
    /// path segment (/v1/person, /v1/membership, …) is passed per-call via
    /// <c>ApiBasedExtractor.EntityPath</c>, never in config.
    ///
    /// The <paramref name="entityName"/> is used only to label the circuit breaker;
    /// it never appears in appsettings. Adding a new entity extractor requires
    /// no new interface and no additional DI call here.
    ///
    /// Config (set once, shared by all entities):
    /// <code>
    /// "SourceApis": {
    ///   "BaseUrl":        "https://aggregator.api.example.com",
    ///   "ApiKey":         "your-key",
    ///   "TimeoutSeconds": 60
    /// }
    /// </code>
    ///
    /// Returns <paramref name="services"/> unchanged when BaseUrl is not configured.
    /// </summary>
    public static IServiceCollection AddSourceApiClient<TApi>(
        this IServiceCollection services,
        IConfiguration configuration,
        string entityName) where TApi : class
    {
        // Single shared section — no entity sub-key needed.
        var opts = configuration
            .GetSection(SourceApiOptions.SectionName)
            .Get<SourceApiOptions>();

        if (opts is null || string.IsNullOrWhiteSpace(opts.BaseUrl))
            return services;

        // Register so IOptions<SourceApiOptions> resolves correctly when injected into extractors.
        services.Configure<SourceApiOptions>(configuration.GetSection(SourceApiOptions.SectionName));

        // PascalCase out / case-insensitive in — matches aggregator API contracts.
        var refitSettings = new RefitSettings
        {
            ContentSerializer = new SystemTextJsonContentSerializer(
                new JsonSerializerOptions
                {
                    PropertyNamingPolicy = null,
                    PropertyNameCaseInsensitive = true,
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                    WriteIndented = false
                })
        };

        // Capture for lambdas to avoid unintended closure capture.
        var baseUrl = opts.BaseUrl.TrimEnd('/') + "/";
        var timeout = TimeSpan.FromSeconds(opts.TimeoutSeconds);
        var apiKey = opts.ApiKey;
        var username = opts.Username;
        var password = opts.Password;
        var label = $"{entityName}SourceApi";

        void ApplyAuthHeaders(System.Net.Http.HttpClient c)
        {
            c.DefaultRequestHeaders.Accept.Clear();
            c.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/json"));

            if (!string.IsNullOrWhiteSpace(username))
            {
                var credentials = Convert.ToBase64String(
                    System.Text.Encoding.UTF8.GetBytes($"{username}:{password}"));
                c.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Basic", credentials);
            }
            else if (!string.IsNullOrWhiteSpace(apiKey))
            {
                c.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
            }

            // X-MC-Service-Id is NOT set here — it is per-request (clientId parameter on each call)
        }

        services.AddTransient<SourceApiLoggingHandler>();

        services
            .AddRefitClient<TApi>(refitSettings)
            .ConfigureHttpClient(c =>
            {
                c.BaseAddress = new Uri(baseUrl);
                c.Timeout = timeout;
                ApplyAuthHeaders(c);
            })
            .AddHttpMessageHandler<SourceApiLoggingHandler>()
            .AddHttpMessageHandler(sp => new SourceApiResilienceHandler(
                sp.GetRequiredService<ILogger<SourceApiResilienceHandler>>(),
                label));

        // Named HttpClient used by ApiBasedExtractor to follow absolute nextPageUrl links.
        // Refit cannot handle absolute URLs, so pagination uses this client directly.
        // Shares the same auth headers (Basic + X-MC-Service-Id) as the Refit ISourceApi client.
        services.AddHttpClient("SourceApiPagination", c =>
        {
            c.Timeout = timeout;
            ApplyAuthHeaders(c);
        });

        return services;
    }
}
