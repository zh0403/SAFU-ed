using System.Text.Json.Nodes;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Rekognition;
using Amazon.Rekognition.Model;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using static SafuEd.Lambdas.Tests.TestEvents;

namespace SafuEd.Lambdas.Tests;

public class PostSurplusTests : DatabaseTest
{
    private readonly IAmazonRekognition rekognition = Substitute.For<IAmazonRekognition>();

    // The test clock reads 2027-01-02T06:00:00Z.
    private static JsonObject Valid() => new()
    {
        ["title"] = "Chicken rice",
        ["foodType"] = "Cooked meal",
        ["portions"] = 20,
        ["tags"] = new JsonArray("Halal"),
        ["pickupPoint"] = "Canteen A",
        ["pickupDeadline"] = "2027-01-02T08:00:00Z",
    };

    private Task<APIGatewayProxyResponse> Post(JsonObject body, string role = "CanteenStaff") =>
        new PostSurplus(Database, rekognition, new TestClock()).Handle(ApiRequest(body.ToJsonString(), role), Context);

    [Fact]
    public async Task CreatesAvailableItem()
    {
        var response = await Post(Valid());
        var item = Body(response);
        Assert.Equal(201, response.StatusCode);
        Assert.Equal("AVAILABLE", (string)item["status"]!);
        Assert.Equal("school-1", (string)item["schoolId"]!);
        Assert.Equal("Test School", (string)item["schoolName"]!);
        Assert.Equal("user-1", (string)item["createdBy"]!);
        Assert.Equal("halal", (string)item["tags"]!.AsArray().Single()!);
        Assert.Equal("2027-01-02T06:00:00Z", (string)item["createdAt"]!);
        Assert.Equal("2027-01-02T06:00:00Z", (string)item["updatedAt"]!);
        Assert.Equal((string)item["surplusId"]!, (await Rows("safu-surplus")).Single()["surplusId"].S);
    }

    [Fact]
    public async Task EmptyFieldsAreNullInTheResponseButNotStored()
    {
        var item = Body(await Post(Valid()));
        Assert.True(item.ContainsKey("claimedByOrgId"));
        Assert.Null(item["claimedByOrgId"]);
        Assert.DoesNotContain("claimedByOrgId", (await Rows("safu-surplus")).Single().Keys);
    }

    [Fact]
    public async Task TagsAreOptional()
    {
        var body = Valid();
        body.Remove("tags");
        var response = await Post(body);
        Assert.Equal(201, response.StatusCode);
        Assert.Empty(Body(response)["tags"]!.AsArray());
    }

    [Fact]
    public async Task StoresOffsetDeadlineAsUtc()
    {
        var body = Valid();
        body["pickupDeadline"] = "2027-01-02T16:00:00+08:00";
        await Post(body);
        Assert.Equal("2027-01-02T08:00:00Z", (await Rows("safu-surplus")).Single()["pickupDeadline"].S);
    }

    [Fact]
    public async Task OnlyCanteenStaffCanPost()
    {
        var response = await Post(Valid(), role: "CharityNGO");
        Assert.Equal(403, response.StatusCode);
        Assert.Equal("FORBIDDEN", ErrorCode(response));
        Assert.Empty(await Rows("safu-surplus"));
    }

    [Theory]
    [InlineData("title", "\"  \"")]
    [InlineData("title", null)]
    [InlineData("foodType", null)]
    [InlineData("portions", "0")]
    [InlineData("portions", "true")]
    [InlineData("portions", "\"5\"")]
    [InlineData("portions", null)]
    [InlineData("tags", "\"halal\"")]
    [InlineData("tags", "[1]")]
    [InlineData("tags", "[null]")]
    [InlineData("photoKey", "5")]
    [InlineData("pickupPoint", null)]
    [InlineData("pickupDeadline", "\"2020-01-01T00:00:00Z\"")]
    [InlineData("pickupDeadline", "\"0027-01-02T08:00:00Z\"")]
    [InlineData("pickupDeadline", "\"2027-01-02T08:00:00\"")]
    [InlineData("pickupDeadline", "5")]
    [InlineData("pickupDeadline", null)]
    public async Task RejectsInvalidInput(string field, string? json)
    {
        var body = Valid();
        if (json is null) body.Remove(field);
        else body[field] = JsonNode.Parse(json);

        var response = await Post(body);
        Assert.Equal(400, response.StatusCode);
        Assert.Equal("VALIDATION_ERROR", ErrorCode(response));
        Assert.Empty(await Rows("safu-surplus"));
    }

    [Fact]
    public async Task SavesPhotoLabels()
    {
        rekognition.DetectLabelsAsync(Arg.Is<DetectLabelsRequest>(request =>
                request.Image.S3Object.Bucket == "photo-bucket" && request.Image.S3Object.Name == "photos/1.jpg"
                && request.MaxLabels == 10 && request.MinConfidence == 70), Arg.Any<CancellationToken>())
            .Returns(new DetectLabelsResponse { Labels = [new() { Name = "Rice" }, new() { Name = "Food" }] });
        var body = Valid();
        body["photoKey"] = "photos/1.jpg";
        await Post(body);
        var stored = (await Rows("safu-surplus")).Single();
        Assert.Equal(["Rice", "Food"], stored["aiLabels"].L.Select(label => label.S));
        Assert.Equal("photos/1.jpg", stored["photoKey"].S);
    }

    [Fact]
    public async Task PhotoCheckFailureStillSavesThePost()
    {
        rekognition.DetectLabelsAsync(Arg.Any<DetectLabelsRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TaskCanceledException("timed out"));
        var body = Valid();
        body["photoKey"] = "photos/1.jpg";
        var response = await Post(body);
        Assert.Equal(201, response.StatusCode);
        Assert.Empty(Body(response)["aiLabels"]!.AsArray());
    }

    [Fact]
    public void PhotoCheckGivesUpBeforeTheLambdaTimesOut()
    {
        Assert.Equal(TimeSpan.FromSeconds(6), PostSurplus.PhotoCheckLimits.Timeout);
        Assert.Equal(0, PostSurplus.PhotoCheckLimits.MaxErrorRetry);
    }
}
