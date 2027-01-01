using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;

namespace SafuEd.Tests;

/// <summary>Step b: POST /surplus/{surplusId}/claim.</summary>
[Collection("api")]
public class ClaimTests(TestApp app) : IAsyncLifetime
{
    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Fifty_charities_claim_one_batch_and_exactly_one_wins()
    {
        const int count = 50;
        var surplusId = await app.AddSurplusAsync();
        var charities = new List<TestUser>();
        for (var i = 0; i < count; i++) charities.Add(await app.AddUserAsync("CharityNGO"));
        var clients = charities.Select(app.ClientFor).ToList();
        // Connect first, so that all 50 claims really do leave together.
        await Task.WhenAll(clients.Select(client => client.GetAsync("/not-a-page")));

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var claims = clients.Select(async client =>
        {
            await start.Task;
            return await ClaimAsync(client, surplusId);
        }).ToList();
        start.SetResult();
        var results = await Task.WhenAll(claims);

        Assert.Equal(1, results.Count(result => result.Status == HttpStatusCode.OK));
        Assert.Equal(count - 1, results.Count(result => result.Status == HttpStatusCode.Conflict));

        // Only the winner gets a token. Every loser gets the contract's error.
        var winnerIndex = Array.FindIndex(results, result => result.Status == HttpStatusCode.OK);
        var token = results[winnerIndex].Body.GetProperty("pickupQrToken").GetString();
        Assert.False(string.IsNullOrEmpty(token));
        foreach (var loser in results.Where(result => result.Status == HttpStatusCode.Conflict))
        {
            AssertError(loser, HttpStatusCode.Conflict, "ALREADY_CLAIMED", surplusId, "CLAIMED");
            Assert.DoesNotContain("pickupQrToken", loser.Body.GetRawText());
            Assert.DoesNotContain(token!, loser.Body.GetRawText());
        }

        // The database agrees with what the winner was told.
        var row = await ReadRowAsync(surplusId);
        Assert.Equal("CLAIMED", row.Status);
        Assert.Equal(charities[winnerIndex].UserId, row.UserId);
        Assert.Equal(charities[winnerIndex].OrgId, row.OrgId);
        Assert.Equal(token, row.Token);
    }

    [Fact]
    public async Task Winner_gets_every_contract_field_in_the_right_format()
    {
        var charity = await app.AddUserAsync("CharityNGO");

        var (status, item) = await ClaimAsync(app.ClientFor(charity), await app.AddSurplusAsync());

        Assert.Equal(HttpStatusCode.OK, status);
        string[] contractFields =
        [
            "surplusId", "schoolId", "schoolName", "createdBy", "title", "foodType", "portions",
            "tags", "aiLabels", "pickupPoint", "status", "pickupDeadline", "createdAt", "updatedAt",
            "photoKey", "photoUrl", "claimedByOrgId", "claimedByUserId", "claimedAt", "pickupQrToken",
            "volunteerId", "assignedAt", "pickedUpAt", "deliveredAt",
        ];
        Assert.Equal(contractFields.Order(), item.EnumerateObject().Select(field => field.Name).Order());
        Assert.Equal("Demo School", item.GetProperty("schoolName").GetString());
        Assert.Equal("halal", item.GetProperty("tags")[0].GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("volunteerId").ValueKind);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", item.GetProperty("claimedAt").GetString());
    }

    [Theory]
    [InlineData("AVAILABLE")] // Deadline passed, but the expiry job has not run yet.
    [InlineData("EXPIRED")]
    public async Task Claiming_after_the_deadline_returns_surplus_expired(string currentStatus)
    {
        var surplusId = await app.AddSurplusAsync(currentStatus, minutesToDeadline: -1);
        var charity = await app.AddUserAsync("CharityNGO");

        var result = await ClaimAsync(app.ClientFor(charity), surplusId);

        AssertError(result, HttpStatusCode.Conflict, "SURPLUS_EXPIRED", surplusId, currentStatus);
        await AssertNotClaimedAsync(surplusId, currentStatus);
    }

    [Fact]
    public async Task Claimed_batch_past_its_deadline_is_still_already_claimed()
    {
        var surplusId = await app.AddSurplusAsync("CLAIMED", minutesToDeadline: -1);
        var charity = await app.AddUserAsync("CharityNGO");

        var result = await ClaimAsync(app.ClientFor(charity), surplusId);

        AssertError(result, HttpStatusCode.Conflict, "ALREADY_CLAIMED", surplusId, "CLAIMED");
    }

