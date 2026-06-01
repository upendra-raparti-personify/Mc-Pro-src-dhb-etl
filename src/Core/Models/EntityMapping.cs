namespace MCProHistoryMigration.Core.Models
{
    /// <summary>
    /// Generic entity mapping table for DataHub ID lookups
    /// Represents DHB_Map_{Entity}_Entity tables in migration_db database
    /// </summary>
    public class EntityMapping
    {
        /// <summary>
        /// The Datahub client ID
        /// </summary>
        public Guid MDPClientID { get; set; }

        /// <summary>
        /// The Transaction ID
        /// </summary>
        public Guid? TransactionId { get; set; }

        /// <summary>
        /// Entity name (e.g., "Person", "Organization", "Invoice")
        /// Part of composite primary key
        /// </summary>
        public string EntityName { get; set; } = string.Empty;

        /// <summary>
        /// Product key (external ID from source system)
        /// Part of composite primary key
        /// </summary>
        public string ExternalKey { get; set; }

        /// <summary>
        /// DataHub ID (target system ID)
        /// NULL means not yet mapped
        /// Non-unique - allows multiple ProductKeys to map to same DataHubID
        /// </summary>
        public Guid? DataHubID { get; set; }

        /// <summary>
        /// UTC timestamp when record was created
        /// </summary>
        public DateTime CreatedOn { get; set; }

        /// <summary>
        /// UTC timestamp when record was last modified
        /// </summary>
        public DateTime ModifiedOn { get; set; }
    }

    /// <summary>
    /// Person-specific entity mapping with additional duplicate detection fields
    /// Represents DHB_Map_Person_Entity table with extended columns
    /// </summary>
    public class PersonEntityMapping : EntityMapping
    {
        /// <summary>
        /// First name for duplicate detection (nullable, allows duplicates)
        /// </summary>
        public string? FirstName { get; set; }

        /// <summary>
        /// Last name for duplicate detection (nullable, allows duplicates)
        /// </summary>
        public string? LastName { get; set; }

        /// <summary>
        /// Email for duplicate detection (nullable, allows duplicates)
        /// </summary>
        public string? Email { get; set; }

        /// <summary>
        /// Flag indicating if this is a duplicate record (nullable, allows duplicates)
        /// </summary>
        public bool? IsDuplicate { get; set; }

        /// <summary>
        /// Number of retry attempts for mapping (nullable, allows duplicates)
        /// </summary>
        public int? RetryCount { get; set; }
    }
}
