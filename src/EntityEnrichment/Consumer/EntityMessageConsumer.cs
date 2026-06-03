using Confluent.Kafka;
using Microsoft.Extensions.Options;
using System.Text;
using System.Text.Json;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.Messaging;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.Kafka;

namespace MCProHistoryMigration.EntityEnrichment.Consumer;

/// <summary>
/// Production-grade Kafka consumer for migration-batches.
///
/// Key design decisions:
///  • CooperativeSticky assignment (via KafkaConfigFactory) — incremental rebalances,
///    partitions not owned by this pod are reassigned without stopping active processing.
///  • Manual offset commit after processing — at-least-once delivery guarantee.
///  • StoreOffset BEFORE commit — prevents the poll loop from racing ahead and losing
///    in-flight offsets on crash.
///  • DLQ forwarding for poison messages — malformed or permanently failing batches are
///    written to MCPro-migration-batches-dlq so the pipeline does not stall.
///  • Bounded concurrency via SemaphoreSlim — prevents OOM when broker delivers bursts
///    faster than DataHub can absorb them.
///  • Graceful shutdown — waits for in-flight handlers to complete before closing the
///    consumer so offsets are committed cleanly and no rebalance is triggered prematurely.
/// </summary>
public class EntityMessageConsumer : IMessageConsumer
{
    private readonly KafkaOptions _options;
    private readonly KafkaTopologyOptions _topology;
    private readonly IDataDogMetrics _metrics;
    private readonly ILogger<EntityMessageConsumer> _logger;
    private readonly ConsumerConfig _consumerConfig;
    private readonly int _concurrentBatchLimit;
    private IConsumer<string, string>? _consumer;
    private IProducer<string, string>? _dlqProducer;
    private CancellationTokenSource? _cancellationTokenSource;

    // Tracks tasks for in-flight batch handlers so graceful shutdown can await them.
    private readonly List<Task> _inFlightTasks = [];
    private readonly object _inFlightLock = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public EntityMessageConsumer(
        IOptions<KafkaOptions> options,
        IOptions<KafkaTopologyOptions> topology,
        IDataDogMetrics metrics,
        ILogger<EntityMessageConsumer> logger)
    {
        _options = options.Value;
        _topology = topology.Value;
        _metrics = metrics;
        _logger = logger;
        _concurrentBatchLimit = _topology.ConcurrentBatchLimit > 0 ? _topology.ConcurrentBatchLimit : 3;

        _consumerConfig = KafkaConfigFactory.CreateBatchConsumerConfig(_topology);
    }

