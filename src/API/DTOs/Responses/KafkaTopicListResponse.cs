namespace MCProHistoryMigration.API.DTOs.Responses;

public class KafkaTopicListResponse
{
    public int TotalTopics { get; set; }
    public long TotalMessages { get; set; }
    public List<KafkaTopicSummary> Topics { get; set; } = [];
}

public class KafkaTopicSummary
{
    public string TopicName { get; set; } = string.Empty;
    public long MessageCount { get; set; }
    public int PartitionCount { get; set; }
}

public class KafkaPurgeResponse
{
    public string TopicName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTime PurgedAt { get; set; }
}
