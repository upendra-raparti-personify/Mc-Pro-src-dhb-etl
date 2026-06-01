using MCProHistoryMigration.Core.Models.DataHubMappingModel;
using System.Text.Json;

namespace MCProHistoryMigration.EntityEnrichment.Helpers;

/// <summary>
/// Helper class for comparing and creating delta objects between source and DataHub entities
/// Optimized for performance and comprehensive PersonV1 schema coverage
/// Only returns fields that are ACTUALLY DIFFERENT - skips matching data
/// </summary>
public static class PersonDeltaHelper
{
    /// <summary>
    /// Create delta object containing ONLY fields that differ between source and DataHub
    /// Returns empty dictionary if all fields match (no differences)
    /// Returns null if sourceData is null
    /// </summary>
    public static Dictionary<string, object>? CreateDelta(
     string dictionaryKeyPrefix,
 PersonDataHubModel sourceData,
    object? dataHubModel)
    {
        if (sourceData == null)
            return null;

        if (string.IsNullOrWhiteSpace(dictionaryKeyPrefix))
            dictionaryKeyPrefix = "AMS_Source";

        var delta = new Dictionary<string, object>();
        var prefix = $"{dictionaryKeyPrefix}_";

        // If no DataHub model exists, return all source data as delta
        if (dataHubModel == null)
            return ConvertToAmsSource(dictionaryKeyPrefix, sourceData);

        try
        {
            var dataHubJson = JsonSerializer.SerializeToElement(dataHubModel);

            // Compare all PersonV1 schema fields - only adds differences
            CompareBasicFields(sourceData, dataHubJson, prefix, delta);
            CompareContactInformation(sourceData, dataHubJson, prefix, delta);
            CompareAddressesInternal(sourceData, dataHubJson, prefix, delta);
            CompareProfileUrls(sourceData, dataHubJson, prefix, delta);

            // ONLY add identifiers and timestamp if there are actual differences
            if (delta.Count > 0)
            {
                SafeAddToDelta(delta, $"{prefix}ExternalId", sourceData.ExternalId);
                SafeAddToDelta(delta, $"{prefix}timestamp", DateTime.UtcNow);
            }
        }
        catch (Exception)
        {
            return ConvertToAmsSource(dictionaryKeyPrefix, sourceData);
        }

        return delta;
    }

    /// <summary>
    /// Compare basic person fields per PersonV1 schema
    /// </summary>
    private static void CompareBasicFields(
        PersonDataHubModel sourceData,
JsonElement dataHubJson,
        string prefix,
        Dictionary<string, object> delta)
    {
        if (sourceData == null || delta == null) return;

        CompareAndAddIfDifferent(sourceData.FirstName, GetJsonProperty(dataHubJson, "firstName"), $"{prefix}firstName", delta);
        CompareAndAddIfDifferent(sourceData.MiddleName, GetJsonProperty(dataHubJson, "middleName"), $"{prefix}middleName", delta);
        CompareAndAddIfDifferent(sourceData.LastName, GetJsonProperty(dataHubJson, "lastName"), $"{prefix}lastName", delta);
        CompareAndAddIfDifferent(ConstructFullName(sourceData), GetJsonProperty(dataHubJson, "fullname"), $"{prefix}fullname", delta);
        CompareAndAddIfDifferent(sourceData.Suffix, GetJsonProperty(dataHubJson, "suffix"), $"{prefix}suffix", delta);
        var sourceIdentity = sourceData.ExternalId.ToString();
        CompareAndAddIfDifferent(sourceIdentity, GetJsonProperty(dataHubJson, "identity"), $"{prefix}identity", delta);
    }

    /// <summary>
    /// Compare ContactInformation per PersonV1 schema
    /// </summary>
    private static void CompareContactInformation(
 PersonDataHubModel sourceData,
JsonElement dataHubJson,
     string prefix,
        Dictionary<string, object> delta)
    {
        if (sourceData == null || delta == null) return;

        // Primary Email
        CompareAndAddIfDifferent(sourceData.PrimaryEmail, GetJsonProperty(dataHubJson, "contactInformation.emails[0].emailAddress"), $"{prefix}primaryEmail", delta);

        // Phone Numbers
        ComparePhoneNumbers(sourceData, dataHubJson, prefix, delta);
    }