    public async Task StartConsumingAsync(
        Func<migration_batches, Task> messageHandler,
        CancellationToken cancellationToken = default)
    {
        _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var linkedToken = _cancellationTokenSource.Token;

        _consumer = new ConsumerBuilder<string, string>(_consumerConfig)
            .SetErrorHandler(OnError)
            .SetLogHandler(OnLog)
            .SetPartitionsAssignedHandler(OnPartitionsAssigned)
            .SetPartitionsRevokedHandler(OnPartitionsRevoked)
            .SetPartitionsLostHandler(OnPartitionsLost)
            .Build();

        _dlqProducer = new ProducerBuilder<string, string>(
                KafkaConfigFactory.CreateProducerConfig(_topology))
            .Build();

        _consumer.Subscribe(_topology.BatchTopic);

        _logger.LogInformation(
            "Batch consumer started — Topic: {Topic}, Group: {Group}, ConcurrentBatchLimit: {Limit}, " +
            "Assignment: CooperativeSticky, PartitionCount: {Partitions}",
            _topology.BatchTopic, _topology.BatchConsumerGroup, _concurrentBatchLimit, _topology.PartitionCount);

        // SemaphoreSlim bounds how many batch-processing Tasks run concurrently.
        var batchSemaphore = new SemaphoreSlim(_concurrentBatchLimit, _concurrentBatchLimit);

        try
        {
            await Task.Run(async () =>
            {
                while (!linkedToken.IsCancellationRequested)
                {
                    ConsumeResult<string, string>? consumeResult = null;

                    try
                    {
                        consumeResult = _consumer.Consume(linkedToken);

                        if (consumeResult?.Message is null) continue;

                        var partition = consumeResult.Partition.Value;
                        var offset = consumeResult.Offset.Value;

                        // Emit consumer lag per partition for KEDA and DataDog alerting.
                        EmitConsumerLag(consumeResult);

                        migration_batches? batch;
                        try
                        {
                            batch = JsonSerializer.Deserialize<migration_batches>(
                                consumeResult.Message.Value, JsonOptions);
                        }
                        catch (JsonException jex)
                        {
                            _logger.LogError(jex,
                                "Deserialization failed for message at partition {Partition} offset {Offset} — routing to DLQ",
                                partition, offset);

                            await SendToDlqAsync(consumeResult, "deserialization_error", linkedToken);
                            CommitOffset(consumeResult);
                            continue;
                        }

                        if (batch is null)
                        {
                            _logger.LogWarning(
                                "Null batch after deserialization at partition {Partition} offset {Offset} — routing to DLQ",
                                partition, offset);

                            await SendToDlqAsync(consumeResult, "null_payload", linkedToken);
                            CommitOffset(consumeResult);
                            continue;
                        }

                        // Acquire processing slot — blocks the poll loop when all slots are taken,
                        // preventing unbounded memory growth under broker burst delivery.
                        await batchSemaphore.WaitAsync(linkedToken);

                        var capturedBatch = batch;
                        var capturedResult = consumeResult;

                        var handlerTask = Task.Run(async () =>
                        {
                            try
                            {
                                await messageHandler(capturedBatch);

                                _logger.LogInformation(
                                    "Processed batch {BatchId} [partition={Partition}, offset={Offset}]",
                                    capturedBatch.BatchId, partition, offset);

                                // Store offset only after successful processing so a crash
                                // before this point causes the message to be redelivered.
                                _consumer.StoreOffset(capturedResult);
                                _consumer.Commit(capturedResult);

                                _metrics.TrackKafkaMessage("consume", _topology.BatchTopic, success: true);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogError(ex,
                                    "Handler failed for batch {BatchId} [partition={Partition}, offset={Offset}] — routing to DLQ",
                                    capturedBatch.BatchId, partition, offset);

                                _metrics.TrackKafkaMessage("consume", _topology.BatchTopic, success: false);

                                // Poison-pill guard: send to DLQ then commit so partition doesn't stall.
                                try
                                {
                                    await SendToDlqAsync(capturedResult, ex.GetType().Name,
                                        CancellationToken.None);
                                }
                                catch (Exception dlqEx)
                                {
                                    _logger.LogCritical(dlqEx,
                                        "DLQ publish failed for batch {BatchId} — offset will NOT be committed. " +
                                        "Manual intervention required to unblock partition {Partition}.",
                                        capturedBatch.BatchId, partition);
                                    return; // do not commit — operator must decide
                                }

                                CommitOffset(capturedResult);
                            }
                            finally
                            {
                                batchSemaphore.Release();
                            }
                        }, linkedToken);

                        TrackInFlight(handlerTask);
                    }
                    catch (ConsumeException ex)
                    {
                        // Topic does not exist yet (broker auto-create is off, provisioner may still be running).
                        // Back off 30s before retrying — prevents tight log-spam loop while waiting for
                        // EnsureTopicsExistAsync to complete or an operator to create the topic.
                        if (ex.Error.Code == ErrorCode.UnknownTopicOrPart)
                        {
                            _logger.LogWarning(
                                "Batch consumer: topic {Topic} not found on broker — waiting 30s before retry. " +
                                "Ensure Kafka topic provisioning completed at startup.",
                                _topology.BatchTopic);
                            await Task.Delay(TimeSpan.FromSeconds(30), linkedToken).ConfigureAwait(false);
                        }
                        else
                        {
                            _logger.LogError(ex, "Kafka consume error: {Error}", ex.Error.Reason);
                        }
                        // Non-fatal: log and continue — broker may be temporarily unavailable
                    }
                    catch (OperationCanceledException)
                    {
                        _logger.LogInformation("Kafka consumer cancellation requested — initiating graceful shutdown");
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Unexpected error in consumer poll loop — backing off 5s");
                        await Task.Delay(TimeSpan.FromSeconds(5), linkedToken).ConfigureAwait(false);
                    }
                }

                // Graceful shutdown: wait for all in-flight handlers to complete before
                // closing the consumer so offsets are committed and no rebalance is triggered.
                await DrainInFlightTasksAsync();

            }, linkedToken);
        }
        finally
        {
            _consumer?.Close();
            _consumer?.Dispose();
            _dlqProducer?.Flush(TimeSpan.FromSeconds(10));
            _dlqProducer?.Dispose();
            _cancellationTokenSource?.Dispose();
            _logger.LogInformation("Kafka batch consumer closed cleanly");
        }
    }

    public Task StopConsumingAsync()
    {
        _cancellationTokenSource?.Cancel();
        return Task.CompletedTask;
    }

    // ── Partition event handlers ─────────────────────────────────────────────

    private void OnPartitionsAssigned(IConsumer<string, string> consumer, List<TopicPartition> partitions)
    {
        _logger.LogInformation(
            "CooperativeSticky — partitions assigned to this pod: [{Partitions}]",
            string.Join(", ", partitions.Select(p => p.Partition.Value)));

        _metrics.TrackKafkaMessage("partitions_assigned", _topology.BatchTopic, success: true);
    }

    private void OnPartitionsRevoked(IConsumer<string, string> consumer, List<TopicPartitionOffset> partitions)
    {
        _logger.LogWarning(
            "CooperativeSticky — partitions revoked (incremental rebalance): [{Partitions}]",
            string.Join(", ", partitions.Select(p => $"{p.Partition.Value}@{p.Offset}")));

        _metrics.TrackKafkaMessage("partitions_revoked", _topology.BatchTopic, success: true);
    }

