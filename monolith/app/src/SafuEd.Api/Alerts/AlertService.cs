using System.Text.Json;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Dapper;
using SafuEd.Api.Common;
using SafuEd.Api.Data;
using SafuEd.Api.Surplus;
using SubscriptionNotFound = Amazon.SimpleNotificationService.Model.NotFoundException;

namespace SafuEd.Api.Alerts;

/// <summary>
/// Email alerts through one SNS topic. Each subscriber has a filter on food tags, so SNS
/// itself decides who gets each email. It behaves like the serverless AlertPreferences.
/// </summary>
public class AlertService(
    Db db, IAmazonSimpleNotificationService sns, IConfiguration config, ILogger<AlertService> logger)
{
    /// <summary>The longest that a request waits for SNS to accept an alert.</summary>
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(2);

    private string? TopicArn => config["SNS_TOPIC_ARN"];

    // ---------- Sending ----------

    /// <summary>Emails subscribers that food is available. It never throws: food matters more than email.</summary>
    public async Task AnnounceAsync(SurplusItem item)
    {
        if (string.IsNullOrEmpty(TopicArn))
        {
            logger.LogWarning("SNS_TOPIC_ARN is not set, so no alert was sent");
            return;
        }
        try
        {
            await sns.PublishAsync(new PublishRequest
            {
                TopicArn = TopicArn,
                // Fixed text, because SNS rejects subjects with emoji or line breaks.
                Subject = "New surplus food available",
                Message = $"""
                    {item.Title}

                    Portions: {item.Portions}
                    School: {item.SchoolName}
                    Pickup point: {item.PickupPoint}
                    Collect before: {item.PickupDeadline:yyyy-MM-dd'T'HH:mm:ss'Z'} (UTC)
                    """,
                MessageAttributes = TagsAttribute(item.Tags),
            }).WaitAsync(MaxWait);
        }
        catch (Exception error)
        {
            logger.LogError(error, "Could not send the alert for {SurplusId}", item.SurplusId);
        }
    }

    /// <summary>SNS compares this with each subscriber's filter. It rejects an empty list, so leave that out.</summary>
    private static Dictionary<string, MessageAttributeValue> TagsAttribute(List<string> tags) =>
        tags.Count == 0 ? [] : new()
        {
            ["tags"] = new() { DataType = "String.Array", StringValue = JsonSerializer.Serialize(tags) },
        };

    // ---------- Preferences ----------

    private record Saved(string Email, string? SubscriptionArn);

    public async Task TurnOnAsync(string userId, string email, List<string> tags)
    {
        var saved = await FindAsync(userId);
        var sameEmail = saved?.Email == email;

        // Reuse the old subscription if we can, so the user need not confirm their email again.
        var canReuse = sameEmail && saved!.SubscriptionArn is not null;
        var arn = canReuse && await UpdateFilterAsync(saved!.SubscriptionArn!, tags)
            ? saved.SubscriptionArn!
            : await SubscribeAsync(email, tags);
        await SaveAsync(userId, email, tags, enabled: true, arn);

        // Last, so that a rejected new address leaves the old subscription working.
        if (!sameEmail && saved?.SubscriptionArn is not null) await UnsubscribeAsync(saved.SubscriptionArn);
    }

    public async Task TurnOffAsync(string userId, string email, List<string> tags)
    {
        var saved = await FindAsync(userId);
        // Keep the ARN of an unconfirmed subscription. The user could still confirm it
        // later, and then we need the ARN to change or remove it.
        var stillExists = saved?.SubscriptionArn is not null && !await UnsubscribeAsync(saved.SubscriptionArn);
        await SaveAsync(userId, stillExists ? saved!.Email : email, tags, enabled: false,
            stillExists ? saved!.SubscriptionArn : null);
    }

    private async Task<Saved?> FindAsync(string userId)
    {
        await using var connection = await db.OpenAsync();
        return await connection.QuerySingleOrDefaultAsync<Saved>(
            "SELECT email, subscription_arn FROM alert_preferences WHERE user_id = @userId", new { userId });
    }

    private async Task SaveAsync(string userId, string email, List<string> tags, bool enabled, string? arn)
    {
        await using var connection = await db.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO alert_preferences (user_id, email, tags, enabled, subscription_arn)
            VALUES (@userId, @email, @tagsJson, @enabled, @arn)
            ON DUPLICATE KEY UPDATE
                email = @email, tags = @tagsJson, enabled = @enabled, subscription_arn = @arn
            """, new { userId, email, tagsJson = JsonSerializer.Serialize(tags), enabled, arn });
    }

    // ---------- SNS subscriptions ----------

    /// <summary>For example {"tags":["halal","vegan"]}: send alerts with ANY of these tags. {} means all alerts.</summary>
    private static string FilterPolicy(List<string> tags) =>
        tags.Count == 0 ? "{}" : JsonSerializer.Serialize(new { tags });

    /// <summary>Subscribes the address. AWS then emails it a link that the user must click.</summary>
    private async Task<string> SubscribeAsync(string email, List<string> tags)
    {
        if (string.IsNullOrEmpty(TopicArn))
            throw new InvalidOperationException("Set the SNS_TOPIC_ARN environment variable");
        try
        {
            var response = await sns.SubscribeAsync(new SubscribeRequest
            {
                TopicArn = TopicArn,
                Protocol = "email",
                Endpoint = email,
                ReturnSubscriptionArn = true,
                Attributes = tags.Count == 0 ? [] : new() { ["FilterPolicy"] = FilterPolicy(tags) },
            });
            return response.SubscriptionArn;
        }
        catch (InvalidParameterException)
        {
            throw ApiException.Validation("This email is invalid or already has alerts with different tags");
        }
    }

    /// <summary>Changes the tag filter. Returns false if the subscription no longer exists.</summary>
    private async Task<bool> UpdateFilterAsync(string arn, List<string> tags)
    {
        try
        {
            await sns.SetSubscriptionAttributesAsync(new SetSubscriptionAttributesRequest
            {
                SubscriptionArn = arn,
                AttributeName = "FilterPolicy",
                AttributeValue = FilterPolicy(tags),
            });
            return true;
        }
        catch (SubscriptionNotFound)
        {
            return false; // The user may have used the unsubscribe link in an email.
        }
    }

    /// <summary>Returns false if SNS refuses, because the address was never confirmed.</summary>
    private async Task<bool> UnsubscribeAsync(string arn)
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
