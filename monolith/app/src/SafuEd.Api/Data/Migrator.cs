using Dapper;

namespace SafuEd.Api.Data;

/// <summary>Creates and updates the database tables when the app starts.</summary>
public class Migrator(Db db, ILogger<Migrator> logger)
{
    private const int LockWaitSeconds = 60;
    private const int CommandTimeoutSeconds = 120; // Must be longer than the lock wait.

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "migrations");

    /// <summary>Runs each .sql file that has not run before, in name order.</summary>
    public async Task<List<string>> RunAsync()
    {
        await using var connection = await db.OpenAsync();

        // If two EC2 instances start together, the second waits here for the first.
        var locked = await connection.ExecuteScalarAsync<int?>(
            "SELECT GET_LOCK(CONCAT(DATABASE(), '.migrate'), @LockWaitSeconds)",
            new { LockWaitSeconds }, commandTimeout: CommandTimeoutSeconds);
        if (locked != 1)
            throw new InvalidOperationException("Another migration is still running");

        try
        {
            await connection.ExecuteAsync(
                """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    name       VARCHAR(255) NOT NULL PRIMARY KEY,
                    applied_at DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6))
                """);
            var done = await connection.QueryAsync<string>("SELECT name FROM schema_migrations");
            var newFiles = Directory.GetFiles(Folder, "*.sql")
                .Select(path => Path.GetFileName(path))
                .Except(done)
                .Order(StringComparer.Ordinal)
                .ToList();

            foreach (var name in newFiles)
            {
                // shortcut: MySQL cannot undo CREATE/ALTER, so a file that fails halfway
                // needs fixing by hand. Keep each migration small.
                var sql = await File.ReadAllTextAsync(Path.Combine(Folder, name));
                await connection.ExecuteAsync(sql, commandTimeout: CommandTimeoutSeconds);
                await connection.ExecuteAsync(
                    "INSERT INTO schema_migrations (name) VALUES (@name)", new { name });
                logger.LogInformation("Applied migration {Name}", name);
            }
            return newFiles;
        }
        finally
        {
            await connection.ExecuteAsync("SELECT RELEASE_LOCK(CONCAT(DATABASE(), '.migrate'))");
        }
    }
}
