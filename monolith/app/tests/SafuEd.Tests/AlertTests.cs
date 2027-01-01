using System.Net;
using System.Text.Json;
using Amazon.SimpleNotificationService.Model;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using SafuEd.Api.Alerts;
using SafuEd.Api.Surplus;
using static SafuEd.Tests.Http;

namespace SafuEd.Tests;

/// <summary>Step e: SNS email alerts, using a fake SNS.</summary>
[Collection("api")]
public class AlertTests(TestApp app) : IAsyncLifetime
{
    private HttpClient _charity = null!;

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        _charity = app.ClientFor(await app.AddUserAsync("CharityNGO"));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---------- PUT /users/me/alert-preferences ----------

    [Fact]
    public async Task Turning_alerts_on_subscribes_with_a_tag_filter()
    {
        var result = await SaveAsync(" me@example.com ", ["Halal", " rice ", "halal", ""]);

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.Equal("""{"subscribed":true,"email":"me@example.com","tags":["halal","rice"]}""",
            result.Body.GetRawText());
        Assert.Equal(("me@example.com", """{"tags":["halal","rice"]}"""), Assert.Single(app.Sns.Subscriptions.Values));
    }

    [Fact]
    public async Task No_tags_means_every_alert()
    {
        await SaveAsync("me@example.com", []);

        Assert.Equal(("me@example.com", "{}"), Assert.Single(app.Sns.Subscriptions.Values));
    }

    [Fact]
    public async Task Changing_tags_keeps_the_subscription_so_no_new_confirmation_is_needed()
    {
        await SaveAsync("me@example.com", ["halal"]);
        var arn = Assert.Single(app.Sns.Subscriptions.Keys);

        await SaveAsync("me@example.com", ["vegan"]);

        Assert.Equal(arn, Assert.Single(app.Sns.Subscriptions.Keys));
        Assert.Equal("""{"tags":["vegan"]}""", app.Sns.Subscriptions[arn].Filter);
    }

    [Fact]
    public async Task Changing_email_replaces_the_subscription()
    {
        await SaveAsync("old@example.com", []);
        await SaveAsync("new@example.com", []);

        Assert.Equal("new@example.com", Assert.Single(app.Sns.Subscriptions.Values).Email);
    }

    [Fact]
    public async Task Rejected_new_email_gets_400_and_keeps_the_old_subscription()
    {
        await SaveAsync("old@example.com", []);
        app.Sns.SubscribeError = new InvalidParameterException("Invalid email");

        AssertError(await SaveAsync("new@example.com", []), HttpStatusCode.BadRequest, "VALIDATION_ERROR");

        Assert.Equal("old@example.com", Assert.Single(app.Sns.Subscriptions.Values).Email);
        Assert.Equal("old@example.com", (await SavedAsync()).Email);
    }

    [Fact]
    public async Task User_who_unsubscribed_from_an_email_can_subscribe_again()
    {
        await SaveAsync("me@example.com", []);
        app.Sns.Subscriptions.Clear(); // They used the unsubscribe link.

        Assert.Equal(HttpStatusCode.OK, (await SaveAsync("me@example.com", ["halal"])).Status);
        Assert.Single(app.Sns.Subscriptions);
    }

    [Fact]
    public async Task Turning_alerts_off_unsubscribes_and_on_again_resubscribes()
    {
        await SaveAsync("me@example.com", ["halal"]);

        var off = await SaveAsync("me@example.com", ["halal"], enabled: false);

        Assert.False(off.Body.GetProperty("subscribed").GetBoolean());
        Assert.Empty(app.Sns.Subscriptions);
        Assert.Equal(("me@example.com", false, null), await SavedAsync());

        await SaveAsync("me@example.com", ["halal"]);
        Assert.Single(app.Sns.Subscriptions);
    }

    [Fact]
    public async Task Turning_off_an_unconfirmed_subscription_remembers_its_arn()
    {
        await SaveAsync("me@example.com", []);
        var arn = Assert.Single(app.Sns.Subscriptions.Keys);
        // SNS refuses to unsubscribe an address that was never confirmed.
        app.Sns.UnsubscribeError = new InvalidParameterException("Pending confirmation");

        var off = await SaveAsync("me@example.com", [], enabled: false);

        Assert.Equal(HttpStatusCode.OK, off.Status);
        // The user could still confirm later, and then we need the ARN to remove it.
        Assert.Equal(("me@example.com", false, arn), await SavedAsync());
    }