    /// <summary>
    /// Compare phone numbers from TblCdbAddressPhones
    /// </summary>
    private static void ComparePhoneNumbers(
        PersonDataHubModel sourceData,
        JsonElement dataHubJson,
        string prefix,
      Dictionary<string, object> delta)
    {
        if (sourceData?.ContactInformation?.PhoneNumbers == null || !sourceData.ContactInformation.PhoneNumbers.Any()) return;

        var phoneIndex = 0;
        foreach (var phone in sourceData.ContactInformation.PhoneNumbers)
        {
            if (phone == null) continue;

            var sourcePhoneNumber = FormatPhoneNumber(phone.Type, phone.Number);
            if (!string.IsNullOrWhiteSpace(sourcePhoneNumber))
            {
                var dataHubPhoneNumber = GetJsonProperty(dataHubJson, $"contactInformation.phoneNumbers[{phoneIndex}].number");
                var dataHubPhoneType = GetJsonProperty(dataHubJson, $"contactInformation.phoneNumbers[{phoneIndex}].type");

                CompareAndAddIfDifferent(sourcePhoneNumber, dataHubPhoneNumber, $"{prefix}phone{phoneIndex}_number", delta);
                CompareAndAddIfDifferent(phone.Type, dataHubPhoneType, $"{prefix}phone{phoneIndex}_type", delta);
            }
            phoneIndex++;
        }
    }

    /// <summary>
    /// Compare Addresses per PersonV1 Address schema
    /// </summary>
    private static void CompareAddressesInternal(
          PersonDataHubModel sourceData,
        JsonElement dataHubJson,
          string prefix,
       Dictionary<string, object> delta)
    {
        if (sourceData?.Addresses == null || !sourceData.Addresses.Any()) return;

        var addressIndex = 0;
        foreach (var sourceAddr in sourceData.Addresses)
        {
            if (sourceAddr == null) continue;

            var addressPrefix = $"{prefix}address{addressIndex}";

            CompareAndAddIfDifferent(sourceAddr.AddressType, GetJsonProperty(dataHubJson, $"addresses[{addressIndex}].addressType"), $"{addressPrefix}_addressType", delta);
            CompareAndAddIfDifferent(sourceAddr.Address1, GetJsonProperty(dataHubJson, $"addresses[{addressIndex}].address1"), $"{addressPrefix}_address1", delta);
            CompareAndAddIfDifferent(sourceAddr.Address2, GetJsonProperty(dataHubJson, $"addresses[{addressIndex}].address2"), $"{addressPrefix}_address2", delta);
            CompareAndAddIfDifferent(sourceAddr.City, GetJsonProperty(dataHubJson, $"addresses[{addressIndex}].city"), $"{addressPrefix}_city", delta);
            CompareAndAddIfDifferent(sourceAddr.State, GetJsonProperty(dataHubJson, $"addresses[{addressIndex}].state"), $"{addressPrefix}_state", delta);
            CompareAndAddIfDifferent(sourceAddr.Province, GetJsonProperty(dataHubJson, $"addresses[{addressIndex}].province"), $"{addressPrefix}_province", delta);
            CompareAndAddIfDifferent(sourceAddr.PostalCode, GetJsonProperty(dataHubJson, $"addresses[{addressIndex}].postalCode"), $"{addressPrefix}_postalCode", delta);
            CompareAndAddIfDifferent(sourceAddr.Country, GetJsonProperty(dataHubJson, $"addresses[{addressIndex}].country"), $"{addressPrefix}_country", delta);

            // IsPrimary - compare as boolean string
            var sourceIsPrimary = (sourceAddr.IsPrimary == true).ToString().ToLowerInvariant();
            var dataHubIsPrimary = GetJsonProperty(dataHubJson, $"addresses[{addressIndex}].isPrimary");
            CompareAndAddIfDifferent(sourceIsPrimary, dataHubIsPrimary, $"{addressPrefix}_isPrimary", delta);

            addressIndex++;
        }
    }

