using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    /// <summary>
    /// Email device for person
    /// </summary>
    public class EmailDevice
    {
        /// <summary>
        /// Email type (nullable string)
        /// </summary>
        [JsonPropertyName("Type")]
        public string? Type { get; set; }

        /// <summary>
        /// Email address (Required, non-nullable string)
        /// </summary>
        [JsonPropertyName("EmailAddress")]
        public string EmailAddress { get; set; } = string.Empty;
    }
}
