using System.Text.Json.Serialization;
using MCProHistoryMigration.Core.Models.Datahub;

public class TransactionResponse
{
    [JsonPropertyName("transactionId")]
    public Guid TransactionId { get; init; }

    [JsonPropertyName("totalEntities")]
    public int TotalEntities { get; init; }

    [JsonPropertyName("entities")]
    public List<TransactionEntity> Entities { get; init; } = new();
}