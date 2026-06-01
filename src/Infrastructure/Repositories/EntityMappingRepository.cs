using Dapper;
using Microsoft.Extensions.Options;
using MySqlConnector;
using Polly;
using Polly.Retry;
using System.Data;
using MCProHistoryMigration.Core.Interfaces.DataHub;
using MCProHistoryMigration.Core.Interfaces.Repositories;
using MCProHistoryMigration.Core.Models;
using MCProHistoryMigration.Infrastructure.Configuration;
using MCProHistoryMigration.Core.Models.DataHubMappingModel;

namespace MCProHistoryMigration.Infrastructure.Repositories;

public class EntityMappingRepository : IEntityMappingRepository
{
    private readonly IDataHubService _dataHubService;
    private readonly ILogger<EntityMappingRepository> _logger;
    private readonly string _migrationConnectionString;
    private readonly AsyncRetryPolicy _sqlRetryPolicy;

    public EntityMappingRepository(
        IDataHubService dataHubService,
        IConfiguration configuration,
        ILogger<EntityMappingRepository> logger,
        IOptions<ProductConfig> productConfig)
    {
        _dataHubService = dataHubService;
        _logger = logger;

        var rawCs = configuration.GetConnectionString("MigrationDatabase")
            ?? throw new InvalidOperationException("MigrationDatabase connection string is not configured");
        // Cap Dapper pool separately — EF Core and Dapper share the same MySqlConnector pool
        // keyed by connection string, so consistent settings prevent server-side "Too many connections".
        var csBuilder = new MySqlConnectionStringBuilder(rawCs)
        {
            MaximumPoolSize = 10,
            MinimumPoolSize = 1,
            ConnectionIdleTimeout = 180,
            ConnectionLifeTime = 300,
            DefaultCommandTimeout = 60
        };
        _migrationConnectionString = csBuilder.ConnectionString;

        _sqlRetryPolicy = Policy
            .Handle<MySqlException>()
            .Or<TimeoutException>()
            .WaitAndRetryAsync(
                retryCount: 3,
                sleepDurationProvider: retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)),
                onRetry: (exception, timeSpan, retryCount, _) =>
                {
                    _logger.LogWarning(exception,
                        "MySQL transient error on attempt {RetryCount}. Waiting {TimeSpan} before next retry.",
                        retryCount, timeSpan);
                });
    }

    private static string GetMappingTableName(string entityName) => entityName switch
    {
        EntityTypeConstants.Article => "DHB_Map_Article_Entity",
        EntityTypeConstants.Certification => "DHB_Map_Certification_Entity",
        EntityTypeConstants.Client => "DHB_Map_Client_Entity",
        EntityTypeConstants.Committee => "DHB_Map_Committee_Entity",
        EntityTypeConstants.CommitteeMembership => "DHB_Map_CommitteeMembership_Entity",
        EntityTypeConstants.Communication => "DHB_Map_Communication_Entity",
        EntityTypeConstants.Course => "DHB_Map_Course_Entity",
        EntityTypeConstants.Donation => "DHB_Map_Donation_Entity",
        EntityTypeConstants.Engagement => "DHB_Map_Engagement_Entity",
        EntityTypeConstants.Event => "DHB_Map_Event_Entity",
        EntityTypeConstants.EventRegistration => "DHB_Map_EventRegistration_Entity",
        EntityTypeConstants.EventRoleAssignment => "DHB_Map_EventRoleAssignment_Entity",
        EntityTypeConstants.Exhibitor => "DHB_Map_Exhibitor_Entity",
        EntityTypeConstants.GLAccount => "DHB_Map_GLAccount_Entity",
        EntityTypeConstants.Invoice => "DHB_Map_Invoice_Entity",
        EntityTypeConstants.Membership => "DHB_Map_Membership_Entity",
        EntityTypeConstants.Order => "DHB_Map_Order_Entity",
        EntityTypeConstants.Payment => "DHB_Map_Payment_Entity",
        EntityTypeConstants.Person => "DHB_Map_Person_Entity",
        EntityTypeConstants.Product => "DHB_Map_Product_Entity",
        EntityTypeConstants.Session => "DHB_Map_Session_Entity",
        EntityTypeConstants.SessionActivity => "DHB_Map_SessionActivity_Entity",
        _ => throw new ArgumentException($"Unknown entity type: {entityName}", nameof(entityName))
    };

    public async Task InsertOrUpdateMappingAsync(
        string entityName,
        string externalId,
        Guid? dataHubId,
        Guid mdpClientGuid,
        Guid? transactionId)
    {
        var tableName = GetMappingTableName(entityName);
        if (!IsSafeSqlIdentifier(tableName))
            throw new ArgumentException("Invalid table name derived from entity name.", nameof(entityName));

        if (mdpClientGuid == Guid.Empty)
            throw new ArgumentException("MDPClientID cannot be Guid.Empty — client GUID was not resolved before calling InsertOrUpdateMappingAsync.", nameof(mdpClientGuid));

        var includeTransactionId = transactionId.HasValue && transactionId.Value != Guid.Empty;

        // ON DUPLICATE KEY UPDATE fires on PRIMARY KEY (MDPClientID, ExternalKey, EntityName)
        var sql = includeTransactionId
            ? $@"
                INSERT INTO `{tableName}`
                    (EntityName, ExternalKey, DataHubID, MDPClientID, TransactionId, CreatedOn, ModifiedOn)
                VALUES
                    (@EntityName, @ExternalId, @DataHubID, @MDPClientID, @TransactionId,
                     UTC_TIMESTAMP(), UTC_TIMESTAMP())
                ON DUPLICATE KEY UPDATE
                    DataHubID     = IF(@DataHubID IS NOT NULL
                                       AND (DataHubID IS NULL OR @DataHubID <> DataHubID),
                                       @DataHubID, DataHubID),
                    MDPClientID   = @MDPClientID,
                    TransactionId = @TransactionId,
                    ModifiedOn    = UTC_TIMESTAMP()"
            : $@"
                INSERT INTO `{tableName}`
                    (EntityName, ExternalKey, DataHubID, MDPClientID, TransactionId, CreatedOn, ModifiedOn)
                VALUES
                    (@EntityName, @ExternalId, @DataHubID, @MDPClientID, NULL,
                     UTC_TIMESTAMP(), UTC_TIMESTAMP())
                ON DUPLICATE KEY UPDATE
                    DataHubID   = IF(@DataHubID IS NOT NULL
                                     AND (DataHubID IS NULL OR @DataHubID <> DataHubID),
                                     @DataHubID, DataHubID),
                    MDPClientID = @MDPClientID,
                    ModifiedOn  = UTC_TIMESTAMP()";

        try
        {
            await using var connection = new MySqlConnection(_migrationConnectionString);
            var parameters = new DynamicParameters();
            parameters.Add("EntityName", entityName, DbType.String, size: 200);
            parameters.Add("ExternalId", externalId, DbType.String, size: 50);
            parameters.Add("DataHubID", ToNullableGuid(dataHubId)?.ToString(), DbType.String);
            parameters.Add("MDPClientID", mdpClientGuid.ToString(), DbType.String);
            parameters.Add("TransactionId", includeTransactionId
                                                ? transactionId!.Value.ToString()
                                                : (object)DBNull.Value, DbType.String);

            var rowsAffected = await connection.ExecuteAsync(sql, parameters).ConfigureAwait(false);

            _logger.LogInformation(
                "Upserted mapping. EntityName: {EntityName}, ExternalId: {ExternalId}, DataHubID: {DataHubID}, RowsAffected: {RowsAffected}",
                entityName, externalId, dataHubId?.ToString() ?? "NULL", rowsAffected);
        }
        catch (MySqlException ex)
        {
            _logger.LogError(ex,
                "MySQL error while upserting mapping. EntityName: {EntityName}, ExternalId: {ExternalId}, DataHubID: {DataHubID}",
                entityName, externalId, dataHubId?.ToString() ?? "NULL");
            throw;
        }
    }

    /// <summary>
    /// Returns distinct TransactionIds from all DHB_Map_*_Entity tables where
    /// DataHubID IS NULL.  The query is built dynamically from
    /// information_schema to avoid hard-coding table names.
    /// </summary>
    public async Task<List<Guid>> GetDistinctTransactionIdsAsync()
    {
        // Step 1: discover qualifying mapping tables
        const string tableQuery = @"
            SELECT t.table_name
            FROM   information_schema.tables t
            WHERE  t.table_schema = DATABASE()
              AND  t.table_name   LIKE 'DHB_Map_%_Entity'
              AND  EXISTS (
                       SELECT 1 FROM information_schema.columns c
                       WHERE  c.table_schema = t.table_schema
                         AND  c.table_name   = t.table_name
                         AND  LOWER(c.column_name) = 'transactionid')
              AND  EXISTS (
                       SELECT 1 FROM information_schema.columns c
                       WHERE  c.table_schema = t.table_schema
                         AND  c.table_name   = t.table_name
                         AND  LOWER(c.column_name) = 'datahubid')";

        try
        {
            await using var connection = new MySqlConnection(_migrationConnectionString);
            var tableNames = (await connection.QueryAsync<string>(tableQuery)).ToList();

            if (tableNames.Count == 0)
                return [];

            // Step 2: build UNION ALL from discovered tables
            var unionParts = tableNames
                .Where(IsSafeSqlIdentifier)
                .Select(t =>
                    $"SELECT `TransactionId` FROM `{t}` WHERE `DataHubID` IS NULL AND `TransactionId` IS NOT NULL");

            var sql =
                $"SELECT DISTINCT `TransactionId` FROM ({string.Join(" UNION ALL ", unionParts)}) AS _all";

            var transactionIds = await _sqlRetryPolicy.ExecuteAsync(async () =>
            {
                var raw = await connection.QueryAsync<Guid>(sql).ConfigureAwait(false);
                return raw.ToList();
            });

            return transactionIds;
        }
        catch (MySqlException ex)
        {
            _logger.LogError(ex, "MySQL error while retrieving distinct transaction IDs");
            throw;
        }
    }

    public async Task<Guid?> GetDataHubIdAsync(string entityName, string externalId)
    {
        var tableName = GetMappingTableName(entityName);
        if (!IsSafeSqlIdentifier(tableName))
            throw new ArgumentException("Invalid table name derived from entity name.", nameof(entityName));

        var query =
            $"SELECT `DataHubID` FROM `{tableName}` WHERE `ExternalKey` = @ExternalId AND `EntityName` = @EntityName LIMIT 1";

        try
        {
            await using var connection = new MySqlConnection(_migrationConnectionString);
            return await connection
                .QueryFirstOrDefaultAsync<Guid?>(query, new { ExternalId = externalId, EntityName = entityName })
                .ConfigureAwait(false);
        }
        catch (MySqlException ex)
        {
            _logger.LogError(ex,
                "MySQL error checking ExternalId: {ExternalId}, EntityName: {EntityName}",
                externalId, entityName);
            throw;
        }
    }

    public async Task InsertOrUpdatePersonMappingAsync(
        string externalId,
        Guid? dataHubId,
        PersonDataHubModel data,
        Guid mdpClientGuid,
        bool isDuplicate = false)
    {
        if (mdpClientGuid == Guid.Empty)
            throw new ArgumentException("MDPClientID cannot be Guid.Empty — client GUID was not resolved before calling InsertOrUpdatePersonMappingAsync.", nameof(mdpClientGuid));

        var tableName = GetMappingTableName(EntityTypeConstants.Person);

        try
        {
            var personInfo = ExtractPersonInformation(data, dataHubId);

            if (isDuplicate)
            {
                _logger.LogWarning(
                    "Duplicate detected — FirstName: {FirstName}, LastName: {LastName}, Email: {Email}. " +
                    "ExternalID: {ExternalID} will be inserted into mapping table; DataHubID will be resolved by background service.",
                    personInfo.FirstName, personInfo.LastName, personInfo.Email, externalId);
            }

            var duplicateInfo = new DuplicateInfo(isDuplicate, externalId, dataHubId);

            await using var connection = new MySqlConnection(_migrationConnectionString);
            await connection.OpenAsync().ConfigureAwait(false);
            await UpsertPersonRecordAsync(connection, tableName, EntityTypeConstants.Person, externalId,
                dataHubId, personInfo, duplicateInfo, 0, mdpClientGuid).ConfigureAwait(false);

            LogPersonMappingResult(EntityTypeConstants.Person, externalId, dataHubId, personInfo, duplicateInfo);
        }
        catch (MySqlException ex)
        {
            _logger.LogError(ex,
                "MySQL error inserting/updating Person mapping. ExternalId: {ExternalId}, DataHubID: {DataHubID}",
                externalId, dataHubId?.ToString() ?? "NULL");
            throw;
        }
    }

    // ─── Private Helpers ─────────────────────────────────────────────────────

    private readonly record struct PersonData(string? FirstName, string? LastName, string? Email, string? DataHubId)
    {
        public static PersonData Empty => new(null, null, null, null);
    }

    private readonly record struct DuplicateInfo(bool IsDuplicate, string? ExistingProductKey, Guid? ExistingDataHubId)
    {
        public static DuplicateInfo NotDuplicate => new(false, null, null);
    }

    private static bool IsSafeSqlIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
            return false;

        foreach (var ch in identifier)
        {
            if (!(char.IsLetterOrDigit(ch) || ch == '_'))
                return false;
        }
        return true;
    }

    private static Guid? ToNullableGuid(Guid? value) =>
        value.HasValue && value.Value != Guid.Empty ? value.Value : null;

    private PersonData ExtractPersonInformation(PersonDataHubModel data, Guid? dataHubId)
    {
        try
        {
            _logger.LogDebug(
                "Extracting person data — FirstName: {FirstName}, LastName: {LastName}, Email: {Email}",
                data.FirstName, data.LastName, data.PrimaryEmail);

            return new PersonData(
                data?.FirstName,
                data?.LastName,
                data?.PrimaryEmail,
                dataHubId?.ToString());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to extract person data; proceeding without additional fields");
            return PersonData.Empty;
        }
    }

    private async Task UpsertPersonRecordAsync(
        MySqlConnection connection,
        string tableName,
        string entityName,
        string externalId,
        Guid? dataHubId,
        PersonData personInfo,
        DuplicateInfo duplicateInfo,
        int retryCount,
        Guid mdpClientGuid)
    {
        var sql = $@"
            INSERT INTO `{tableName}`
                (EntityName, ExternalKey, DataHubID, FirstName, LastName, Email,
                 IsDuplicate, MDPClientID, RetryCount, CreatedOn, ModifiedOn)
            VALUES
                (@EntityName, @ExternalId, @DataHubID, @FirstName, @LastName, @Email,
                 @IsDuplicate, @MdpClientId, @RetryCount, UTC_TIMESTAMP(), UTC_TIMESTAMP())
            ON DUPLICATE KEY UPDATE
                DataHubID   = IF(@DataHubID IS NOT NULL
                                 AND (DataHubID IS NULL OR @DataHubID <> DataHubID),
                                 @DataHubID, DataHubID),
                FirstName   = @FirstName,
                LastName    = @LastName,
                Email       = @Email,
                IsDuplicate = @IsDuplicate,
                MDPClientID = @MdpClientId,
                RetryCount  = @RetryCount,
                ModifiedOn  = UTC_TIMESTAMP()";

        await connection.ExecuteAsync(sql, new
        {
            EntityName = entityName,
            ExternalId = externalId,
            DataHubID = ToNullableGuid(dataHubId)?.ToString(),
            personInfo.FirstName,
            personInfo.LastName,
            personInfo.Email,
            duplicateInfo.IsDuplicate,
            RetryCount = retryCount,
            MdpClientId = mdpClientGuid.ToString()
        }).ConfigureAwait(false);
    }

    private void LogPersonMappingResult(
        string entityName, string externalId, Guid? dataHubId,
        PersonData personInfo, DuplicateInfo duplicateInfo)
    {
        _logger.LogInformation(
            "Upserted Person mapping. EntityName: {EntityName}, ExternalKey: {ExternalId}, DataHubID: {DataHubID}, " +
            "FirstName: {FirstName}, LastName: {LastName}, Email: {Email}, IsDuplicate: {IsDuplicate}",
            entityName, externalId, dataHubId?.ToString() ?? "NULL",
            personInfo.FirstName ?? "NULL", personInfo.LastName ?? "NULL",
            personInfo.Email ?? "NULL", duplicateInfo.IsDuplicate);

        if (duplicateInfo is { IsDuplicate: true, ExistingProductKey: not null })
        {
            _logger.LogWarning(
                "Person marked as duplicate. Original ExternalKey: {OriginalKey}, Duplicate ExternalKey: {DuplicateKey}",
                duplicateInfo.ExistingProductKey, externalId);
        }
    }
}
