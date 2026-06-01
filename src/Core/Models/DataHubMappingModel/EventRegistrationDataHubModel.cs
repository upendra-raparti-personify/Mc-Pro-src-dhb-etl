using System.Text.Json;
using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.DataHubMappingModel;

/// <summary>
/// EventRegistration model conforming to EventRegistrationV1 JSON schema.
/// The converter flattens the /datahub/v1/event-registration API envelope
/// (top-level externalId/clientId + nested data fields) into a flat model
/// during deserialization, and writes it back flat so DeserializeEntity round-trips cleanly.
/// </summary>
[JsonConverter(typeof(EventRegistrationDataHubModelConverter))]
public class EventRegistrationDataHubModel : CommonModel
{
    [JsonPropertyName("EventId")]
    public Guid? EventId { get; set; }

    [JsonPropertyName("OrganizationId")]
    public Guid? OrganizationId { get; set; }

    [JsonPropertyName("PersonId")]
    public Guid? PersonId { get; set; }

    [JsonPropertyName("OrderId")]
    public Guid? OrderId { get; set; }

    [JsonPropertyName("Name")]
    public string? Name { get; set; }

    [JsonPropertyName("Description")]
    public string? Description { get; set; }

    [JsonPropertyName("CheckInStatus")]
    public bool? CheckInStatus { get; set; }

    [JsonPropertyName("BidderNumber")]
    public string? BidderNumber { get; set; }

    [JsonPropertyName("Quantity")]
    public int? Quantity { get; set; }

    [JsonPropertyName("Status")]
    public string? Status { get; set; }

    [JsonPropertyName("CancellationReason")]
    public string? CancellationReason { get; set; }

    [JsonPropertyName("ExhibitorId")]
    public Guid? ExhibitorId { get; set; }

    [JsonPropertyName("RegSource")]
    public string? RegSource { get; set; }

    [JsonPropertyName("IsGroupRegistration")]
    public bool? IsGroupRegistration { get; set; }

    [JsonPropertyName("RegCode")]
    public string? RegCode { get; set; }

    [JsonPropertyName("RegFeeName")]
    public string? RegFeeName { get; set; }

    [JsonPropertyName("Dates")]
    public EventRegistrationDates? Dates { get; set; }

    [JsonPropertyName("Fees")]
    public EventRegistrationFees? Fees { get; set; }

    [JsonPropertyName("Discount")]
    public EventRegistrationDiscount? Discount { get; set; }

    [JsonPropertyName("ManageUrl")]
    public string? ManageUrl { get; set; }

    [JsonPropertyName("GuestDetails")]
    public List<EventRegistrationGuestDetail>? GuestDetails { get; set; }

    [JsonPropertyName("AdditionalDetails")]
    public Dictionary<string, JsonElement>? AdditionalDetails { get; set; }

    [JsonPropertyName("SessionDetails")]
    public List<EventRegistrationSessionDetail>? SessionDetails { get; set; }
}

public class EventRegistrationSessionDetail
{
    [JsonPropertyName("SeatCount")]
    public int? SeatCount { get; set; }
}

public class EventRegistrationDates
{
    [JsonPropertyName("RegistrationDate")]
    public DateTime? RegistrationDate { get; set; }

    [JsonPropertyName("CheckInDate")]
    public DateTime? CheckInDate { get; set; }
}

public class EventRegistrationFees
{
    [JsonPropertyName("EventFee")]
    public decimal? EventFee { get; set; }

    [JsonPropertyName("AdditionalFee")]
    public decimal? AdditionalFee { get; set; }

    [JsonPropertyName("CancellationFee")]
    public decimal? CancellationFee { get; set; }

    [JsonPropertyName("TotalPrice")]
    public decimal? TotalPrice { get; set; }

    [JsonPropertyName("TotalDiscount")]
    public decimal? TotalDiscount { get; set; }

    [JsonPropertyName("RegPrice")]
    public decimal? RegPrice { get; set; }

    [JsonPropertyName("RegQty")]
    public int? RegQty { get; set; }

    [JsonPropertyName("Currency")]
    public string? Currency { get; set; }
}

public class EventRegistrationDiscount
{
    [JsonPropertyName("DiscountApplied")]
    public bool? DiscountApplied { get; set; }

    [JsonPropertyName("DiscountCode")]
    public string? DiscountCode { get; set; }
}

