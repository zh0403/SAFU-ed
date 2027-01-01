using System.Net;
using System.Text.Json;
using Dapper;
using static SafuEd.Tests.Http;

namespace SafuEd.Tests;

/// <summary>Step c: cancel a claim, accept a delivery, and move it to PICKED_UP and DELIVERED.</summary>
[Collection("api")]
public class DispatchTests(TestApp app) : IAsyncLifetime
{
    private HttpClient _charity = null!, _volunteer = null!, _staff = null!;

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        _charity = app.ClientFor(await app.AddUserAsync("CharityNGO"));
        _volunteer = app.ClientFor(await app.AddUserAsync("Volunteer"));
        _staff = app.ClientFor(TestApp.DemoStaff);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---------- Cancel a claim ----------

    [Fact]
    public async Task Cancelled_claim_is_available_again_with_every_claim_field_cleared()
    {
        var (id, oldToken) = await ClaimedAsync(requestDelivery: false);

        var result = await CancelAsync(_charity, id);

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.Equal("AVAILABLE", Text(result, "status"));
        foreach (var field in new[] { "claimedByOrgId", "claimedByUserId", "claimedAt", "pickupQrToken" })
            Assert.Null(Text(result, field));
        Assert.True(await ColumnAsync<bool>(id, "request_delivery"));

        // Another charity can claim it now, and gets a new token.
        var other = app.ClientFor(await app.AddUserAsync("CharityNGO"));
        var claim = await other.CallAsync("POST", $"/surplus/{id}/claim");
        Assert.Equal(HttpStatusCode.OK, claim.Status);
        Assert.NotEqual(oldToken, Text(claim, "pickupQrToken"));
    }

    [Fact]
    public async Task Only_the_claiming_charity_can_cancel()
    {
        var (id, _) = await ClaimedAsync();
        var other = app.ClientFor(await app.AddUserAsync("CharityNGO"));

        AssertError(await CancelAsync(other, id), HttpStatusCode.Forbidden, "FORBIDDEN");
        AssertError(await CancelAsync(_staff, id), HttpStatusCode.Forbidden, "FORBIDDEN");
        Assert.Equal("CLAIMED", await ColumnAsync<string>(id, "status"));
    }

    [Fact]
    public async Task Claim_cannot_be_cancelled_after_the_deadline()
    {
        var (id, _) = await ClaimedAsync();
        await PassDeadlineAsync(id);

        AssertError(await CancelAsync(_charity, id), HttpStatusCode.Conflict, "SURPLUS_EXPIRED", id, "CLAIMED");
    }

    [Fact]
    public async Task Claim_cannot_be_cancelled_once_a_volunteer_accepts()
    {
        var (id, _) = await AssignedAsync();

        AssertError(await CancelAsync(_charity, id),
            HttpStatusCode.Conflict, "INVALID_STATE_TRANSITION", id, "ASSIGNED");
    }

    [Fact]
    public async Task Unclaimed_batch_has_no_claim_to_cancel()
    {
        var id = await app.AddSurplusAsync();

        AssertError(await CancelAsync(_charity, id),
            HttpStatusCode.Conflict, "INVALID_STATE_TRANSITION", id, "AVAILABLE");
    }

    // ---------- Accept a delivery ----------

    [Fact]
    public async Task Fifty_volunteers_accept_one_delivery_and_exactly_one_wins()
    {
        const int count = 50;
        var (id, _) = await ClaimedAsync();
        var volunteers = new List<TestUser>();
        for (var i = 0; i < count; i++) volunteers.Add(await app.AddUserAsync("Volunteer"));
        var clients = volunteers.Select(app.ClientFor).ToList();
        // Connect first, so that all 50 requests really do leave together.
        await Task.WhenAll(clients.Select(client => client.GetAsync("/not-a-page")));

        var results = await Task.WhenAll(clients.Select(client => AcceptAsync(client, id)));

        Assert.Equal(1, results.Count(result => result.Status == HttpStatusCode.OK));
        foreach (var loser in results.Where(result => result.Status != HttpStatusCode.OK))
            AssertError(loser, HttpStatusCode.Conflict, "ALREADY_ASSIGNED", id, "ASSIGNED");

        var winnerIndex = Array.FindIndex(results, result => result.Status == HttpStatusCode.OK);
        Assert.Equal("ASSIGNED", await ColumnAsync<string>(id, "status"));
        Assert.Equal(volunteers[winnerIndex].UserId, await ColumnAsync<string>(id, "volunteer_id"));
    }

