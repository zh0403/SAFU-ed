using System.Text.Json.Nodes;
using Amazon.DynamoDBv2.Model;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using NSubstitute;
using static SafuEd.Lambdas.Tests.TestEvents;
using SnsNotFound = Amazon.SimpleNotificationService.Model.NotFoundException;

namespace SafuEd.Lambdas.Tests;

public class AlertPreferencesTests : DatabaseTest
{
    private const string OldArn = "arn:aws:sns:us-east-1:123456789012:surplus-alerts:old";
    private const string NewArn = "arn:aws:sns:us-east-1:123456789012:surplus-alerts:new";

    private readonly IAmazonSimpleNotificationService sns = Substitute.For<IAmazonSimpleNotificationService>();
    private readonly List<SubscribeRequest> subscribed = [];
    private readonly List<SetSubscriptionAttributesRequest> filters = [];
    private readonly List<string> unsubscribed = [];
    private string subscribeArn = NewArn;
    private Exception? subscribeError, filterError, unsubscribeError;

    public AlertPreferencesTests()
    {
        sns.SubscribeAsync(Arg.Any<SubscribeRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            subscribed.Add(call.Arg<SubscribeRequest>());
            return subscribeError is null ? new SubscribeResponse { SubscriptionArn = subscribeArn } : throw subscribeError;
        });
        sns.SetSubscriptionAttributesAsync(Arg.Any<SetSubscriptionAttributesRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            filters.Add(call.Arg<SetSubscriptionAttributesRequest>());
            return filterError is null ? new SetSubscriptionAttributesResponse() : throw filterError;
        });
        sns.UnsubscribeAsync(Arg.Any<UnsubscribeRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            unsubscribed.Add(call.Arg<UnsubscribeRequest>().SubscriptionArn);
            return unsubscribeError is null ? new UnsubscribeResponse() : throw unsubscribeError;
        });
    }

    private Task AddExisting() => Database.PutItemAsync("AlertPreferences", new()
    {
        ["userId"] = new("user-1"),
        ["email"] = new("ngo@example.com"),
        ["tags"] = new() { L = [new("halal")] },
        ["subscriptionArn"] = new(OldArn),
    });

    private Task<APIGatewayProxyResponse> Put(
        string email = "ngo@example.com", string tags = """["Halal"]""", string enabled = "true", string role = "CharityNGO") =>
        new AlertPreferences(Database, sns).Handle(
            ApiRequest($$"""{"email":"{{email}}","tags":{{tags}},"enabled":{{enabled}}}""", role), Context);

    private async Task<(string Email, string Tags, string Arn)?> Saved()
    {
        var row = (await Rows("AlertPreferences")).SingleOrDefault();
        return row is null ? null : (row["email"].S, string.Join(",", (row["tags"].L ?? []).Select(tag => tag.S)), row["subscriptionArn"].S);
    }

    [Fact]
    public async Task FirstSubscription()
    {
        var response = await Put();
        Assert.Equal(200, response.StatusCode);
        Assert.Equal("""{"subscribed":true,"email":"ngo@example.com","tags":["halal"]}""", response.Body);
        var request = Assert.Single(subscribed);
        Assert.EndsWith(":surplus-alerts", request.TopicArn);
        Assert.Equal(("email", "ngo@example.com", true), (request.Protocol, request.Endpoint, request.ReturnSubscriptionArn));
        Assert.Equal("""{"tags":["halal"]}""", request.Attributes["FilterPolicy"]);
        Assert.Equal(("ngo@example.com", "halal", NewArn), await Saved());
    }

    [Fact]
    public async Task NoTagsMeansAllAlerts()
    {
        await Put(tags: "[]");
        Assert.DoesNotContain("FilterPolicy", Assert.Single(subscribed).Attributes?.Keys.ToArray() ?? []);
        Assert.Equal(("ngo@example.com", "", NewArn), await Saved());
    }

    [Theory]
    [InlineData("""["vegan"]""", """{"tags":["vegan"]}""")]
    [InlineData("[]", "{}")]
    public async Task ChangingTagsUpdatesTheFilter(string tags, string filter)
    {
        await AddExisting();
        subscribeArn = OldArn;
        Assert.Equal(200, (await Put(tags: tags)).StatusCode);
        var request = Assert.Single(filters);
        Assert.Equal((OldArn, "FilterPolicy", filter), (request.SubscriptionArn, request.AttributeName, request.AttributeValue));
        Assert.Equal(OldArn, (await Saved())!.Value.Arn);
    }

    /// <summary>
    /// After someone uses the unsubscribe link, SNS still accepts filter changes for
    /// up to 48 hours but sends nothing. Only subscribing again brings the emails back.
    /// SNS rejects that call unless the filter matches the one just set, and for
    /// "all alerts" the filter must be left out.
    /// </summary>
    [Theory]
    [InlineData("""["vegan"]""", """{"tags":["vegan"]}""")]
    [InlineData("[]", null)]
    public async Task ChangingSettingsAlwaysSubscribesAgain(string tags, string? filter)
    {
        await AddExisting();
        await Put(tags: tags);
        var attributes = Assert.Single(subscribed).Attributes ?? [];
        Assert.Equal(filter, attributes.GetValueOrDefault("FilterPolicy"));
    }

    [Fact]
    public async Task ChangingEmailMovesTheSubscription()
    {
        await AddExisting();
        await Put(email: "new@example.com");
        Assert.Equal("new@example.com", Assert.Single(subscribed).Endpoint);
        Assert.Equal([OldArn], unsubscribed);
        Assert.Equal(("new@example.com", "halal", NewArn), await Saved());
    }

    [Fact]
    public async Task SubscribesAgainWhenSnsHasForgottenTheSubscription()
    {
        await AddExisting();
        filterError = new SnsNotFound("gone");
        Assert.Equal(200, (await Put()).StatusCode);
        Assert.Single(subscribed);
        Assert.Equal(NewArn, (await Saved())!.Value.Arn);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TurningOffRemovesTheSubscription(bool alreadyGone)
    {
        await AddExisting();
        if (alreadyGone) unsubscribeError = new SnsNotFound("gone");
        var response = await Put(enabled: "false");
        Assert.Equal(200, response.StatusCode);
        Assert.False((bool)Body(response)["subscribed"]!);
        Assert.Equal([OldArn], unsubscribed);
        Assert.Null(await Saved());
    }

    [Fact]
    public async Task UnconfirmedSubscriptionIsRememberedAndReused()
    {
        await AddExisting();
        unsubscribeError = new InvalidParameterException("pending confirmation");
        Assert.Equal(200, (await Put(enabled: "false")).StatusCode);
        Assert.Equal(OldArn, (await Saved())!.Value.Arn);

        subscribeArn = OldArn;
        await Put(tags: """["vegan"]""");
        Assert.Equal(("ngo@example.com", "vegan", OldArn), await Saved());
    }

    [Fact]
    public async Task TurningOffWithoutASubscriptionIsFine()
    {
        Assert.Equal(200, (await Put(enabled: "false")).StatusCode);
        Assert.Empty(unsubscribed);
    }

    [Theory]
    [InlineData("CharityNGO", 200)]
    [InlineData("SchoolAdmin", 200)]
    [InlineData("Volunteer", 403)]
    [InlineData("CanteenStaff", 403)]
    public async Task ChecksTheRole(string role, int expected) =>
        Assert.Equal(expected, (await Put(role: role)).StatusCode);

    [Theory]
    [InlineData("nope", "[]", "true")]
    [InlineData("ngo@example.com", "\"halal\"", "true")]
    [InlineData("ngo@example.com", "null", "true")]
    [InlineData("ngo@example.com", "[null]", "true")]
    [InlineData("ngo@example.com", "[]", "\"yes\"")]
    [InlineData("ngo@example.com", "[]", "null")]
    public async Task RejectsInvalidInput(string email, string tags, string enabled)
    {
        var response = await Put(email, tags, enabled);
        Assert.Equal(400, response.StatusCode);
        Assert.Equal("VALIDATION_ERROR", ErrorCode(response));
        Assert.Empty(subscribed);
    }

    [Fact]
    public async Task ARejectedEmailKeepsTheOldSubscription()
    {
        await AddExisting();
        subscribeError = new InvalidParameterException("Invalid email");
        var response = await Put(email: "bad@address");
        Assert.Equal(400, response.StatusCode);
        Assert.Empty(unsubscribed);
        Assert.Equal(("ngo@example.com", "halal", OldArn), await Saved());
    }
}
