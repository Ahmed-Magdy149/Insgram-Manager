using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Data.Common;

namespace Insgram_Manager.Data;

/// <summary>
/// Handles database initialization on application startup.
/// Applies EF Core migrations on startup so schema changes are managed safely.
/// In development and production this avoids deleting the database file.
/// </summary>
public static class DbInitializer
{
    private const string InitialMigrationId = "20260803000000_InitialCreate";

    public static async Task InitializeAsync(IServiceProvider serviceProvider)
    {
        var logger = serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DbInitializer");
        var factory = serviceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var context = await factory.CreateDbContextAsync();

        try
        {
            await EnableReadingWhileWritingAsync(context, logger);
            await EnsureCoreSchemaAsync(context, logger);
            await EnsureMigrationHistoryAsync(context, logger);

            // MigrateAsync leaves a lock in the database when the app is closed halfway, and every later start then waits forever.
            // The steps above already keep the schema right, so it only runs when there is a real migration.
            if (context.Database.GetMigrations().Any())
                await context.Database.MigrateAsync();

            logger.LogInformation("Database schema verified and migrations applied successfully.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to apply database migrations.");
            throw;
        }
    }

    /// <summary>
    /// In WAL mode pages can read while a job saves. Without it the save fails with "database is locked".
    /// The database file keeps this mode.
    /// </summary>
    private static async Task EnableReadingWhileWritingAsync(ApplicationDbContext context, ILogger logger)
    {
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();

        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode = WAL;";
            var mode = await command.ExecuteScalarAsync() as string;

            if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
                logger.LogWarning("The database stayed in {Mode} mode, so reading and writing can block each other.", mode);
        }
        finally
        {
            await connection.CloseAsync();
        }
    }

    private static async Task EnsureCoreSchemaAsync(ApplicationDbContext context, ILogger logger)
    {
        var connection = context.Database.GetDbConnection();
        var shouldCloseConnection = connection.State != System.Data.ConnectionState.Open;

        if (shouldCloseConnection)
            await connection.OpenAsync();

        try
        {
            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"Settings\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_Settings\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"Key\" TEXT NOT NULL, \"Value\" TEXT NULL);");
            await ExecuteNonQueryAsync(connection, "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Settings_Key\" ON \"Settings\" (\"Key\");");

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"InstagramAccounts\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_InstagramAccounts\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"Username\" TEXT NOT NULL, \"FullName\" TEXT NULL, \"Biography\" TEXT NULL, \"ProfilePictureUrl\" TEXT NULL, \"FollowerCount\" INTEGER NOT NULL, \"FollowingCount\" INTEGER NOT NULL, \"PostCount\" INTEGER NOT NULL, \"IsVerified\" INTEGER NOT NULL, \"IsPrivate\" INTEGER NOT NULL, \"SourceFileName\" TEXT NULL, \"ImportSessionId\" TEXT NULL);");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_InstagramAccounts_Username\" ON \"InstagramAccounts\" (\"Username\");");

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"InstagramRelationships\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_InstagramRelationships\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"Username\" TEXT NOT NULL, \"FullName\" TEXT NULL, \"ProfileUrl\" TEXT NULL, \"RelationshipType\" INTEGER NOT NULL, \"SourceFileName\" TEXT NULL, \"ImportSessionId\" TEXT NULL, \"FollowDate\" TEXT NULL, \"IsCancelled\" INTEGER NOT NULL DEFAULT 0, \"CancelledAt\" TEXT NULL);");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_InstagramRelationships_Username\" ON \"InstagramRelationships\" (\"Username\");");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_InstagramRelationships_RelationshipType\" ON \"InstagramRelationships\" (\"RelationshipType\");");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_InstagramRelationships_Username_RelationshipType\" ON \"InstagramRelationships\" (\"Username\", \"RelationshipType\");");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_InstagramRelationships_IsCancelled\" ON \"InstagramRelationships\" (\"IsCancelled\");");

            // Add columns to existing tables if they don't exist (idempotent migration for existing DBs)
            await TryAddColumnAsync(connection, "InstagramRelationships", "FollowDate", "TEXT NULL");
            await TryAddColumnAsync(connection, "InstagramRelationships", "IsCancelled", "INTEGER NOT NULL DEFAULT 0");
            await TryAddColumnAsync(connection, "InstagramRelationships", "CancelledAt", "TEXT NULL");
            await TryAddColumnAsync(connection, "InstagramRelationships", "RemovedAt", "TEXT NULL");

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"ImportRecords\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_ImportRecords\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"SessionId\" TEXT NOT NULL, \"FileName\" TEXT NOT NULL, \"StartedAt\" TEXT NOT NULL, \"CompletedAt\" TEXT NULL, \"Status\" TEXT NOT NULL, \"TotalRecords\" INTEGER NOT NULL, \"ImportedRecords\" INTEGER NOT NULL, \"SkippedRecords\" INTEGER NOT NULL, \"FailedRecords\" INTEGER NOT NULL, \"AccountCount\" INTEGER NOT NULL, \"RelationshipCount\" INTEGER NOT NULL, \"ErrorMessage\" TEXT NULL);");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_ImportRecords_SessionId\" ON \"ImportRecords\" (\"SessionId\");");

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"AutomationJobs\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_AutomationJobs\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"JobId\" TEXT NOT NULL, \"Type\" INTEGER NOT NULL, \"Status\" INTEGER NOT NULL, \"ParametersJson\" TEXT NOT NULL, \"QueuedAt\" TEXT NOT NULL, \"StartedAt\" TEXT NULL, \"CompletedAt\" TEXT NULL, \"RetryCount\" INTEGER NOT NULL, \"MaxRetries\" INTEGER NOT NULL, \"ErrorMessage\" TEXT NULL, \"ResultMessage\" TEXT NULL);");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_AutomationJobs_JobId\" ON \"AutomationJobs\" (\"JobId\");");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_AutomationJobs_Status\" ON \"AutomationJobs\" (\"Status\");");

            await TryAddColumnAsync(connection, "AutomationJobs", "AccountKey", "TEXT NULL");
            if (await TryAddColumnAsync(connection, "AutomationJobs", "ResumeAt", "TEXT NULL"))
                await AdoptJobsFromOlderVersionsAsync(connection);

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"AutomationJobItems\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_AutomationJobItems\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"JobId\" TEXT NOT NULL, \"Username\" TEXT NOT NULL, \"Status\" INTEGER NOT NULL, \"Note\" TEXT NULL, \"CompletedAt\" TEXT NULL);");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_AutomationJobItems_JobId_Status\" ON \"AutomationJobItems\" (\"JobId\", \"Status\");");

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"PeopleCategories\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_PeopleCategories\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"Name\" TEXT NOT NULL, \"Keywords\" TEXT NULL, \"MinAge\" INTEGER NULL, \"MaxAge\" INTEGER NULL);");

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"BackupRequests\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_BackupRequests\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"AccountKey\" TEXT NOT NULL, \"Destination\" INTEGER NOT NULL, \"DateRange\" INTEGER NOT NULL, \"FollowersOnly\" INTEGER NOT NULL, \"Status\" INTEGER NOT NULL, \"RequestedAt\" TEXT NULL, \"NextCheckAt\" TEXT NULL, \"CompletedAt\" TEXT NULL, \"ShowBrowser\" INTEGER NOT NULL, \"KnownDownloads\" TEXT NULL, \"MayBeIncomplete\" INTEGER NOT NULL, \"Message\" TEXT NULL, \"FileName\" TEXT NULL);");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_BackupRequests_Status\" ON \"BackupRequests\" (\"Status\");");

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"InstagramSessions\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_InstagramSessions\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"AccountKey\" TEXT NOT NULL, \"Username\" TEXT NOT NULL, \"ProtectedAccessToken\" TEXT NULL, \"ProtectedCookieHeader\" TEXT NULL, \"ProtectedCsrfToken\" TEXT NULL, \"Notes\" TEXT NULL);");
            await ExecuteNonQueryAsync(connection, "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_InstagramSessions_AccountKey\" ON \"InstagramSessions\" (\"AccountKey\");");

            // Add commonly added columns to InstagramSessions for backwards compatibility
            await TryAddColumnAsync(connection, "InstagramSessions", "IsAuthenticated", "INTEGER NOT NULL DEFAULT 0");
            await TryAddColumnAsync(connection, "InstagramSessions", "LastAuthenticatedAt", "TEXT NULL");
            await TryAddColumnAsync(connection, "InstagramSessions", "LastRefreshedAt", "TEXT NULL");
            await TryAddColumnAsync(connection, "InstagramSessions", "ExpiresAt", "TEXT NULL");

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"InstagramInteractions\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_InstagramInteractions\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"AccountKey\" TEXT NOT NULL, \"Action\" TEXT NOT NULL, \"Method\" TEXT NOT NULL, \"Endpoint\" TEXT NOT NULL, \"Summary\" TEXT NULL, \"Error\" TEXT NULL, \"RequestBody\" TEXT NULL, \"ResponseBody\" TEXT NULL);");
            await TryAddColumnAsync(connection, "InstagramInteractions", "StatusCode", "INTEGER NULL");
            await TryAddColumnAsync(connection, "InstagramInteractions", "Success", "INTEGER NOT NULL DEFAULT 0");
            await TryAddColumnAsync(connection, "InstagramInteractions", "Duration", "TEXT NULL");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_InstagramInteractions_AccountKey\" ON \"InstagramInteractions\" (\"AccountKey\");");
            await ExecuteNonQueryAsync(connection, "CREATE INDEX IF NOT EXISTS \"IX_InstagramInteractions_CreatedAt\" ON \"InstagramInteractions\" (\"CreatedAt\");");

            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"InstagramAuthSessions\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK_InstagramAuthSessions\" PRIMARY KEY AUTOINCREMENT, \"CreatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"UpdatedAt\" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP, \"AccountKey\" TEXT NOT NULL, \"Username\" TEXT NOT NULL, \"DisplayName\" TEXT NULL, \"ProfilePictureUrl\" TEXT NULL, \"ProfileDirectory\" TEXT NOT NULL, \"IsLoggedIn\" INTEGER NOT NULL, \"LastLoginAt\" TEXT NULL, \"LastValidatedAt\" TEXT NULL, \"RememberSession\" INTEGER NOT NULL);");
            await ExecuteNonQueryAsync(connection, "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_InstagramAuthSessions_AccountKey\" ON \"InstagramAuthSessions\" (\"AccountKey\");");

            logger.LogInformation("Core database schema verified or repaired successfully.");
        }
        finally
        {
            if (shouldCloseConnection)
                await connection.CloseAsync();
        }
    }

    private static async Task EnsureMigrationHistoryAsync(ApplicationDbContext context, ILogger logger)
    {
        var connection = context.Database.GetDbConnection();
        var shouldCloseConnection = connection.State != System.Data.ConnectionState.Open;

        if (shouldCloseConnection)
            await connection.OpenAsync();

        try
        {
            await ExecuteNonQueryAsync(connection, "CREATE TABLE IF NOT EXISTS \"__EFMigrationsHistory\" (\"MigrationId\" TEXT NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, \"ProductVersion\" TEXT NOT NULL);");

            using var countCommand = connection.CreateCommand();
            countCommand.CommandText = "SELECT COUNT(*) FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = $migrationId;";
            AddParameter(countCommand, "$migrationId", InitialMigrationId);
            var historyCount = Convert.ToInt32(await countCommand.ExecuteScalarAsync());
            if (historyCount > 0)
                return;

            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ($migrationId, $productVersion);";
            AddParameter(command, "$migrationId", InitialMigrationId);
            AddParameter(command, "$productVersion", typeof(DbContext).Assembly.GetName().Version?.ToString() ?? "10.0.0");
            await command.ExecuteNonQueryAsync();

            logger.LogInformation("Seeded EF migrations history with the initial migration.");
        }
        finally
        {
            if (shouldCloseConnection)
                await connection.CloseAsync();
        }
    }

    private static async Task<bool> TableExistsAsync(DbConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $tableName;";
        AddParameter(command, "$tableName", tableName);

        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result) > 0;
    }

    private static async Task<int> ScalarIntAsync(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result);
    }

    private static async Task ExecuteNonQueryAsync(DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Jobs used to have no account and no time to continue. A job that already ran belongs to the only account
    /// there is, and a job that stopped at the daily limit continues 24 hours after its last removal.
    /// </summary>
    private static async Task AdoptJobsFromOlderVersionsAsync(DbConnection connection)
    {
        // The tables may not exist yet in a new database.
        if (!await TableExistsAsync(connection, "InstagramAuthSessions") || !await TableExistsAsync(connection, "AutomationJobItems"))
            return;

        await ExecuteNonQueryAsync(connection,
            "UPDATE \"AutomationJobs\" SET \"AccountKey\" = (SELECT \"AccountKey\" FROM \"InstagramAuthSessions\") " +
            "WHERE \"StartedAt\" IS NOT NULL AND (SELECT COUNT(*) FROM \"InstagramAuthSessions\") = 1;");

        await ExecuteNonQueryAsync(connection,
            "UPDATE \"AutomationJobs\" SET \"ErrorMessage\" = 'The daily limit was reached.', " +
            "\"ResumeAt\" = (SELECT datetime(MAX(\"CompletedAt\"), '+1 day', '+1 minute') FROM \"AutomationJobItems\" i WHERE i.\"JobId\" = \"AutomationJobs\".\"JobId\" AND i.\"Status\" = 1) " +
            "WHERE \"Status\" = 5 AND \"AccountKey\" IS NOT NULL AND \"ErrorMessage\" LIKE 'The daily limit was reached.%';");
    }

    /// <summary>Returns true when the column was added now.</summary>
    private static async Task<bool> TryAddColumnAsync(DbConnection connection, string tableName, string columnName, string columnDefinition)
    {
        using var checkCommand = connection.CreateCommand();
        checkCommand.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        using var reader = await checkCommand.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var existingName = reader.GetString(1);
            if (string.Equals(existingName, columnName, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        await ExecuteNonQueryAsync(connection, $"ALTER TABLE \"{tableName}\" ADD COLUMN \"{columnName}\" {columnDefinition};");
        return true;
    }

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