    /// <summary>
    /// Compare ProfileImageUrl and ViewProfileUrl
    /// </summary>
    private static void CompareProfileUrls(
        PersonDataHubModel sourceData,
      JsonElement dataHubJson,
     string prefix,
        Dictionary<string, object> delta)
    {
        if (sourceData == null || delta == null) return;

        CompareAndAddIfDifferent(sourceData.ProfileImageUrl, GetJsonProperty(dataHubJson, "profileImageUrl"), $"{prefix}profileImageUrl", delta);
        CompareAndAddIfDifferent(sourceData.ViewProfileUrl, GetJsonProperty(dataHubJson, "viewProfileUrl"), $"{prefix}viewProfileUrl", delta);
    }


    /// <summary>
    /// Compare and add to delta ONLY if values differ
    /// </summary>
    private static void CompareAndAddIfDifferent(
        string? sourceValue,
        string? dataHubValue,
  string key,
Dictionary<string, object> delta)
    {
        if (delta == null || string.IsNullOrWhiteSpace(key)) return;

        var normalizedSource = string.IsNullOrWhiteSpace(sourceValue) ? null : sourceValue.Trim();
        var normalizedDataHub = string.IsNullOrWhiteSpace(dataHubValue) ? null : dataHubValue.Trim();

        // Only add if source has a value AND it differs from DataHub
        if (!string.IsNullOrWhiteSpace(normalizedSource) &&
   !string.Equals(normalizedSource, normalizedDataHub, StringComparison.OrdinalIgnoreCase))
        {
            SafeAddToDelta(delta, key, normalizedSource);
        }
    }

    /// <summary>
    /// Safely add to delta dictionary
    /// </summary>
    private static void SafeAddToDelta(Dictionary<string, object> delta, string key, object value)
    {
        if (delta == null || string.IsNullOrWhiteSpace(key)) return;
        if (!delta.ContainsKey(key))
        {
            delta[key] = value;
        }
    }

    /// <summary>
    /// Construct full name from source data
    /// </summary>
    private static string? ConstructFullName(PersonDataHubModel sourceData)
    {
        if (sourceData == null) return null;

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(sourceData.FirstName)) parts.Add(sourceData.FirstName.Trim());
        if (!string.IsNullOrWhiteSpace(sourceData.MiddleName)) parts.Add(sourceData.MiddleName.Trim());
        if (!string.IsNullOrWhiteSpace(sourceData.LastName)) parts.Add(sourceData.LastName.Trim());
        if (!string.IsNullOrWhiteSpace(sourceData.Suffix)) parts.Add(sourceData.Suffix.Trim());

