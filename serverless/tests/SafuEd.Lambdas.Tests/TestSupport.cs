using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Lambda.TestUtilities;

// Tests share one local database, so they run one at a time.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace SafuEd.Lambdas.Tests;

/// <summary>A clock that only moves when a test moves it.</summary>
public class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2027, 1, 2, 6, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public override long GetTimestamp() => Now.Ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
}

public static class TestEvents
{
    public static readonly TestLambdaContext Context = new();

    /// <summary>Reads an event exactly as the Lambda runtime does.</summary>
    public static T FromJson<T>(JsonNode json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.ToJsonString()));
        return new DefaultLambdaJsonSerializer().Deserialize<T>(stream);
    }

    /// <summary>Writes a response exactly as the Lambda runtime does.</summary>
    public static string ToJson<T>(T value)
    {
        using var stream = new MemoryStream();
        new DefaultLambdaJsonSerializer().Serialize(value, stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static APIGatewayProxyRequest ApiRequest(string? body, string role) =>
        FromJson<APIGatewayProxyRequest>(new JsonObject
        {
            ["body"] = body,
            ["requestContext"] = new JsonObject
            {
                ["authorizer"] = new JsonObject
                {
                    ["claims"] = new JsonObject
                    {
                        ["sub"] = "user-1",
                        ["email"] = "user@example.com",
                        ["cognito:groups"] = role,
                        ["custom:orgId"] = "school-1",
                        ["custom:orgName"] = "Test School",
                    },
                },
            },
        });

    public static JsonObject Body(APIGatewayProxyResponse response) =>
        JsonNode.Parse(response.Body)!.AsObject();

    public static string ErrorCode(APIGatewayProxyResponse response) =>
        (string)Body(response)["error"]!["code"]!;
}

/// <summary>
/// Base class for tests that use DynamoDB Local. Start it first with:
/// docker run -d --rm --name safu-dynamodb-test -p 8000:8000 amazon/dynamodb-local
/// </summary>
public abstract class DatabaseTest : IAsyncLifetime
{
    protected AmazonDynamoDBClient Database { get; } = new(
        "testing", "testing",
        new AmazonDynamoDBConfig
        {
            ServiceURL = Environment.GetEnvironmentVariable("DYNAMODB_TEST_URL") ?? "http://localhost:8000",
            AuthenticationRegion = "us-east-1",
        });

    private static readonly string[] Tables = ["safu-surplus", "safu-connections", "AlertPreferences"];

    public async ValueTask InitializeAsync()
    {
        Environment.SetEnvironmentVariable("SURPLUS_TABLE", Tables[0]);
        Environment.SetEnvironmentVariable("CONNECTIONS_TABLE", Tables[1]);
        Environment.SetEnvironmentVariable("ALERT_PREFERENCES_TABLE", Tables[2]);
        Environment.SetEnvironmentVariable("S3_PHOTO_BUCKET", "photo-bucket");
        Environment.SetEnvironmentVariable("EVENTS_TOPIC_ARN", "arn:aws:sns:us-east-1:123456789012:surplus-events");
        Environment.SetEnvironmentVariable("ALERTS_TOPIC_ARN", "arn:aws:sns:us-east-1:123456789012:surplus-alerts");

        foreach (var name in (await Database.ListTablesAsync()).TableNames ?? [])
            await Database.DeleteTableAsync(name);

        await Database.CreateTableAsync(new CreateTableRequest
        {
            TableName = Tables[0],
            BillingMode = BillingMode.PAY_PER_REQUEST,
            KeySchema = [new("surplusId", KeyType.HASH)],
            AttributeDefinitions =
            [
                new("surplusId", ScalarAttributeType.S),
                new("status", ScalarAttributeType.S),
                new("pickupDeadline", ScalarAttributeType.S),
                new("claimedByOrgId", ScalarAttributeType.S),
                new("claimedAt", ScalarAttributeType.S),
            ],
            GlobalSecondaryIndexes =
            [
                Index("StatusIndex", "status", "pickupDeadline"),
                Index("ClaimedByIndex", "claimedByOrgId", "claimedAt"),
            ],
        });
        await CreateTable(Tables[1], "connectionId");
        await CreateTable(Tables[2], "userId");
    }

    private static GlobalSecondaryIndex Index(string name, string hash, string range) => new()
    {
        IndexName = name,
        KeySchema = [new(hash, KeyType.HASH), new(range, KeyType.RANGE)],
        Projection = new Projection { ProjectionType = ProjectionType.ALL },
    };

    private Task CreateTable(string name, string key) => Database.CreateTableAsync(new CreateTableRequest
    {
        TableName = name,
        BillingMode = BillingMode.PAY_PER_REQUEST,
        KeySchema = [new(key, KeyType.HASH)],
        AttributeDefinitions = [new(key, ScalarAttributeType.S)],
    });

    protected async Task<List<Dictionary<string, AttributeValue>>> Rows(string table) =>
        (await Database.ScanAsync(new ScanRequest(table))).Items ?? [];

    public ValueTask DisposeAsync()
    {
        Database.Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}
