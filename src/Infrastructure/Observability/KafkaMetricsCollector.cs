using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MCProHistoryMigration.Infrastructure.Observability;

/// <summary>
/// OpenTelemetry-compatible Kafka metrics using System.Diagnostics.Metrics.
///
/// These metrics are exported via the OpenTelemetry SDK (configured in Program.cs)
/// to Prometheus for Grafana dashboards and KEDA external metrics, alongside the
/// existing DataDog StatsD metrics which are preserved unchanged.
///
/// Naming convention: lowercase dotted names matching OpenTelemetry semantic conventions
/// (https://opentelemetry.io/docs/specs/semconv/messaging/kafka/).
///
/// Usage: inject IKafkaMetrics, call the appropriate method from producer/consumer.
/// Registration: builder.Services.AddSingleton<IKafkaMetrics, KafkaMetricsCollector>()
/// </summary>
public interface IKafkaMetrics
{
    void RecordProduced(string topic, string entityType, bool success, double durationMs);
    void RecordConsumed(string topic, string entityType, bool success, double durationMs);
    void RecordConsumerLag(string topic, int partition, long lag);
    void RecordDlq(string topic, string reason);
    void RecordRebalance(string topic, string eventType, int partitionCount);
    void RecordBatchSplit(string topic);
    void RecordProcessingBatchSize(string entityType, int recordCount);
}

public sealed class KafkaMetricsCollector : IKafkaMetrics, IDisposable
{
    public static readonly string MeterName = "MCPro.Migration.Kafka";
    public static readonly ActivitySource ActivitySource = new(MeterName, "1.0.0");

    private readonly Meter _meter;

    // Counters
    private readonly Counter<long> _messagesProduced;
    private readonly Counter<long> _messagesConsumed;
    private readonly Counter<long> _dlqMessages;
    private readonly Counter<long> _rebalanceEvents;
    private readonly Counter<long> _batchSplits;

    // Histograms (distributions)
    private readonly Histogram<double> _produceLatencyMs;
    private readonly Histogram<double> _consumeLatencyMs;
    private readonly Histogram<int> _batchRecordCount;

    // Observable gauge per (topic, partition) is wired via a concurrent dictionary
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _lagByPartition = new();
    private readonly ObservableGauge<long> _consumerLagGauge;

    public KafkaMetricsCollector()
    {
        _meter = new Meter(MeterName, "1.0.0");

        _messagesProduced = _meter.CreateCounter<long>(
            "kafka.producer.messages",
            unit: "{message}",
            description: "Total messages produced to Kafka");

        _messagesConsumed = _meter.CreateCounter<long>(
            "kafka.consumer.messages",
            unit: "{message}",
            description: "Total messages consumed from Kafka");

        _dlqMessages = _meter.CreateCounter<long>(
            "kafka.consumer.dlq",
            unit: "{message}",
            description: "Messages routed to the dead-letter queue");

        _rebalanceEvents = _meter.CreateCounter<long>(
            "kafka.consumer.rebalance",
            unit: "{event}",
            description: "Consumer group rebalance events");

        _batchSplits = _meter.CreateCounter<long>(
            "kafka.producer.batch_splits",
            unit: "{event}",
            description: "Number of batches auto-split due to size limit");

        _produceLatencyMs = _meter.CreateHistogram<double>(
            "kafka.producer.duration",
            unit: "ms",
            description: "Time to produce a message to Kafka");

        _consumeLatencyMs = _meter.CreateHistogram<double>(
            "kafka.consumer.processing_duration",
            unit: "ms",
            description: "Time to process a consumed message end-to-end");

        _batchRecordCount = _meter.CreateHistogram<int>(
            "kafka.consumer.batch_record_count",
            unit: "{record}",
            description: "Number of entity records per consumed batch");

        _consumerLagGauge = _meter.CreateObservableGauge<long>(
            "kafka.consumer.lag",
            observeValues: ObserveLag,
            unit: "{message}",
            description: "Current consumer lag per (topic, partition)");
    }

    public void RecordProduced(string topic, string entityType, bool success, double durationMs)
    {
        var tags = new TagList
        {
            { "topic", topic },
            { "entity_type", entityType },
            { "status", success ? "success" : "failure" }
        };
        _messagesProduced.Add(1, tags);
        _produceLatencyMs.Record(durationMs, tags);
    }

    public void RecordConsumed(string topic, string entityType, bool success, double durationMs)
    {
        var tags = new TagList
        {
            { "topic", topic },
            { "entity_type", entityType },
            { "status", success ? "success" : "failure" }
        };
        _messagesConsumed.Add(1, tags);
        _consumeLatencyMs.Record(durationMs, tags);
    }

    public void RecordConsumerLag(string topic, int partition, long lag)
    {
        var key = $"{topic}:{partition}";
        _lagByPartition[key] = lag;
    }

    public void RecordDlq(string topic, string reason)
    {
        _dlqMessages.Add(1, new TagList { { "topic", topic }, { "reason", reason } });
    }

    public void RecordRebalance(string topic, string eventType, int partitionCount)
    {
        _rebalanceEvents.Add(1, new TagList
        {
            { "topic", topic },
            { "event_type", eventType },
            { "partition_count", partitionCount.ToString() }
        });
    }

    public void RecordBatchSplit(string topic)
    {
        _batchSplits.Add(1, new TagList { { "topic", topic } });
    }

    public void RecordProcessingBatchSize(string entityType, int recordCount)
    {
        _batchRecordCount.Record(recordCount, new TagList { { "entity_type", entityType } });
    }

    private IEnumerable<Measurement<long>> ObserveLag()
    {
        foreach (var (key, lag) in _lagByPartition)
        {
            var parts = key.Split(':');
            if (parts.Length == 2)
                yield return new Measurement<long>(lag,
                    new KeyValuePair<string, object?>("topic", parts[0]),
                    new KeyValuePair<string, object?>("partition", parts[1]));
        }
    }

    public void Dispose() => _meter.Dispose();
}