    [Fact]
    public async Task Accept_and_cancel_at_the_same_moment_never_both_succeed()
    {
        for (var i = 0; i < 10; i++)
        {
            var (id, _) = await ClaimedAsync();

            var results = await Task.WhenAll(AcceptAsync(_volunteer, id), CancelAsync(_charity, id));

            Assert.Equal(1, results.Count(result => result.Status == HttpStatusCode.OK));
            Assert.Equal(1, results.Count(result => result.Status == HttpStatusCode.Conflict));
        }
    }

    [Fact]
    public async Task Volunteer_gets_the_charitys_token_to_show_at_pickup()
    {
        var (id, token) = await ClaimedAsync();

        var result = await AcceptAsync(_volunteer, id);

        Assert.Equal(token, Text(result, "pickupQrToken"));
        Assert.NotNull(Text(result, "assignedAt"));
    }

    [Fact]
    public async Task Delivery_cannot_be_accepted_after_the_deadline()
    {
        var (id, _) = await ClaimedAsync();
        await PassDeadlineAsync(id);

        AssertError(await AcceptAsync(_volunteer, id), HttpStatusCode.Conflict, "SURPLUS_EXPIRED", id, "CLAIMED");
        Assert.Equal("CLAIMED", await ColumnAsync<string>(id, "status"));
    }

    [Fact]
    public async Task Self_collected_batch_cannot_be_accepted()
    {
        var (id, _) = await ClaimedAsync(requestDelivery: false);

        AssertError(await AcceptAsync(_volunteer, id),
            HttpStatusCode.Conflict, "INVALID_STATE_TRANSITION", id, "CLAIMED");
    }

    [Theory]
    [InlineData("AVAILABLE", "INVALID_STATE_TRANSITION")]
    [InlineData("CANCELLED", "INVALID_STATE_TRANSITION")]
    [InlineData("EXPIRED", "SURPLUS_EXPIRED")]
    public async Task Unclaimed_batch_cannot_be_accepted(string status, string expectedCode)
    {
        var id = await app.AddSurplusAsync(status);

        AssertError(await AcceptAsync(_volunteer, id), HttpStatusCode.Conflict, expectedCode, id, status);
    }

