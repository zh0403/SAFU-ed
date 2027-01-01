using System.Text;
using System.Text.Json.Nodes;
using Amazon.ApiGatewayManagementApi;
using Amazon.ApiGatewayManagementApi.Model;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Lambda.SQSEvents;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using NSubstitute;
using YamlDotNet.RepresentationModel;
using static SafuEd.Lambdas.Tests.TestEvents;

namespace SafuEd.Lambdas.Tests;

public class NotifyOrganisationsTests : DatabaseTest
{
    private readonly IAmazonApiGatewayManagementApi websocket = Substitute.For<IAmazonApiGatewayManagementApi>();
    private readonly IAmazonSimpleNotificationService sns = Substitute.For<IAmazonSimpleNotificationService>();
    private readonly TestClock clock = new();
    private readonly List<(string Id, string Data)> pushed = [];
    private readonly List<PublishRequest> emails = [];
    private readonly Dictionary<string, Exception> pushErrors = [];

    public NotifyOrganisationsTests()
    {
        websocket.PostToConnectionAsync(Arg.Any<PostToConnectionRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var request = call.Arg<PostToConnectionRequest>();
            if (pushErrors.TryGetValue(request.ConnectionId, out var error)) throw error;
            pushed.Add((request.ConnectionId, Encoding.UTF8.GetString(request.Data.ToArray())));
            return new PostToConnectionResponse();
        });
        sns.PublishAsync(Arg.Do<PublishRequest>(emails.Add), Arg.Any<CancellationToken>()).Returns(new PublishResponse());
    }

    private static string Event(string status = "AVAILABLE", string title = "Chicken rice", params string[] tags) =>
        new JsonObject
        {
            ["eventId"] = "e1",
            ["eventType"] = "SURPLUS_CREATED",
            ["occurredAt"] = "2027-01-02T05:30:00Z",
            ["surplus"] = new JsonObject
            {
                ["surplusId"] = "s1", ["status"] = status, ["title"] = title, ["portions"] = 20,
                ["schoolName"] = "Test School", ["pickupPoint"] = "Canteen A",
                ["pickupDeadline"] = "2027-01-02T07:30:00Z", ["updatedAt"] = "2027-01-02T05:30:00Z",
                ["tags"] = new JsonArray([.. tags.Select(tag => JsonValue.Create(tag))]),
            },
        }.ToJsonString();

    private async Task Connect(params string[] ids)
    {
        foreach (var id in ids)
            await Database.PutItemAsync("safu-connections", new() { ["connectionId"] = new(id) });
    }

    private async Task<string[]> Connections() =>
        [.. (await Rows("safu-connections")).Select(row => row["connectionId"].S).Order()];

    private async Task<string> Notify(params string[] bodies) => await Notify(websocket, Database, bodies);

    private async Task<string> Notify(IAmazonApiGatewayManagementApi? push, IAmazonDynamoDB database, params string[] bodies)
    {
        var records = bodies.Select((body, index) =>
            (JsonNode)new JsonObject { ["messageId"] = $"m{index + 1}", ["body"] = body });
        var input = FromJson<SQSEvent>(new JsonObject { ["Records"] = new JsonArray([.. records]) });
        return ToJson(await new NotifyOrganisations(database, sns, push, clock).Handle(input, Context));
    }

    private const string NoFailures = """{"batchItemFailures":[]}""";

    [Fact]
    public async Task PushesToEveryConnection()
    {
        await Connect("c1", "c2");
        var body = Event();
        Assert.Equal(NoFailures, await Notify(body));
        Assert.Equal([("c1", body), ("c2", body)], pushed.OrderBy(push => push.Id));
    }

    [Fact]
    public async Task ReadsEveryPageOfConnections()
    {
        var paged = Substitute.For<IAmazonDynamoDB>();
        paged.ScanAsync(Arg.Any<ScanRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<ScanRequest>().ExclusiveStartKey is null
                ? new ScanResponse
                {
                    Items = [new() { ["connectionId"] = new("c1") }],
                    LastEvaluatedKey = new() { ["connectionId"] = new("c1") },
                }
                : new ScanResponse { Items = [new() { ["connectionId"] = new("c2") }] });
        await Notify(websocket, paged, Event());
        Assert.Equal(["c1", "c2"], pushed.Select(push => push.Id));
    }

    [Fact]
    public async Task ForgetsClosedConnections()
    {
        await Connect("c1", "c2");
        pushErrors["c1"] = new GoneException("closed");
        Assert.Equal(NoFailures, await Notify(Event()));
        Assert.Equal(["c2"], await Connections());
        Assert.Equal(["c2"], pushed.Select(push => push.Id));
    }

    [Fact]
    public async Task OtherPushErrorsAreNotRetried()
    {
        await Connect("c1", "c2");
        pushErrors["c1"] = new TaskCanceledException("timed out");
        Assert.Equal(NoFailures, await Notify(Event()));
        Assert.Equal(["c1", "c2"], await Connections());
        Assert.Equal(["c2"], pushed.Select(push => push.Id));
    }

    [Fact]
    public async Task SlowConnectionsDoNotBlockTheEmail()
    {
        await Connect("c1", "c2");
        websocket.PostToConnectionAsync(Arg.Any<PostToConnectionRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            pushed.Add((call.Arg<PostToConnectionRequest>().ConnectionId, ""));
            clock.Now += TimeSpan.FromSeconds(100);
            return new PostToConnectionResponse();
        });
        Assert.Equal(NoFailures, await Notify(Event()));
        Assert.Single(pushed);
        Assert.Single(emails);
    }

    [Fact]
    public async Task WorksWithoutAWebSocketApi()
    {
        await Connect("c1");
        Assert.Equal(NoFailures, await Notify(null, Database, Event()));
        Assert.Empty(pushed);
        Assert.Single(emails);
    }

    [Fact]
    public void WebSocketClientHasShortLimits()
    {
        Assert.Null(NotifyOrganisations.CreateWebSocketClient(""));
        Assert.Null(NotifyOrganisations.CreateWebSocketClient(null));
        var limits = NotifyOrganisations.PushLimits("https://ws.example.com/prod");
        Assert.StartsWith("https://ws.example.com/prod", limits.ServiceURL);
        Assert.Equal(TimeSpan.FromSeconds(4), limits.Timeout);
        Assert.Equal(0, limits.MaxErrorRetry);
    }

    [Fact]
    public async Task EmailsOnlyWhenFoodIsAvailable()
    {
        await Notify(Event(), Event("CLAIMED"));
        Assert.EndsWith(":surplus-alerts", Assert.Single(emails).TopicArn);
    }

    [Fact]
    public async Task EmailCarriesTagsForFiltering()
    {
        await Notify(Event(tags: ["halal", "rice"]), Event());
        Assert.Equal("String.Array", emails[0].MessageAttributes["tags"].DataType);
        Assert.Equal("""["halal","rice"]""", emails[0].MessageAttributes["tags"].StringValue);
        Assert.DoesNotContain("tags", emails[1].MessageAttributes?.Keys.ToArray() ?? []);
    }

    [Fact]
    public async Task UnusualTitlesDoNotBreakTheEmail()
    {
        var title = "🍛\n" + new string('x', 148);
        await Notify(Event(title: title));
        Assert.Equal("New surplus food available", emails[0].Subject);
        Assert.Contains(title, emails[0].Message);
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task ABadMessageFailsAlone(string bad)
    {
        Assert.Equal("""{"batchItemFailures":[{"itemIdentifier":"m2"}]}""", await Notify(Event(), bad));
        Assert.Single(emails);
    }

    [Fact]
    public async Task FailedEmailIsRetried()
    {
        sns.PublishAsync(Arg.Any<PublishRequest>(), Arg.Any<CancellationToken>())
            .Returns<PublishResponse>(_ => throw new InternalErrorException("down"));
        Assert.Equal("""{"batchItemFailures":[{"itemIdentifier":"m1"}]}""", await Notify(Event()));
    }

    [Fact]
    public void TemplateGivesTheNotifierTimeToFinish()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "infra", "template.yaml"))) folder = folder.Parent!;
        var yaml = new YamlStream();
        yaml.Load(File.OpenText(Path.Combine(folder.FullName, "infra", "template.yaml")));
        string Read(params string[] path) => ((YamlScalarNode)path.Aggregate(
            yaml.Documents[0].RootNode["Resources"], (node, key) => node[key])).Value!;

        // One message per run, so a timeout can never resend another message's email.
        Assert.Equal("1", Read("NotifyOrganisationsFunction", "Properties", "Events", "Queue", "Properties", "BatchSize"));
        var timeout = int.Parse(Read("NotifyOrganisationsFunction", "Properties", "Timeout"));
        Assert.True(timeout >= NotifyOrganisations.PushTimeLimit.TotalSeconds + 10);
        Assert.True(int.Parse(Read("NotifyQueue", "Properties", "VisibilityTimeout")) >= 6 * timeout);
    }
}
