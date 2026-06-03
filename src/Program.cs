using Dapper;

using StatsdClient;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.EntityEnrichment.Helpers;
using MCProHistoryMigration.Extraction.TypeHandlers;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.Database;
using MCProHistoryMigration.Infrastructure.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

// Configure service provider options to skip validation for background services
builder.Host.UseDefaultServiceProvider((context, options) =>
{
    // Disable scope validation in development to allow background services to create their own scopes
    options.ValidateScopes = context.HostingEnvironment.IsDevelopment();
    // Disable validation on build to prevent false positives for background services with test constructors
    options.ValidateOnBuild = false;
});

var dogstatsdConfig = new StatsdConfig
{
    StatsdServerName = Environment.GetEnvironmentVariable("AgentHost") ?? "localhost",
    StatsdPort = int.TryParse(Environment.GetEnvironmentVariable("AgentPort"), out var port) ? port : 8125,

    Prefix = "dhbhistorypub",
    ConstantTags = new[]
    {
        $"service:dhbhistorypub",
        $"env:{builder.Environment.EnvironmentName}"
    }
};
DogStatsd.Configure(dogstatsdConfig);


// Register Dapper type handlers
SqlMapper.AddTypeHandler(new GuidTypeHandler());
SqlMapper.AddTypeHandler(new NullableGuidTypeHandler());
SqlMapper.AddTypeHandler(new DateOnlyTypeHandler());
SqlMapper.AddTypeHandler(new NullableDateOnlyTypeHandler());

// Add services to the container
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "McPro History Migration API",
        Version = "v1",
        Description = "API for managing historical data migration from legacy systems to DataHub"
    });

    // Add API Key authentication
    options.AddSecurityDefinition("ApiKey", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Name = "X-API-Key",
        Description = "API Key authentication. Enter your API key in the text input below."
    });

    options.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "ApiKey"
                }
            },
            Array.Empty<string>()
        }
    });
});

// Add CORS
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

//Enforce the route ids to be lowercase
builder.Services.Configure<RouteOptions>(options => options.LowercaseUrls = true);

// Add custom migration services
builder.Services.AddMigrationServices(builder.Configuration);

// Bind API key options
builder.Services.Configure<ApiKeyOptions>(builder.Configuration.GetSection(ApiKeyOptions.SectionName));

// Register PersonDeduplication for DI
builder.Services.AddScoped<PersonDeduplication>();

// Add background services
// Migration Job Consumer - processes migration requests from Kafka queue (Backpressure Management)
builder.Services.AddMigrationJobConsumerBackgroundService();

// Enrichment Consumer - processes extracted data batches and sends to DataHub
// Uncomment the line below to enable automatic consumption of Kafka messages
builder.Services.AddConsumerBackgroundService();

// Person Deduplication Service - runs every 30 minutes to resolve DataHub IDs for person records
builder.Services.AddPersonDeduplicationService();

// background service to process transaction data and update DataHub IDs for all entities in a transaction
builder.Services.AddTransactionDataBackgroundService();

// Bulk Migration Phase Coordinator - polls active bulk runs and advances phases automatically
builder.Services.AddMigrationPhaseCoordinatorService();

var app = builder.Build();

// ===== DATABASE SCHEMA INITIALIZATION =====
// Initialize database schema on startup
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    try
    {
        var dbInitializer = services.GetRequiredService<IDatabaseInitializer>();
        await dbInitializer.InitializeAsync();
        app.Logger.LogInformation("Database schema initialization completed successfully");
    }
    catch (OperationCanceledException)
    {
        app.Logger.LogWarning("Database schema initialization cancelled");
    }
    catch (Exception ex)
    {
        // Log and continue — the schema already exists from a prior run in most cases.
        // A connection timeout at startup should not prevent the app from serving requests.
        app.Logger.LogError(ex, "Database schema initialization failed; the application will start but schema may be outdated. Error: {Message}", ex.Message);
    }
}
// ===== END DATABASE SCHEMA INITIALIZATION =====

// ===== KAFKA TOPIC PROVISIONING =====
// Runs in a background task so startup is never blocked by broker latency.
// Consumers back off 30s on UnknownTopicOrPart so the app stays healthy while
// this task completes. Topics are created once; subsequent startups are no-ops.
_ = Task.Run(async () =>
{
    // Brief delay to let the app finish starting before making broker connections.
    await Task.Delay(TimeSpan.FromSeconds(3));
    using var scope = app.Services.CreateScope();
    var kafkaAdmin = scope.ServiceProvider.GetRequiredService<IKafkaAdminService>();
    try
    {
        await kafkaAdmin.EnsureTopicsExistAsync();
        app.Logger.LogInformation("Kafka topic provisioning completed successfully");
    }
    catch (Exception ex)
    {
        // Common causes: MSK IAM policy missing kafka:CreateTopic, Kafka ACLs deny the client.
        // Consumers will keep retrying every 30s. Create topics manually if this persists.
        app.Logger.LogError(ex,
            "Kafka topic provisioning FAILED — create topics manually if this persists. " +
            "Error type: {ErrorType}, Message: {Message}",
            ex.GetType().Name, ex.Message);
    }
});
// ===== END KAFKA TOPIC PROVISIONING =====

// Configure the HTTP request pipeline
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "McPro History Migration API v1");
});

app.UseHttpsRedirection();
app.UseCors();
app.UseAuthorization();
app.MapControllers();

app.Logger.LogInformation("McPro History Migration API starting...");
app.Logger.LogInformation("Environment: {Environment}", app.Environment.EnvironmentName);

app.Run();