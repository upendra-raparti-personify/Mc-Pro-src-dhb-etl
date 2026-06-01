using System.Text.Json;
using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    [JsonConverter(typeof(ClientDataHubModelConverter))]
    public class ClientDataHubModel : CommonModel
    {
        public string Name { get; set; } = string.Empty;
        public ClientTypeEnum? Type { get; set; }
        public string? Industry { get; set; }
        public bool? IsActive { get; set; }
        public string? ParentClientId { get; set; }
        public List<Address> Address { get; set; } = new();
        public ContactInformation? ContactInformation { get; set; }
        public List<ContactPerson>? ContactPersons { get; set; }
        public string? CreatedOn { get; set; }
        public string? UpdatedOn { get; set; }
        public string? Subdomain { get; set; }
        public string? URL { get; set; }
        public Dictionary<string, object?>? AdditionalDetails { get; set; }
    }

    /// <summary>
    /// Flattens the /v1/client response envelope — top-level fields (externalId, clientId)
    /// and nested data fields (name, isActive, etc.) — directly into ClientDataHubModel
    /// without requiring an intermediate wrapper class.
    /// </summary>
    public class ClientDataHubModelConverter : JsonConverter<ClientDataHubModel>
    {
        private static readonly JsonSerializerOptions InnerOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public override ClientDataHubModel Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            var model = new ClientDataHubModel();

            // externalId: camelCase primary (CDC schema); PascalCase fallback for stored records.
            var extId = DataHubConverterHelpers.TryGet(root, "externalId", "ExternalId");
            if (extId.HasValue) model.ExternalId = extId.Value.GetString();

            var cid = DataHubConverterHelpers.TryGet(root, "clientId", "ClientId");
            if (cid.HasValue && cid.Value.ValueKind != JsonValueKind.Null)
                model.ClientId = cid.Value.ValueKind == JsonValueKind.Number ? cid.Value.GetInt32() : null;

            // API response: fields nested under "data". Stored/flat format: fields at root level.
            var fields = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                ? data
                : root;

            MapFields(fields, model);
            return model;
        }

        private static void MapFields(JsonElement src, ClientDataHubModel model)
        {
            // Try camelCase (API wire) then PascalCase (stored flat format) for every field.
            var name = DataHubConverterHelpers.TryGet(src, "name", "Name");
            if (name.HasValue) model.Name = name.Value.GetString() ?? string.Empty;

            var typeEl = DataHubConverterHelpers.TryGet(src, "type", "Type");
            if (typeEl.HasValue && typeEl.Value.ValueKind == JsonValueKind.String &&
                Enum.TryParse(typeEl.Value.GetString(), ignoreCase: true, out ClientTypeEnum ct))
                model.Type = ct;
            else if (typeEl.HasValue && typeEl.Value.ValueKind == JsonValueKind.Number)
                model.Type = (ClientTypeEnum)typeEl.Value.GetInt32();

            var industry = DataHubConverterHelpers.TryGet(src, "industry", "Industry");
            if (industry.HasValue && industry.Value.ValueKind != JsonValueKind.Null)
                model.Industry = industry.Value.GetString();

            var parentClientId = DataHubConverterHelpers.TryGet(src, "parentClientId", "ParentClientId");
            if (parentClientId.HasValue && parentClientId.Value.ValueKind != JsonValueKind.Null)
                model.ParentClientId = parentClientId.Value.GetString();

            var address = DataHubConverterHelpers.TryGet(src, "address", "Address");
            if (address.HasValue && address.Value.ValueKind == JsonValueKind.Array)
                model.Address = JsonSerializer.Deserialize<List<Address>>(address.Value.GetRawText(), InnerOptions) ?? new();

            var contactInfo = DataHubConverterHelpers.TryGet(src, "contactInformation", "ContactInformation");
            if (contactInfo.HasValue && contactInfo.Value.ValueKind == JsonValueKind.Object)
                model.ContactInformation = JsonSerializer.Deserialize<ContactInformation>(contactInfo.Value.GetRawText(), InnerOptions);

            var ia = DataHubConverterHelpers.TryGet(src, "isActive", "IsActive");
            if (ia.HasValue && ia.Value.ValueKind != JsonValueKind.Null)
                model.IsActive = ia.Value.GetBoolean();

            var createdOn = DataHubConverterHelpers.TryGet(src, "createdOn", "CreatedOn");
            if (createdOn.HasValue) model.CreatedOn = createdOn.Value.GetString();

            var updatedOn = DataHubConverterHelpers.TryGet(src, "updatedOn", "UpdatedOn");
            if (updatedOn.HasValue) model.UpdatedOn = updatedOn.Value.GetString();

            var subdomain = DataHubConverterHelpers.TryGet(src, "subdomain", "Subdomain");
            if (subdomain.HasValue) model.Subdomain = subdomain.Value.GetString();

            var url = DataHubConverterHelpers.TryGet(src, "url", "URL", "Url");
            if (url.HasValue) model.URL = url.Value.GetString();

            var cp = DataHubConverterHelpers.TryGet(src, "contactPersons", "ContactPersons");
            if (cp.HasValue && cp.Value.ValueKind == JsonValueKind.Array)
                model.ContactPersons = JsonSerializer.Deserialize<List<ContactPerson>>(cp.Value.GetRawText(), InnerOptions);

            var ad = DataHubConverterHelpers.TryGet(src, "additionalDetails", "AdditionalDetails");
            if (ad.HasValue && ad.Value.ValueKind == JsonValueKind.Object)
                model.AdditionalDetails = JsonSerializer.Deserialize<Dictionary<string, object?>>(ad.Value.GetRawText(), InnerOptions);
        }

        public override void Write(Utf8JsonWriter writer, ClientDataHubModel value, JsonSerializerOptions options)
        {
            // externalId: camelCase — matches [JsonPropertyName("externalId")] on CDC CommonModel.
            // All other fields: PascalCase — matches C# property names on ClientDataHubModel.
            writer.WriteStartObject();
            writer.WriteString("externalId", value.ExternalId);
            writer.WriteString("Name", value.Name);
            if (value.Type.HasValue) writer.WriteNumber("Type", (int)value.Type.Value);
            else writer.WriteNull("Type");
            writer.WriteString("Industry", value.Industry);
            writer.WriteString("ParentClientId", value.ParentClientId);
            writer.WritePropertyName("Address");
            JsonSerializer.Serialize(writer, value.Address, InnerOptions);
            writer.WritePropertyName("ContactInformation");
            JsonSerializer.Serialize(writer, value.ContactInformation, InnerOptions);
            if (value.IsActive.HasValue) writer.WriteBoolean("IsActive", value.IsActive.Value);
            else writer.WriteNull("IsActive");
            writer.WriteString("CreatedOn", value.CreatedOn);
            writer.WriteString("UpdatedOn", value.UpdatedOn);
            writer.WriteString("Subdomain", value.Subdomain);
            writer.WriteString("URL", value.URL);
            writer.WritePropertyName("ContactPersons");
            JsonSerializer.Serialize(writer, value.ContactPersons, InnerOptions);
            writer.WritePropertyName("AdditionalDetails");
            JsonSerializer.Serialize(writer, value.AdditionalDetails, InnerOptions);
            writer.WriteEndObject();
        }
    }

    public enum ClientTypeEnum
    {
        Undefined = 0,
        Association = 1,
        Trade = 2,
        Union = 3,
        Standalone = 4,
        Company = 5,
        Household = 6,
        Chapter = 7,
        ProfessionalAssociation = 8,
        Publisher = 9,
        Local = 10,
        National = 11
    }

    public class ContactPerson
    {
        public string PersonId { get; init; } = string.Empty;
        public bool IsPrimary { get; init; }
    }
}
