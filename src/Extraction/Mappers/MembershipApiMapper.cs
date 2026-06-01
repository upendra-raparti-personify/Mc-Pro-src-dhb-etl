using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.Extraction.Mappers;

public static class MembershipApiMapper
{
    /// <summary>
    /// Flattening is handled at deserialization time by MembershipDataHubModelConverter.
    /// ExternalId, ClientId, and MdpClientId are explicitly stamped here — each only
    /// when the value coming from the API is missing or empty.
    /// ClientId is commonly missing because the membership API returns "clientId": "".
    /// </summary>
    public static MembershipDataHubModel MapToDomain(
        MembershipDataHubModel record,
        string? externalClientId = null,
        Guid mdpClientId = default)
    {
        if (string.IsNullOrEmpty(record.ExternalId) && !string.IsNullOrEmpty(externalClientId))
            record.ExternalId = externalClientId;

        if (record.ClientId is null && int.TryParse(externalClientId, out var parsed))
            record.ClientId = parsed;

        if (record.MdpClientId == Guid.Empty && mdpClientId != Guid.Empty)
            record.MdpClientId = mdpClientId;

        return record;
    }
}
