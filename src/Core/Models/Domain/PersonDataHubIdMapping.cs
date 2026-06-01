namespace MCProHistoryMigration.Core.Models.Domain;

/// <summary>
/// Represents a mapping between external person identifiers and DataHub IDs
/// Cached locally to avoid repeated GraphQL lookups
/// Also tracks duplicate person records identified at source
/// </summary>
public class PersonDataHubIdMapping
{
    /// <summary>
    /// DataHub entity ID (nullable for duplicate records)
    /// </summary>
    public Guid? DataHubId { get; set; }

    /// <summary>
    /// Product ID (e.g., 4588bf0a-6aaf-470b-89fb-668cf49a34c3). Nullable because rows
    /// inserted via the Dapper path (TransactionDataBackgroundService) omit this column.
    /// </summary>
    public Guid? ProductId { get; set; }

    /// <summary>
    /// MDP Client ID from tblMDPClientConfig
    /// </summary>
    public Guid MdpClientId { get; set; }

    /// <summary>
    /// Entity name — part of the DB PK (MDPClientID, ExternalKey, EntityName). Always "Person".
    /// </summary>
    public string EntityName { get; set; } = "Person";

    /// <summary>
    /// External key from source system
    /// </summary>
    public string ExternalKey { get; set; } = string.Empty;

    /// <summary>
    /// First name from source record (for duplicate tracking)
    /// </summary>
    public string? FirstName { get; set; }

    /// <summary>
    /// Last name from source record (for duplicate tracking)
    /// </summary>
    public string? LastName { get; set; }

    /// <summary>
    /// Email from source record (for duplicate tracking)
    /// </summary>
    public string? Email { get; set; }

    /// <summary>
    /// Indicates if this record is a duplicate (based on firstName, lastName, email)
    /// </summary>
    public bool IsDuplicate { get; set; } = false;

    /// <summary>
    /// Number of retry attempts for deduplication (max 3)
    /// </summary>
    public int RetryCount { get; set; } = 0;

    /// <summary>
    /// Timestamp when the mapping was created
    /// </summary>
    public DateTime CreatedOn { get; set; } = DateTime.UtcNow;
}
