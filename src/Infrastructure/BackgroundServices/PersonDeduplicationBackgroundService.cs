using Dapper;
using MySqlConnector;
using Microsoft.Extensions.Options;
using System.Data;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.Processing;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using MCProHistoryMigration.EntityEnrichment.Processors;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.Infrastructure.BackgroundServices;

/// <summary>
/// Background service that periodically deduplicates person records
/// by resolving DataHub IDs for records with null DataHubId.
/// Uses data already stored in DHB_Map_Person_Entity (FirstName, LastName, Email)
/// rather than re-fetching from the Source API.
/// </summary>
public class PersonDeduplicationBackgroundService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IDataDogMetrics _metrics;
    private readonly ILogger<PersonDeduplicationBackgroundService> _logger;
    private readonly PersonDeduplicationOptions _options;
    private readonly TimeSpan _interval;
    private readonly string _connectionString;

    public PersonDeduplicationBackgroundService(
        IServiceProvider serviceProvider,
        IDataDogMetrics metrics,
        ILogger<PersonDeduplicationBackgroundService> logger,
        IConfiguration configuration,
        IOptions<PersonDeduplicationOptions> options,
        IOptions<ProductConfig> productConfig)
    {
        _serviceProvider = serviceProvider;
        _metrics = metrics;
        _logger = logger;
        _ = productConfig?.Value ?? throw new ArgumentNullException(nameof(productConfig));
        _options = options.Value;
        _interval = TimeSpan.FromMinutes(_options.IntervalMinutes);
        _connectionString = configuration.GetConnectionString("MigrationDatabase")
            ?? throw new ArgumentNullException("MigrationDatabase connection string is not configured");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Person deduplication background service is disabled");
            return;
        }

        _logger.LogInformation(
            "Person deduplication background service starting with interval: {Interval} minutes",
            _options.IntervalMinutes);

        await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessDeduplicationAsync(stoppingToken);

                _logger.LogInformation(
                    "Person deduplication completed. Next run in {Interval} minutes",
                    _options.IntervalMinutes);

                await Task.Delay(_interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Person deduplication background service is stopping");
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in person deduplication background service");
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }
    }

    private async Task ProcessDeduplicationAsync(CancellationToken cancellationToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var processors = scope.ServiceProvider.GetServices<IEntityProcessor>();

        var personProcessor = processors.FirstOrDefault(p => p.EntityType == EntityTypeConstants.Person) as PersonProcessor;
        if (personProcessor == null)
        {
            _logger.LogError("PersonProcessor not found in registered IEntityProcessor implementations");
            return;
        }

        _logger.LogInformation("Starting person deduplication process");

        await using var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        var recordsToProcess = await GetRecordsWithNullDataHubIdAsync(connection, cancellationToken);

        if (recordsToProcess.Count == 0)
        {
            _logger.LogInformation("No person records found with null DataHubId");
            return;
        }

        _logger.LogInformation("Found {Count} person records with null DataHubId to process", recordsToProcess.Count);

        var processedCount = 0;
        var batchSize = _options.BatchSize;

        // Up to 5 concurrent DataHub calls per batch.
        using var semaphore = new SemaphoreSlim(5);

        for (int i = 0; i < recordsToProcess.Count; i += batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batch = recordsToProcess.Skip(i).Take(batchSize).ToList();
            var batchSuccessCount = 0;
            var batchFailureCount = 0;

            // Build PersonDataHubModel directly from DHB_Map_Person_Entity data.
            // The mapping table already stores FirstName, LastName, Email — no Source API call
            // is needed. The /batch-by-ids endpoint requires X-MC-Service-Id (client-scoped)
            // which the background service does not have.
            var processTasks = batch.Select(async mapping =>
            {
                await semaphore.WaitAsync(cancellationToken);
                try
                {
                    var personData = new PersonDataHubModel
                    {
                        ExternalId   = mapping.ExternalKey,
                        MdpClientId  = mapping.MDPClientID,
                        FirstName    = mapping.FirstName,
                        LastName     = mapping.LastName,
                        PrimaryEmail = mapping.Email
                    };

                    _logger.LogInformation(
                        "Processing person dedup - ExternalKey: {ExternalKey}, Name: {FirstName} {LastName}, Email: {Email}",
                        mapping.ExternalKey, mapping.FirstName, mapping.LastName, mapping.Email);

                    await personProcessor.ProcessPersonDeduplicationAsync(
                        personData,
                        cancellationToken,
                        isDuplicate: mapping.IsDuplicate == true);

                    Interlocked.Increment(ref processedCount);
                    Interlocked.Increment(ref batchSuccessCount);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref batchFailureCount);
                    try
                    {
                        await IncrementRetryCountAsync(
                            _connectionString,
                            mapping.ExternalKey,
                            mapping.FirstName,
                            mapping.LastName,
                            mapping.Email,
                            cancellationToken);
                    }
                    catch (Exception retryEx)
                    {
                        _logger.LogError(retryEx,
                            "Failed to increment retry count for ExternalKey={ExternalKey}", mapping.ExternalKey);
                    }

                    _logger.LogError(ex,
                        "Error processing person mapping (Retry {RetryCount}/3): ExternalKey={ExternalKey}",
                        mapping.RetryCount + 1, mapping.ExternalKey);
                }
                finally
                {
                    semaphore.Release();
                }
            });

            await Task.WhenAll(processTasks);
            if (batchSuccessCount > 0) _metrics.TrackRecordsEnriched(EntityTypeConstants.Person, batchSuccessCount);
            if (batchFailureCount > 0) _metrics.TrackRecordsFailed(EntityTypeConstants.Person, batchFailureCount, "DeduplicationFailed");

            _logger.LogInformation(
                "Processed batch {Current}/{Total}",
                Math.Min(i + batchSize, recordsToProcess.Count),
                recordsToProcess.Count);
        }

        _logger.LogInformation(
            "Person deduplication process completed. Processed: {ProcessedCount} record(s)", processedCount);
    }

    /// <summary>
    /// Increment retry count for a single person mapping record.
    /// Opens its own connection so it is safe to call from concurrent tasks.
    /// </summary>
    private async Task IncrementRetryCountAsync(
        string connectionString,
        string externalKey,
        string? firstName,
        string? lastName,
        string? email,
        CancellationToken cancellationToken)
    {
        const string sql = @"
            UPDATE DHB_Map_Person_Entity
            SET RetryCount = COALESCE(RetryCount, 0) + 1
            WHERE ExternalKey = @ExternalKey
              AND COALESCE(TRIM(FirstName), '') = @FirstName
              AND COALESCE(TRIM(LastName), '') = @LastName
              AND COALESCE(TRIM(Email), '') = @Email
              AND DataHubID IS NULL
              AND COALESCE(RetryCount, 0) < 3";

        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(
            new CommandDefinition(sql, new
            {
                ExternalKey = externalKey,
                FirstName   = firstName?.Trim() ?? string.Empty,
                LastName    = lastName?.Trim() ?? string.Empty,
                Email       = email?.Trim() ?? string.Empty
            }, cancellationToken: cancellationToken));
    }

    private async Task<List<PersonEntityMapping>> GetRecordsWithNullDataHubIdAsync(
        IDbConnection connection,
        CancellationToken cancellationToken)
    {
        const string sql = @"
            SELECT
                ExternalKey,
                MDPClientID,
                FirstName,
                LastName,
                Email,
                DataHubID,
                RetryCount,
                CreatedOn,
                IsDuplicate
            FROM DHB_Map_Person_Entity
            WHERE DataHubID IS NULL
              AND COALESCE(RetryCount, 0) < 3
            ORDER BY CreatedOn
            LIMIT @MaxRecords";

        var result = await connection.QueryAsync<PersonEntityMapping>(
            new CommandDefinition(
                sql,
                new { MaxRecords = _options.MaxRecordsPerRun },
                cancellationToken: cancellationToken));

        return result.ToList();
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Person deduplication background service is stopping");
        await base.StopAsync(cancellationToken);
    }
}
