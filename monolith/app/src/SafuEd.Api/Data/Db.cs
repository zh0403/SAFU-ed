using MySqlConnector;

namespace SafuEd.Api.Data;

/// <summary>Opens MySQL connections. All settings come from environment variables.</summary>
public class Db(IConfiguration config)
{
    private readonly string _connectionString = new MySqlConnectionStringBuilder
    {
        Server = Require(config, "DB_HOST"),
        Port = config.GetValue("DB_PORT", 3306u),
        Database = Require(config, "DB_NAME"),
        UserID = Require(config, "DB_USER"),
        Password = Require(config, "DB_PASSWORD"),
        // Marks every time we read as UTC, so the JSON ends in "Z".
        DateTimeKind = MySqlDateTimeKind.Utc,
        ConnectionTimeout = 5,
        // A db.t3.micro allows only about 60 connections, shared by up to 2 EC2 instances.
        // When all 25 are busy, a request waits for one instead of failing.
        MaximumPoolSize = 25,
    }.ConnectionString;

    /// <summary>Use with "await using", so the connection always goes back to the pool.</summary>
    public async Task<MySqlConnection> OpenAsync(CancellationToken cancel = default)
    {
        var connection = new MySqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancel);
            // Makes NOW() return UTC, whatever timezone the server uses.
            await using var command = new MySqlCommand("SET time_zone = '+00:00'", connection);
            await command.ExecuteNonQueryAsync(cancel);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static string Require(IConfiguration config, string name) =>
        config[name] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"Set the {name} environment variable");
}
