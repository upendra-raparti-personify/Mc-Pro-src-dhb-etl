using System.Text.Json;
using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    /// <summary>
    /// Event model conforming to EventV1 JSON schema.
    /// The converter flattens the /v1/event API envelope (top-level externalId/clientId
    /// + nested data fields) into a flat model during deserialization, and writes it back
    /// flat so DeserializeEntity round-trips cleanly.
    /// </summary>
    [JsonConverter(typeof(EventDataHubModelConverter))]
    public class EventDataHubModel : CommonModel
    {
        [JsonPropertyName("Name")]
        public string? Name { get; init; }

        [JsonPropertyName("Description")]
        public string? Description { get; init; }

        // ISO 8601 date-time string
        [JsonPropertyName("StartDate")]
        public string? StartDate { get; init; }

        [JsonPropertyName("Registration")]
        public EventRegistrationDetails? Registration { get; init; }

        [JsonPropertyName("IsActive")]
        public bool? IsActive { get; init; }

        [JsonPropertyName("AdditionalDetails")]
        public Dictionary<string, object?>? AdditionalDetails { get; init; }
    }

    public class EventRegistrationDetails
    {
        [JsonPropertyName("Url")]
        public string? Url { get; init; }

        // ISO 8601 date-time strings
        [JsonPropertyName("StartDate")]
        public string? StartDate { get; init; }

        [JsonPropertyName("EndDate")]
        public string? EndDate { get; init; }
    }

    /// <summary>
    /// Flattens the /v1/event API response envelope into EventDataHubModel.
    /// Handles both the API format (fields nested under "data") and the stored flat format
    /// (fields at root) so the converter is used for both deserialization paths.
    /// </summary>
    public class EventDataHubModelConverter : JsonConverter<EventDataHubModel>
    {
        private static readonly JsonSerializerOptions InnerOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public override EventDataHubModel Read(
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

            string? name = DataHubConverterHelpers.GetStr(fields, "name", "Name");
            string? description = DataHubConverterHelpers.GetStr(fields, "description", "Description");
            string? startDate = DataHubConverterHelpers.GetStr(fields, "startDate", "StartDate");
            bool? isActive = null;
            EventRegistrationDetails? registration = null;
            Dictionary<string, object?>? additionalDetails = null;

            var isActiveEl = DataHubConverterHelpers.TryGet(fields, "isActive", "IsActive");
            if (isActiveEl.HasValue &&
                (isActiveEl.Value.ValueKind == JsonValueKind.True || isActiveEl.Value.ValueKind == JsonValueKind.False))
                isActive = isActiveEl.Value.GetBoolean();

            var regEl = DataHubConverterHelpers.TryGet(fields, "registration", "Registration");
            if (regEl.HasValue && regEl.Value.ValueKind == JsonValueKind.Object)
                registration = JsonSerializer.Deserialize<EventRegistrationDetails>(regEl.Value.GetRawText(), InnerOptions);

            var adEl = DataHubConverterHelpers.TryGet(fields, "additionalDetails", "AdditionalDetails");
            if (adEl.HasValue && adEl.Value.ValueKind == JsonValueKind.Object)
                additionalDetails = JsonSerializer.Deserialize<Dictionary<string, object?>>(adEl.Value.GetRawText(), InnerOptions);

            return new EventDataHubModel
            {
                ExternalId = externalId,
                ClientId = clientId,
                Name = name,
                Description = description,
                StartDate = startDate,
                IsActive = isActive,
                Registration = registration,
                AdditionalDetails = additionalDetails,
            };
        }

        public override void Write(
            Utf8JsonWriter writer, EventDataHubModel value, JsonSerializerOptions options)
        {
            // externalId: camelCase — matches [JsonPropertyName("externalId")] on CDC CommonModel.
            // All other fields: PascalCase — matches [JsonPropertyName] on EventDataHubModel.
            writer.WriteStartObject();
            writer.WriteString("externalId", value.ExternalId);
            writer.WriteString("Name", value.Name);
            writer.WriteString("Description", value.Description);
            writer.WriteString("StartDate", value.StartDate);
            if (value.IsActive.HasValue) writer.WriteBoolean("IsActive", value.IsActive.Value);
            else writer.WriteNull("IsActive");
            writer.WritePropertyName("Registration");
            JsonSerializer.Serialize(writer, value.Registration, InnerOptions);
            writer.WritePropertyName("AdditionalDetails");
            JsonSerializer.Serialize(writer, value.AdditionalDetails, InnerOptions);
            writer.WriteEndObject();
        }
    }
}
