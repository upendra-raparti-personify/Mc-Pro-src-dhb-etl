using MCProHistoryMigration.Core.Models.Domain;

namespace MCProHistoryMigration.Core.Interfaces;

public interface IKafkaAdminService
{
    Task<List<KafkaTopicInfo>> GetTopicsWithMessageCountAsync();
    Task PurgeTopicAsync(string topicName);
    Task EnsureTopicsExistAsync(CancellationToken cancellationToken = default);
}
