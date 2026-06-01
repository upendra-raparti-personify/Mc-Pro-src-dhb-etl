using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.Extraction.Mappers;

public static class PersonApiMapper
{
    /// <summary>
    /// Flattening is handled at deserialization time by PersonDataHubModelConverter.
    /// ExternalId, ClientId, and MdpClientId are explicitly stamped here — each only
    /// when the value coming from the API is missing or empty.
    /// PrimaryEmail is promoted from nested ContactInformation for pipeline convenience.
    /// </summary>
    public static PersonDataHubModel MapToDomain(
        PersonDataHubModel record,
        string? externalClientId = null,
        Guid mdpClientId = default)
    {
        if (string.IsNullOrEmpty(record.ExternalId) && !string.IsNullOrEmpty(externalClientId))
            record.ExternalId = externalClientId;

        if (record.ClientId is null && int.TryParse(externalClientId, out var parsed))
            record.ClientId = parsed;

        if (record.MdpClientId == Guid.Empty && mdpClientId != Guid.Empty)
            record.MdpClientId = mdpClientId;

        record.PrimaryEmail = ResolvePrimaryEmail(record);
        return record;
    }

    private static string? ResolvePrimaryEmail(PersonDataHubModel record)
    {
        var emails = record.ContactInformation?.Emails;
        if (emails is null || emails.Count == 0)
            return null;

        return (emails.FirstOrDefault(e =>
                    string.Equals(e.Type, "Primary", StringComparison.OrdinalIgnoreCase))
                ?? emails[0])
            .EmailAddress;
    }
}
