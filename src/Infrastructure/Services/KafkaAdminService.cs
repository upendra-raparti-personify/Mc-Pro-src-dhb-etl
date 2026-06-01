using Confluent.Kafka;
using Microsoft.Extensions.Options;
using MCProHistoryMigration.Core.Interfaces;
using MCProHistoryMigration.Core.Models.Domain;
using MCProHistoryMigration.Infrastructure.Configuration;

namespace MCProHistoryMigration.Infrastructure.Services;

public class KafkaAdminService : IKafkaAdminService, IDisposable
{
    private readonly KafkaOptions _options;
    private readonly ILogger<KafkaAdminService> _logger;
    private readonly IAdminClient _adminClient;

    public KafkaAdminService(IOptions<KafkaOptions> options, ILogger<KafkaAdminService> logger)
    {
        _options = options.Value;
        _logger = logger;
        _adminClient = new AdminClientBuilder(new AdminClientConfig
        {
            BootstrapServers = _options.BootstrapServers
        }).Build();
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
