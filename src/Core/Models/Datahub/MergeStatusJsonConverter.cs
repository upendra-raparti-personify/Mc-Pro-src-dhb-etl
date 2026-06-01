using System.Text.Json;
using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.Datahub
{
    /// <summary>
    /// Json converter for MergeStatus that tolerates numeric and case-insensitive string values and handles nulls.
    /// </summary>
    public class MergeStatusJsonConverter : JsonConverter<MergeStatus>
    {
        public override MergeStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return default;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var intValue))
            {
                if (Enum.IsDefined(typeof(MergeStatus), intValue))
                    return (MergeStatus)intValue;

                return default;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
                var str = reader.GetString();
                if (string.IsNullOrWhiteSpace(str))
                    return default;

                // Try parse ignoring case
                if (Enum.TryParse<MergeStatus>(str, true, out var parsed))
                    return parsed;

                // Try parse numeric string
                if (int.TryParse(str, out var numeric) && Enum.IsDefined(typeof(MergeStatus), numeric))
                    return (MergeStatus)numeric;

                return default;
            }

            return default;
        }

        public override void Write(Utf8JsonWriter writer, MergeStatus value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.ToString());
        }
    }
    public enum MergeStatus
    {
        New,
        Processing,
        Completed,
        Failed
    }
}