    [Fact]
    public async Task Turning_alerts_off_without_ever_turning_them_on_is_fine()
    {
        var result = await SaveAsync("me@example.com", [], enabled: false);

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.Empty(app.Sns.Subscriptions);
    }

    [Theory]
    [InlineData("""{"email":"not-an-email","tags":[],"enabled":true}""")]
    [InlineData("""{"tags":[],"enabled":true}""")]
    [InlineData("""{"email":"me@example.com","enabled":true}""")]
    [InlineData("""{"email":"me@example.com","tags":[null],"enabled":true}""")]
    [InlineData("""{"email":"me@example.com","tags":"halal","enabled":true}""")]
    [InlineData("""{"email":"me@example.com","tags":[]}""")]
    public async Task Bad_preferences_get_400(string body)
    {
        AssertError(await PutAsync(_charity, body), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        Assert.Empty(app.Sns.Subscriptions);
    }

    [Theory]
    [InlineData("CharityNGO", HttpStatusCode.OK)]
    [InlineData("SchoolAdmin", HttpStatusCode.OK)]
    [InlineData("CanteenStaff", HttpStatusCode.Forbidden)]
    [InlineData("Volunteer", HttpStatusCode.Forbidden)]
    public async Task Only_charities_and_admins_have_alert_preferences(string role, HttpStatusCode expected)
    {
        var client = app.ClientFor(await app.AddUserAsync(role));

        var result = await PutAsync(client, """{"email":"me@example.com","tags":[],"enabled":true}""");

        Assert.Equal(expected, result.Status);
    }

    // ---------- Publishing ----------

    [Fact]
    public async Task Alert_has_the_details_and_a_tags_attribute()
    {
        await AnnounceAsync(await app.AddSurplusAsync());

        var alert = Assert.Single(app.Sns.Published);
        Assert.Equal(TestApp.TopicArn, alert.TopicArn);
        Assert.Equal("String.Array", alert.MessageAttributes["tags"].DataType);
        Assert.Equal("""["halal"]""", alert.MessageAttributes["tags"].StringValue);
        foreach (var detail in new[] { "Rice", "Portions: 10", "Demo School", "Gate A" })
            Assert.Contains(detail, alert.Message);
    }

    [Fact]
    public async Task Alert_without_tags_has_no_tags_attribute()
    {
        var id = await app.AddSurplusAsync();
        await using (var connection = await app.Db.OpenAsync())
            await connection.ExecuteAsync("UPDATE surplus SET tags = '[]' WHERE surplus_id = @id", new { id });

        await AnnounceAsync(id);

        Assert.Empty(Assert.Single(app.Sns.Published).MessageAttributes);
    }

    [Fact]
    public async Task Released_batch_is_announced_again_without_its_qr_token()
    {
        var id = await app.AddSurplusAsync();
        var claim = await _charity.CallAsync("POST", $"/surplus/{id}/claim");
        Assert.Empty(app.Sns.Published); // A claim is not announced.

        await _charity.CallAsync("POST", $"/surplus/{id}/cancel-claim");

        var alert = Assert.Single(app.Sns.Published);
        Assert.DoesNotContain(claim.Body.GetProperty("pickupQrToken").GetString()!, alert.Message);
    }

    [Fact]
    public async Task Failed_alert_never_fails_the_request()
    {
        var id = await app.AddSurplusAsync();
        await _charity.CallAsync("POST", $"/surplus/{id}/claim");
        app.Sns.PublishError = new HttpRequestException("SNS is down");

        var result = await _charity.CallAsync("POST", $"/surplus/{id}/cancel-claim");

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.Equal("AVAILABLE", result.Body.GetProperty("status").GetString());
    }

    // ---------- Helpers ----------

    private Task<ApiResult> SaveAsync(string email, string[] tags, bool enabled = true) =>
        PutAsync(_charity, JsonSerializer.Serialize(new { email, tags, enabled }));

    private static Task<ApiResult> PutAsync(HttpClient client, string body) =>
        client.CallAsync("PUT", "/users/me/alert-preferences", body);

    private async Task<(string Email, bool Enabled, string? Arn)> SavedAsync()
    {
        await using var connection = await app.Db.OpenAsync();
        return await connection.QuerySingleAsync<(string, bool, string?)>(
            "SELECT email, enabled, subscription_arn FROM alert_preferences");
    }

    private async Task AnnounceAsync(string surplusId)
    {
        await using var connection = await app.Db.OpenAsync();
        await app.Services.GetRequiredService<AlertService>()
            .AnnounceAsync(await SurplusItem.FindAsync(connection, surplusId));
    }
}
