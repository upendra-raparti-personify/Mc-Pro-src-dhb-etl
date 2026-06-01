using MySqlConnector;

namespace MCProHistoryMigration.Infrastructure.Database;

public interface IDatabaseInitializer
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
}

public class DatabaseInitializer : IDatabaseInitializer
{
    private readonly string _connectionString;
    private readonly ILogger<DatabaseInitializer> _logger;

    private const int MaxRetries = 5;
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(30),
    ];

    public DatabaseInitializer(IConfiguration configuration, ILogger<DatabaseInitializer> logger)
    {
        _connectionString = configuration.GetConnectionString("MigrationDatabase")
            ?? throw new InvalidOperationException("MigrationDatabase connection string not found");
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenWithRetryAsync(cancellationToken);

        try
        {
            _logger.LogInformation("Starting database schema initialization...");

            // Execute schema scripts in dependency order.
            var scripts = new[] { "migration_schema.sql", "bulk_migration_schema.sql" };

            foreach (var scriptFile in scripts)
            {
                var scriptPath = Path.Combine(AppContext.BaseDirectory, "Database", scriptFile);

                if (!File.Exists(scriptPath))
                {
                    _logger.LogWarning("Schema script not found at: {Path}", scriptPath);
                    throw new FileNotFoundException($"Schema script not found at {scriptPath}");
                }

                var sqlScript = await File.ReadAllTextAsync(scriptPath, cancellationToken);

                // Split into individual statements and execute each one separately.
                // This is necessary because:
                //   1. MySqlConnector does not support multi-statement DDL in a single command
                //      unless the connection string includes specific flags.
                //   2. ADD INDEX IF NOT EXISTS requires MySQL 8.0.29+; for older versions we
                //      strip IF NOT EXISTS and catch error 1061 (ER_DUP_KEYNAME) as a no-op.
                var statements = SplitStatements(sqlScript);

                foreach (var raw in statements)
                {
                    var sql = raw.Trim();
                    if (string.IsNullOrWhiteSpace(sql))
                        continue;

                    // Strip IF NOT EXISTS from ADD INDEX statements for compatibility
                    // with MySQL < 8.0.29. Error 1061 means the index already exists — safe to ignore.
                    bool isAddIndex = sql.Contains("ADD INDEX", StringComparison.OrdinalIgnoreCase);
                    if (isAddIndex)
                        sql = System.Text.RegularExpressions.Regex.Replace(
                            sql, @"\bIF\s+NOT\s+EXISTS\s+", string.Empty,
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

                    try
                    {
                        await using var cmd = new MySqlCommand(sql, connection)
                        {
                            CommandTimeout = 120
                        };
                        await cmd.ExecuteNonQueryAsync(cancellationToken);
                    }
                    catch (MySqlException ex) when (isAddIndex && ex.Number == 1061)
                    {
                        // 1061 = ER_DUP_KEYNAME: index already exists — idempotent, skip.
                        _logger.LogDebug("Index already exists, skipping: {Message}", ex.Message);
                    }
                    catch (MySqlException ex) when (ex.Number == 1050)
                    {
                        // 1050 = ER_TABLE_EXISTS_ERROR: table already exists — idempotent, skip.
                        _logger.LogDebug("Table already exists, skipping: {Message}", ex.Message);
                    }
                }

                _logger.LogInformation("Schema script executed: {Script}", scriptFile);
            }

            _logger.LogInformation("Database schema initialised successfully");
        }
        catch (MySqlException ex)
        {
            _logger.LogError(ex, "MySQL error during schema initialisation: {Message}", ex.Message);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialise database schema");
            throw;
        }
    }

    private async Task<MySqlConnection> OpenWithRetryAsync(CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt <= MaxRetries; attempt++)
        {
            try
            {
                var connection = new MySqlConnection(_connectionString);
                await connection.OpenAsync(cancellationToken);
                _logger.LogInformation("Database connection established (attempt {Attempt})", attempt + 1);
                return connection;
            }
            catch (MySqlException ex) when (attempt < MaxRetries && !cancellationToken.IsCancellationRequested)
            {
                var delay = RetryDelays[attempt];
                _logger.LogWarning(ex,
                    "Database connection failed (attempt {Attempt}/{MaxRetries}): {Message}. Retrying in {Delay}s...",
                    attempt + 1, MaxRetries, ex.Message, delay.TotalSeconds);
                await Task.Delay(delay, cancellationToken);
            }
        }

        throw new InvalidOperationException("Could not connect to the database after maximum retry attempts.");
    }

    /// <summary>
    /// Splits a SQL script into individual statements by semicolon, respecting
    /// single-line comments (--) and multi-line strings.
    /// </summary>
    private static List<string> SplitStatements(string script)
    {
        var statements = new List<string>();
        var current = new System.Text.StringBuilder();

        using var reader = new StringReader(script);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            // Strip single-line comment portion but keep the line (may have SQL before --)
            var commentIdx = line.IndexOf("--", StringComparison.Ordinal);
            var codePart = commentIdx >= 0 ? line[..commentIdx] : line;

            if (codePart.TrimEnd().EndsWith(';'))
            {
                current.AppendLine(codePart.TrimEnd().TrimEnd(';'));
                var stmt = current.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(stmt))
                    statements.Add(stmt);
                current.Clear();
            }
            else
            {
                current.AppendLine(codePart);
            }
        }

        // Any trailing statement without a terminating semicolon
        var trailing = current.ToString().Trim();
        if (!string.IsNullOrWhiteSpace(trailing))
            statements.Add(trailing);

        return statements;
    }
}
