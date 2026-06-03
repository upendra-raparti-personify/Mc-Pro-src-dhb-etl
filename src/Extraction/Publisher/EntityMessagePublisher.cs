using Confluent.Kafka;
using Microsoft.Extensions.Options;
using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Interfaces.Messaging;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using Microsoft.Extensions.DependencyInjection;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.Kafka;

namespace MCProHistoryMigration.Extraction.Publisher;

/// <summary>
/// Kafka message publisher for migration batches with automatic size-based splitting.
///
/// Partition key: "{clientId}:{entityType}" — deterministic routing guarantees all
/// records for the same client+entity land on one partition (ordering preserved) while
/// spreading work across partitions (no hotspot). See PartitionKeyStrategy.
/// </summary>
public class EntityMessagePublisher : IMessagePublisher, IDisposable
{
    private readonly KafkaOptions _options;
    private readonly KafkaTopologyOptions _topology;
    private readonly ILogger<EntityMessagePublisher> _logger;
    private readonly ProducerConfig _producerConfig;
    private readonly IDataDogMetrics _metrics;
    private readonly Lazy<IProducer<string, string>> _producer;
    private readonly IServiceScopeFactory _scopeFactory;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public EntityMessagePublisher(
        IOptions<KafkaOptions> options,
        IOptions<KafkaTopologyOptions> topology,
        ILogger<EntityMessagePublisher> logger,
        IDataDogMetrics metrics,
        IServiceScopeFactory scopeFactory)
    {
        _options = options.Value;
        _topology = topology.Value;
        _logger = logger;
        _metrics = metrics;
        // IServiceScopeFactory is used to resolve IMigrationRepository per operation
        // because EntityMessagePublisher is Singleton while IMigrationRepository is Scoped.
        // Capturing a Scoped service directly in a Singleton constructor causes a captive
        // dependency — the scoped instance outlives its intended lifetime.
        _scopeFactory = scopeFactory;

        _producerConfig = KafkaConfigFactory.CreateProducerConfig(_topology);
        // ClientId kept from legacy KafkaOptions so existing DataDog tags are unchanged
        _producerConfig.ClientId = _options.ProducerGroupId;

        _producer = new Lazy<IProducer<string, string>>(() =>
        {
            var producer = new ProducerBuilder<string, string>(_producerConfig)
                .SetErrorHandler((_, e) =>
                {
                    if (e.IsFatal)
                    {
                        _logger.LogCritical(
                            "Kafka producer fatal error: Code={ErrorCode}, Reason={Reason}",
                            e.Code, e.Reason);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "Kafka producer error: Code={ErrorCode}, Reason={Reason}",
                            e.Code, e.Reason);
                    }
                })
                .SetLogHandler((_, log) =>
                {
                    var logLevel = log.Level switch
                    {
                        SyslogLevel.Emergency or SyslogLevel.Alert or SyslogLevel.Critical => LogLevel.Critical,
                        SyslogLevel.Error => LogLevel.Error,
                        SyslogLevel.Warning => LogLevel.Warning,
                        SyslogLevel.Notice or SyslogLevel.Info => LogLevel.Information,
                        _ => LogLevel.Debug
                    };

                    _logger.Log(logLevel, "Kafka: {Message}", log.Message);
                })
                .Build();

            _logger.LogInformation(
                "Kafka producer initialized - Server: {BootstrapServers}, Topic: {Topic}, MaxMessageBytes: {MaxBytes}, Idempotence: {Idempotence}, Compression: {Compression}",
                _topology.BootstrapServers, _options.Topic, _producerConfig.MessageMaxBytes,
                _producerConfig.EnableIdempotence, _producerConfig.CompressionType);

            return producer;
        });
    }

    public async Task PublishBatchAsync(migration_batches batch, CancellationToken cancellationToken = default)
    {
        var messageSize = CalculateMessageSize(batch);
        var maxKafkaSize = _producerConfig.MessageMaxBytes ?? 1048576;
        var safeMaxSize = (int)(maxKafkaSize * 0.9);

        _logger.LogDebug(
            "Publishing batch {BatchId} ({EntityType}) - Records: {RecordCount}, Size: {Size} bytes ({Percentage:F1}% of safe limit)",
            batch.BatchId, batch.EntityType, batch.Records.Count, messageSize, (messageSize * 100.0 / safeMaxSize));

        if (messageSize > safeMaxSize)
        {
            var avgRecordSize = messageSize / batch.RecordCount;
            var targetRecordsPerBatch = (int)((safeMaxSize * 0.8) / avgRecordSize);

            _logger.LogWarning(
                "Batch {BatchId} size {Size} bytes EXCEEDS safe limit {SafeLimit} bytes. " +
                "AUTO-SPLITTING into ~{SubBatchCount} batches with {TargetRecords} records each.",
                batch.BatchId, messageSize, safeMaxSize,
                (int)Math.Ceiling((double)batch.RecordCount / targetRecordsPerBatch), targetRecordsPerBatch);

            _metrics.TrackKafkaMessage("oversized_batch_auto_split", _options.Topic, success: false);

            try
            {
                await SplitAndPublishBatchAsync(batch, targetRecordsPerBatch, cancellationToken);
                _logger.LogInformation("Successfully auto-split oversized batch {BatchId}", batch.BatchId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to split/publish batch {BatchId} (Size: {Size} bytes, Target: {TargetRecords} records/batch)",
                    batch.BatchId, messageSize, targetRecordsPerBatch);
                throw;
            }

            return;
        }

        if (messageSize > (int)(safeMaxSize * 0.8))
        {
            _logger.LogWarning(
                "Batch {BatchId} size {Size} bytes approaching limit ({Percentage:F1}% of safe limit). Consider reducing batch size.",
                batch.BatchId, messageSize, (messageSize * 100.0 / safeMaxSize));
        }

        await PublishSingleBatchAsync(batch, cancellationToken);
    }

    /// <summary>
    /// Publish multiple batches
    /// </summary>
    public async Task PublishBatchesAsync(IEnumerable<migration_batches> batches, CancellationToken cancellationToken = default)
    {
        var batchList = batches.ToList();

        _logger.LogInformation(
            "Publishing {BatchCount} batches to Kafka topic {Topic}",
            batchList.Count, _options.Topic);

        var sw = Stopwatch.StartNew();
        var successCount = 0;
        var failureCount = 0;

        foreach (var batch in batchList)
        {
            try
            {
                await PublishBatchAsync(batch, cancellationToken);
                successCount++;
            }
            catch (Exception ex)
            {
                failureCount++;
                _logger.LogError(ex,
                    "Failed to publish batch {BatchId} (batch {Current}/{Total})",
                    batch.BatchId, successCount + failureCount, batchList.Count);
                throw;
            }
        }

        sw.Stop();
        _logger.LogInformation(
            "Completed publishing {Total} batches in {Duration}ms: {Success} succeeded, {Failed} failed",
            batchList.Count, sw.ElapsedMilliseconds, successCount, failureCount);
    }

    private async Task SplitAndPublishBatchAsync(
        migration_batches originalBatch,
        int targetRecordsPerBatch,
        CancellationToken cancellationToken)
    {
        if (targetRecordsPerBatch <= 0)
        {
            _logger.LogError(
                "Cannot split batch {BatchId} - target records per batch is {Target}. Records are too large for Kafka.",
                originalBatch.BatchId, targetRecordsPerBatch);
            throw new InvalidOperationException(
                $"Batch {originalBatch.BatchId} contains records that exceed Kafka message size limits individually.");
        }

        var allRecords = originalBatch.Records;
        var totalRecords = allRecords.Count;
        var correlationId = originalBatch.BatchId.ToString("N")[..8];
        var maxKafkaSize = _producerConfig.MessageMaxBytes ?? 1048576;
        var safeMaxSize = (int)(maxKafkaSize * 0.9);

        _logger.LogInformation(
            "[SPLIT-{CorrelationId}] Splitting batch {BatchId} ({RecordCount} records) - Initial target: {TargetRecords} records per sub-batch",
            correlationId, originalBatch.BatchId, totalRecords, targetRecordsPerBatch);

        _metrics.TrackKafkaMessage("batch_split_started", _options.Topic, success: true);

        var successfulSubBatches = 0;
        var failedSubBatches = 0;
        var currentIndex = 0;

        while (currentIndex < totalRecords)
        {
            var remainingRecords = totalRecords - currentIndex;
            var recordsToTake = Math.Min(targetRecordsPerBatch, remainingRecords);

            // Keep reducing recordsToTake until we find a size that fits or we get down to 1 record
            migration_batches? validSubBatch = null;
            int actualRecordCount = recordsToTake;

            while (actualRecordCount > 0 && validSubBatch == null)
            {
                var subBatchRecords = allRecords.Skip(currentIndex).Take(actualRecordCount).ToList();

                var testSubBatch = new migration_batches
                {
                    BatchId = Guid.NewGuid(),
                    MigrationId = originalBatch.MigrationId,
                    MdpClientId = originalBatch.MdpClientId,
                    EntityType = originalBatch.EntityType,
                    BatchNumber = originalBatch.BatchNumber,
                    RecordCount = subBatchRecords.Count,
                    Status = originalBatch.Status,
                    CreatedAt = DateTime.UtcNow,
                    Records = subBatchRecords
                };

                foreach (var record in subBatchRecords)
                {
                    record.BatchId = testSubBatch.BatchId;
                }

                var subBatchSize = CalculateMessageSize(testSubBatch);

                if (subBatchSize <= safeMaxSize)
                {
                    // Found a valid size
                    validSubBatch = testSubBatch;

                    _logger.LogInformation(
                        "[SPLIT-{CorrelationId}] Created sub-batch {SubBatchId} with {RecordCount} records, size: {Size} bytes ({Percentage:F1}% of safe limit)",
                        correlationId, testSubBatch.BatchId, actualRecordCount, subBatchSize, (subBatchSize * 100.0 / safeMaxSize));
                }
                else
                {
                    if (actualRecordCount == 1)
                    {
                        // Single record exceeds safe size - this is a fatal error
                        _logger.LogError(
                            "[SPLIT-{CorrelationId}] FATAL: Single record at index {RecordIndex} size {Size} bytes EXCEEDS safe limit {SafeLimit} bytes! " +
                            "Record ID: {RecordId}, External ID: {ExternalId}. Individual record is too large for Kafka.",
                            correlationId, currentIndex, subBatchSize, safeMaxSize, subBatchRecords[0].RecordId, subBatchRecords[0].ExternalId);

                        _metrics.TrackKafkaMessage("single_record_too_large", _options.Topic, success: false);

                        throw new InvalidOperationException(
                            $"Single record {subBatchRecords[0].RecordId} (External ID: {subBatchRecords[0].ExternalId}) " +
                            $"size {subBatchSize} bytes exceeds Kafka safe limit {safeMaxSize} bytes. Record is too large to publish.");
                    }

                    // Reduce by 50% and try again
                    var previousCount = actualRecordCount;
                    actualRecordCount = Math.Max(1, actualRecordCount / 2);

                    _logger.LogWarning(
                        "[SPLIT-{CorrelationId}] Sub-batch with {PreviousCount} records ({Size} bytes) exceeds safe limit {SafeLimit} bytes. " +
                        "Reducing to {NewCount} records and retrying...",
                        correlationId, previousCount, subBatchSize, safeMaxSize, actualRecordCount);

                    _metrics.TrackKafkaMessage("sub_batch_size_adjusted", _options.Topic, success: true);
                }
            }

            if (validSubBatch == null)
            {
                // This should never happen due to the single record check above, but add as safety
                _logger.LogError(
                    "[SPLIT-{CorrelationId}] Failed to create valid sub-batch at index {RecordIndex}. This should not happen.",
                    correlationId, currentIndex);
                throw new InvalidOperationException("Failed to create valid sub-batch");
            }

            // Publish the valid sub-batch
            var subBatchNumber = successfulSubBatches + failedSubBatches + 1;

            _logger.LogInformation(
                "[SPLIT-{CorrelationId}] Publishing sub-batch #{SubBatchNumber}: {SubBatchId} ({RecordCount} records, {Size} bytes - {Percentage:F1}% of safe limit, starting at index {StartIndex})",
                correlationId, subBatchNumber, validSubBatch.BatchId, validSubBatch.RecordCount,
           CalculateMessageSize(validSubBatch), (CalculateMessageSize(validSubBatch) * 100.0 / safeMaxSize), currentIndex);

            try
            {
                using var dbScope = _scopeFactory.CreateScope();
                var repository = dbScope.ServiceProvider.GetRequiredService<IMigrationRepository>();
                await repository.CreateBatchAsync(validSubBatch, cancellationToken);
                await repository.UpdateRecordsAsync(validSubBatch.Records, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "[SPLIT-{CorrelationId}] Failed to save sub-batch {SubBatchId} (sub-batch #{SubBatchNumber}) to database",
                    correlationId, validSubBatch.BatchId, subBatchNumber);
                failedSubBatches++;
                throw;
            }

            try
            {
                await PublishSingleBatchAsync(validSubBatch, cancellationToken);
                successfulSubBatches++;
                currentIndex += validSubBatch.RecordCount;

                _logger.LogDebug(
                    "[SPLIT-{CorrelationId}] Progress: {ProcessedRecords}/{TotalRecords} records processed ({Percentage:F1}%)",
                    correlationId, currentIndex, totalRecords, (currentIndex * 100.0 / totalRecords));
            }
            catch (Exception ex)
            {
                failedSubBatches++;
                _logger.LogError(ex,
                    "[SPLIT-{CorrelationId}] Failed to publish sub-batch {SubBatchId} (sub-batch #{SubBatchNumber}). Saved to DB but Kafka publish failed.",
                    correlationId, validSubBatch.BatchId, subBatchNumber);
                _metrics.TrackKafkaMessage("sub_batch_publish_failed", _options.Topic, success: false);
                throw;
            }
        }

        _logger.LogInformation(
            "[SPLIT-{CorrelationId}] Batch split summary: {SuccessCount}/{TotalBatches} sub-batches published successfully, {TotalRecords} total records processed",
            correlationId, successfulSubBatches, successfulSubBatches + failedSubBatches, totalRecords);

        try
        {
            originalBatch.Status = RecordStatus.Completed;
            originalBatch.ProcessedAt = DateTime.UtcNow;
            using var finalScope = _scopeFactory.CreateScope();
            var finalRepository = finalScope.ServiceProvider.GetRequiredService<IMigrationRepository>();
            await finalRepository.UpdateBatchAsync(originalBatch, cancellationToken);

            _logger.LogInformation(
                "[SPLIT-{CorrelationId}] Updated original batch {BatchId} status to Completed",
                correlationId, originalBatch.BatchId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[SPLIT-{CorrelationId}] Failed to update original batch {BatchId} status after splitting into {SubBatchCount} sub-batches. " +
                "{SuccessfulCount} sub-batches published successfully. Manual database update recommended.",
                correlationId, originalBatch.BatchId, successfulSubBatches + failedSubBatches, successfulSubBatches);
        }

        if (failedSubBatches == 0)
        {
            _metrics.TrackKafkaMessage("batch_split_completed", _options.Topic, success: true);
        }
        else
        {
            _metrics.TrackKafkaMessage("batch_split_completed_with_failures", _options.Topic, success: false);
        }
    }

    /// <summary>
    /// Measures the serialised JSON size of <paramref name="batch"/> using
    /// <see cref="ArrayBufferWriter{T}"/> to avoid allocating an intermediate string
    /// and a separate byte array — both of which would land on the Large Object Heap
    /// for batches larger than ~85 KB, causing Gen2 GC pauses under 100 K-record load.
    ///
    /// The 64 KB initial capacity covers the majority of normal batches (≤ ~250 records
    /// at typical sizes) with zero LOH allocation.  The writer grows from the pool only
    /// when the batch genuinely exceeds that threshold, and the backing array is released
    /// at the end of the call — no pinned memory, no LOH retention.
    /// </summary>
    private int CalculateMessageSize(migration_batches batch)
    {
        try
        {
            // 64 KB initial buffer — covers most batches without a heap resize
            var bufferWriter = new ArrayBufferWriter<byte>(initialCapacity: 65_536);
            using var writer = new Utf8JsonWriter(bufferWriter,
                new JsonWriterOptions { SkipValidation = true });

            JsonSerializer.Serialize(writer, batch, JsonOptions);
            writer.Flush();

            const int kafkaHeaderOverhead = 1_024; // key + custom headers
            return bufferWriter.WrittenCount + kafkaHeaderOverhead;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to calculate message size for batch {BatchId}", batch.BatchId);

            var estimatedSize = batch.RecordCount * 10_000;
            _logger.LogWarning(
                "Using fallback size estimation for batch {BatchId}: {EstimatedSize} bytes ({RecordCount} records × 10 KB). This may be inaccurate.",
                batch.BatchId, estimatedSize, batch.RecordCount);

            return estimatedSize;
        }
    }

    private async Task PublishSingleBatchAsync(migration_batches batch, CancellationToken cancellationToken)
    {
        var producer = _producer.Value;
        var sw = Stopwatch.StartNew();

        try
        {
            var message = JsonSerializer.Serialize(batch, JsonOptions);
            // Deterministic partition key: routes all records for the same
            // client+entity to one partition, preserving phase ordering guarantees.
            var partitionKey = PartitionKeyStrategy.ForBatch(batch);
            PartitionKeyStrategy.AssertValid(partitionKey);

            var kafkaMessage = new Message<string, string>
            {
                Key = partitionKey,
                Value = message,
                Headers = new Headers
                {
                    { "migration-id", Encoding.UTF8.GetBytes(batch.MigrationId.ToString()) },
                    { "entity-type", Encoding.UTF8.GetBytes(batch.EntityType) },
                    { "batch-number", Encoding.UTF8.GetBytes(batch.BatchNumber.ToString()) },
                    { "record-count", Encoding.UTF8.GetBytes(batch.Records.Count.ToString()) },
                    { "batch-id", Encoding.UTF8.GetBytes(batch.BatchId.ToString()) },
                    { "correlation-id", Encoding.UTF8.GetBytes(Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")) }
                }
            };

            // Adaptive backpressure: when the producer's internal queue is full (the broker
            // is not keeping up) we back off exponentially rather than hammering the queue
            // and escalating to an unrecoverable error.
            DeliveryResult<string, string> result = null!; // assigned in the retry loop or loop throws
            const int maxQueueFullRetries = 5;
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    result = await producer.ProduceAsync(_options.Topic, kafkaMessage, cancellationToken);
                    break; // success
                }
                catch (ProduceException<string, string> qex)
                    when (qex.Error.Code == ErrorCode.Local_QueueFull && attempt < maxQueueFullRetries)
                {
                    var backoffMs = 100 * (int)Math.Pow(2, attempt); // 100 → 200 → 400 → 800 → 1600 ms
                    _logger.LogWarning(
                        "Kafka LocalQueueFull for batch {BatchId} — producer queue saturated. " +
                        "Backpressure attempt {Attempt}/{Max}, backing off {Backoff}ms.",
                        batch.BatchId, attempt + 1, maxQueueFullRetries, backoffMs);

                    _metrics.TrackKafkaMessageRetry("publish_queue_full", _options.Topic);
                    await Task.Delay(backoffMs, cancellationToken);
                }
            }

            sw.Stop();

            _logger.LogInformation(
                "Published batch {BatchId} to {Topic} [Partition: {Partition}, Offset: {Offset}] - {RecordCount} records in {Duration}ms",
                batch.BatchId, result.Topic, result.Partition.Value, result.Offset.Value, batch.Records.Count, sw.ElapsedMilliseconds);

            _metrics.TrackKafkaMessage("publish", _options.Topic, success: true);
        }
        catch (ProduceException<string, string> ex)
        {
            sw.Stop();

            if (ex.Error.Code == ErrorCode.MsgSizeTooLarge)
            {
                var messageSize = CalculateMessageSize(batch);
                _logger.LogError(
                    "Kafka rejected batch {BatchId} on topic {Topic} - MESSAGE TOO LARGE after {Duration}ms! " +
                    "Size: {Size} bytes, Records: {RecordCount}, Kafka limit: {Limit} bytes. This should have been auto-split.",
                    batch.BatchId, _options.Topic, sw.ElapsedMilliseconds, messageSize, batch.RecordCount, _producerConfig.MessageMaxBytes);
            }
            else
            {
                _logger.LogError(ex,
                    "Failed to publish batch {BatchId} to {Topic} after {Duration}ms - Error: {ErrorCode} ({ErrorReason})",
                    batch.BatchId, _options.Topic, sw.ElapsedMilliseconds, ex.Error.Code, ex.Error.Reason);
            }

            _metrics.TrackKafkaMessage("publish", _options.Topic, success: false);
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogError(ex,
                "Unexpected error publishing batch {BatchId} to {Topic} after {Duration}ms",
                batch.BatchId, _options.Topic, sw.ElapsedMilliseconds);

            _metrics.TrackKafkaMessage("publish", _options.Topic, success: false);
            throw;
        }
    }

    public void Dispose()
    {
        if (_producer.IsValueCreated)
        {
            _producer.Value?.Dispose();
            _logger.LogDebug("Kafka producer disposed");
        }
    }
}