    [Fact]
    public async Task Only_volunteers_can_accept()
    {
        var (id, _) = await ClaimedAsync();

        AssertError(await AcceptAsync(_charity, id), HttpStatusCode.Forbidden, "FORBIDDEN");
        AssertError(await AcceptAsync(_staff, id), HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    // ---------- Pickup and delivery ----------

    [Fact]
    public async Task Staff_scan_the_token_then_the_volunteer_delivers()
    {
        var (id, token) = await AssignedAsync();

        var pickup = await PickUpAsync(_staff, id, token);
        Assert.Equal(HttpStatusCode.OK, pickup.Status);
        Assert.Equal("PICKED_UP", Text(pickup, "status"));
        Assert.NotNull(Text(pickup, "pickedUpAt"));
        Assert.Null(Text(pickup, "pickupQrToken")); // Staff never see the token.

        var delivery = await DeliverAsync(_volunteer, id);
        Assert.Equal(HttpStatusCode.OK, delivery.Status);
        Assert.Equal("DELIVERED", Text(delivery, "status"));
        Assert.NotNull(Text(delivery, "deliveredAt"));
    }

    [Fact]
    public async Task Staff_complete_a_self_collected_batch()
    {
        var (id, token) = await ClaimedAsync(requestDelivery: false);

        Assert.Equal(HttpStatusCode.OK, (await PickUpAsync(_staff, id, token)).Status);
        Assert.Equal(HttpStatusCode.OK, (await DeliverAsync(_staff, id)).Status);
    }

    [Theory]
    [InlineData("""{"status":"PICKED_UP","qrToken":"wrong"}""")]
    [InlineData("""{"status":"PICKED_UP","qrToken":null}""")]
    [InlineData("""{"status":"PICKED_UP"}""")]
    [InlineData("""{"status":"CLAIMED"}""")]
    [InlineData("{}")]
    public async Task Wrong_token_or_bad_request_gets_400_and_changes_nothing(string body)
    {
        var (id, _) = await AssignedAsync();

        AssertError(await StatusAsync(_staff, id, body), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        Assert.Equal("ASSIGNED", await ColumnAsync<string>(id, "status"));
    }

    [Fact]
    public async Task Steps_cannot_be_skipped_or_repeated()
    {
        var (id, token) = await ClaimedAsync();
        // This one is waiting for a volunteer, so staff cannot hand it over yet.
        AssertError(await PickUpAsync(_staff, id, token),
            HttpStatusCode.Conflict, "INVALID_STATE_TRANSITION", id, "CLAIMED");

        await AcceptAsync(_volunteer, id);
        AssertError(await DeliverAsync(_volunteer, id),
            HttpStatusCode.Conflict, "INVALID_STATE_TRANSITION", id, "ASSIGNED");

        await PickUpAsync(_staff, id, token);
        AssertError(await PickUpAsync(_staff, id, token),
            HttpStatusCode.Conflict, "INVALID_STATE_TRANSITION", id, "PICKED_UP");

        await DeliverAsync(_volunteer, id);
        AssertError(await DeliverAsync(_volunteer, id),
            HttpStatusCode.Conflict, "INVALID_STATE_TRANSITION", id, "DELIVERED");
    }

    [Fact]
    public async Task Only_the_assigned_volunteer_and_the_posting_school_can_update()
    {
        var (id, token) = await AssignedAsync();
        var otherVolunteer = app.ClientFor(await app.AddUserAsync("Volunteer"));
        var otherSchool = app.ClientFor(await app.AddUserAsync("CanteenStaff"));

        foreach (var client in new[] { otherVolunteer, otherSchool, _charity })
            AssertError(await PickUpAsync(client, id, token), HttpStatusCode.Forbidden, "FORBIDDEN");
        Assert.Equal("ASSIGNED", await ColumnAsync<string>(id, "status"));
    }

    [Fact]
    public async Task Accepted_delivery_can_still_be_picked_up_after_the_deadline()
    {
        var (id, token) = await AssignedAsync();
        await PassDeadlineAsync(id);

        Assert.Equal(HttpStatusCode.OK, (await PickUpAsync(_staff, id, token)).Status);
    }

    [Fact]
    public async Task Unknown_batch_gets_404()
    {
        AssertError(await CancelAsync(_charity, "no-such-id"), HttpStatusCode.NotFound, "NOT_FOUND");
        AssertError(await AcceptAsync(_volunteer, "no-such-id"), HttpStatusCode.NotFound, "NOT_FOUND");
        AssertError(await DeliverAsync(_staff, "no-such-id"), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    // ---------- Helpers ----------

    private async Task<(string Id, string Token)> ClaimedAsync(bool requestDelivery = true)
    {
        var id = await app.AddSurplusAsync();
        var body = JsonSerializer.Serialize(new { requestDelivery });
        var claim = await _charity.CallAsync("POST", $"/surplus/{id}/claim", body);
        return (id, Text(claim, "pickupQrToken")!);
    }

    private async Task<(string Id, string Token)> AssignedAsync()
    {
        var claimed = await ClaimedAsync();
        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(_volunteer, claimed.Id)).Status);
        return claimed;
    }

    private static Task<ApiResult> CancelAsync(HttpClient client, string id) =>
        client.CallAsync("POST", $"/surplus/{id}/cancel-claim");

    private static Task<ApiResult> AcceptAsync(HttpClient client, string id) =>
        client.CallAsync("POST", $"/surplus/{id}/dispatch/accept");

    private static Task<ApiResult> StatusAsync(HttpClient client, string id, string body) =>
        client.CallAsync("PATCH", $"/surplus/{id}/dispatch/status", body);

    private static Task<ApiResult> PickUpAsync(HttpClient client, string id, string token) =>
        StatusAsync(client, id, JsonSerializer.Serialize(new { status = "PICKED_UP", qrToken = token }));

    private static Task<ApiResult> DeliverAsync(HttpClient client, string id) =>
        StatusAsync(client, id, """{"status":"DELIVERED"}""");

    private static string? Text(ApiResult result, string field) => result.Body.GetProperty(field).GetString();

    private async Task PassDeadlineAsync(string id)
    {
        await using var connection = await app.Db.OpenAsync();
        await connection.ExecuteAsync(
            "UPDATE surplus SET pickup_deadline = NOW(6) - INTERVAL 1 MINUTE WHERE surplus_id = @id", new { id });
    }

    private async Task<T?> ColumnAsync<T>(string id, string column)
    {
        await using var connection = await app.Db.OpenAsync();
        return await connection.ExecuteScalarAsync<T>(
            $"SELECT {column} FROM surplus WHERE surplus_id = @id", new { id });
    }
}