public class EventRegistrationGuestDetail
{
    [JsonPropertyName("PersonId")]
    public Guid? PersonId { get; set; }

    [JsonPropertyName("FirstName")]
    public string? FirstName { get; set; }

    [JsonPropertyName("LastName")]
    public string? LastName { get; set; }

    [JsonPropertyName("FullName")]
    public string? FullName { get; set; }
}

/// <summary>
/// Flattens the /datahub/v1/event-registration API response envelope into EventRegistrationDataHubModel.
/// Handles both the API format (fields nested under "data") and the stored flat format
/// (fields at root) so the converter is used for both deserialization paths.
/// </summary>
public class EventRegistrationDataHubModelConverter : JsonConverter<EventRegistrationDataHubModel>
{
    private static readonly JsonSerializerOptions InnerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public override EventRegistrationDataHubModel Read(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;

        // Accept both camelCase (API wire format) and PascalCase (stored flat format).
        string? externalId = DataHubConverterHelpers.TryGet(root, "externalId", "ExternalId")?.GetString();
        int? clientId = null;
        var cidEl = DataHubConverterHelpers.TryGet(root, "clientId", "ClientId");
        if (cidEl.HasValue && cidEl.Value.ValueKind == JsonValueKind.Number)
            clientId = cidEl.Value.GetInt32();

        // API format nests entity fields under "data"; stored flat format has fields at root.
        var fields = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            ? data
            : root;

        Guid? eventId = null;
        Guid? organizationId = null;
        Guid? personId = null;
        Guid? orderId = null;
        string? name = null;
        string? description = null;
        bool? checkInStatus = null;
        string? bidderNumber = null;
        int? quantity = null;
        string? status = null;
        string? cancellationReason = null;
        Guid? exhibitorId = null;
        string? regSource = null;
        bool? isGroupRegistration = null;
        string? regCode = null;
        string? regFeeName = null;
        EventRegistrationDates? dates = null;
        EventRegistrationFees? fees = null;
        EventRegistrationDiscount? discount = null;
        string? manageUrl = null;
        List<EventRegistrationGuestDetail>? guestDetails = null;
        Dictionary<string, JsonElement>? additionalDetails = null;
        List<EventRegistrationSessionDetail>? sessionDetails = null;

        var eventIdEl = DataHubConverterHelpers.TryGet(fields, "eventId", "EventId");
        if (eventIdEl.HasValue && eventIdEl.Value.ValueKind == JsonValueKind.String &&
            Guid.TryParse(eventIdEl.Value.GetString(), out var eid))
            eventId = eid;

        var orgIdEl = DataHubConverterHelpers.TryGet(fields, "organizationId", "OrganizationId");
        if (orgIdEl.HasValue && orgIdEl.Value.ValueKind == JsonValueKind.String &&
            Guid.TryParse(orgIdEl.Value.GetString(), out var oid))
            organizationId = oid;

        var personIdEl = DataHubConverterHelpers.TryGet(fields, "personId", "PersonId");
        if (personIdEl.HasValue && personIdEl.Value.ValueKind == JsonValueKind.String &&
            Guid.TryParse(personIdEl.Value.GetString(), out var pid))
            personId = pid;

        var orderIdEl = DataHubConverterHelpers.TryGet(fields, "orderId", "OrderId");
        if (orderIdEl.HasValue && orderIdEl.Value.ValueKind == JsonValueKind.String &&
            Guid.TryParse(orderIdEl.Value.GetString(), out var orid))
            orderId = orid;

        var nameEl = DataHubConverterHelpers.TryGet(fields, "name", "Name");
        if (nameEl.HasValue && nameEl.Value.ValueKind != JsonValueKind.Null)
            name = nameEl.Value.GetString();

        var descEl = DataHubConverterHelpers.TryGet(fields, "description", "Description");
        if (descEl.HasValue && descEl.Value.ValueKind != JsonValueKind.Null)
            description = descEl.Value.GetString();

        var checkInEl = DataHubConverterHelpers.TryGet(fields, "checkInStatus", "CheckInStatus");
        if (checkInEl.HasValue && checkInEl.Value.ValueKind == JsonValueKind.True)
            checkInStatus = true;
        else if (checkInEl.HasValue && checkInEl.Value.ValueKind == JsonValueKind.False)
            checkInStatus = false;

        var bidderEl = DataHubConverterHelpers.TryGet(fields, "bidderNumber", "BidderNumber");
        if (bidderEl.HasValue && bidderEl.Value.ValueKind != JsonValueKind.Null)
            bidderNumber = bidderEl.Value.GetString();

        var qtyEl = DataHubConverterHelpers.TryGet(fields, "quantity", "Quantity");
        if (qtyEl.HasValue && qtyEl.Value.ValueKind == JsonValueKind.Number)
            quantity = qtyEl.Value.GetInt32();

        var statusEl = DataHubConverterHelpers.TryGet(fields, "status", "Status");
        if (statusEl.HasValue && statusEl.Value.ValueKind != JsonValueKind.Null)
            status = statusEl.Value.GetString();

        var cancelReasonEl = DataHubConverterHelpers.TryGet(fields, "cancellationReason", "CancellationReason");
        if (cancelReasonEl.HasValue && cancelReasonEl.Value.ValueKind != JsonValueKind.Null)
            cancellationReason = cancelReasonEl.Value.GetString();

        var exhibitorIdEl = DataHubConverterHelpers.TryGet(fields, "exhibitorId", "ExhibitorId");
        if (exhibitorIdEl.HasValue && exhibitorIdEl.Value.ValueKind == JsonValueKind.String &&
            Guid.TryParse(exhibitorIdEl.Value.GetString(), out var exid))
            exhibitorId = exid;

        var regSourceEl = DataHubConverterHelpers.TryGet(fields, "regSource", "RegSource");
        if (regSourceEl.HasValue && regSourceEl.Value.ValueKind != JsonValueKind.Null)
            regSource = regSourceEl.Value.GetString();

        var isGroupEl = DataHubConverterHelpers.TryGet(fields, "isGroupRegistration", "IsGroupRegistration");
        if (isGroupEl.HasValue && isGroupEl.Value.ValueKind == JsonValueKind.True)
            isGroupRegistration = true;
        else if (isGroupEl.HasValue && isGroupEl.Value.ValueKind == JsonValueKind.False)
            isGroupRegistration = false;

        var regCodeEl = DataHubConverterHelpers.TryGet(fields, "regCode", "RegCode");
        if (regCodeEl.HasValue && regCodeEl.Value.ValueKind != JsonValueKind.Null)
            regCode = regCodeEl.Value.GetString();

        var regFeeNameEl = DataHubConverterHelpers.TryGet(fields, "regFeeName", "RegFeeName");
        if (regFeeNameEl.HasValue && regFeeNameEl.Value.ValueKind != JsonValueKind.Null)
            regFeeName = regFeeNameEl.Value.GetString();

        var datesEl = DataHubConverterHelpers.TryGet(fields, "dates", "Dates");
        if (datesEl.HasValue && datesEl.Value.ValueKind == JsonValueKind.Object)
            dates = JsonSerializer.Deserialize<EventRegistrationDates>(datesEl.Value.GetRawText(), InnerOptions);

        var feesEl = DataHubConverterHelpers.TryGet(fields, "fees", "Fees");
        if (feesEl.HasValue && feesEl.Value.ValueKind == JsonValueKind.Object)
            fees = JsonSerializer.Deserialize<EventRegistrationFees>(feesEl.Value.GetRawText(), InnerOptions);

        var discountEl = DataHubConverterHelpers.TryGet(fields, "discount", "Discount");
        if (discountEl.HasValue && discountEl.Value.ValueKind == JsonValueKind.Object)
            discount = JsonSerializer.Deserialize<EventRegistrationDiscount>(discountEl.Value.GetRawText(), InnerOptions);

        var urlEl = DataHubConverterHelpers.TryGet(fields, "manageUrl", "ManageUrl");
        if (urlEl.HasValue && urlEl.Value.ValueKind != JsonValueKind.Null)
            manageUrl = urlEl.Value.GetString();

        var guestEl = DataHubConverterHelpers.TryGet(fields, "guestDetails", "GuestDetails");
        if (guestEl.HasValue && guestEl.Value.ValueKind == JsonValueKind.Array)
            guestDetails = JsonSerializer.Deserialize<List<EventRegistrationGuestDetail>>(guestEl.Value.GetRawText(), InnerOptions);

        var addlEl = DataHubConverterHelpers.TryGet(fields, "additionalDetails", "AdditionalDetails");
        if (addlEl.HasValue && addlEl.Value.ValueKind == JsonValueKind.Object)
            additionalDetails = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(addlEl.Value.GetRawText(), InnerOptions);

        var sessionEl = DataHubConverterHelpers.TryGet(fields, "sessionDetails", "SessionDetails");
        if (sessionEl.HasValue && sessionEl.Value.ValueKind == JsonValueKind.Array)
            sessionDetails = JsonSerializer.Deserialize<List<EventRegistrationSessionDetail>>(sessionEl.Value.GetRawText(), InnerOptions);

        return new EventRegistrationDataHubModel
        {
            ExternalId = externalId,
            ClientId = clientId,
            EventId = eventId,
            OrganizationId = organizationId,
            PersonId = personId,
            OrderId = orderId,
            Name = name,
            Description = description,
            CheckInStatus = checkInStatus,
            BidderNumber = bidderNumber,
            Quantity = quantity,
            Status = status,
            CancellationReason = cancellationReason,
            ExhibitorId = exhibitorId,
            RegSource = regSource,
            IsGroupRegistration = isGroupRegistration,
            RegCode = regCode,
            RegFeeName = regFeeName,
            Dates = dates,
            Fees = fees,
            Discount = discount,
            ManageUrl = manageUrl,
            GuestDetails = guestDetails,
            AdditionalDetails = additionalDetails,
            SessionDetails = sessionDetails
        };
    }

