using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    public class PhoneDevice
    {
        /// <summary>
        /// Phone type (nullable string)
        /// </summary>
        [JsonPropertyName("Type")]
        public string? Type { get; set; }

        /// <summary>
        /// Phone number (Required, non-nullable string)
        /// </summary>
        [JsonPropertyName("Number")]
        public string Number { get; set; } = string.Empty;

        /// <summary>
        /// Primary flag (nullable boolean)
        /// </summary>
        [JsonPropertyName("IsPrimary")]
        public bool? IsPrimary { get; set; }
    }
}
