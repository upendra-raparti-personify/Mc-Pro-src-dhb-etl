using System.Text.Json;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel;

/// <summary>
/// Shared helpers for all DataHub JsonConverter implementations.
/// TryGetProperty is case-sensitive, so every field tries camelCase (API wire) then PascalCase (stored flat).
/// </summary>
internal static class DataHubConverterHelpers
{
    /// <summary>
    /// Returns the first matching JsonElement for any of the candidate names, or null if none found.
    /// </summary>
    internal static JsonElement? TryGet(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (element.TryGetProperty(name, out var val))
                return val;
        return null;
    }

    /// <summary>
    /// Returns the string value of the first matching non-null property, or null.
    /// </summary>
    internal static string? GetStr(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (element.TryGetProperty(name, out var val) && val.ValueKind != JsonValueKind.Null)
                return val.GetString();
        return null;
    }

    /// <summary>
    /// Returns the decimal value of the first matching numeric property, or 0.
    /// </summary>
    internal static decimal GetDecimal(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (element.TryGetProperty(name, out var val) && val.ValueKind == JsonValueKind.Number)
                return val.GetDecimal();
        return 0m;
    }

    /// <summary>
    /// Returns the decimal value of the first matching property, or null if absent/null.
    /// </summary>
    internal static decimal? GetDecimalNullable(JsonElement element, params string[] names)
    {
        foreach (var name in names)
            if (element.TryGetProperty(name, out var val))
                return val.ValueKind == JsonValueKind.Number ? val.GetDecimal() : null;
        return null;
    }
}
