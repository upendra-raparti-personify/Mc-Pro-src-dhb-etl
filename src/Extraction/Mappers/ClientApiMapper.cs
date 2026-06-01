using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.Extraction.Mappers;

public static class ClientApiMapper
{
    /// <summary>
    /// Flattening is handled at deserialization time by ClientDataHubModelConverter.
    /// ExternalId, ClientId, and MdpClientId are explicitly stamped here — each only
    /// when the value coming from the API is missing or empty.
    /// </summary>
    public static ClientDataHubModel MapToDomain(
        ClientDataHubModel record,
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
