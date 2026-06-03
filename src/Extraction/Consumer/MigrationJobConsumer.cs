
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using System.Text.Json;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.Kafka;

namespace MCProHistoryMigration.Extraction.Consumer;

/// <summary>
/// Consumes migration job requests from Kafka
/// </summary>
public interface IMigrationJobConsumer
{
    Task StartConsumingAsync(CancellationToken cancellationToken);
}

public class MigrationJobConsumer : IMigrationJobConsumer, IDisposable
{
    private readonly IConsumer<string, string> _consumer;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SemaphoreSlim _processingThrottle;
    private readonly KafkaOptions _kafkaOptions;
    private readonly KafkaTopologyOptions _topology;
    private readonly ILogger<MigrationJobConsumer> _logger;
    private readonly IDataDogMetrics _metrics;

    public MigrationJobConsumer(
        IOptions<KafkaOptions> kafkaOptions,
        IOptions<KafkaTopologyOptions> topology,
        IServiceScopeFactory scopeFactory,
        IOptions<MigrationOptions> migrationOptions,
        ILogger<MigrationJobConsumer> logger,
        IDataDogMetrics metrics)
    {
        _kafkaOptions = kafkaOptions.Value;
        _topology = topology.Value;
        _scopeFactory = scopeFactory;
        _processingThrottle = new SemaphoreSlim(migrationOptions.Value.MaxConcurrency);
        _logger = logger;
        _metrics = metrics;

        // Use KafkaConfigFactory so SASL/SSL, CooperativeSticky, and all tuning settings
        // are applied consistently — previously this consumer hardcoded Range assignor
        // and MaxPollIntervalMs=300s independently of KafkaTopologyOptions.
        var config = KafkaConfigFactory.CreateJobsConsumerConfig(_topology);

        _consumer = new ConsumerBuilder<string, string>(config)
            .SetErrorHandler((_, error) =>
            {
                _metrics.TrackKafkaMessage("consume", _kafkaOptions.MigrationJobsTopic, success: false);
                _logger.LogError("Kafka consumer error: {Reason}", error.Reason);
            })
            .SetPartitionsAssignedHandler((c, partitions) =>
            {
                _logger.LogInformation("CooperativeSticky — job partitions assigned: [{Partitions}]",
                    string.Join(", ", partitions.Select(p => p.Partition.Value)));
            })
            .SetPartitionsRevokedHandler((c, partitions) =>
            {
                _logger.LogInformation("CooperativeSticky — job partitions revoked: [{Partitions}]",
                    string.Join(", ", partitions.Select(p => p.Partition.Value)));
            })
            .SetPartitionsLostHandler((c, partitions) =>
            {
                _logger.LogCritical("Job consumer partitions LOST: [{Partitions}]",
                    string.Join(", ", partitions.Select(p => p.Partition.Value)));
            })
            .Build();

        _consumer.Subscribe(_kafkaOptions.MigrationJobsTopic);

        _logger.LogInformation(
            "MigrationJobConsumer initialized for topic: {Topic}, group: {GroupId}, concurrency: {Concurrency}",
            _kafkaOptions.MigrationJobsTopic,
            _kafkaOptions.MigrationJobsConsumerGroupId,
            migrationOptions.Value.MaxConcurrency);
    }

    public async Task StartConsumingAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting migration job consumer");

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    var consumeResult = _consumer.Consume(cancellationToken);

                    if (consumeResult?.Message == null)
                        continue;

                    _logger.LogInformation(
                        "Received migration job message from partition {Partition} at offset {Offset}",
                        consumeResult.Partition.Value,
                        consumeResult.Offset.Value);

                    var jobMessage = JsonSerializer.Deserialize<MigrationJobMessage>(
                        consumeResult.Message.Value,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    if (jobMessage == null)
                    {
                        _logger.LogWarning("Failed to deserialize migration job message");
                        _metrics.TrackKafkaMessage("consume", _kafkaOptions.MigrationJobsTopic, success: false);
                        _consumer.StoreOffset(consumeResult);
                        _consumer.Commit(consumeResult);
                        continue;
                    }

                    // Commit immediately — job state is tracked in the DB, so a committed-but-unfinished
                    // job is safe to reprocess (processor checks job status before executing).
                    _consumer.StoreOffset(consumeResult);
                    _consumer.Commit(consumeResult);
                    _metrics.TrackKafkaMessage("consume", _kafkaOptions.MigrationJobsTopic, success: true);

                    // Throttle concurrency, then fire-and-forget so the poll loop keeps running.
                    await _processingThrottle.WaitAsync(cancellationToken);
                    _ = Task.Run(async () =>
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var processor = scope.ServiceProvider.GetRequiredService<IMigrationJobProcessor>();
                        try
                        {
                            await processor.ProcessMigrationJobAsync(jobMessage, cancellationToken);
                            _logger.LogInformation(
                                "Successfully processed migration job {MigrationId}", jobMessage.MigrationId);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex,
                                "Error processing migration job {MigrationId}", jobMessage.MigrationId);
                        }
                        finally
                        {
                            _processingThrottle.Release();
                        }
                    }, cancellationToken);
                }
                catch (ConsumeException ex)
                {
                    if (ex.Error.Code == ErrorCode.UnknownTopicOrPart)
                    {
                        _logger.LogWarning(
                            "Job consumer: topic {Topic} not found on broker — waiting 30s before retry. " +
                            "Ensure Kafka topic provisioning completed at startup.",
                            _kafkaOptions.MigrationJobsTopic);
                        await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    _logger.LogError(ex, "Error consuming message: {Error}", ex.Error.Reason);
                    _metrics.TrackKafkaMessage("consume", _kafkaOptions.MigrationJobsTopic, success: false);

                    if (!ex.Error.IsFatal)
                        _metrics.TrackKafkaMessageRetry("consume", _kafkaOptions.MigrationJobsTopic);

                    if (ex.Error.IsFatal)
                    {
                        _logger.LogCritical("Fatal Kafka error occurred. Stopping consumer.");
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("Migration job consumer cancelled");
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unexpected error processing migration job");
                    _metrics.TrackKafkaMessage("consume", _kafkaOptions.MigrationJobsTopic, success: false);
                    _metrics.TrackKafkaMessageRetry("consume", _kafkaOptions.MigrationJobsTopic);
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                }
            }
        }
        finally
        {
            _logger.LogInformation("Migration job consumer stopped");
        }
    }

    public void Dispose()
    {
        _processingThrottle.Dispose();
        _consumer?.Close();
        _consumer?.Dispose();
    }
}
