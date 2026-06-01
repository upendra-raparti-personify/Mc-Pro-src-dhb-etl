using System.Text.Json;
using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    /// <summary>
    /// Invoice model conforming strictly to the InvoiceV1 JSON schema.
    /// </summary>
    [JsonConverter(typeof(InvoiceDataHubModelConverter))]
    public class InvoiceDataHubModel : CommonModel
    {
        [JsonPropertyName("InvoiceNumber")]
        public string InvoiceNumber { get; init; } = string.Empty;

        [JsonPropertyName("OrganizationId")]
        public string? OrganizationId { get; init; }

        [JsonPropertyName("PersonId")]
        public string? PersonId { get; init; }

        [JsonPropertyName("OrderId")]
        public string? OrderId { get; init; }

        [JsonPropertyName("PaymentIds")]
        public List<string> PaymentIds { get; init; } = new();

        // ISO 8601 date-time string
        [JsonPropertyName("InvoiceDate")]
        public string InvoiceDate { get; init; } = string.Empty;

        [JsonPropertyName("InvoiceType")]
        public InvoiceTypeEnum InvoiceType { get; init; }

        [JsonPropertyName("InvoiceStatus")]
        public string InvoiceStatus { get; init; } = string.Empty;

        [JsonPropertyName("TermDays")]
        public int? TermDays { get; init; }

        [JsonPropertyName("InvoiceAmountTotal")]
        public decimal InvoiceAmountTotal { get; init; }

        [JsonPropertyName("InvoiceAmountPaid")]
        public decimal InvoiceAmountPaid { get; init; }

        [JsonPropertyName("PaymentUrl")]
        public string? PaymentUrl { get; init; }

        [JsonPropertyName("InvoiceItems")]
        public List<InvoiceItem> InvoiceItems { get; init; } = new();

        // ISO 8601 date-time string
        [JsonPropertyName("InvoiceDueDate")]
        public string? InvoiceDueDate { get; init; }

        [JsonPropertyName("Shipping")]
        public decimal? Shipping { get; init; }

        [JsonPropertyName("Discount")]
        public decimal? Discount { get; init; }

        [JsonPropertyName("WriteOff")]
        public decimal? WriteOff { get; init; }

        [JsonPropertyName("InvoiceName")]
        public string? InvoiceName { get; init; }

        [JsonPropertyName("InvoiceOutstandingAmount")]
        public decimal? InvoiceOutstandingAmount { get; init; }

        [JsonPropertyName("AdditionalDetails")]
        public Dictionary<string, object?>? AdditionalDetails { get; init; }
    }

    public class InvoiceItem
    {
        [JsonPropertyName("InvoiceItemId")]
        public string? InvoiceItemId { get; init; }

        [JsonPropertyName("InvoiceItemName")]
        public string? InvoiceItemName { get; init; }

        [JsonPropertyName("InvoiceItemType")]
        public string? InvoiceItemType { get; init; }

        // ISO 8601 date-time string
        [JsonPropertyName("InvoiceItemDate")]
        public string? InvoiceItemDate { get; init; }

        [JsonPropertyName("OrderItemId")]
        public string? OrderItemId { get; init; }

        [JsonPropertyName("Amount")]
        public decimal Amount { get; init; }

        [JsonPropertyName("Tax")]
        public decimal? Tax { get; init; }

        [JsonPropertyName("Discount")]
        public decimal? Discount { get; init; }

        [JsonPropertyName("Total")]
        public decimal Total { get; init; }

        [JsonPropertyName("BaseCurrency")]
        public CurrencyEnum BaseCurrency { get; init; }

        [JsonPropertyName("LocalCurrency")]
        public CurrencyEnum LocalCurrency { get; init; }
    }

    /// <summary>
    /// Flattens the /v1/invoice API envelope (top-level externalId/clientId + nested data fields)
    /// into InvoiceDataHubModel during deserialization. Handles both API wire format (camelCase
    /// under "data") and the stored flat format (PascalCase at root) so round-trips work cleanly.
    /// API field name mismatches handled explicitly:
    ///   invoiceTotalAmount → InvoiceAmountTotal
    ///   invoicePaidAmount  → InvoiceAmountPaid
    ///   invoiceType        → InvoiceTypeEnum (string → enum)
    ///   BaseCurrency/LocalCurrency → CurrencyEnum (string → enum)
    /// </summary>
    public class InvoiceDataHubModelConverter : JsonConverter<InvoiceDataHubModel>
    {
        private static readonly JsonSerializerOptions InnerOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public override InvoiceDataHubModel Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;

            string? externalId = DataHubConverterHelpers.TryGet(root, "externalId", "ExternalId")?.GetString();
            int? clientId = null;
            var cidEl = DataHubConverterHelpers.TryGet(root, "clientId", "ClientId");
            if (cidEl.HasValue && cidEl.Value.ValueKind == JsonValueKind.Number)
                clientId = cidEl.Value.GetInt32();

            var fields = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                ? data
                : root;

            string invoiceNumber = DataHubConverterHelpers.GetStr(fields, "invoiceNumber", "InvoiceNumber") ?? string.Empty;
            string? organizationId = DataHubConverterHelpers.GetStr(fields, "organizationId", "OrganizationId");
            string? rawPersonId = DataHubConverterHelpers.GetStr(fields, "personId", "PersonId");
            string? personId = Guid.TryParse(rawPersonId, out _) ? rawPersonId : null;
            string? orderId = DataHubConverterHelpers.GetStr(fields, "orderId", "OrderId");
            string invoiceDate = DataHubConverterHelpers.GetStr(fields, "invoiceDate", "InvoiceDate") ?? string.Empty;
            string invoiceStatus = DataHubConverterHelpers.GetStr(fields, "invoiceStatus", "InvoiceStatus") ?? string.Empty;
            string? invoiceDueDate = DataHubConverterHelpers.GetStr(fields, "invoiceDueDate", "InvoiceDueDate");
            string? paymentUrl = DataHubConverterHelpers.GetStr(fields, "paymentUrl", "PaymentUrl");
            string? invoiceName = DataHubConverterHelpers.GetStr(fields, "invoiceName", "InvoiceName");

            // InvoiceType: API sends "Standard"/"CreditMemo" string
            InvoiceTypeEnum invoiceType = InvoiceTypeEnum.Standard;
            var typeEl = DataHubConverterHelpers.TryGet(fields, "invoiceType", "InvoiceType");
            if (typeEl.HasValue && typeEl.Value.ValueKind == JsonValueKind.String)
                Enum.TryParse(typeEl.Value.GetString(), ignoreCase: true, out invoiceType);
            else if (typeEl.HasValue && typeEl.Value.ValueKind == JsonValueKind.Number)
                invoiceType = (InvoiceTypeEnum)typeEl.Value.GetInt32();

            // API uses invoiceTotalAmount / invoicePaidAmount; stored uses InvoiceAmountTotal / InvoiceAmountPaid
            decimal invoiceAmountTotal = DataHubConverterHelpers.GetDecimal(fields, "invoiceTotalAmount", "InvoiceAmountTotal");
            decimal invoiceAmountPaid = DataHubConverterHelpers.GetDecimal(fields, "invoicePaidAmount", "InvoiceAmountPaid");

            int? termDays = null;
            var tdEl = DataHubConverterHelpers.TryGet(fields, "termDays", "TermDays");
            if (tdEl.HasValue && tdEl.Value.ValueKind == JsonValueKind.Number)
                termDays = tdEl.Value.GetInt32();

            decimal? shipping = DataHubConverterHelpers.GetDecimalNullable(fields, "shipping", "Shipping");
            decimal? discount = DataHubConverterHelpers.GetDecimalNullable(fields, "discount", "Discount");
            decimal? writeOff = DataHubConverterHelpers.GetDecimalNullable(fields, "writeOff", "WriteOff");
            decimal? outstanding = DataHubConverterHelpers.GetDecimalNullable(fields, "invoiceOutstandingAmount", "InvoiceOutstandingAmount");

            List<string> paymentIds = new();
            var pidEl = DataHubConverterHelpers.TryGet(fields, "paymentIds", "PaymentIds");
            if (pidEl.HasValue && pidEl.Value.ValueKind == JsonValueKind.Array)
                paymentIds = JsonSerializer.Deserialize<List<string>>(pidEl.Value.GetRawText(), InnerOptions) ?? new();

            List<InvoiceItem> invoiceItems = new();
            var itemsEl = DataHubConverterHelpers.TryGet(fields, "invoiceItems", "InvoiceItems");
            if (itemsEl.HasValue && itemsEl.Value.ValueKind == JsonValueKind.Array)
                invoiceItems = DeserializeItems(itemsEl.Value);

            Dictionary<string, object?>? additionalDetails = null;
            var adEl = DataHubConverterHelpers.TryGet(fields, "additionalDetails", "AdditionalDetails");
            if (adEl.HasValue && adEl.Value.ValueKind == JsonValueKind.Object)
                additionalDetails = JsonSerializer.Deserialize<Dictionary<string, object?>>(adEl.Value.GetRawText(), InnerOptions);

            return new InvoiceDataHubModel
            {
                ExternalId = externalId,
                ClientId = clientId,
                InvoiceNumber = invoiceNumber,
                OrganizationId = organizationId,
                PersonId = personId,
                OrderId = orderId,
                PaymentIds = paymentIds,
                InvoiceDate = invoiceDate,
                InvoiceType = invoiceType,
                InvoiceStatus = invoiceStatus,
                InvoiceAmountTotal = invoiceAmountTotal,
                InvoiceAmountPaid = invoiceAmountPaid,
                TermDays = termDays,
                PaymentUrl = paymentUrl,
                InvoiceDueDate = invoiceDueDate,
                Shipping = shipping,
                Discount = discount,
                WriteOff = writeOff,
                InvoiceName = invoiceName,
                InvoiceOutstandingAmount = outstanding,
                InvoiceItems = invoiceItems,
                AdditionalDetails = additionalDetails
            };
        }

        private static List<InvoiceItem> DeserializeItems(JsonElement arrayEl)
        {
            var items = new List<InvoiceItem>();
            foreach (var el in arrayEl.EnumerateArray())
            {
                CurrencyEnum baseCurrency = ParseCurrency(DataHubConverterHelpers.TryGet(el, "baseCurrency", "BaseCurrency"));
                CurrencyEnum localCurrency = ParseCurrency(DataHubConverterHelpers.TryGet(el, "localCurrency", "LocalCurrency"));

                items.Add(new InvoiceItem
                {
                    InvoiceItemId   = DataHubConverterHelpers.GetStr(el, "invoiceItemId",   "InvoiceItemId"),
                    InvoiceItemName = DataHubConverterHelpers.GetStr(el, "invoiceItemName",  "InvoiceItemName"),
                    InvoiceItemType = DataHubConverterHelpers.GetStr(el, "invoiceItemType",  "InvoiceItemType"),
                    InvoiceItemDate = DataHubConverterHelpers.GetStr(el, "invoiceItemDate",  "InvoiceItemDate"),
                    OrderItemId     = DataHubConverterHelpers.GetStr(el, "orderItemId",      "OrderItemId"),
                    Amount   = DataHubConverterHelpers.GetDecimal(el, "amount",   "Amount"),
                    Tax      = DataHubConverterHelpers.GetDecimalNullable(el, "tax",      "Tax"),
                    Discount = DataHubConverterHelpers.GetDecimalNullable(el, "discount", "Discount"),
                    Total    = DataHubConverterHelpers.GetDecimal(el, "total",    "Total"),
                    BaseCurrency  = baseCurrency,
                    LocalCurrency = localCurrency
                });
            }
            return items;
        }

        private static CurrencyEnum ParseCurrency(JsonElement? el)
        {
            if (!el.HasValue) return CurrencyEnum.USD;
            if (el.Value.ValueKind == JsonValueKind.String &&
                Enum.TryParse<CurrencyEnum>(el.Value.GetString(), ignoreCase: true, out var c))
                return c;
            if (el.Value.ValueKind == JsonValueKind.Number)
                return (CurrencyEnum)el.Value.GetInt32();
            return CurrencyEnum.USD;
        }

        public override void Write(Utf8JsonWriter writer, InvoiceDataHubModel value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("externalId", value.ExternalId);
            writer.WriteString("InvoiceNumber", value.InvoiceNumber);
            writer.WriteString("OrganizationId", value.OrganizationId);
            var personId = Guid.TryParse(value.PersonId, out _) ? value.PersonId : null;
            writer.WriteString("PersonId", personId);
            writer.WriteString("OrderId", value.OrderId);
            writer.WritePropertyName("PaymentIds");
            JsonSerializer.Serialize(writer, value.PaymentIds, InnerOptions);
            writer.WriteString("InvoiceDate", value.InvoiceDate);
            writer.WriteNumber("InvoiceType", (int)value.InvoiceType);
            writer.WriteString("InvoiceStatus", value.InvoiceStatus);
            writer.WriteNumber("InvoiceAmountTotal", value.InvoiceAmountTotal);
            writer.WriteNumber("InvoiceAmountPaid", value.InvoiceAmountPaid);
            if (value.TermDays.HasValue) writer.WriteNumber("TermDays", value.TermDays.Value);
            else writer.WriteNull("TermDays");
            writer.WriteString("PaymentUrl", value.PaymentUrl);
            writer.WriteString("InvoiceDueDate", value.InvoiceDueDate);
            if (value.Shipping.HasValue) writer.WriteNumber("Shipping", value.Shipping.Value);
            else writer.WriteNull("Shipping");
            if (value.Discount.HasValue) writer.WriteNumber("Discount", value.Discount.Value);
            else writer.WriteNull("Discount");
            if (value.WriteOff.HasValue) writer.WriteNumber("WriteOff", value.WriteOff.Value);
            else writer.WriteNull("WriteOff");
            writer.WriteString("InvoiceName", value.InvoiceName);
            if (value.InvoiceOutstandingAmount.HasValue) writer.WriteNumber("InvoiceOutstandingAmount", value.InvoiceOutstandingAmount.Value);
            else writer.WriteNull("InvoiceOutstandingAmount");
            writer.WritePropertyName("InvoiceItems");
            JsonSerializer.Serialize(writer, value.InvoiceItems, InnerOptions);
            writer.WritePropertyName("AdditionalDetails");
            JsonSerializer.Serialize(writer, value.AdditionalDetails, InnerOptions);
            writer.WriteEndObject();
        }
    }

    /// <summary>
    /// Defined by definitions/InvoiceTypeEnum
    /// </summary>
    public enum InvoiceTypeEnum
    {
        Standard = 0,
        CreditMemo = 1,
        Proforma = 2
    }

    /// <summary>
    /// Defined by definitions/CurrencyEnum
    /// </summary>
    public enum CurrencyEnum
    {
        AED = 0, AFN = 1, ALL = 2, AMD = 3, AOA = 4, ARS = 5, AUD = 6, AWG = 7, AZN = 8, BAM = 9,
        BBD = 10, BDT = 11, BGN = 12, BHD = 13, BIF = 14, BMD = 15, BND = 16, BOB = 17, BOV = 18, BRL = 19,
        BSD = 20, BTN = 21, BWP = 22, BYN = 23, BZD = 24, CAD = 25, CDF = 26, CHE = 27, CHF = 28, CHW = 29,
        CLF = 30, CLP = 31, CNY = 32, COP = 33, COU = 34, CRC = 35, CUP = 36, CVE = 37, CZK = 38, DJF = 39,
        DKK = 40, DOP = 41, DZD = 42, EGP = 43, ERN = 44, ETB = 45, EUR = 46, FJD = 47, FKP = 48, GBP = 49,
        GEL = 50, GHS = 51, GIP = 52, GMD = 53, GNF = 54, GTQ = 55, GYD = 56, HKD = 57, HNL = 58, HTG = 59,
        HUF = 60, IDR = 61, ILS = 62, INR = 63, IQD = 64, IRR = 65, ISK = 66, JMD = 67, JOD = 68, JPY = 69,
        KES = 70, KGS = 71, KHR = 72, KMF = 73, KPW = 74, KRW = 75, KWD = 76, KYD = 77, KZT = 78, LAK = 79,
        LBP = 80, LKR = 81, LRD = 82, LSL = 83, LYD = 84, MAD = 85, MDL = 86, MGA = 87, MKD = 88, MMK = 89,
        MNT = 90, MOP = 91, MRU = 92, MUR = 93, MVR = 94, MWK = 95, MXN = 96, MXV = 97, MYR = 98, MZN = 99,
        NAD = 100, NGN = 101, NIO = 102, NOK = 103, NPR = 104, NZD = 105, OMR = 106, PAB = 107, PEN = 108, PGK = 109,
        PHP = 110, PKR = 111, PLN = 112, PYG = 113, QAR = 114, RON = 115, RSD = 116, RUB = 117, RWF = 118, SAR = 119,
        SBD = 120, SCR = 121, SDG = 122, SEK = 123, SGD = 124, SHP = 125, SLE = 126, SOS = 127, SRD = 128, SSP = 129,
        STN = 130, SVC = 131, SYP = 132, SZL = 133, THB = 134, TJS = 135, TMT = 136, TND = 137, TOP = 138, TRY = 139,
        TTD = 140, TWD = 141, TZS = 142, UAH = 143, UGX = 144, USD = 145, USN = 146, UYI = 147, UYU = 148, UYW = 149,
        UZS = 150, VED = 151, VES = 152, VND = 153, VUV = 154, WST = 155, XAD = 156, XAF = 157, XAG = 158, XAU = 159,
        XBA = 160, XBB = 161, XBC = 162, XBD = 163, XCD = 164, XCG = 165, XDR = 166, XOF = 167, XPD = 168, XPF = 169,
        XPT = 170, XSU = 171, XTS = 172, XUA = 173, XXX = 174, YER = 175, ZAR = 176, ZMW = 177, ZWG = 178
    }
}