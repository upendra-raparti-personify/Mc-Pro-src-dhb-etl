namespace MCProHistoryMigration.Extraction.Mappers;

public static class PaymentApiMapper
{
    /// <summary>
    /// Stamps identity fields that the API returns empty ("clientId": "", "id": "").
    /// All three fields are guarded — only written when the API value is missing.
    /// </summary>
    public static PaymentDataHubModelV2 MapToDomain(
        PaymentDataHubModelV2 record,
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
