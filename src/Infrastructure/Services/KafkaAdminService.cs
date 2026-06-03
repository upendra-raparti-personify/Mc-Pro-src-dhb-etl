using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Options;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Infrastructure.Kafka;

namespace MCProHistoryMigration.Infrastructure.Services;

public class KafkaAdminService : IKafkaAdminService, IDisposable
{
    private readonly KafkaOptions _options;
    private readonly KafkaTopologyOptions _topology;
    private readonly ILogger<KafkaAdminService> _logger;
    private readonly IAdminClient _adminClient;

    public KafkaAdminService(
        IOptions<KafkaOptions> options,
        IOptions<KafkaTopologyOptions> topology,
        ILogger<KafkaAdminService> logger)
    {
        _options = options.Value;
        _topology = topology.Value;
        _logger = logger;

        var adminConfig = new AdminClientConfig { BootstrapServers = _topology.BootstrapServers };
        KafkaConfigFactory.ApplySecurityToAdmin(adminConfig, _topology);
        _adminClient = new AdminClientBuilder(adminConfig).Build();
    }

    /// <summary>
    /// Creates all pipeline topics (pipeline + DLQ) if they do not already exist on the broker.
    /// Safe to call on every startup — existing topics are left untouched.
    /// </summary>
    public async Task EnsureTopicsExistAsync(CancellationToken cancellationToken = default)
    {
        var topicsToEnsure = new[]
        {
            (_topology.BatchTopic,    _topology.PartitionCount, _topology.TopicRetentionMs),
            (_topology.JobsTopic,     _topology.PartitionCount, _topology.TopicRetentionMs),
            (_topology.BatchDlqTopic, _topology.PartitionCount, -1L),  // DLQ: infinite retention
            (_topology.JobsDlqTopic,  _topology.PartitionCount, -1L),
        };

        // Fetch existing topics once to avoid per-topic metadata calls
        Metadata brokerMetadata;
        try
        {
            // 8-second timeout — long enough for a cold MSK connection, short enough
            // that a misconfigured broker doesn't hold the provisioner task for too long.
            brokerMetadata = _adminClient.GetMetadata(TimeSpan.FromSeconds(8));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Kafka topic provisioning: could not reach broker at {Servers} — {ErrorType}: {Message}",
                _topology.BootstrapServers, ex.GetType().Name, ex.Message);
            throw;
        }

        var existingTopics = brokerMetadata.Topics
            .Where(t => t.Error.Code == ErrorCode.NoError)
            .Select(t => t.Topic)
            .ToHashSet(StringComparer.Ordinal);

        var toCreate = topicsToEnsure
            .Where(t => !existingTopics.Contains(t.Item1))
            .Select(t => new TopicSpecification
            {
                Name              = t.Item1,
                NumPartitions     = t.Item2,
                ReplicationFactor = (short)Math.Min(_topology.ReplicationFactor, brokerMetadata.Brokers.Count),
                Configs           = t.Item3 > 0
                    ? new Dictionary<string, string> { ["retention.ms"] = t.Item3.ToString() }
                    : new Dictionary<string, string> { ["retention.ms"] = "-1" }
            })
            .ToList();

        if (toCreate.Count == 0)
        {
            _logger.LogInformation("Kafka topic provisioning: all {Count} topics already exist", topicsToEnsure.Length);
            return;
        }

        _logger.LogInformation(
            "Kafka topic provisioning: creating {Count} missing topic(s): [{Topics}]",
            toCreate.Count, string.Join(", ", toCreate.Select(t => t.Name)));

        try
        {
            await _adminClient.CreateTopicsAsync(toCreate, new CreateTopicsOptions
            {
                RequestTimeout = TimeSpan.FromSeconds(30)
            });

            _logger.LogInformation("Kafka topic provisioning: topics created successfully");
        }
        catch (CreateTopicsException ex)
        {
            // Filter out "already exists" results — a race between two pods at startup is harmless
            var realErrors = ex.Results
                .Where(r => r.Error.Code != ErrorCode.TopicAlreadyExists)
                .ToList();

            if (realErrors.Count > 0)
            {
                foreach (var result in realErrors)
                    _logger.LogError("Failed to create topic {Topic}: {Error}", result.Topic, result.Error.Reason);
                throw;
            }

            _logger.LogInformation("Kafka topic provisioning: topics already existed (race condition, safe to ignore)");
        }
    }

    public Task<List<KafkaTopicInfo>> GetTopicsWithMessageCountAsync()
    {
        var metadata = _adminClient.GetMetadata(TimeSpan.FromSeconds(10));

        using var consumer = BuildQueryConsumer();

        var result = metadata.Topics
            .Where(t => !t.Topic.StartsWith("__"))
            .Select(t =>
            {
                long totalMessages = 0;
                foreach (var partition in t.Partitions)
                {
                    try
                    {
                        var tp = new TopicPartition(t.Topic, new Partition(partition.PartitionId));
                        var watermarks = consumer.QueryWatermarkOffsets(tp, TimeSpan.FromSeconds(5));
                        totalMessages += Math.Max(0, watermarks.High - watermarks.Low);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Could not query watermarks for {Topic} partition {Partition}",
                            t.Topic, partition.PartitionId);
                    }
                }
                return new KafkaTopicInfo
                {
                    TopicName = t.Topic,
                    MessageCount = totalMessages,
                    PartitionCount = t.Partitions.Count
                };
            })
            .OrderBy(t => t.TopicName)
            .ToList();

        return Task.FromResult(result);
    }

    public async Task PurgeTopicAsync(string topicName)
    {
        var metadata = _adminClient.GetMetadata(topicName, TimeSpan.FromSeconds(10));
        var topicMetadata = metadata.Topics.FirstOrDefault(t => t.Topic == topicName);

        if (topicMetadata == null || topicMetadata.Error.Code == ErrorCode.UnknownTopicOrPart)
            throw new InvalidOperationException($"Topic '{topicName}' not found");

        using var consumer = BuildQueryConsumer();

        var offsets = topicMetadata.Partitions
            .Select(p =>
            {
                var tp = new TopicPartition(topicName, new Partition(p.PartitionId));
                var watermarks = consumer.QueryWatermarkOffsets(tp, TimeSpan.FromSeconds(5));
                return new TopicPartitionOffset(tp, watermarks.High);
            })
            .ToList();

        _logger.LogInformation("Purging {Count} partitions for topic {Topic}", offsets.Count, topicName);

        await _adminClient.DeleteRecordsAsync(offsets);

        _logger.LogInformation("Purge complete for topic {Topic}", topicName);
    }

    public void Dispose() => _adminClient.Dispose();

    private IConsumer<Ignore, Ignore> BuildQueryConsumer() =>
        new ConsumerBuilder<Ignore, Ignore>(new ConsumerConfig
        {
            BootstrapServers = _options.BootstrapServers,
            // Fixed admin-only group ID — never subscribes or assigns partitions,
            // so it never joins a consumer group and cannot disrupt ETL consumers.
            GroupId = "kafka-etl-admin-query-group",
            EnableAutoCommit = false,
            EnablePartitionEof = false
        }).Build();
}
