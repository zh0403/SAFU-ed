using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Amazon.SimpleNotificationService;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using SafuEd.Api.Data;
using SafuEd.Api.Expiry;
using SafuEd.Api.Shell;

namespace SafuEd.Tests;

/// <summary>
/// Runs the real API against its own safued_test database, so tests never touch safued.
/// DB_HOST, DB_PORT, DB_USER and DB_PASSWORD come from your shell.
/// </summary>
public class TestApp : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string DemoPassword = "local-test-password";
    private const string JwtSecret = "test-only-secret-of-at-least-32-characters";

    /// <summary>Use a real web server on a free port, so tests send real HTTP requests.</summary>
    public TestApp() => UseKestrel(0);

    public Db Db => Services.GetRequiredService<Db>();

    public const string TopicArn = "arn:aws:sns:us-east-1:000000000000:test-topic";
    public FakeSns Sns { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureTestServices(services =>
    {
        // Stop the expiry job running by itself, so it cannot change batches during other tests.
        // ExpiryTests runs it directly. Single() also fails if the app forgets to register it.
        services.Remove(services.Single(service => service.ImplementationType == typeof(ExpiryService)));
        // Replaces the real SNS client, so no test can send an email.
        services.AddSingleton<IAmazonSimpleNotificationService>(Sns);
    });

    /// <summary>Builds a fresh database once per test run. Starting the app migrates it.</summary>
    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("DB_NAME", "safued_test");
        Environment.SetEnvironmentVariable("DEMO_PASSWORD", DemoPassword);
        Environment.SetEnvironmentVariable("JWT_SECRET", JwtSecret);
        Environment.SetEnvironmentVariable("SNS_TOPIC_ARN", TopicArn);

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
        Sns.Reset();
        await using var connection = await Db.OpenAsync();
        // Children first, because of the foreign keys.
        await connection.ExecuteAsync(
            """
            DELETE FROM alert_preferences; DELETE FROM surplus;
            DELETE FROM users; DELETE FROM organisations;
            """);
        await Services.GetRequiredService<DemoSeeder>().RunAsync();
    }

    /// <summary>Adds a user in their own new organisation.</summary>
    public async Task<TestUser> AddUserAsync(string role, bool approved = true)
    {
        var id = Guid.NewGuid().ToString();
        var user = new TestUser(id, $"{id}@example.com", "Test User", role, Guid.NewGuid().ToString(), $"Org {id}");
        await using var connection = await Db.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO organisations (org_id, org_name, approved) VALUES (@OrgId, @OrgName, @approved);
            INSERT INTO users (user_id, email, password_hash, name, role, org_id)
            VALUES (@UserId, @Email, 'unused', @Name, @Role, @OrgId);
            """, new { user.UserId, user.Email, user.Name, user.Role, user.OrgId, user.OrgName, approved });
        return user;
    }

    /// <summary>Adds a batch posted by the demo school and returns its ID.</summary>
    public async Task<string> AddSurplusAsync(
        string status = "AVAILABLE", int minutesToDeadline = 60, int portions = 10)
    {
        var id = Guid.NewGuid().ToString();
        await using var connection = await Db.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO surplus (surplus_id, school_id, created_by, title, food_type, portions,
                                 tags, ai_labels, pickup_point, status, pickup_deadline)
            SELECT @id, org_id, user_id, 'Rice', 'Cooked', @portions,
                   '["halal"]', '[]', 'Gate A', @status, NOW(6) + INTERVAL @minutesToDeadline MINUTE
            FROM users WHERE email = 'canteen@example.com'
            """, new { id, portions, status, minutesToDeadline });
        return id;
    }

    /// <summary>The demo canteen staff user, whose school posts every test batch.</summary>
    public static readonly TestUser DemoStaff = new("00000000-0000-4000-8000-000000000011",
        "canteen@example.com", "Demo Canteen", "CanteenStaff", DemoSeeder.SchoolId, "Demo School");

    /// <summary>An HTTP client signed in as this user.</summary>
    public HttpClient ClientFor(TestUser user)
    {
        var client = CreateClient();
        var token = DevToken.Create(
            JwtSecret, user.UserId, user.Email, user.Name, user.Role, user.OrgId, user.OrgName);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    async Task IAsyncLifetime.DisposeAsync() => await DisposeAsync();
}

public record TestUser(
    string UserId, string Email, string Name, string Role, string OrgId, string OrgName);

public record ApiResult(HttpStatusCode Status, JsonElement Body);

public static class Http
{
    /// <summary>Sends a request with an optional JSON body and reads the JSON reply.</summary>
    public static async Task<ApiResult> CallAsync(
        this HttpClient client, string method, string url, string? body = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null) request.Content = new StringContent(body, null, "application/json");
        var response = await client.SendAsync(request);
        return new ApiResult(response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    /// <summary>Checks that the reply is the contract's ErrorResponse.</summary>
    public static void AssertError(ApiResult result, HttpStatusCode status, string code,
        string? surplusId = null, string? currentStatus = null)
    {
        Assert.Equal(status, result.Status);
        var error = result.Body.GetProperty("error");
        Assert.Equal(code, error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(error.GetProperty("message").GetString()));
        Assert.EndsWith("Z", error.GetProperty("timestamp").GetString());
        if (surplusId is not null) Assert.Equal(surplusId, error.GetProperty("surplusId").GetString());
        if (currentStatus is not null) Assert.Equal(currentStatus, error.GetProperty("currentStatus").GetString());
    }
}

/// <summary>Test classes in this collection share one TestApp and run one at a time.</summary>
[CollectionDefinition("api")]
public class ApiCollection : ICollectionFixture<TestApp>;
