using Confluent.Kafka;
using Microsoft.Extensions.Options;
using System.Text.Json;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.Messaging;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.EntityEnrichment.Consumer;

/// <summary>
/// Kafka message consumer for migration batches.
/// Processes up to KafkaOptions.ConcurrentBatchLimit batches simultaneously so the Kafka
/// consumer loop keeps reading while earlier batches are still being enriched + pushed.
/// </summary>
public class EntityMessageConsumer : IMessageConsumer
{
    private readonly KafkaOptions _options;
    private readonly IDataDogMetrics _metrics;
    private readonly ILogger<EntityMessageConsumer> _logger;
    private readonly ConsumerConfig _consumerConfig;
    private readonly int _concurrentBatchLimit;
    private IConsumer<string, string>? _consumer;
    private CancellationTokenSource? _cancellationTokenSource;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public EntityMessageConsumer(
        IOptions<KafkaOptions> options,
        IDataDogMetrics metrics,
        ILogger<EntityMessageConsumer> logger)
    {
        _options = options.Value;
        _metrics = metrics;
        _logger = logger;
        _concurrentBatchLimit = _options.ConcurrentBatchLimit > 0 ? _options.ConcurrentBatchLimit : 3;

        _consumerConfig = new ConsumerConfig
        {
            BootstrapServers = _options.BootstrapServers,
            GroupId = _options.ConsumerGroupId,
            AutoOffsetReset = _options.AutoOffsetReset == "Earliest"
                ? AutoOffsetReset.Earliest
                : AutoOffsetReset.Latest,
            EnableAutoCommit = _options.EnableAutoCommit,
            EnableAutoOffsetStore = false,
            SessionTimeoutMs = 30000,
            // Raised from 300s to accommodate up to 3 concurrent long-running batches
            MaxPollIntervalMs = 600000
        };

    }

    public async Task StartConsumingAsync(
        Func<migration_batches, Task> messageHandler,
        CancellationToken cancellationToken = default)
    {
        _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _consumer = new ConsumerBuilder<string, string>(_consumerConfig)
            .SetErrorHandler((_, error) =>
            {
                _logger.LogError("Kafka consumer error: {Reason}", error.Reason);
            })
            .Build();

        _consumer.Subscribe(_options.Topic);
        _logger.LogInformation(
            "Started consuming from topic: {Topic} with concurrent batch limit={Limit}",
            _options.Topic, _concurrentBatchLimit);

        // Semaphore bounds how many batches are being processed at the same time.
        // The consumer loop keeps reading from Kafka while earlier batches are still
        // in-flight; the semaphore blocks it when all slots are occupied.
        var batchSemaphore = new SemaphoreSlim(_concurrentBatchLimit, _concurrentBatchLimit);

        try
        {
            await Task.Run(async () =>
            {
                while (!_cancellationTokenSource.Token.IsCancellationRequested)
                {
                    try
                    {
                        var consumeResult = _consumer.Consume(_cancellationTokenSource.Token);

                        if (consumeResult?.Message != null)
                        {
                            _logger.LogInformation(
                                "Consumed message from partition {Partition} at offset {Offset}",
                                consumeResult.Partition.Value, consumeResult.Offset.Value);

                            // Emit partition lag so DataDog can alert when consumer falls behind.
                            var watermarks = _consumer!.GetWatermarkOffsets(consumeResult.TopicPartition);
                            var lag = Math.Max(0, watermarks.High.Value - consumeResult.Offset.Value - 1);
                            _metrics.TrackKafkaConsumerLag(
                                consumeResult.Topic, consumeResult.Partition.Value, lag);

                            var batch = JsonSerializer.Deserialize<migration_batches>(
                                consumeResult.Message.Value, JsonOptions);

                            if (batch != null)
                            {
                                // Commit offset immediately — records are persisted in Postgres
                                // before Kafka consumption so at-most-once redelivery is acceptable
                                // for the migration use case. This lets the consumer loop continue
                                // reading without waiting for enrichment to finish.
                                _consumer.StoreOffset(consumeResult);
                                if (!_options.EnableAutoCommit)
                                {
                                    _consumer.Commit(consumeResult);
                                }

                                // Acquire a concurrent-batch slot (blocks if ConcurrentBatchLimit reached)
                                await batchSemaphore.WaitAsync(_cancellationTokenSource.Token);

                                var capturedBatch = batch;
                                _ = Task.Run(async () =>
                                {
                                    try
                                    {
                                        await messageHandler(capturedBatch);
                                        _logger.LogInformation(
                                            "Successfully processed batch {BatchId} from Kafka",
                                            capturedBatch.BatchId);
                                    }
                                    catch (Exception ex)
                                    {
                                        _logger.LogError(ex,
                                            "Error processing batch {BatchId}", capturedBatch.BatchId);
                                    }
                                    finally
                                    {
                                        batchSemaphore.Release();
                                    }
                                }, _cancellationTokenSource.Token);
                            }
                            else
                            {
                                // Poison-pill guard: commit offset even on deserialization failure so
                                // this malformed message is not replayed indefinitely and the partition
                                // is not blocked forever.
                                _logger.LogWarning(
                                    "Failed to deserialize Kafka message at partition {Partition} offset {Offset}; " +
                                    "committing offset to skip poison pill",
                                    consumeResult.Partition.Value, consumeResult.Offset.Value);
                                _consumer.StoreOffset(consumeResult);
                                if (!_options.EnableAutoCommit)
                                {
                                    _consumer.Commit(consumeResult);
                                }
                            }
                        }
                    }
                    catch (ConsumeException ex)
                    {
                        _logger.LogError(ex, "Error consuming message from Kafka: {Error}", ex.Error.Reason);
                    }
                    catch (OperationCanceledException)
                    {
                        _logger.LogInformation("Kafka consumer operation cancelled");
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Unexpected error processing Kafka message");
                        await Task.Delay(TimeSpan.FromSeconds(5), _cancellationTokenSource.Token);
                    }
                }
            }, _cancellationTokenSource.Token);
        }
        finally
        {
            _consumer?.Close();
            _consumer?.Dispose();
            _cancellationTokenSource?.Dispose();
            _logger.LogInformation("Kafka consumer closed and disposed");
        }
    }

    public Task StopConsumingAsync()
    {
        _cancellationTokenSource?.Cancel();
        return Task.CompletedTask;
    }
}
