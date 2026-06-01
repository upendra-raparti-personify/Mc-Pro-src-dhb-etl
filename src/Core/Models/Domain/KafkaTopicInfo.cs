namespace MCProHistoryMigration.Core.Models.Domain;

public class KafkaTopicInfo
{
    public string TopicName { get; set; } = string.Empty;
    public long MessageCount { get; set; }
    public int PartitionCount { get; set; }
}
