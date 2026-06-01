using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    public class Address
    {
        [JsonPropertyName("AddressType")]
        public string? AddressType { get; set; }

        [JsonPropertyName("Description")]
        public string? Description { get; set; }

        [JsonPropertyName("Address1")]
        public string? Address1 { get; set; }

        [JsonPropertyName("Address2")]
        public string? Address2 { get; set; }

        [JsonPropertyName("Address3")]
        public string? Address3 { get; set; }

        [JsonPropertyName("Street")]
        public string? Street { get; set; }

        [JsonPropertyName("City")]
        public string? City { get; set; }

        [JsonPropertyName("State")]
        public string? State { get; set; }

        [JsonPropertyName("Province")]
        public string? Province { get; set; }

        [JsonPropertyName("PostalCode")]
        public string? PostalCode { get; set; }

        [JsonPropertyName("Country")]
        public string? Country { get; set; }

        [JsonPropertyName("ISOStateCode")]
        public string? ISOStateCode { get; set; }

        [JsonPropertyName("ISOCountryCode")]
        public string? ISOCountryCode { get; set; }

        [JsonPropertyName("Latitude")]
        public double? Latitude { get; set; }

        [JsonPropertyName("Longitude")]
        public double? Longitude { get; set; }

        [JsonPropertyName("IsPrimary")]
        public bool? IsPrimary { get; set; }
    }
}
