using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using SafuEd.Api.Data;

namespace SafuEd.Tests;

/// <summary>Step a: the schema, the migrator and the demo accounts.</summary>
[Collection("api")]
public class DatabaseTests(TestApp app) : IAsyncLifetime
{
    private MySqlConnection _connection = null!;

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        _connection = await app.Db.OpenAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Startup_runs_each_migration_once()
    {
        Assert.Equal(["001_initial_schema.sql"],
            await _connection.QueryAsync<string>("SELECT name FROM schema_migrations"));
        Assert.Empty(await app.Services.GetRequiredService<Migrator>().RunAsync());
    }

    [Fact]
    public async Task Expiry_index_is_on_status_then_deadline()
    {
        var columns = await _connection.QueryAsync<string>(
            """
            SELECT column_name FROM information_schema.statistics
            WHERE table_schema = DATABASE() AND index_name = 'idx_status_deadline'
            ORDER BY seq_in_index
            """);
        Assert.Equal(["status", "pickup_deadline"], columns);
    }

    [Fact]
    public async Task Every_connection_uses_utc()
    {
        // The second connection is a reused one, which must still be set to UTC.
        for (var i = 0; i < 2; i++)
        {
            await using var connection = await app.Db.OpenAsync();
            Assert.Equal("+00:00", await connection.ExecuteScalarAsync<string>("SELECT @@session.time_zone"));
            var now = await connection.ExecuteScalarAsync<DateTime>("SELECT NOW(6)");
            Assert.Equal(DateTimeKind.Utc, now.Kind);
        }
    }

    [Fact]
    public async Task Seed_makes_one_login_per_role_and_can_run_twice()
    {
        await app.Services.GetRequiredService<DemoSeeder>().RunAsync();

        var users = (await _connection.QueryAsync<(string Role, string Hash)>(
            "SELECT role, password_hash FROM users")).ToList();

        Assert.Equal(["CanteenStaff", "CharityNGO", "SchoolAdmin", "Volunteer"],
            users.Select(user => user.Role).Order());
        Assert.All(users, user => Assert.Equal(PasswordVerificationResult.Success,
            new PasswordHasher<object>().VerifyHashedPassword(new object(), user.Hash, TestApp.DemoPassword)));
    }

    [Fact]
    public async Task New_surplus_is_available_and_updated_at_changes()
    {
        await AddSurplusAsync(portions: 10);
        Assert.Equal("AVAILABLE", await _connection.ExecuteScalarAsync<string>("SELECT status FROM surplus"));
        var before = await _connection.ExecuteScalarAsync<DateTime>("SELECT updated_at FROM surplus");

        await _connection.ExecuteAsync("UPDATE surplus SET portions = 9");

        var after = await _connection.ExecuteScalarAsync<DateTime>("SELECT updated_at FROM surplus");
        Assert.True(after > before);
    }

    [Fact]
    public async Task Zero_portions_is_rejected()
    {
        var error = await Assert.ThrowsAsync<MySqlException>(() => AddSurplusAsync(portions: 0));
        Assert.Contains("chk_portions", error.Message);
    }

    private Task AddSurplusAsync(int portions) => _connection.ExecuteAsync(
        """
        INSERT INTO surplus (surplus_id, school_id, created_by, title, food_type, portions,
                             tags, ai_labels, pickup_point, pickup_deadline)
        SELECT 's1', org_id, user_id, 'Rice', 'Cooked', @portions,
               '["halal"]', '[]', 'Gate A', NOW(6) + INTERVAL 1 HOUR
        FROM users WHERE role = 'CanteenStaff'
        """, new { portions });
}
