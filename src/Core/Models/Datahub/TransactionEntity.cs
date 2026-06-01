using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.Datahub
{
    public class TransactionEntity
    {
        [JsonPropertyName("entityType")]
        public string EntityType { get; init; } = string.Empty;

        [JsonPropertyName("entityId")]
        public Guid EntityId { get; init; }

        [JsonPropertyName("productId")]
        public Guid ProductId { get; init; }

        [JsonPropertyName("externalKey")]
        public string ExternalKey { get; init; } = string.Empty;

        [JsonPropertyName("clientId")]
        public Guid ClientId { get; init; }

        [JsonPropertyName("entityMergeStatus")]
        public MergeStatus EntityMergeStatus { get; init; }

        [JsonPropertyName("transactionTimestamp")]
        public DateTimeOffset TransactionTimestamp { get; init; }
    }
}