        return parts.Any() ? string.Join(" ", parts) : null;
    }

    /// <summary>
    /// Format phone number
    /// </summary>
    private static string? FormatPhoneNumber(string? areaCode, string? phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber)) return null;
        if (!string.IsNullOrWhiteSpace(areaCode))
            return $"({areaCode.Trim()}) {phoneNumber.Trim()}";
        return phoneNumber.Trim();
    }

    /// <summary>
    /// Convert source person data to full AMS_Source format (when no DataHub model exists)
    /// </summary>
    public static Dictionary<string, object>? ConvertToAmsSource(string dictionaryKeyPrefix, PersonDataHubModel sourceData)
    {
        if (sourceData == null) return null;

        if (string.IsNullOrWhiteSpace(dictionaryKeyPrefix))
            dictionaryKeyPrefix = "AMS_Source";

        var prefix = $"{dictionaryKeyPrefix}_";
        var amsSource = new Dictionary<string, object>();

        // Identifiers
        SafeAddToDelta(amsSource, $"{prefix}ExternalId", sourceData.ExternalId);

        // Basic fields
        AddIfNotEmpty(amsSource, $"{prefix}firstName", sourceData.FirstName);
        AddIfNotEmpty(amsSource, $"{prefix}middleName", sourceData.MiddleName);
        AddIfNotEmpty(amsSource, $"{prefix}lastName", sourceData.LastName);
        AddIfNotEmpty(amsSource, $"{prefix}fullname", ConstructFullName(sourceData));
        AddIfNotEmpty(amsSource, $"{prefix}suffix", sourceData.Suffix);

        // URLs
        AddIfNotEmpty(amsSource, $"{prefix}profileImageUrl", sourceData.ProfileImageUrl);
        AddIfNotEmpty(amsSource, $"{prefix}viewProfileUrl", sourceData.ViewProfileUrl);

        // Addresses
        ConvertAddressesToAmsSource(sourceData, prefix, amsSource);

        SafeAddToDelta(amsSource, $"{prefix}timestamp", DateTime.UtcNow);

        return amsSource;
    }

    private static void ConvertAddressesToAmsSource(PersonDataHubModel sourceData, string prefix, Dictionary<string, object> amsSource)
    {
        if (sourceData?.Addresses == null || !sourceData.Addresses.Any()) return;

        var addressIndex = 0;
        foreach (var address in sourceData.Addresses)
        {
            if (address == null) continue;
            var addressPrefix = $"{prefix}address{addressIndex}";

            AddIfNotEmpty(amsSource, $"{addressPrefix}_addressType", address.AddressType);
            AddIfNotEmpty(amsSource, $"{addressPrefix}_address1", address.Address1);
            AddIfNotEmpty(amsSource, $"{addressPrefix}_address2", address.Address2);
            AddIfNotEmpty(amsSource, $"{addressPrefix}_city", address.City);
            AddIfNotEmpty(amsSource, $"{addressPrefix}_state", address.State);
            AddIfNotEmpty(amsSource, $"{addressPrefix}_province", address.Province);
            AddIfNotEmpty(amsSource, $"{addressPrefix}_postalCode", address.PostalCode);
            AddIfNotEmpty(amsSource, $"{addressPrefix}_country", address.Country);
            SafeAddToDelta(amsSource, $"{addressPrefix}_isPrimary", address.IsPrimary ?? false);

            addressIndex++;
        }
    }

    private static void AddIfNotEmpty(Dictionary<string, object> dictionary, string key, string? value)
    {
        if (dictionary == null || string.IsNullOrWhiteSpace(key)) return;
        if (!string.IsNullOrWhiteSpace(value))
            SafeAddToDelta(dictionary, key, value.Trim());
    }

    private static string? GetJsonProperty(JsonElement element, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            var parts = path.Split('.');
            var current = element;

            foreach (var part in parts)
            {
                if (string.IsNullOrWhiteSpace(part)) continue;

                if (part.Contains('['))
                {
                    var openBracket = part.IndexOf('[');
                    var closeBracket = part.IndexOf(']');
                    if (openBracket < 0 || closeBracket < 0 || closeBracket <= openBracket) return null;

                    var arrayName = part[..openBracket];
                    var indexStr = part.Substring(openBracket + 1, closeBracket - openBracket - 1);
                    if (!int.TryParse(indexStr, out var index) || index < 0) return null;

                    if (current.TryGetProperty(arrayName, out var arrayElement) &&
                     arrayElement.ValueKind == JsonValueKind.Array &&
                    arrayElement.GetArrayLength() > index)
                    {
                        current = arrayElement[index];
                    }
                    else return null;
                }
                else
                {
                    if (current.TryGetProperty(part, out var property))
                        current = property;
                    else return null;
                }
            }

            return current.ValueKind switch
            {
                JsonValueKind.String => current.GetString(),
                JsonValueKind.Number => current.ToString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Null => null,
                JsonValueKind.Undefined => null,
                _ => current.ToString()
            };
        }
        catch { return null; }
    }

    /// <summary>
    /// Public API for comparing addresses
    /// </summary>
    public static Dictionary<string, object> CompareAddresses(List<Address>? sourceAddresses, JsonElement? dataHubJson, string prefix)
    {
        var delta = new Dictionary<string, object>();
        if (string.IsNullOrWhiteSpace(prefix) || sourceAddresses == null || !sourceAddresses.Any()) return delta;

        if (dataHubJson == null || !dataHubJson.HasValue)
            return ConvertAddressListToDelta(sourceAddresses, prefix);

        try
        {
            var dataHubAddresses = dataHubJson.Value.TryGetProperty("addresses", out var addressesElement) ? addressesElement : default;
            if (dataHubAddresses.ValueKind != JsonValueKind.Array)
                return ConvertAddressListToDelta(sourceAddresses, prefix);

            for (int i = 0; i < sourceAddresses.Count; i++)
            {
                var sourceAddr = sourceAddresses[i];
                if (sourceAddr == null) continue;
                var addressPrefix = $"{prefix}_address{i}";

                if (i < dataHubAddresses.GetArrayLength())
                {
                    var dataHubAddr = dataHubAddresses[i];
                    CompareAddressFieldsPublic(sourceAddr, dataHubAddr, addressPrefix, delta);
                }
                else
                {
                    AddFullAddressToDelta(sourceAddr, addressPrefix, delta);
                }
            }
        }
        catch { return ConvertAddressListToDelta(sourceAddresses, prefix); }

        return delta;
    }

    private static void CompareAddressFieldsPublic(Address sourceAddr, JsonElement dataHubAddr, string prefix, Dictionary<string, object> delta)
    {
        if (sourceAddr == null || delta == null || string.IsNullOrWhiteSpace(prefix)) return;

        CompareAndAddIfDifferent(sourceAddr.AddressType, GetJsonProperty(dataHubAddr, "addressType"), $"{prefix}_addressType", delta);
        CompareAndAddIfDifferent(sourceAddr.Address1, GetJsonProperty(dataHubAddr, "address1"), $"{prefix}_address1", delta);
        CompareAndAddIfDifferent(sourceAddr.Address2, GetJsonProperty(dataHubAddr, "address2"), $"{prefix}_address2", delta);
        CompareAndAddIfDifferent(sourceAddr.City, GetJsonProperty(dataHubAddr, "city"), $"{prefix}_city", delta);
        CompareAndAddIfDifferent(sourceAddr.State, GetJsonProperty(dataHubAddr, "state"), $"{prefix}_state", delta);
        CompareAndAddIfDifferent(sourceAddr.Province, GetJsonProperty(dataHubAddr, "province"), $"{prefix}_province", delta);
        CompareAndAddIfDifferent(sourceAddr.PostalCode, GetJsonProperty(dataHubAddr, "postalCode"), $"{prefix}_postalCode", delta);
        CompareAndAddIfDifferent(sourceAddr.Country, GetJsonProperty(dataHubAddr, "country"), $"{prefix}_country", delta);

        var sourceIsPrimary = (sourceAddr.IsPrimary == true).ToString().ToLowerInvariant();
        CompareAndAddIfDifferent(sourceIsPrimary, GetJsonProperty(dataHubAddr, "isPrimary"), $"{prefix}_isPrimary", delta);
    }

    private static void AddFullAddressToDelta(Address sourceAddr, string prefix, Dictionary<string, object> delta)
    {
        if (sourceAddr == null || delta == null || string.IsNullOrWhiteSpace(prefix)) return;

        AddIfNotEmpty(delta, $"{prefix}_addressType", sourceAddr.AddressType);
        AddIfNotEmpty(delta, $"{prefix}_address1", sourceAddr.Address1);
        AddIfNotEmpty(delta, $"{prefix}_address2", sourceAddr.Address2);
        AddIfNotEmpty(delta, $"{prefix}_city", sourceAddr.City);
        AddIfNotEmpty(delta, $"{prefix}_state", sourceAddr.State);
        AddIfNotEmpty(delta, $"{prefix}_province", sourceAddr.Province);
        AddIfNotEmpty(delta, $"{prefix}_postalCode", sourceAddr.PostalCode);
        AddIfNotEmpty(delta, $"{prefix}_country", sourceAddr.Country);
        SafeAddToDelta(delta, $"{prefix}_isPrimary", sourceAddr.IsPrimary ?? false);
    }

    private static Dictionary<string, object> ConvertAddressListToDelta(List<Address> sourceAddresses, string prefix)
    {
        var delta = new Dictionary<string, object>();
        if (sourceAddresses == null || string.IsNullOrWhiteSpace(prefix)) return delta;

        for (int i = 0; i < sourceAddresses.Count; i++)
        {
            var address = sourceAddresses[i];
            if (address == null) continue;
            AddFullAddressToDelta(address, $"{prefix}_address{i}", delta);
        }
        return delta;
    }
}
