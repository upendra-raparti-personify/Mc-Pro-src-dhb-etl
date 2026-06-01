using System.Text.Json;
using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    [JsonConverter(typeof(PersonDataHubModelConverter))]
    public class PersonDataHubModel : CommonModel
    {
        public string? FirstName { get; set; }
        public string? MiddleName { get; set; }
        public string? LastName { get; set; }
        public string? Fullname { get; set; }
        public string? Suffix { get; set; }
        public string? CreatedOn { get; set; }
        public string? UpdatedOn { get; set; }
        public string? Identity { get; set; }
        public string PersonType { get; set; } = "Individual";
        public string? ProfileImageUrl { get; set; }
        public string? ViewProfileUrl { get; set; }
        public PersonDemographics? Demographics { get; set; }
        public ContactInformation? ContactInformation { get; set; }
        public Dictionary<string, string>? SocialProfile { get; set; }
        public List<Address>? Addresses { get; set; }
        public List<string>? MembershipIds { get; set; }
        public PersonAdditionalFields? AdditionalFields { get; set; }
        public Dictionary<string, object?>? AdditionalDetails { get; set; }

        /// <summary>Promoted primary email — not in API schema, resolved by PersonApiMapper.</summary>
        public string? PrimaryEmail { get; set; }
    }

    /// <summary>
    /// Flattens the /v1/person response envelope — top-level fields (externalId, clientId)
    /// and nested data fields — directly into PersonDataHubModel during deserialization.
    /// </summary>
    public class PersonDataHubModelConverter : JsonConverter<PersonDataHubModel>
    {
        private static readonly JsonSerializerOptions InnerOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public override PersonDataHubModel Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            var model = new PersonDataHubModel();

            // externalId: camelCase primary (CDC schema); PascalCase fallback for stored records.
            var extId = TryGet(root, "externalId", "ExternalId");
            if (extId.HasValue) model.ExternalId = extId.Value.GetString();

            var cid = TryGet(root, "clientId", "ClientId");
            if (cid.HasValue && cid.Value.ValueKind != JsonValueKind.Null)
                model.ClientId = cid.Value.ValueKind == JsonValueKind.Number ? cid.Value.GetInt32() : null;

            // API response: fields nested under "data". Stored/flat format: fields at root level.
            var fields = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
                ? data
                : root;

            MapFields(fields, model);
            return model;
        }

        private static void MapFields(JsonElement src, PersonDataHubModel model)
        {
            // Try camelCase (API wire) then PascalCase (stored flat format) for every field.
            model.FirstName       = Get(src, "firstName",       "FirstName");
            model.MiddleName      = Get(src, "middleName",      "MiddleName");
            model.LastName        = Get(src, "lastName",        "LastName");
            model.Fullname        = Get(src, "fullName",        "FullName",        "Fullname");
            model.Suffix          = Get(src, "suffix",          "Suffix");
            model.CreatedOn       = Get(src, "createdOn",       "CreatedOn");
            model.UpdatedOn       = Get(src, "updatedOn",       "UpdatedOn");
            model.Identity        = Get(src, "identity",        "Identity");
            model.PersonType      = Get(src, "personType",      "PersonType") ?? "Individual";
            model.ProfileImageUrl = Get(src, "profileImageUrl", "ProfileImageUrl");
            model.ViewProfileUrl  = Get(src, "viewProfileUrl",  "ViewProfileUrl");
            model.PrimaryEmail    = Get(src, "primaryEmail",    "PrimaryEmail");

            var demo = TryGet(src, "demographics",        "Demographics");
            if (demo.HasValue && demo.Value.ValueKind == JsonValueKind.Object)
                model.Demographics = JsonSerializer.Deserialize<PersonDemographics>(demo.Value.GetRawText(), InnerOptions);

            var ci = TryGet(src, "contactInformation", "ContactInformation");
            if (ci.HasValue && ci.Value.ValueKind == JsonValueKind.Object)
                model.ContactInformation = JsonSerializer.Deserialize<ContactInformation>(ci.Value.GetRawText(), InnerOptions);

            var addr = TryGet(src, "addresses", "Addresses");
            if (addr.HasValue && addr.Value.ValueKind == JsonValueKind.Array)
                model.Addresses = JsonSerializer.Deserialize<List<Address>>(addr.Value.GetRawText(), InnerOptions);

            var sp = TryGet(src, "socialProfile", "SocialProfile");
            if (sp.HasValue && sp.Value.ValueKind == JsonValueKind.Object)
                model.SocialProfile = JsonSerializer.Deserialize<Dictionary<string, string>>(sp.Value.GetRawText(), InnerOptions);

            var mi = TryGet(src, "membershipIds", "MembershipIds");
            if (mi.HasValue && mi.Value.ValueKind == JsonValueKind.Array)
                model.MembershipIds = JsonSerializer.Deserialize<List<string>>(mi.Value.GetRawText(), InnerOptions);

            var af = TryGet(src, "additionalFields", "AdditionalFields");
            if (af.HasValue && af.Value.ValueKind == JsonValueKind.Object)
                model.AdditionalFields = JsonSerializer.Deserialize<PersonAdditionalFields>(af.Value.GetRawText(), InnerOptions);

            var ad = TryGet(src, "additionalDetails", "AdditionalDetails");
            if (ad.HasValue && ad.Value.ValueKind == JsonValueKind.Object)
                model.AdditionalDetails = JsonSerializer.Deserialize<Dictionary<string, object?>>(ad.Value.GetRawText(), InnerOptions);
        }

        private static string? Get(JsonElement el, params string[] names)
        {
            foreach (var n in names)
                if (el.TryGetProperty(n, out var v) && v.ValueKind != JsonValueKind.Null)
                    return v.GetString();
            return null;
        }

        private static JsonElement? TryGet(JsonElement el, params string[] names)
        {
            foreach (var n in names)
                if (el.TryGetProperty(n, out var v))
                    return v;
            return null;
        }

        public override void Write(Utf8JsonWriter writer, PersonDataHubModel value, JsonSerializerOptions options)
        {
            // externalId: camelCase — matches [JsonPropertyName("externalId")] on CDC CommonModel.
            // All other fields: PascalCase — matches [JsonPropertyName] on CDC PersonDataHubModel.
            writer.WriteStartObject();
            writer.WriteString("externalId", value.ExternalId);
            writer.WriteString("FirstName", value.FirstName);
            writer.WriteString("MiddleName", value.MiddleName);
            writer.WriteString("LastName", value.LastName);
            writer.WriteString("Fullname", value.Fullname);
            writer.WriteString("Suffix", value.Suffix);
            writer.WriteString("CreatedOn", value.CreatedOn);
            writer.WriteString("UpdatedOn", value.UpdatedOn);
            writer.WriteString("Identity", value.Identity);
            writer.WriteString("PersonType", value.PersonType);
            writer.WriteString("ProfileImageUrl", value.ProfileImageUrl);
            writer.WriteString("ViewProfileUrl", value.ViewProfileUrl);
            writer.WriteString("PrimaryEmail", value.PrimaryEmail);
            writer.WritePropertyName("Demographics");
            JsonSerializer.Serialize(writer, value.Demographics, InnerOptions);
            writer.WritePropertyName("ContactInformation");
            JsonSerializer.Serialize(writer, value.ContactInformation, InnerOptions);
            writer.WritePropertyName("Addresses");
            JsonSerializer.Serialize(writer, value.Addresses, InnerOptions);
            writer.WritePropertyName("SocialProfile");
            JsonSerializer.Serialize(writer, value.SocialProfile, InnerOptions);
            writer.WritePropertyName("MembershipIds");
            JsonSerializer.Serialize(writer, value.MembershipIds, InnerOptions);
            writer.WritePropertyName("AdditionalFields");
            JsonSerializer.Serialize(writer, value.AdditionalFields, InnerOptions);
            writer.WritePropertyName("AdditionalDetails");
            JsonSerializer.Serialize(writer, value.AdditionalDetails, InnerOptions);
            writer.WriteEndObject();
        }
    }

    public class PersonDemographics
    {
        public string? Gender { get; set; }
        public string? BirthDate { get; set; }
    }

    public class PersonAdditionalFields
    {
        public Dictionary<string, string>? String { get; set; }
        public Dictionary<string, bool>? Bool { get; set; }
        public Dictionary<string, double>? Numeric { get; set; }
        public Dictionary<string, string>? DateTime { get; set; }
    }
}
