using System.Text;
using System.Text.Json;
using Amazon.ApiGatewayManagementApi;
using Amazon.ApiGatewayManagementApi.Model;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Lambda.Core;
using Amazon.Lambda.SQSEvents;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using SafuEd.Lambdas.Shared;

namespace SafuEd.Lambdas;

/// <summary>Sends queued surplus events to connected browsers and email subscribers.</summary>
public class NotifyOrganisations(
    IAmazonDynamoDB database,
    IAmazonSimpleNotificationService sns,
    IAmazonApiGatewayManagementApi? websocket,
    TimeProvider clock)
{
    /// <summary>Leaves time to send the email before the function's 30 second timeout.</summary>
    public static readonly TimeSpan PushTimeLimit = TimeSpan.FromSeconds(15);

    public NotifyOrganisations() : this(
        new AmazonDynamoDBClient(),
        new AmazonSimpleNotificationServiceClient(),
        CreateWebSocketClient(Environment.GetEnvironmentVariable("WS_ENDPOINT")),
        TimeProvider.System) { }

    /// <summary>Returns null when there is no WebSocket API, which turns off browser pushes.</summary>
    public static IAmazonApiGatewayManagementApi? CreateWebSocketClient(string? endpoint) =>
        string.IsNullOrEmpty(endpoint) ? null : new AmazonApiGatewayManagementApiClient(PushLimits(endpoint));

    public static AmazonApiGatewayManagementApiConfig PushLimits(string endpoint) => new()
    {
        ServiceURL = endpoint,
        Timeout = TimeSpan.FromSeconds(4),
        MaxErrorRetry = 0,
    };

    public async Task<SQSBatchResponse> Handle(SQSEvent input, ILambdaContext context)
    {
        var failures = new List<SQSBatchResponse.BatchItemFailure>();
        foreach (var record in input.Records)
        {
            try
            {
                var message = JsonSerializer.Deserialize<SurplusEvent>(record.Body, Api.Json);
                if (message?.Surplus is null) throw new JsonException("The message has no surplus item");

                // Push first: a failed push never fails the message, so a retry
                // can only mean that the email was not sent.
                await Push(record.Body, context);
                if (message.Surplus.Status == "AVAILABLE") await SendEmail(message.Surplus);
            }
            catch (Exception error)
            {
                context.Logger.LogError($"Could not process message {record.MessageId}: {error}");
                failures.Add(new() { ItemIdentifier = record.MessageId });
            }
        }
        // SQS retries only these messages, then moves them to the DLQ.
        return new SQSBatchResponse(failures);
    }

    private async Task Push(string message, ILambdaContext context)
    {
        if (websocket is null) return;
        var data = Encoding.UTF8.GetBytes(message);
        var started = clock.GetTimestamp();
        await foreach (var connectionId in OpenConnections())
        {
            if (clock.GetElapsedTime(started) > PushTimeLimit)
            {
                context.Logger.LogWarning("Push time limit reached, skipping the remaining connections");
                return;
            }
            try
            {
                await websocket.PostToConnectionAsync(new() { ConnectionId = connectionId, Data = new MemoryStream(data) });
            }
            catch (GoneException)
            {
                // The browser closed without telling us.
                await database.DeleteItemAsync(Settings.Get("CONNECTIONS_TABLE"), Key(connectionId));
            }
            catch (Exception error)
            {
                context.Logger.LogWarning($"Push to {connectionId} failed: {error.Message}");
            }
        }
    }

    private static Dictionary<string, AttributeValue> Key(string connectionId) =>
        new() { ["connectionId"] = new(connectionId) };

    /// <summary>Lists every connection. DynamoDB returns large tables one page at a time.</summary>
    private async IAsyncEnumerable<string> OpenConnections()
    {
        var request = new ScanRequest(Settings.Get("CONNECTIONS_TABLE"));
        do
        {
            var page = await database.ScanAsync(request);
            foreach (var row in page.Items ?? []) yield return row["connectionId"].S;
            request = new ScanRequest(request.TableName) { ExclusiveStartKey = page.LastEvaluatedKey };
        } while (request.ExclusiveStartKey is { Count: > 0 });
    }

    /// <summary>Publishes an alert. SNS emails the subscribers whose tag filter matches.</summary>
    private Task SendEmail(SurplusItem item)
    {
        var request = new PublishRequest
        {
            TopicArn = Settings.Get("ALERTS_TOPIC_ARN"),
            // Fixed text, because SNS rejects subjects with emoji or line breaks.
            Subject = "New surplus food available",
            Message = $"""
                {item.Title}

                Portions: {item.Portions}
                School: {item.SchoolName}
                Pickup point: {item.PickupPoint}
                Collect before: {item.PickupDeadline} (UTC)
                """,
            MessageAttributes = [],
        };
        if (item.Tags.Count > 0)
        {
            request.MessageAttributes["tags"] = new()
            {
                DataType = "String.Array",
                StringValue = JsonSerializer.Serialize(item.Tags),
            };
        }
        return sns.PublishAsync(request);
    }
}
