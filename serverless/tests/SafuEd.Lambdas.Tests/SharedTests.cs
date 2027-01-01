using Amazon.DynamoDBv2.DocumentModel;
using Amazon.Lambda.APIGatewayEvents;
using SafuEd.Lambdas.Shared;
using static SafuEd.Lambdas.Tests.TestEvents;

namespace SafuEd.Lambdas.Tests;

public class SharedTests
{
    private record Example(string? Name);

    [Theory]
    [InlineData("2027-01-02T13:30:00+08:00", "2027-01-02T05:30:00Z")]
    [InlineData("2027-01-02T05:30:00.123Z", "2027-01-02T05:30:00Z")]
    [InlineData("2027-01-02T05:30Z", "2027-01-02T05:30:00Z")]
    [InlineData("0027-01-02T05:30:00Z", "0027-01-02T05:30:00Z")]
    public void ConvertsTimesToUtc(string input, string expected) =>
        Assert.Equal(expected, SurplusRules.ToUtc(input));

    [Theory]
    [InlineData(null)]
    [InlineData("tomorrow")]
    [InlineData("2027-01-02")]
    [InlineData("2027-01-02T13:30:00")]
    [InlineData("2027-13-45T13:30:00Z")]
    public void RejectsUnclearTimes(string? input) => Assert.Null(SurplusRules.ToUtc(input));

    [Fact]
    public void NormalisesTags() =>
        Assert.Equal(["halal", "rice"], SurplusRules.NormaliseTags([" Halal ", "halal", "", "Rice"]));

    [Fact]
    public void RequireRoleAcceptsAnyOfTheUsersGroups()
    {
        var claims = Api.RequireRole(ApiRequest("{}", "Volunteer,CanteenStaff"), "CanteenStaff");
        Assert.Equal("user-1", claims["sub"]);
    }

    [Fact]
    public void RequireRoleRejectsOtherRoles()
    {
        var error = Assert.Throws<ApiException>(
            () => Api.RequireRole(ApiRequest("{}", "Volunteer"), "CanteenStaff"));
        Assert.Equal((403, "FORBIDDEN"), (error.Status, error.Code));
    }

    [Fact]
    public void MissingSignInIs401()
    {
        var error = Assert.Throws<ApiException>(
            () => Api.RequireRole(new APIGatewayProxyRequest(), "CanteenStaff"));
        Assert.Equal((401, "UNAUTHORIZED"), (error.Status, error.Code));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    public void BodyMustBeAnObject(string? body)
    {
        var error = Assert.Throws<ApiException>(
            () => Api.ParseBody<Example>(new APIGatewayProxyRequest { Body = body }));
        Assert.Equal((400, "VALIDATION_ERROR"), (error.Status, error.Code));
    }

    [Fact]
    public void ErrorsMatchTheContract()
    {
        var response = Api.Error(new ApiException(403, "FORBIDDEN", "No access"));
        var error = Body(response)["error"]!;
        Assert.Equal(403, response.StatusCode);
        Assert.Equal("*", response.Headers["Access-Control-Allow-Origin"]);
        Assert.Equal("FORBIDDEN", (string)error["code"]!);
        Assert.Equal("No access", (string)error["message"]!);
        Assert.EndsWith("Z", (string)error["timestamp"]!);
    }

    [Fact]
    public void ItemSurvivesSavingAndLoading()
    {
        var item = new SurplusItem
        {
            SurplusId = "s1", Status = "AVAILABLE", UpdatedAt = "2027-01-02T05:30:00Z",
            Title = "Nasi 🍛", Portions = 20, Tags = ["halal"], AiLabels = [],
        };
        var saved = item.ToAttributes();
        Assert.Equal("20", saved["portions"].N);
        Assert.Equal("halal", saved["tags"].L.Single().S);
        Assert.DoesNotContain("claimedByOrgId", saved.Keys);

        var loaded = SurplusItem.FromAttributes(saved);
        Assert.Equal(Document.FromAttributeMap(saved).ToJson(), Document.FromAttributeMap(loaded.ToAttributes()).ToJson());
        Assert.Equal(item.Title, loaded.Title);
    }
}