    public override void Write(
        Utf8JsonWriter writer, EventRegistrationDataHubModel value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("externalId", value.ExternalId);
        if (value.EventId.HasValue) writer.WriteString("EventId", value.EventId.Value.ToString());
        else writer.WriteNull("EventId");
        if (value.OrganizationId.HasValue) writer.WriteString("OrganizationId", value.OrganizationId.Value.ToString());
        else writer.WriteNull("OrganizationId");
        if (value.PersonId.HasValue) writer.WriteString("PersonId", value.PersonId.Value.ToString());
        else writer.WriteNull("PersonId");
        if (value.OrderId.HasValue) writer.WriteString("OrderId", value.OrderId.Value.ToString());
        else writer.WriteNull("OrderId");
        writer.WriteString("Name", value.Name);
        writer.WriteString("Description", value.Description);
        if (value.CheckInStatus.HasValue) writer.WriteBoolean("CheckInStatus", value.CheckInStatus.Value);
        else writer.WriteNull("CheckInStatus");
        writer.WriteString("BidderNumber", value.BidderNumber);
        if (value.Quantity.HasValue) writer.WriteNumber("Quantity", value.Quantity.Value);
        else writer.WriteNull("Quantity");
        writer.WriteString("Status", value.Status);
        writer.WriteString("CancellationReason", value.CancellationReason);
        if (value.ExhibitorId.HasValue) writer.WriteString("ExhibitorId", value.ExhibitorId.Value.ToString());
        else writer.WriteNull("ExhibitorId");
        writer.WriteString("RegSource", value.RegSource);
        if (value.IsGroupRegistration.HasValue) writer.WriteBoolean("IsGroupRegistration", value.IsGroupRegistration.Value);
        else writer.WriteNull("IsGroupRegistration");
        writer.WriteString("RegCode", value.RegCode);
        writer.WriteString("RegFeeName", value.RegFeeName);
        writer.WritePropertyName("Dates");
        JsonSerializer.Serialize(writer, value.Dates, InnerOptions);
        writer.WritePropertyName("Fees");
        JsonSerializer.Serialize(writer, value.Fees, InnerOptions);
        writer.WritePropertyName("Discount");
        JsonSerializer.Serialize(writer, value.Discount, InnerOptions);
        writer.WriteString("ManageUrl", value.ManageUrl);
        writer.WritePropertyName("GuestDetails");
        JsonSerializer.Serialize(writer, value.GuestDetails, InnerOptions);
        writer.WritePropertyName("AdditionalDetails");
        JsonSerializer.Serialize(writer, value.AdditionalDetails, InnerOptions);
        writer.WritePropertyName("SessionDetails");
        JsonSerializer.Serialize(writer, value.SessionDetails, InnerOptions);
        writer.WriteEndObject();
    }
}
