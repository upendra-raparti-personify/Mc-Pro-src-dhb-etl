using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel
{
    public class ContactInformation
    {
        /// <summary>
        /// Email devices (nullable array)
        /// </summary>
        [JsonPropertyName("Emails")]
        public List<EmailDevice>? Emails { get; set; }

        /// <summary>
        /// Phone devices (nullable array)
        /// </summary>
        [JsonPropertyName("PhoneNumbers")]
        public List<PhoneDevice>? PhoneNumbers { get; set; }
    }
}
