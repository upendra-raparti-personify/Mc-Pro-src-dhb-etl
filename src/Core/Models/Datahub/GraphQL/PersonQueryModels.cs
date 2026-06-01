using System.Text.Json.Serialization;

namespace MCProHistoryMigration.Core.Models.Datahub.GraphQL;

/// <summary>
/// PersonsV1 query response
/// </summary>
public class PersonsV1Response
{
    [JsonPropertyName("personsV1")]
    public PersonsV1Result? PersonsV1 { get; set; }
}

/// <summary>
/// PersonsV1 query result with items and totalCount
/// </summary>
public class PersonsV1Result
{
    [JsonPropertyName("items")]
    public List<PersonV1Item> Items { get; set; } = new();

    [JsonPropertyName("totalCount")]
    public int? TotalCount { get; set; }
}

/// <summary>
/// Person item from GraphQL query
/// </summary>
public class PersonV1Item
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("firstName")]
public string? FirstName { get; set; }

    [JsonPropertyName("lastName")]
    public string? LastName { get; set; }

    [JsonPropertyName("contactInformation")]
    public ContactInformation? ContactInformation { get; set; }

    [JsonPropertyName("provenance")]
    public ProvenanceInfo? Provenance { get; set; }
}

/// <summary>
/// Contact information for Person
/// </summary>
public class ContactInformation
{
[JsonPropertyName("emails")]
    public List<EmailInfo>? Emails { get; set; }

    [JsonPropertyName("phoneNumbers")]
    public List<PhoneNumberInfo>? PhoneNumbers { get; set; }
}

/// <summary>
/// Email information
/// </summary>
public class EmailInfo
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

  [JsonPropertyName("emailAddress")]
    public string? EmailAddress { get; set; }
}

/// <summary>
/// Phone number information
/// </summary>
public class PhoneNumberInfo
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("number")]
    public string? Number { get; set; }

    [JsonPropertyName("isPrimary")]
    public bool? IsPrimary { get; set; }
}

/// <summary>
/// Provenance information
/// </summary>
public class ProvenanceInfo
{
    [JsonPropertyName("productId")]
    public string? ProductId { get; set; }

    [JsonPropertyName("externalKey")]
    public string? ExternalKey { get; set; }

    [JsonPropertyName("clientId")]
    public string? ClientId { get; set; }
}

/// <summary>
/// Person search filter for GraphQL query
/// </summary>
public class PersonV1Filter
{
 public string? FirstNameContains { get; set; }
    public string? LastNameContains { get; set; }
    public string? EmailEq { get; set; }
    public string? ExternalKey { get; set; }
    public string? ClientId { get; set; }
}

/// <summary>
/// Sort options for Person queries
/// Must match DataHub GraphQL schema: PersonSortField (not PersonV1SortField)
/// </summary>
public enum PersonV1SortField
{
    FIRST_NAME,
    LAST_NAME,
    EMAIL,
    CREATED_DATE
}

/// <summary>
/// Sort direction
/// Must match DataHub GraphQL schema: SortEnumType (not SortDirection)
/// </summary>
public enum SortDirection
{
    ASC,
    DESC
}
