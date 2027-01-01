using System.Net;
using Dapper;
using SafuEd.Api.Data;
using static SafuEd.Tests.Http;

namespace SafuEd.Tests;

/// <summary>Step e: the impact dashboard and organisation approval.</summary>
[Collection("api")]
public class AnalyticsAdminTests(TestApp app) : IAsyncLifetime
{
    private HttpClient _admin = null!;

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        _admin = app.ClientFor(await app.AddUserAsync("SchoolAdmin"));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---------- GET /analytics/summary ----------

    [Fact]
    public async Task Summary_counts_only_the_chosen_days()
    {
        await AddBatchAsync("DELIVERED", portions: 20, daysAgo: 1);
        await AddBatchAsync("DELIVERED", portions: 11, daysAgo: 2);
        await AddBatchAsync("DELIVERED", portions: 500, daysAgo: 10); // Too old for 7 days.
        await AddBatchAsync("EXPIRED", portions: 5, daysAgo: 1);
        await AddBatchAsync("PICKED_UP", portions: 3, daysAgo: 1); // Posted, but not saved yet.

        var week = (await _admin.CallAsync("GET", "/analytics/summary")).Body;
        Assert.Equal(31, week.GetProperty("mealsSaved").GetInt32());
        Assert.Equal(12.4m, week.GetProperty("estimatedKgSaved").GetDecimal()); // 31 x 0.4
        Assert.Equal(1, week.GetProperty("expiredCount").GetInt32());
        Assert.Equal(6, week.GetProperty("forecastNextDayPortions").GetInt32()); // 39 / 7 = 5.57
        var school = Assert.Single(week.GetProperty("bySchool").EnumerateArray());
        Assert.Equal(DemoSeeder.SchoolId, school.GetProperty("schoolId").GetString());
        Assert.Equal("Demo School", school.GetProperty("schoolName").GetString());
        Assert.Equal(31, school.GetProperty("mealsSaved").GetInt32());

        var month = (await _admin.CallAsync("GET", "/analytics/summary?days=30")).Body;
        Assert.Equal(531, month.GetProperty("mealsSaved").GetInt32());
    }

    [Fact]
    public async Task Summary_is_all_zeros_when_there_is_no_data()
    {
        var result = await app.ClientFor(TestApp.DemoStaff).CallAsync("GET", "/analytics/summary");

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.Equal(0, result.Body.GetProperty("mealsSaved").GetInt32());
        Assert.Equal(0, result.Body.GetProperty("forecastNextDayPortions").GetInt32());
        Assert.Equal(0, result.Body.GetProperty("bySchool").GetArrayLength());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("91")]
    [InlineData("week")]
    public async Task Bad_days_gets_400(string days) =>
        AssertError(await _admin.CallAsync("GET", $"/analytics/summary?days={days}"),
            HttpStatusCode.BadRequest, "VALIDATION_ERROR");

    [Theory]
    [InlineData("CharityNGO")]
    [InlineData("Volunteer")]
    public async Task Other_roles_cannot_see_the_summary(string role) =>
        AssertError(await app.ClientFor(await app.AddUserAsync(role)).CallAsync("GET", "/analytics/summary"),
            HttpStatusCode.Forbidden, "FORBIDDEN");

    // ---------- /admin/organisations ----------

    [Fact]
    public async Task Organisations_can_be_filtered_by_status()
    {
        var pending = await app.AddUserAsync("CharityNGO", approved: false);

        var onlyPending = await _admin.CallAsync("GET", "/admin/organisations?status=PENDING");
        Assert.Equal($$"""{"items":[{"orgId":"{{pending.OrgId}}","orgName":"{{pending.OrgName}}","approved":false}]}""",
            onlyPending.Body.GetRawText());

        // The 3 demo organisations and the admin's own are approved.
        Assert.Equal(4, await CountAsync("/admin/organisations?status=APPROVED"));
        Assert.Equal(5, await CountAsync("/admin/organisations"));
        AssertError(await _admin.CallAsync("GET", "/admin/organisations?status=OTHER"),
            HttpStatusCode.BadRequest, "VALIDATION_ERROR");
    }

    [Fact]
    public async Task Approval_lets_a_charity_claim_and_revoking_stops_it()
    {
        var user = await app.AddUserAsync("CharityNGO", approved: false);
        var charity = app.ClientFor(user);

        var approved = await ApproveAsync(_admin, user.OrgId, """{"approved":true}""");
        Assert.Equal(HttpStatusCode.OK, approved.Status);
        Assert.True(approved.Body.GetProperty("approved").GetBoolean());
        Assert.Equal(HttpStatusCode.OK,
            (await charity.CallAsync("POST", $"/surplus/{await app.AddSurplusAsync()}/claim")).Status);

        // Approving again changes nothing, and is not an error.
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(_admin, user.OrgId, """{"approved":true}""")).Status);

        await ApproveAsync(_admin, user.OrgId, """{"approved":false}""");
        AssertError(await charity.CallAsync("POST", $"/surplus/{await app.AddSurplusAsync()}/claim"),
            HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    [Fact]
    public async Task Bad_approvals_are_rejected()
    {
        AssertError(await ApproveAsync(_admin, "no-such-id", """{"approved":true}"""),
            HttpStatusCode.NotFound, "NOT_FOUND");
        AssertError(await ApproveAsync(_admin, DemoSeeder.CharityId, "{}"),
            HttpStatusCode.BadRequest, "VALIDATION_ERROR");
    }

    [Theory]
    [InlineData("CanteenStaff")]
    [InlineData("CharityNGO")]
    [InlineData("Volunteer")]
    public async Task Only_admins_can_manage_organisations(string role)
    {
        var user = await app.AddUserAsync(role, approved: false);
        var client = app.ClientFor(user);

        AssertError(await client.CallAsync("GET", "/admin/organisations"), HttpStatusCode.Forbidden, "FORBIDDEN");
        AssertError(await ApproveAsync(client, user.OrgId, """{"approved":true}"""),
            HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    // ---------- Helpers ----------

    private static Task<ApiResult> ApproveAsync(HttpClient client, string orgId, string body) =>
        client.CallAsync("PATCH", $"/admin/organisations/{orgId}/approve", body);

    private async Task<int> CountAsync(string url) =>
        (await _admin.CallAsync("GET", url)).Body.GetProperty("items").GetArrayLength();

    /// <summary>Adds a batch that was posted, due and delivered this many days ago.</summary>
    private async Task AddBatchAsync(string status, int portions, int daysAgo)
    {
        var id = await app.AddSurplusAsync(status, portions: portions);
        await using var connection = await app.Db.OpenAsync();
        await connection.ExecuteAsync(
            """
            UPDATE surplus
            SET created_at = NOW(6) - INTERVAL @daysAgo DAY,
                pickup_deadline = NOW(6) - INTERVAL @daysAgo DAY,
                delivered_at = IF(status = 'DELIVERED', NOW(6) - INTERVAL @daysAgo DAY, NULL)
            WHERE surplus_id = @id
            """, new { id, daysAgo });
    }
}
