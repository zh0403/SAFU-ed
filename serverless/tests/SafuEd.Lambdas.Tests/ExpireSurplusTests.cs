using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using NSubstitute;
using static SafuEd.Lambdas.Tests.TestEvents;

namespace SafuEd.Lambdas.Tests;

public class ExpireSurplusTests : DatabaseTest
{
    private const string Past = "2027-01-02T05:00:00Z";
    private const string Now = "2027-01-02T06:00:00Z";
    private const string Future = "2027-01-02T07:00:00Z";

    private ExpireSurplus Function(IAmazonDynamoDB? database = null) => new(database ?? Database, new TestClock());

    private Task Add(string id, string status, string deadline) => Database.PutItemAsync("safu-surplus", new()
    {
        ["surplusId"] = new(id),
        ["status"] = new(status),
        ["pickupDeadline"] = new(deadline),
        ["updatedAt"] = new("2027-01-02T04:00:00Z"),
    });

    private async Task<(string Status, string UpdatedAt)> Get(string id)
    {
        var item = (await Database.GetItemAsync("safu-surplus", new() { ["surplusId"] = new(id) })).Item;
        return (item["status"].S, item["updatedAt"].S);
    }

    [Fact]
    public async Task ExpiresOnlyOverdueAvailableItems()
    {
        await Add("overdue", "AVAILABLE", Past);
        await Add("future", "AVAILABLE", Future);
        await Add("claimed", "CLAIMED", Past);
        Assert.Equal(1, await Function().Handle(Context));
        Assert.Equal(("EXPIRED", Now), await Get("overdue"));
        Assert.Equal(("AVAILABLE", "2027-01-02T04:00:00Z"), await Get("future"));
        Assert.Equal(("CLAIMED", "2027-01-02T04:00:00Z"), await Get("claimed"));
    }

    [Fact]
    public async Task ExpiresAtExactlyTheDeadline()
    {
        await Add("s1", "AVAILABLE", Now);
        Assert.Equal(1, await Function().Handle(Context));
    }

    [Theory]
    [InlineData("CLAIMED", Past)]
    [InlineData("AVAILABLE", Future)]
    public async Task AClaimOrANewDeadlineWinsTheRace(string status, string deadline)
    {
        await Add("s1", status, deadline);
        Assert.False(await Function().ExpireItem("s1", Now));
        Assert.Equal((status, "2027-01-02T04:00:00Z"), await Get("s1"));
    }

    [Fact]
    public async Task ReadsEveryPageOfOverdueItems()
    {
        var paged = Substitute.For<IAmazonDynamoDB>();
        paged.QueryAsync(Arg.Any<QueryRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<QueryRequest>().ExclusiveStartKey is null
                ? new QueryResponse
                {
                    Items = [new() { ["surplusId"] = new("s1") }],
                    LastEvaluatedKey = new() { ["surplusId"] = new("s1") },
                }
                : new QueryResponse { Items = [new() { ["surplusId"] = new("s2") }] });
        Assert.Equal(2, await Function(paged).Handle(Context));
    }
}
