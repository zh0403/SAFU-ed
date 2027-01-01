using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Lambda.Core;
using SafuEd.Lambdas.Shared;

namespace SafuEd.Lambdas;

/// <summary>Runs every minute to expire surplus that nobody claimed before its deadline.</summary>
public class ExpireSurplus(IAmazonDynamoDB database, TimeProvider clock)
{
    public ExpireSurplus() : this(new AmazonDynamoDBClient(), TimeProvider.System) { }

    public async Task<int> Handle(ILambdaContext context)
    {
        var now = SurplusRules.FormatTime(clock.GetUtcNow());
        var overdue = await FindOverdue(now);
        var expired = 0;
        foreach (var surplusId in overdue)
            if (await ExpireItem(surplusId, now)) expired++;

        context.Logger.LogInformation($"Expired {expired} of {overdue.Count} overdue items");
        return expired;
    }

    /// <summary>Finds every AVAILABLE item whose deadline has passed.</summary>
    private async Task<List<string>> FindOverdue(string now)
    {
        var ids = new List<string>();
        Dictionary<string, AttributeValue>? nextPage = null;
        do
        {
            var page = await database.QueryAsync(new QueryRequest
            {
                TableName = Settings.Get("SURPLUS_TABLE"),
                IndexName = "StatusIndex",
                KeyConditionExpression = "#status = :available AND pickupDeadline <= :now",
                // "status" is a reserved word in DynamoDB, so it needs a placeholder.
                ExpressionAttributeNames = new() { ["#status"] = "status" },
                ExpressionAttributeValues = new() { [":available"] = new("AVAILABLE"), [":now"] = new(now) },
                ExclusiveStartKey = nextPage,
            });
            ids.AddRange((page.Items ?? []).Select(item => item["surplusId"].S));
            nextPage = page.LastEvaluatedKey;
        } while (nextPage is { Count: > 0 });
        return ids;
    }

    /// <summary>Expires one item. Returns false if it was claimed or edited in the meantime.</summary>
    public async Task<bool> ExpireItem(string surplusId, string now)
    {
        try
        {
            await database.UpdateItemAsync(new UpdateItemRequest
            {
                TableName = Settings.Get("SURPLUS_TABLE"),
                Key = new() { ["surplusId"] = new(surplusId) },
                UpdateExpression = "SET #status = :expired, updatedAt = :now",
                // DynamoDB checks this as part of the write, so a claim cannot be overwritten.
                ConditionExpression = "#status = :available AND pickupDeadline <= :now",
                ExpressionAttributeNames = new() { ["#status"] = "status" },
                ExpressionAttributeValues = new()
                {
                    [":expired"] = new("EXPIRED"),
                    [":available"] = new("AVAILABLE"),
                    [":now"] = new(now),
                },
            });
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }
}
