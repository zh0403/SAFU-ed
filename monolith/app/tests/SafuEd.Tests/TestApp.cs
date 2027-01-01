using Dapper;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using SafuEd.Api.Data;

namespace SafuEd.Tests;

/// <summary>
/// Runs the real API against its own safued_test database, so tests never touch safued.
/// DB_HOST, DB_PORT, DB_USER and DB_PASSWORD come from your shell.
/// </summary>
public class TestApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string DemoPassword = "local-test-password";

    public Db Db => Services.GetRequiredService<Db>();

    /// <summary>Builds a fresh database once per test run. Starting the app migrates it.</summary>
    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("DB_NAME", "safued_test");
        Environment.SetEnvironmentVariable("DEMO_PASSWORD", DemoPassword);

        var server = new MySqlConnectionStringBuilder
        {
            Server = Environment.GetEnvironmentVariable("DB_HOST"),
            Port = uint.Parse(Environment.GetEnvironmentVariable("DB_PORT") ?? "3306"),
            UserID = Environment.GetEnvironmentVariable("DB_USER"),
            Password = Environment.GetEnvironmentVariable("DB_PASSWORD"),
        };
        await using var connection = new MySqlConnection(server.ConnectionString);
        await connection.ExecuteAsync("DROP DATABASE IF EXISTS safued_test; CREATE DATABASE safued_test");
    }

    /// <summary>Empties the tables, then adds the demo accounts. Call at the start of each test.</summary>
    public async Task ResetAsync()
    {
        await using var connection = await Db.OpenAsync();
        // Children first, because of the foreign keys.
        await connection.ExecuteAsync(
            """
            DELETE FROM alert_preferences; DELETE FROM surplus;
            DELETE FROM users; DELETE FROM organisations;
            """);
        await Services.GetRequiredService<DemoSeeder>().RunAsync();
    }

    async Task IAsyncLifetime.DisposeAsync() => await DisposeAsync();
}

/// <summary>Test classes in this collection share one TestApp and run one at a time.</summary>
[CollectionDefinition("api")]
public class ApiCollection : ICollectionFixture<TestApp>;