    private void OnPartitionsLost(IConsumer<string, string> consumer, List<TopicPartitionOffset> partitions)
    {
        // Lost (not revoked) means the consumer was considered dead by the broker.
        // In-flight work for these partitions may be reprocessed — idempotent upserts handle duplicates.
        _logger.LogCritical(
            "Partitions LOST (consumer was considered dead by broker): [{Partitions}]. " +
            "In-flight batches may be redelivered. Idempotent upserts will handle duplicates.",
            string.Join(", ", partitions.Select(p => p.Partition.Value)));

        _metrics.TrackKafkaMessage("partitions_lost", _topology.BatchTopic, success: false);
    }

    // ── DLQ ─────────────────────────────────────────────────────────────────

    private async Task SendToDlqAsync(
        ConsumeResult<string, string> original,
        string errorReason,
        CancellationToken cancellationToken)
    {
        if (_dlqProducer is null) return;

        var dlqHeaders = new Headers();
        foreach (var h in original.Message.Headers)
            dlqHeaders.Add(h.Key, h.GetValueBytes());

        dlqHeaders.Add("dlq-error-reason", Encoding.UTF8.GetBytes(errorReason));
        dlqHeaders.Add("dlq-source-topic", Encoding.UTF8.GetBytes(original.Topic));
        dlqHeaders.Add("dlq-source-partition", Encoding.UTF8.GetBytes(original.Partition.Value.ToString()));
        dlqHeaders.Add("dlq-source-offset", Encoding.UTF8.GetBytes(original.Offset.Value.ToString()));
        dlqHeaders.Add("dlq-timestamp-utc", Encoding.UTF8.GetBytes(DateTime.UtcNow.ToString("O")));

        var dlqMessage = new Message<string, string>
        {
            Key = original.Message.Key,
            Value = original.Message.Value,
            Headers = dlqHeaders
        };

        await _dlqProducer.ProduceAsync(_topology.BatchDlqTopic, dlqMessage, cancellationToken);

        _logger.LogWarning(
            "Message [partition={Partition}, offset={Offset}] sent to DLQ — reason: {Reason}",
            original.Partition.Value, original.Offset.Value, errorReason);

        _metrics.TrackKafkaMessage("dlq_publish", _topology.BatchDlqTopic, success: true);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private void CommitOffset(ConsumeResult<string, string> result)
    {
        try
        {
            _consumer?.StoreOffset(result);
            _consumer?.Commit(result);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to commit offset [partition={Partition}, offset={Offset}]",
                result.Partition.Value, result.Offset.Value);
        }
    }

    private void EmitConsumerLag(ConsumeResult<string, string> result)
    {
        try
        {
            var watermarks = _consumer!.GetWatermarkOffsets(result.TopicPartition);
            var lag = Math.Max(0, watermarks.High.Value - result.Offset.Value - 1);
            _metrics.TrackKafkaConsumerLag(result.Topic, result.Partition.Value, lag);
        }
        catch
        {
            // Lag is advisory — never let metric emission break the consumer loop
        }
    }

    private void TrackInFlight(Task task)
    {
        lock (_inFlightLock)
        {
            _inFlightTasks.Add(task);
            // Prune completed tasks to prevent unbounded list growth
            _inFlightTasks.RemoveAll(t => t.IsCompleted);
        }
    }

    private async Task DrainInFlightTasksAsync()
    {
        Task[] snapshot;
        lock (_inFlightLock)
        {
            snapshot = [.. _inFlightTasks.Where(t => !t.IsCompleted)];
        }

        if (snapshot.Length == 0) return;

        _logger.LogInformation("Waiting for {Count} in-flight batch handlers to complete before shutdown...", snapshot.Length);

        try
        {
            await Task.WhenAll(snapshot).WaitAsync(TimeSpan.FromSeconds(60));
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("Graceful shutdown timed out after 60s — some in-flight batches may be redelivered");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error awaiting in-flight tasks during shutdown");
        }
    }

    private void OnError(IConsumer<string, string> _, Error error)
    {
        if (error.IsFatal)
            _logger.LogCritical("Kafka consumer FATAL error: Code={Code}, Reason={Reason}", error.Code, error.Reason);
        else
            _logger.LogError("Kafka consumer error: Code={Code}, Reason={Reason}", error.Code, error.Reason);
    }

    private void OnLog(IConsumer<string, string> _, LogMessage log)
    {
        var level = log.Level switch
        {
            SyslogLevel.Emergency or SyslogLevel.Alert or SyslogLevel.Critical => LogLevel.Critical,
            SyslogLevel.Error => LogLevel.Error,
            SyslogLevel.Warning => LogLevel.Warning,
            SyslogLevel.Notice or SyslogLevel.Info => LogLevel.Information,
            _ => LogLevel.Debug
        };
        _logger.Log(level, "Kafka: {Message}", log.Message);
    }
}
