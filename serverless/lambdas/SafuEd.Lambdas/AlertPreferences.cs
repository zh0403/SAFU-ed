using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using SafuEd.Lambdas.Shared;
using SubscriptionNotFound = Amazon.SimpleNotificationService.Model.NotFoundException;

namespace SafuEd.Lambdas;

/// <summary>PUT /users/me/alert-preferences: manages a user's surplus email alerts.</summary>
public class AlertPreferences(IAmazonDynamoDB database, IAmazonSimpleNotificationService sns)
{
    public AlertPreferences() : this(new AmazonDynamoDBClient(), new AmazonSimpleNotificationServiceClient()) { }

    public record Request(string? Email, List<string?>? Tags, bool? Enabled);

    public async Task<APIGatewayProxyResponse> Handle(APIGatewayProxyRequest request, ILambdaContext context)
    {
        try
        {
            var userId = Api.RequireRole(request, "CharityNGO", "SchoolAdmin")["sub"];
            var body = Api.ParseBody<Request>(request);
            // SNS checks the address properly, so this only catches obvious mistakes.
            if (body.Email is null || !body.Email.Contains('@')) throw Api.Invalid("email must be a valid address");
            if (body.Tags is null || body.Tags.Contains(null)) throw Api.Invalid("tags must be a list of text values");
            if (body.Enabled is not { } enabled) throw Api.Invalid("enabled must be true or false");

            var email = body.Email.Trim();
            var tags = SurplusRules.NormaliseTags(body.Tags!);
            if (enabled) await TurnOn(userId, email, tags);
            else await TurnOff(userId);
            return Api.Respond(200, new { Subscribed = enabled, Email = email, Tags = tags });
        }
        catch (ApiException error)
        {
            return Api.Error(error);
        }
    }

    private async Task TurnOn(string userId, string email, List<string> tags)
    {
        var saved = await FindSaved(userId);
        var sameEmail = saved?.Email == email;
        // Subscribing again changes nothing for an active subscription, but it revives
        // one that the user ended with an email's unsubscribe link. SNS rejects it if
        // the filter differs from the saved one, so the filter is updated first.
        if (sameEmail) await UpdateFilter(saved!.Arn, tags);
        var arn = await Subscribe(email, tags);

        await database.PutItemAsync(Settings.Get("ALERT_PREFERENCES_TABLE"), new()
        {
            ["userId"] = new(userId),
            ["email"] = new(email),
            ["tags"] = new() { L = [.. tags.Select(tag => new AttributeValue(tag))] },
            ["subscriptionArn"] = new(arn),
        });
        // Last, so that a rejected new address leaves the old subscription working.
        if (saved is not null && !sameEmail) await Unsubscribe(saved.Arn);
    }

    private async Task TurnOff(string userId)
    {
        var saved = await FindSaved(userId);
        // Keep the record of an unconfirmed subscription. The user could still
        // confirm it later, and we need its ARN to change or remove it then.
        if (saved is not null && await Unsubscribe(saved.Arn))
            await database.DeleteItemAsync(Settings.Get("ALERT_PREFERENCES_TABLE"), Key(userId));
    }

    private record SavedSubscription(string Email, string Arn);

    private async Task<SavedSubscription?> FindSaved(string userId)
    {
        var row = (await database.GetItemAsync(Settings.Get("ALERT_PREFERENCES_TABLE"), Key(userId))).Item;
        return row is { Count: > 0 } ? new(row["email"].S, row["subscriptionArn"].S) : null;
    }

    private static Dictionary<string, AttributeValue> Key(string userId) => new() { ["userId"] = new(userId) };

    private static string FilterPolicy(List<string> tags) =>
        tags.Count > 0 ? JsonSerializer.Serialize(new { tags }) : "{}";

    /// <summary>Subscribes the address. SNS emails a new subscriber a confirmation link.</summary>
    private async Task<string> Subscribe(string email, List<string> tags)
    {
        try
        {
            var result = await sns.SubscribeAsync(new SubscribeRequest
            {
                TopicArn = Settings.Get("ALERTS_TOPIC_ARN"),
                Protocol = "email",
                Endpoint = email,
                ReturnSubscriptionArn = true,
                Attributes = tags.Count > 0 ? new() { ["FilterPolicy"] = FilterPolicy(tags) } : [],
            });
            return result.SubscriptionArn;
        }
        catch (InvalidParameterException)
        {
            throw Api.Invalid("This email is invalid or already has alerts with different tags");
        }
    }

    /// <summary>Changes the tag filter of an existing subscription.</summary>
    private async Task UpdateFilter(string arn, List<string> tags)
    {
        try
        {
            await sns.SetSubscriptionAttributesAsync(new SetSubscriptionAttributesRequest
            {
                SubscriptionArn = arn,
                AttributeName = "FilterPolicy",
                AttributeValue = FilterPolicy(tags),
            });
        }
        catch (SubscriptionNotFound)
        {
            // SNS has removed it completely, so there is no filter to change.
        }
    }

    /// <summary>Returns false if SNS refuses because the address was never confirmed.</summary>
    private async Task<bool> Unsubscribe(string arn)
    {
        try
        {
            await sns.UnsubscribeAsync(new UnsubscribeRequest { SubscriptionArn = arn });
            return true;
        }
        catch (SubscriptionNotFound)
        {
            return true;
        }
        catch (InvalidParameterException)
        {
            return false;
        }
    }
}
