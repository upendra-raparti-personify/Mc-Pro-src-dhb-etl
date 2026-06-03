using Confluent.Kafka;
using Microsoft.Extensions.Options;
using System.Text.Json;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.Kafka;

namespace MCProHistoryMigration.Extraction.Publisher;

/// <summary>
/// Publishes migration job requests to Kafka for asynchronous processing
/// </summary>
public interface IMigrationJobPublisher
{
    Task PublishMigrationJobAsync(MigrationJobMessage message, CancellationToken cancellationToken = default);
}

public class MigrationJobPublisher : IMigrationJobPublisher, IDisposable
{
    private readonly IProducer<string, string> _producer;
    private readonly KafkaOptions _kafkaOptions;
    private readonly KafkaTopologyOptions _topology;
    private readonly ILogger<MigrationJobPublisher> _logger;

    public MigrationJobPublisher(
        IOptions<KafkaOptions> kafkaOptions,
        IOptions<KafkaTopologyOptions> topology,
        ILogger<MigrationJobPublisher> logger)
    {
        _kafkaOptions = kafkaOptions.Value;
        _topology = topology.Value;
        _logger = logger;

        // Use KafkaConfigFactory for consistent SASL/SSL, compression, and retry settings.
        // Idempotence is intentionally disabled here: the Migration_Jobs DB table is the
        // source of truth — duplicate job messages are safe because the processor checks
        // job status before executing. Idempotence caused PID acquisition races at startup
        // that silently dropped bulk phase jobs.
        var config = KafkaConfigFactory.CreateProducerConfig(_topology);
        config.EnableIdempotence = false;
        config.ClientId = _kafkaOptions.ProducerGroupId;

        _producer = new ProducerBuilder<string, string>(config)
            .SetErrorHandler((_, error) =>
                _logger.LogError("Kafka producer error: {Reason}", error.Reason))
            .Build();

        _logger.LogInformation("MigrationJobPublisher initialized for topic: {Topic}",
            _kafkaOptions.MigrationJobsTopic);
    }

    public async Task PublishMigrationJobAsync(
        MigrationJobMessage message,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var messageJson = JsonSerializer.Serialize(message);
            // Deterministic key: routes all jobs for the same client to the same partition.
            // This preserves relative ordering of Phase 1 → Phase 2 → Phase 3 jobs for a
            // given client within the jobs topic, matching the batch topic key strategy.
            var partitionKey = PartitionKeyStrategy.ForJob(message.ClientId);
            var kafkaMessage = new Message<string, string>
            {
                Key = partitionKey,
                Value = messageJson,
                Headers = new Headers
                {
                    { "ClientId", System.Text.Encoding.UTF8.GetBytes(message.ClientId) },
                    { "RequestedAt", System.Text.Encoding.UTF8.GetBytes(message.RequestedAt.ToString("o")) }
                }
            };

            _logger.LogInformation(
                "Publishing migration job {MigrationId} to Kafka topic {Topic}",
                message.MigrationId, _kafkaOptions.MigrationJobsTopic);

            var result = await _producer.ProduceAsync(
                _kafkaOptions.MigrationJobsTopic,
                kafkaMessage,
                cancellationToken);

            _logger.LogInformation(
                "Successfully published migration job {MigrationId} to partition {Partition} at offset {Offset}",
                message.MigrationId, result.Partition.Value, result.Offset.Value);
        }
        catch (ProduceException<string, string> ex)
        {
            _logger.LogError(ex,
                "Failed to publish migration job {MigrationId} to Kafka: {Error}",
                message.MigrationId, ex.Error.Reason);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Unexpected error publishing migration job {MigrationId}",
                message.MigrationId);
            throw;
        }
    }

    public void Dispose()
    {
        _producer?.Flush(TimeSpan.FromSeconds(10));
        _producer?.Dispose();
    }
}
