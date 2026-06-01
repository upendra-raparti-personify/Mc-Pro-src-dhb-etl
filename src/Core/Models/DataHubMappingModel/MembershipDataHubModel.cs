using System.Text.Json;
using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    /// <summary>
    /// Membership model conforming to MembershipV1 JSON schema.
    /// The converter flattens the /v1/membership API envelope (top-level externalId/clientId
    /// + nested data fields) into a flat model during deserialization, and writes it back
    /// flat so DeserializeEntity round-trips cleanly.
    /// </summary>
    [JsonConverter(typeof(MembershipDataHubModelConverter))]
    public class MembershipDataHubModel : CommonModel
    {
        [JsonPropertyName("PersonId")]
        public string? PersonId { get; init; }

        [JsonPropertyName("OrganizationId")]
        public string? OrganizationId { get; init; }

        [JsonPropertyName("OrderId")]
        public string? OrderId { get; init; }

        [JsonPropertyName("InvoiceNumber")]
        public string? InvoiceNumber { get; init; }

        [JsonPropertyName("MembershipType")]
        public MembershipTypeDetails? MembershipType { get; init; }

        // Required non-nullable object in the schema
        [JsonPropertyName("Dates")]
        public MembershipDates Dates { get; init; } = new();

        // Required non-nullable string in the schema
        [JsonPropertyName("Status")]
        public string Status { get; init; } = string.Empty;

        [JsonPropertyName("AutoRenew")]
        public bool? AutoRenew { get; init; }

        [JsonPropertyName("BecomeMemberUrl")]
        public string? BecomeMemberUrl { get; init; }

        [JsonPropertyName("ViewDetailsUrl")]
        public string? ViewDetailsUrl { get; init; }

        [JsonPropertyName("RenewalUrl")]
        public string? RenewalUrl { get; init; }

        [JsonPropertyName("IsReadyForRenewal")]
        public bool? IsReadyForRenewal { get; init; }

        // ISO 8601 date-time string
        [JsonPropertyName("CreatedDate")]
        public string? CreatedDate { get; init; }

        [JsonPropertyName("Description")]
        public string? Description { get; init; }

        [JsonPropertyName("GracePeriodInDays")]
        public int? GracePeriodInDays { get; init; }

        [JsonPropertyName("SubscriptionDetails")]
        public SubscriptionDetails? SubscriptionDetails { get; init; }

        [JsonPropertyName("AdditionalDetails")]
        public Dictionary<string, object?>? AdditionalDetails { get; init; }
    }

    public class MembershipTypeDetails
    {
        [JsonPropertyName("MembershipTypeId")]
        public string? MembershipTypeId { get; init; }

        [JsonPropertyName("MembershipTypeName")]
        public string? MembershipTypeName { get; init; }

        [JsonPropertyName("MembershipProductId")]
        public string? MembershipProductId { get; init; }

        [JsonPropertyName("MembershipProductName")]
        public string? MembershipProductName { get; init; }

        [JsonPropertyName("MembershipTypeCode")]
        public string? MembershipTypeCode { get; init; }

        [JsonPropertyName("MembershipProductCode")]
        public string? MembershipProductCode { get; init; }
    }

    public class MembershipDates
    {
        // ISO 8601 date-time strings
        [JsonPropertyName("StartDate")]
        public string? StartDate { get; init; }

        [JsonPropertyName("EndDate")]
        public string? EndDate { get; init; }

        [JsonPropertyName("JoinDate")]
        public string? JoinDate { get; init; }

        [JsonPropertyName("TerminationDate")]
        public string? TerminationDate { get; init; }

        [JsonPropertyName("ReJoinDate")]
        public string? ReJoinDate { get; init; }
    }

    public class SubscriptionDetails
    {
        [JsonPropertyName("SubscriptionId")]
        public string? SubscriptionId { get; init; }

        [JsonPropertyName("SubscriptionType")]
        public string? SubscriptionType { get; init; }

        [JsonPropertyName("PaymentOption")]
        public PaymentOptionEnum? PaymentOption { get; init; }

        [JsonPropertyName("InitialDueAmount")]
        public decimal? InitialDueAmount { get; init; }

        // ISO 8601 date-time string
        [JsonPropertyName("RenewalDate")]
        public string? RenewalDate { get; init; }

        [JsonPropertyName("InstallmentFrequency")]
        public InstallmentFrequencyEnum? InstallmentFrequency { get; init; }

        [JsonPropertyName("NumberOfInstallments")]
        public int? NumberOfInstallments { get; init; }
    }

    /// <summary>
    /// Payment options sequence defined by the JSON Schema
    /// </summary>
    public enum PaymentOptionEnum
    {
        None = 0,
        CreditCard = 1,
        BankTransfer = 2,
        UPI = 3,
        PayPal = 4
    }

    /// <summary>
    /// Installment frequency sequence defined by the JSON Schema
    /// </summary>
    public enum InstallmentFrequencyEnum
    {
        None = 0,
        Monthly = 1,
        Quarterly = 2,
        Yearly = 3
    }

    /// <summary>
    /// Flattens the /v1/membership API response envelope into MembershipDataHubModel.
    /// Handles both the API format (fields nested under "data") and the stored flat format
    /// (fields at root) so the converter is used for both deserialization paths.
    /// </summary>
    public class MembershipDataHubModelConverter : JsonConverter<MembershipDataHubModel>
    {
        private static readonly JsonSerializerOptions InnerOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public override MembershipDataHubModel Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;

            // Accept both camelCase (API wire format) and PascalCase (stored flat format).
            string? externalId = DataHubConverterHelpers.TryGet(root, "externalId", "ExternalId")?.GetString();
            int? clientId = null;
            var cidEl = DataHubConverterHelpers.TryGet(root, "clientId", "ClientId");
            if (cidEl.HasValue && cidEl.Value.ValueKind == JsonValueKind.Number)
                clientId = cidEl.Value.GetInt32();

            // API format nests fields under "data"; stored flat format has fields at root.
            var fields = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                ? data
                : root;

            MembershipTypeDetails? membershipType = null;
            MembershipDates dates = new();
            string status = string.Empty;
            bool? autoRenew = null;
            int? gracePeriodInDays = null;
            bool? isReadyForRenewal = null;
            Dictionary<string, object?>? additionalDetails = null;

            // String fields — try camelCase (API wire) then PascalCase (stored flat).
            string? personId        = DataHubConverterHelpers.GetStr(fields, "personId",        "PersonId");
            string? organizationId  = DataHubConverterHelpers.GetStr(fields, "organizationId",  "OrganizationId");
            string? orderId         = DataHubConverterHelpers.GetStr(fields, "orderId",         "OrderId");
            string? invoiceNumber   = DataHubConverterHelpers.GetStr(fields, "invoiceNumber",   "InvoiceNumber");
            string? becomeMemberUrl = DataHubConverterHelpers.GetStr(fields, "becomeMemberUrl", "BecomeMemberUrl");
            string? viewDetailsUrl  = DataHubConverterHelpers.GetStr(fields, "viewDetailsUrl",  "ViewDetailsUrl");
            string? renewalUrl      = DataHubConverterHelpers.GetStr(fields, "renewalUrl",      "RenewalUrl");
            string? createdDate     = DataHubConverterHelpers.GetStr(fields, "createdDate",     "CreatedDate");
            string? description     = DataHubConverterHelpers.GetStr(fields, "description",     "Description");

            var mtEl = DataHubConverterHelpers.TryGet(fields, "membershipType", "MembershipType");
            if (mtEl.HasValue && mtEl.Value.ValueKind == JsonValueKind.Object)
                membershipType = JsonSerializer.Deserialize<MembershipTypeDetails>(mtEl.Value.GetRawText(), InnerOptions);

            var dEl = DataHubConverterHelpers.TryGet(fields, "dates", "Dates");
            if (dEl.HasValue && dEl.Value.ValueKind == JsonValueKind.Object)
                dates = JsonSerializer.Deserialize<MembershipDates>(dEl.Value.GetRawText(), InnerOptions) ?? new();

            var sEl = DataHubConverterHelpers.TryGet(fields, "status", "Status");
            if (sEl.HasValue && sEl.Value.ValueKind != JsonValueKind.Null)
                status = sEl.Value.GetString() ?? string.Empty;

            // API uses "autoRenewal"; stored PascalCase uses "AutoRenew".
            var arEl = DataHubConverterHelpers.TryGet(fields, "autoRenewal", "autoRenew", "AutoRenew");
            if (arEl.HasValue && (arEl.Value.ValueKind == JsonValueKind.True || arEl.Value.ValueKind == JsonValueKind.False))
                autoRenew = arEl.Value.GetBoolean();

            var gpEl = DataHubConverterHelpers.TryGet(fields, "gracePeriodInDays", "GracePeriodInDays");
            if (gpEl.HasValue && gpEl.Value.ValueKind == JsonValueKind.Number)
                gracePeriodInDays = gpEl.Value.GetInt32();

            var rrEl = DataHubConverterHelpers.TryGet(fields, "isReadyForRenewal", "IsReadyForRenewal");
            if (rrEl.HasValue && (rrEl.Value.ValueKind == JsonValueKind.True || rrEl.Value.ValueKind == JsonValueKind.False))
                isReadyForRenewal = rrEl.Value.GetBoolean();

            SubscriptionDetails? subscriptionDetails = null;
            var sdEl = DataHubConverterHelpers.TryGet(fields, "subscriptionDetails", "SubscriptionDetails");
            if (sdEl.HasValue && sdEl.Value.ValueKind == JsonValueKind.Object)
                subscriptionDetails = JsonSerializer.Deserialize<SubscriptionDetails>(sdEl.Value.GetRawText(), InnerOptions);

            var adEl = DataHubConverterHelpers.TryGet(fields, "additionalDetails", "AdditionalDetails");
            if (adEl.HasValue && adEl.Value.ValueKind == JsonValueKind.Object)
                additionalDetails = JsonSerializer.Deserialize<Dictionary<string, object?>>(adEl.Value.GetRawText(), InnerOptions);

            return new MembershipDataHubModel
            {
                ExternalId          = externalId,
                ClientId            = clientId,
                PersonId            = personId,
                OrganizationId      = organizationId,
                OrderId             = orderId,
                InvoiceNumber       = invoiceNumber,
                BecomeMemberUrl     = becomeMemberUrl,
                ViewDetailsUrl      = viewDetailsUrl,
                RenewalUrl          = renewalUrl,
                CreatedDate         = createdDate,
                Description         = description,
                MembershipType      = membershipType,
                Dates               = dates,
                Status              = status,
                AutoRenew           = autoRenew,
                GracePeriodInDays   = gracePeriodInDays,
                IsReadyForRenewal   = isReadyForRenewal,
                SubscriptionDetails = subscriptionDetails,
                AdditionalDetails   = additionalDetails,
            };
        }

        public override void Write(
            Utf8JsonWriter writer, MembershipDataHubModel value, JsonSerializerOptions options)
        {
            // externalId: camelCase — matches [JsonPropertyName("externalId")] on CDC CommonModel.
            // All other fields: PascalCase — matches [JsonPropertyName] on CDC MembershipDataHubModel.
            writer.WriteStartObject();
            writer.WriteString("externalId", value.ExternalId);
            writer.WriteString("PersonId", value.PersonId);
            writer.WriteString("OrganizationId", value.OrganizationId);
            writer.WriteString("OrderId", value.OrderId);
            writer.WriteString("InvoiceNumber", value.InvoiceNumber);
            writer.WritePropertyName("MembershipType");
            JsonSerializer.Serialize(writer, value.MembershipType, InnerOptions);
            writer.WritePropertyName("Dates");
            JsonSerializer.Serialize(writer, value.Dates, InnerOptions);
            writer.WriteString("Status", value.Status);
            if (value.AutoRenew.HasValue) writer.WriteBoolean("AutoRenew", value.AutoRenew.Value);
            else writer.WriteNull("AutoRenew");
            writer.WriteString("BecomeMemberUrl", value.BecomeMemberUrl);
            writer.WriteString("ViewDetailsUrl", value.ViewDetailsUrl);
            writer.WriteString("RenewalUrl", value.RenewalUrl);
            if (value.IsReadyForRenewal.HasValue) writer.WriteBoolean("IsReadyForRenewal", value.IsReadyForRenewal.Value);
            else writer.WriteNull("IsReadyForRenewal");
            writer.WriteString("CreatedDate", value.CreatedDate);
            writer.WriteString("Description", value.Description);
            if (value.GracePeriodInDays.HasValue) writer.WriteNumber("GracePeriodInDays", value.GracePeriodInDays.Value);
            else writer.WriteNull("GracePeriodInDays");
            writer.WritePropertyName("SubscriptionDetails");
            JsonSerializer.Serialize(writer, value.SubscriptionDetails, InnerOptions);
            writer.WritePropertyName("AdditionalDetails");
            JsonSerializer.Serialize(writer, value.AdditionalDetails, InnerOptions);
            writer.WriteEndObject();
        }
    }
}