using System.Text.Json.Nodes;
using Amazon.Lambda.DynamoDBEvents;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using NSubstitute;
using static SafuEd.Lambdas.Tests.TestEvents;

namespace SafuEd.Lambdas.Tests;

public class StreamRouterTests
{
    private readonly IAmazonSimpleNotificationService sns = Substitute.For<IAmazonSimpleNotificationService>();
    private readonly List<PublishRequest> published = [];

    public StreamRouterTests()
    {
        Environment.SetEnvironmentVariable("EVENTS_TOPIC_ARN", "arn:aws:sns:us-east-1:123456789012:surplus-events");
        sns.PublishAsync(Arg.Do<PublishRequest>(published.Add), Arg.Any<CancellationToken>())
            .Returns(new PublishResponse());
    }

    private static JsonObject Image(string status = "AVAILABLE", int portions = 20, string? qrToken = null)
    {
        var image = new JsonObject
        {
            ["surplusId"] = new JsonObject { ["S"] = "s1" },
            ["title"] = new JsonObject { ["S"] = "Chicken rice" },
            ["portions"] = new JsonObject { ["N"] = portions.ToString() },
            ["tags"] = new JsonObject { ["L"] = new JsonArray(new JsonObject { ["S"] = "halal" }) },
            ["status"] = new JsonObject { ["S"] = status },
            ["updatedAt"] = new JsonObject { ["S"] = "2027-01-02T05:30:00Z" },
        };
        if (qrToken is not null) image["pickupQrToken"] = new JsonObject { ["S"] = qrToken };
        return image;
    }

    private static JsonObject Record(string name, JsonObject? newImage, JsonObject? oldImage = null, string sequence = "1")
    {
        var change = new JsonObject { ["SequenceNumber"] = sequence };
        if (newImage is not null) change["NewImage"] = newImage;
        if (oldImage is not null) change["OldImage"] = oldImage;
        return new JsonObject { ["eventID"] = "e1", ["eventName"] = name, ["dynamodb"] = change };
    }

    private async Task<string> Route(params JsonObject[] records)
    {
        var input = FromJson<DynamoDBEvent>(new JsonObject { ["Records"] = new JsonArray(records) });
        return ToJson(await new StreamRouter(sns).Handle(input, Context));
    }

    private JsonObject Message() => JsonNode.Parse(Assert.Single(published).Message)!.AsObject();

    [Fact]
    public async Task PublishesNewItems()
    {
        Assert.Equal("""{"batchItemFailures":[]}""", await Route(Record("INSERT", Image())));
        Assert.EndsWith(":surplus-events", Assert.Single(published).TopicArn);
        Assert.Equal("e1", (string)Message()["eventId"]!);
        Assert.Equal("SURPLUS_CREATED", (string)Message()["eventType"]!);
        Assert.Equal("2027-01-02T05:30:00Z", (string)Message()["occurredAt"]!);
        Assert.Equal(20, (int)Message()["surplus"]!["portions"]!);
        Assert.Equal("halal", (string)Message()["surplus"]!["tags"]![0]!);
    }

    [Fact]
    public async Task PublishesStatusChanges()
    {
        await Route(Record("MODIFY", Image("CLAIMED"), Image()));
        Assert.Equal("SURPLUS_STATUS_CHANGED", (string)Message()["eventType"]!);
        Assert.Equal("CLAIMED", (string)Message()["surplus"]!["status"]!);
    }

    [Fact]
    public async Task IgnoresOtherChanges()
    {
        await Route(Record("MODIFY", Image(portions: 5), Image()), Record("REMOVE", null, Image()));
        Assert.Empty(published);
    }

    [Fact]
    public async Task NeverPublishesTheQrToken()
    {
        await Route(Record("MODIFY", Image("CLAIMED", qrToken: "secret-token"), Image()));
        Assert.False(Message()["surplus"]!.AsObject().ContainsKey("pickupQrToken"));
        Assert.DoesNotContain("secret-token", published[0].Message);
    }

    [Fact]
    public async Task StopsAtTheFirstFailure()
    {
        var calls = 0;
        sns.PublishAsync(Arg.Any<PublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++calls == 2 ? throw new InternalErrorException("down") : new PublishResponse());
        var result = await Route(
            Record("INSERT", Image(), sequence: "1"),
            Record("INSERT", Image(), sequence: "2"),
            Record("INSERT", Image(), sequence: "3"));
        Assert.Equal("""{"batchItemFailures":[{"itemIdentifier":"2"}]}""", result);
        Assert.Equal(2, calls);
    }
}