    [Fact]
    public async Task Cancelled_batch_cannot_be_claimed()
    {
        var surplusId = await app.AddSurplusAsync("CANCELLED");
        var charity = await app.AddUserAsync("CharityNGO");

        var result = await ClaimAsync(app.ClientFor(charity), surplusId);

        AssertError(result, HttpStatusCode.Conflict, "INVALID_STATE_TRANSITION", surplusId, "CANCELLED");
    }

    [Fact]
    public async Task Unapproved_charity_gets_403()
    {
        var surplusId = await app.AddSurplusAsync();
        var charity = await app.AddUserAsync("CharityNGO", approved: false);

        AssertError(await ClaimAsync(app.ClientFor(charity), surplusId), HttpStatusCode.Forbidden, "FORBIDDEN");
        await AssertNotClaimedAsync(surplusId, "AVAILABLE");
    }

    [Theory]
    [InlineData("CanteenStaff")]
    [InlineData("Volunteer")]
    [InlineData("SchoolAdmin")]
    public async Task Other_roles_get_403(string role)
    {
        var surplusId = await app.AddSurplusAsync();
        var user = await app.AddUserAsync(role);

        AssertError(await ClaimAsync(app.ClientFor(user), surplusId), HttpStatusCode.Forbidden, "FORBIDDEN");
        await AssertNotClaimedAsync(surplusId, "AVAILABLE");
    }

    [Fact]
    public async Task Missing_or_wrong_token_gets_401()
    {
        var surplusId = await app.AddSurplusAsync();
        var client = app.CreateClient();
        AssertError(await ClaimAsync(client, surplusId), HttpStatusCode.Unauthorized, "UNAUTHORIZED");

        client.DefaultRequestHeaders.Add("Authorization", "Bearer not-a-real-token");
        AssertError(await ClaimAsync(client, surplusId), HttpStatusCode.Unauthorized, "UNAUTHORIZED");
    }

    [Fact]
    public async Task Unknown_batch_gets_404()
    {
        var charity = await app.AddUserAsync("CharityNGO");
        AssertError(await ClaimAsync(app.ClientFor(charity), "no-such-id"), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Theory]
    [InlineData(null, true)] // No body: the contract's default is delivery.
    [InlineData("{}", true)]
    [InlineData("""{"requestDelivery":false}""", false)]
    public async Task Request_delivery_is_saved(string? body, bool expected)
    {
        var surplusId = await app.AddSurplusAsync();
        var charity = await app.AddUserAsync("CharityNGO");

        var result = await ClaimAsync(app.ClientFor(charity), surplusId, body);

        Assert.Equal(HttpStatusCode.OK, result.Status);
        await using var connection = await app.Db.OpenAsync();
        Assert.Equal(expected, await connection.ExecuteScalarAsync<bool>(
            "SELECT request_delivery FROM surplus WHERE surplus_id = @surplusId", new { surplusId }));
    }

    [Fact]
    public async Task Bad_body_gets_400()
    {
        var surplusId = await app.AddSurplusAsync();
        var charity = await app.AddUserAsync("CharityNGO");

        var result = await ClaimAsync(app.ClientFor(charity), surplusId, """{"requestDelivery":"yes"}""");

        AssertError(result, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        await AssertNotClaimedAsync(surplusId, "AVAILABLE");
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ClaimAsync(
        HttpClient client, string surplusId, string? body = null)
    {
        var content = body is null ? null : new StringContent(body, null, "application/json");
        var response = await client.PostAsync($"/surplus/{surplusId}/claim", content);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    private static void AssertError((HttpStatusCode Status, JsonElement Body) result,
        HttpStatusCode status, string code, string? surplusId = null, string? currentStatus = null)
    {
        Assert.Equal(status, result.Status);
        var error = result.Body.GetProperty("error");
        Assert.Equal(code, error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(error.GetProperty("message").GetString()));
        Assert.EndsWith("Z", error.GetProperty("timestamp").GetString());
        if (surplusId is not null) Assert.Equal(surplusId, error.GetProperty("surplusId").GetString());
        if (currentStatus is not null) Assert.Equal(currentStatus, error.GetProperty("currentStatus").GetString());
    }

    private async Task<(string Status, string? UserId, string? OrgId, string? Token)> ReadRowAsync(string surplusId)
    {
        await using var connection = await app.Db.OpenAsync();
        return await connection.QuerySingleAsync<(string, string?, string?, string?)>(
            """
            SELECT status, claimed_by_user_id, claimed_by_org_id, pickup_qr_token
            FROM surplus WHERE surplus_id = @surplusId
            """, new { surplusId });
    }

    private async Task AssertNotClaimedAsync(string surplusId, string status) =>
        Assert.Equal((status, null, null, null), await ReadRowAsync(surplusId));
}
