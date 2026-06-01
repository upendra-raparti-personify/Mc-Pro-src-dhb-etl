using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// Payment model conforming strictly to the PaymentV2 JSON schema.
/// </summary>
[JsonConverter(typeof(PaymentDataHubModelV2Converter))]
public class PaymentDataHubModelV2 : CommonModel
{
    [JsonPropertyName("Type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("Amount")]
    public decimal Amount { get; set; }

    [JsonPropertyName("Currency")]
    public string Currency { get; set; } = string.Empty;

    // ISO 8601 date-time string
    [JsonPropertyName("Date")]
    public string Date { get; set; } = string.Empty;

    [JsonPropertyName("Status")]
    public string? Status { get; set; }

    [JsonPropertyName("Card")]
    public CardDetails? Card { get; set; }

    [JsonPropertyName("BankDetails")]
    public PaymentBankDetails? BankDetails { get; set; }

    [JsonPropertyName("CheckNumber")]
    public string? CheckNumber { get; set; }

    [JsonPropertyName("Merchant")]
    public string? Merchant { get; set; }

    [JsonPropertyName("PaymentLines")]
    public List<PaymentLine>? PaymentLines { get; set; }

    // V2: array of GUIDs
    [JsonPropertyName("OrderIds")]
    public List<string>? OrderIds { get; set; }

    // V2: array of GUIDs
    [JsonPropertyName("InvoiceIds")]
    public List<string>? InvoiceIds { get; set; }

    [JsonPropertyName("AdditionalDetails")]
    public Dictionary<string, object?>? AdditionalDetails { get; set; }
}

public class CardDetails
{
    [JsonPropertyName("Type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("TokenizedId")]
    public string? TokenizedId { get; init; }

    [JsonPropertyName("Last4")]
    public string? Last4 { get; init; }

    [JsonPropertyName("TransactionId")]
    public string? TransactionId { get; init; }

    [JsonPropertyName("CardExp")]
    public string? CardExp { get; init; }

    [JsonPropertyName("CardHolderName")]
    public string? CardHolderName { get; init; }
}

public class PaymentBankDetails
{
    [JsonPropertyName("BankName")]
    public string BankName { get; init; } = string.Empty;

    [JsonPropertyName("RoutingNumber")]
    public string? RoutingNumber { get; init; }

    [JsonPropertyName("Last4")]
    public string? Last4 { get; init; }
}

public class PaymentLine
{
    [JsonPropertyName("PaymentLineId")]
    public string? PaymentLineId { get; init; }

    [JsonPropertyName("PaymentLineItemId")]
    public string? PaymentLineItemId { get; init; }

    [JsonPropertyName("Amount")]
    public decimal? Amount { get; init; }

    [JsonPropertyName("BaseCurrency")]
    public string? BaseCurrency { get; init; }

    [JsonPropertyName("LocalCurrency")]
    public string? LocalCurrency { get; init; }
}

/// <summary>
/// Flattens the /v1/payment API envelope (top-level externalId/clientId + nested data fields)
/// into PaymentDataHubModelV2 during deserialization. Handles both API wire format (camelCase
/// under "data") and the stored flat format (PascalCase at root) so round-trips work cleanly.
/// </summary>
public class PaymentDataHubModelV2Converter : JsonConverter<PaymentDataHubModelV2>
{
    private static readonly JsonSerializerOptions InnerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public override PaymentDataHubModelV2 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;

        string? externalId = DataHubConverterHelpers.TryGet(root, "externalId", "ExternalId")?.GetString();

        int? clientId = null;
        var cidEl = DataHubConverterHelpers.TryGet(root, "clientId", "ClientId");
        if (cidEl.HasValue && cidEl.Value.ValueKind == JsonValueKind.Number)
            clientId = cidEl.Value.GetInt32();

        // Flatten nested "data" envelope if present
        var fields = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            ? data
            : root;

        string type     = DataHubConverterHelpers.GetStr(fields, "type",     "Type")     ?? string.Empty;
        string currency = DataHubConverterHelpers.GetStr(fields, "currency", "Currency") ?? string.Empty;
        string date     = DataHubConverterHelpers.GetStr(fields, "date",     "Date")     ?? string.Empty;
        string? status  = DataHubConverterHelpers.GetStr(fields, "status",   "Status");
        string? checkNumber = DataHubConverterHelpers.GetStr(fields, "checkNumber", "CheckNumber");
        string? merchant    = DataHubConverterHelpers.GetStr(fields, "merchant",    "Merchant");

        decimal amount = DataHubConverterHelpers.GetDecimal(fields, "amount", "Amount");

        CardDetails? card = null;
        var cardEl = DataHubConverterHelpers.TryGet(fields, "card", "Card");
        if (cardEl.HasValue && cardEl.Value.ValueKind == JsonValueKind.Object)
            card = new CardDetails
            {
                Type            = DataHubConverterHelpers.GetStr(cardEl.Value, "type",            "Type")            ?? string.Empty,
                TokenizedId     = DataHubConverterHelpers.GetStr(cardEl.Value, "tokenizedId",     "TokenizedId"),
                Last4           = DataHubConverterHelpers.GetStr(cardEl.Value, "last4",           "Last4"),
                TransactionId   = DataHubConverterHelpers.GetStr(cardEl.Value, "transactionId",   "TransactionId"),
                CardExp         = DataHubConverterHelpers.GetStr(cardEl.Value, "cardExp",         "CardExp"),
                CardHolderName  = DataHubConverterHelpers.GetStr(cardEl.Value, "cardHolderName",  "CardHolderName")
            };

        PaymentBankDetails? bankDetails = null;
        var bankEl = DataHubConverterHelpers.TryGet(fields, "bankDetails", "BankDetails");
        if (bankEl.HasValue && bankEl.Value.ValueKind == JsonValueKind.Object)
            bankDetails = new PaymentBankDetails
            {
                BankName      = DataHubConverterHelpers.GetStr(bankEl.Value, "bankName",      "BankName")      ?? string.Empty,
                RoutingNumber = DataHubConverterHelpers.GetStr(bankEl.Value, "routingNumber", "RoutingNumber"),
                Last4         = DataHubConverterHelpers.GetStr(bankEl.Value, "last4",         "Last4")
            };

        List<string>? orderIds = null;
        var orderIdsEl = DataHubConverterHelpers.TryGet(fields, "orderIds", "OrderIds");
        if (orderIdsEl.HasValue && orderIdsEl.Value.ValueKind == JsonValueKind.Array)
            orderIds = JsonSerializer.Deserialize<List<string>>(orderIdsEl.Value.GetRawText(), InnerOptions);

        List<string>? invoiceIds = null;
        var invoiceIdsEl = DataHubConverterHelpers.TryGet(fields, "invoiceIds", "InvoiceIds");
        if (invoiceIdsEl.HasValue && invoiceIdsEl.Value.ValueKind == JsonValueKind.Array)
            invoiceIds = JsonSerializer.Deserialize<List<string>>(invoiceIdsEl.Value.GetRawText(), InnerOptions);

        List<PaymentLine>? paymentLines = null;
        var linesEl = DataHubConverterHelpers.TryGet(fields, "paymentLines", "PaymentLines");
        if (linesEl.HasValue && linesEl.Value.ValueKind == JsonValueKind.Array)
            paymentLines = JsonSerializer.Deserialize<List<PaymentLine>>(linesEl.Value.GetRawText(), InnerOptions);

        Dictionary<string, object?>? additionalDetails = null;
        var adEl = DataHubConverterHelpers.TryGet(fields, "additionalDetails", "AdditionalDetails");
        if (adEl.HasValue && adEl.Value.ValueKind == JsonValueKind.Object)
            additionalDetails = JsonSerializer.Deserialize<Dictionary<string, object?>>(adEl.Value.GetRawText(), InnerOptions);

        return new PaymentDataHubModelV2
        {
            ExternalId       = externalId,
            ClientId         = clientId,
            Type             = type,
            Amount           = amount,
            Currency         = currency,
            Date             = date,
            Status           = status,
            Card             = card,
            BankDetails      = bankDetails,
            CheckNumber      = checkNumber,
            Merchant         = merchant,
            OrderIds         = orderIds,
            InvoiceIds       = invoiceIds,
            PaymentLines     = paymentLines,
            AdditionalDetails = additionalDetails
        };
    }

    public override void Write(Utf8JsonWriter writer, PaymentDataHubModelV2 value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("externalId", value.ExternalId);
        writer.WriteString("Type", value.Type);
        writer.WriteNumber("Amount", value.Amount);
        writer.WriteString("Currency", value.Currency);
        writer.WriteString("Date", value.Date);
        writer.WriteString("Status", value.Status);
        writer.WriteString("CheckNumber", value.CheckNumber);
        writer.WriteString("Merchant", value.Merchant);
        writer.WritePropertyName("Card");
        JsonSerializer.Serialize(writer, value.Card, InnerOptions);
        writer.WritePropertyName("BankDetails");
        JsonSerializer.Serialize(writer, value.BankDetails, InnerOptions);
        writer.WritePropertyName("OrderIds");
        JsonSerializer.Serialize(writer, value.OrderIds, InnerOptions);
        writer.WritePropertyName("InvoiceIds");
        JsonSerializer.Serialize(writer, value.InvoiceIds, InnerOptions);
        writer.WritePropertyName("PaymentLines");
        JsonSerializer.Serialize(writer, value.PaymentLines, InnerOptions);
        writer.WritePropertyName("AdditionalDetails");
        JsonSerializer.Serialize(writer, value.AdditionalDetails, InnerOptions);
        writer.WriteEndObject();
    }

}
