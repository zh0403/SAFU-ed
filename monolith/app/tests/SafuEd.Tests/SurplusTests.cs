using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Dapper;
using SafuEd.Api.Data;
using static SafuEd.Tests.Http;

namespace SafuEd.Tests;

/// <summary>Step f: post, browse, view and edit surplus, and list deliveries.</summary>
[Collection("api")]
public class SurplusTests(TestApp app) : IAsyncLifetime
{
    private HttpClient _staff = null!, _charity = null!, _volunteer = null!, _admin = null!;

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        _staff = app.ClientFor(TestApp.DemoStaff);
        _charity = app.ClientFor(await app.AddUserAsync("CharityNGO"));
        _volunteer = app.ClientFor(await app.AddUserAsync("Volunteer"));
        _admin = app.ClientFor(await app.AddUserAsync("SchoolAdmin"));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ---------- POST /surplus ----------

    [Fact]
    public async Task Posted_batch_is_saved_available_and_announced()
    {
        var result = await PostAsync(body =>
        {
            body["title"] = "  Nasi lemak 🍛 ";
            body["tags"] = new JsonArray("Halal", " rice ", "halal");
            body["pickupDeadline"] = "2099-01-02T13:30:00+08:00";
            body["photoKey"] = "photos/1.jpg";
        });

        Assert.Equal(HttpStatusCode.Created, result.Status);
        Assert.Equal("Nasi lemak 🍛", Text(result, "title"));
        Assert.Equal("AVAILABLE", Text(result, "status"));
        Assert.Equal("""["halal","rice"]""", result.Body.GetProperty("tags").GetRawText());
        Assert.Equal("[]", result.Body.GetProperty("aiLabels").GetRawText());
        Assert.Equal("2099-01-02T05:30:00Z", Text(result, "pickupDeadline")); // Converted to UTC.
        Assert.Equal("photos/1.jpg", Text(result, "photoKey"));
        Assert.Equal(DemoSeeder.SchoolId, Text(result, "schoolId"));
        Assert.Equal("Demo School", Text(result, "schoolName"));
        Assert.Equal(TestApp.DemoStaff.UserId, Text(result, "createdBy"));

        var saved = await _charity.CallAsync("GET", $"/surplus/{Text(result, "surplusId")}");
        Assert.Equal(result.Body.GetRawText(), saved.Body.GetRawText());
        Assert.Equal("""["halal","rice"]""",
            Assert.Single(app.Sns.Published).MessageAttributes["tags"].StringValue);
    }

    [Fact]
    public async Task Optional_fields_can_be_left_out()
    {
        var result = await PostAsync(body => body.Remove("tags"));

        Assert.Equal(HttpStatusCode.Created, result.Status);
        Assert.Equal("[]", result.Body.GetProperty("tags").GetRawText());
        Assert.Null(Text(result, "photoKey"));
    }

    [Fact]
    public async Task Post_returns_quickly_when_sns_never_answers()
    {
        await PostAsync(); // Warm up, so that only the SNS wait is measured.
        app.Sns.NeverAnswers = true;

        var timer = Stopwatch.StartNew();
        var result = await PostAsync();
        timer.Stop();

        Assert.Equal(HttpStatusCode.Created, result.Status);
        // The limit is 2 seconds. The rest is an allowance for a busy computer.
        Assert.InRange(timer.Elapsed.TotalSeconds, 0, 3);
        Assert.Equal(HttpStatusCode.OK, (await _staff.CallAsync("GET", $"/surplus/{Text(result, "surplusId")}")).Status);
    }

    [Fact]
    public async Task Post_succeeds_when_sns_fails()
    {
        app.Sns.PublishError = new HttpRequestException("SNS is down");

        Assert.Equal(HttpStatusCode.Created, (await PostAsync()).Status);
    }

    [Theory]
    [InlineData("title", null)]
    [InlineData("title", "\"   \"")]
    [InlineData("foodType", null)]
    [InlineData("pickupPoint", null)]
    [InlineData("portions", null)]
    [InlineData("portions", "0")]
    [InlineData("portions", "1.5")]
    [InlineData("portions", "\"ten\"")]
    [InlineData("tags", "[null]")]
    [InlineData("tags", "\"halal\"")]
    [InlineData("pickupDeadline", null)]
    [InlineData("pickupDeadline", "\"2020-01-01T00:00:00Z\"")] // In the past.
    [InlineData("pickupDeadline", "\"2099-01-01T00:00:00\"")] // No timezone.
    [InlineData("pickupDeadline", "\"tomorrow\"")]
    [InlineData("pickupDeadline", "123")]
    public async Task Bad_post_gets_400_and_saves_nothing(string field, string? json)
    {
        var result = await PostAsync(body =>
        {
            body.Remove(field);
            if (json is not null) body[field] = JsonNode.Parse(json);
        });

        AssertError(result, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        Assert.Equal(0, await CountAsync("/surplus"));
        Assert.Empty(app.Sns.Published);
    }

    [Fact]
    public async Task Text_longer_than_the_column_gets_400() =>
        AssertError(await PostAsync(body => body["title"] = new string('x', 256)),
            HttpStatusCode.BadRequest, "VALIDATION_ERROR");

    [Fact]
    public async Task Only_canteen_staff_can_post_or_edit()
    {
        var id = await app.AddSurplusAsync();
        foreach (var client in new[] { _charity, _volunteer, _admin })
        {
            AssertError(await PostAsync(client: client), HttpStatusCode.Forbidden, "FORBIDDEN");
            AssertError(await EditAsync(client, id, """{"portions":1}"""), HttpStatusCode.Forbidden, "FORBIDDEN");
        }
    }

    // ---------- GET /surplus and GET /surplus/{surplusId} ----------

    [Fact]
    public async Task List_can_be_filtered_by_status_tag_and_school()
    {
        await PostAsync(body => body["tags"] = new JsonArray("vegan"));
        await app.AddSurplusAsync(); // Tagged "halal".
        await app.AddSurplusAsync("DELIVERED"); // Also "halal".

        Assert.Equal(3, await CountAsync("/surplus"));
        Assert.Equal(2, await CountAsync("/surplus?status=AVAILABLE"));
        Assert.Equal(1, await CountAsync("/surplus?tag=Vegan"));
        Assert.Equal(1, await CountAsync("/surplus?tag=halal&status=DELIVERED"));
        Assert.Equal(3, await CountAsync($"/surplus?schoolId={DemoSeeder.SchoolId}"));
        Assert.Equal(0, await CountAsync("/surplus?schoolId=another-school"));
        Assert.Equal(0, await CountAsync("/surplus?tag=%22%5D%20OR%201=1")); // Odd text is just a tag.
        AssertError(await _staff.CallAsync("GET", "/surplus?status=EATEN"),
            HttpStatusCode.BadRequest, "VALIDATION_ERROR");
    }

    [Fact]
    public async Task Only_the_claiming_charity_and_assigned_volunteer_see_the_qr_token()
    {
        var id = await app.AddSurplusAsync();
        var token = Text(await _charity.CallAsync("POST", $"/surplus/{id}/claim"), "pickupQrToken");
        await _volunteer.CallAsync("POST", $"/surplus/{id}/dispatch/accept");
        var otherCharity = app.ClientFor(await app.AddUserAsync("CharityNGO"));
        var otherVolunteer = app.ClientFor(await app.AddUserAsync("Volunteer"));

        foreach (var url in new[] { $"/surplus/{id}", "/surplus", "/dispatches" })
        {
            foreach (var client in new[] { _charity, _volunteer })
                Assert.Contains(token!, (await client.CallAsync("GET", url)).Body.GetRawText());
            foreach (var client in new[] { otherCharity, otherVolunteer, _staff, _admin })
            {
                var result = await client.CallAsync("GET", url);
                Assert.Equal(HttpStatusCode.OK, result.Status);
                Assert.DoesNotContain(token!, result.Body.GetRawText());
            }
        }
    }

    [Fact]
    public async Task Unknown_batch_gets_404()
    {
        AssertError(await _staff.CallAsync("GET", "/surplus/no-such-id"), HttpStatusCode.NotFound, "NOT_FOUND");
        AssertError(await EditAsync(_staff, "no-such-id", """{"portions":1}"""), HttpStatusCode.NotFound, "NOT_FOUND");
    }

    [Theory]
    [InlineData("/surplus")]
    [InlineData("/surplus/some-id")]
    [InlineData("/dispatches")]
    public async Task Signed_out_users_get_401(string url) =>
        AssertError(await app.CreateClient().CallAsync("GET", url), HttpStatusCode.Unauthorized, "UNAUTHORIZED");

    // ---------- PATCH /surplus/{surplusId} ----------

    [Fact]
    public async Task Edit_changes_only_the_given_fields()
    {
        var id = await app.AddSurplusAsync(portions: 10);

        var result = await EditAsync(_staff, id,
            """{"portions":4,"pickupDeadline":"2099-01-01T00:00:00Z"}""");

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.Equal(4, result.Body.GetProperty("portions").GetInt32());
        Assert.Equal("2099-01-01T00:00:00Z", Text(result, "pickupDeadline"));
        Assert.Equal("Gate A", Text(result, "pickupPoint"));
        Assert.Equal("AVAILABLE", Text(result, "status"));
    }

    [Fact]
    public async Task Updated_at_changes_even_if_the_values_are_the_same()
    {
        var id = await app.AddSurplusAsync(portions: 10);
        var before = await UpdatedAtAsync(id);

        await EditAsync(_staff, id, """{"portions":10}""");

        Assert.True(await UpdatedAtAsync(id) > before);
    }

    [Fact]
    public async Task Cancelled_listing_cannot_be_changed_again()
    {
        var id = await app.AddSurplusAsync();

        Assert.Equal("CANCELLED", Text(await EditAsync(_staff, id, """{"status":"CANCELLED"}"""), "status"));
        AssertError(await EditAsync(_staff, id, """{"portions":5}"""),
            HttpStatusCode.Conflict, "INVALID_STATE_TRANSITION", id, "CANCELLED");
    }

    [Theory]
    [InlineData("CLAIMED", 60, "INVALID_STATE_TRANSITION")]
    [InlineData("DELIVERED", 60, "INVALID_STATE_TRANSITION")]
    [InlineData("EXPIRED", -1, "SURPLUS_EXPIRED")]
    [InlineData("AVAILABLE", -1, "SURPLUS_EXPIRED")] // The expiry job has not run yet.
    public async Task Only_a_live_available_listing_can_be_edited(string status, int minutes, string code)
    {
        var id = await app.AddSurplusAsync(status, minutes);

        AssertError(await EditAsync(_staff, id, """{"pickupDeadline":"2099-01-01T00:00:00Z"}"""),
            HttpStatusCode.Conflict, code, id, status);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"portions":0}""")]
    [InlineData("""{"pickupPoint":" "}""")]
    [InlineData("""{"pickupDeadline":"2020-01-01T00:00:00Z"}""")]
    [InlineData("""{"status":"DELIVERED"}""")]
    public async Task Bad_edit_gets_400(string body)
    {
        var id = await app.AddSurplusAsync();
        AssertError(await EditAsync(_staff, id, body), HttpStatusCode.BadRequest, "VALIDATION_ERROR");
    }

    [Fact]
    public async Task Staff_of_another_school_cannot_edit()
    {
        var id = await app.AddSurplusAsync();
        var otherStaff = app.ClientFor(await app.AddUserAsync("CanteenStaff"));

        AssertError(await EditAsync(otherStaff, id, """{"status":"CANCELLED"}"""),
            HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    [Fact]
    public async Task Cancelling_a_listing_while_it_is_claimed_never_lets_both_succeed()
    {
        for (var i = 0; i < 10; i++)
        {
            var id = await app.AddSurplusAsync();

            var results = await Task.WhenAll(
                EditAsync(_staff, id, """{"status":"CANCELLED"}"""),
                _charity.CallAsync("POST", $"/surplus/{id}/claim"));

            Assert.Equal(1, results.Count(result => result.Status == HttpStatusCode.OK));
            Assert.Equal(1, results.Count(result => result.Status == HttpStatusCode.Conflict));
        }
    }

    // ---------- GET /dispatches ----------

    [Fact]
    public async Task Dispatches_list_only_deliveries_and_can_be_filtered()
    {
        foreach (var status in new[] { "AVAILABLE", "CLAIMED", "ASSIGNED", "PICKED_UP", "DELIVERED", "EXPIRED", "CANCELLED" })
            await app.AddSurplusAsync(status);

        Assert.Equal(4, await CountAsync("/dispatches"));
        Assert.Equal(1, await CountAsync("/dispatches?status=CLAIMED"));
        AssertError(await _volunteer.CallAsync("GET", "/dispatches?status=AVAILABLE"),
            HttpStatusCode.BadRequest, "VALIDATION_ERROR");
    }

    [Fact]
    public async Task Volunteers_do_not_see_self_collected_batches()
    {
        var id = await app.AddSurplusAsync();
        await _charity.CallAsync("POST", $"/surplus/{id}/claim", """{"requestDelivery":false}""");

        Assert.Equal(0, await CountAsync("/dispatches", _volunteer));
        Assert.Equal(1, await CountAsync("/dispatches", _charity));
        Assert.Equal(1, await CountAsync("/dispatches", _staff));
    }

    // ---------- Helpers ----------

    /// <summary>Posts a valid batch, after the test has changed what it wants to.</summary>
    private Task<ApiResult> PostAsync(Action<JsonObject>? change = null, HttpClient? client = null)
    {
        var body = new JsonObject
        {
            ["title"] = "Rice",
            ["foodType"] = "Cooked",
            ["portions"] = 10,
            ["tags"] = new JsonArray("halal"),
            ["pickupPoint"] = "Gate A",
            ["pickupDeadline"] = "2099-01-01T00:00:00Z",
        };
        change?.Invoke(body);
        return (client ?? _staff).CallAsync("POST", "/surplus", body.ToJsonString());
    }

    private static Task<ApiResult> EditAsync(HttpClient client, string id, string body) =>
        client.CallAsync("PATCH", $"/surplus/{id}", body);

    private static string? Text(ApiResult result, string field) => result.Body.GetProperty(field).GetString();

    /// <summary>Checks that "count" matches the list, and returns it.</summary>
    private async Task<int> CountAsync(string url, HttpClient? client = null)
    {
        var result = await (client ?? _admin).CallAsync("GET", url);
        Assert.Equal(HttpStatusCode.OK, result.Status);
        var count = result.Body.GetProperty("count").GetInt32();
        Assert.Equal(count, result.Body.GetProperty("items").GetArrayLength());
        return count;
    }

    private async Task<DateTime> UpdatedAtAsync(string id)
    {
        await using var connection = await app.Db.OpenAsync();
        return await connection.ExecuteScalarAsync<DateTime>(
            "SELECT updated_at FROM surplus WHERE surplus_id = @id", new { id });
    }
}
