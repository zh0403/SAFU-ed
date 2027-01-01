using System.Text.Json;
using Amazon.Lambda.Core;
using Amazon.Lambda.DynamoDBEvents;
using Amazon.SimpleNotificationService;
using SafuEd.Lambdas.Shared;

namespace SafuEd.Lambdas;

/// <summary>Turns changes in the surplus table into events on the surplus-events topic.</summary>
public class StreamRouter(IAmazonSimpleNotificationService sns)
{
    public StreamRouter() : this(new AmazonSimpleNotificationServiceClient()) { }

    public async Task<StreamsEventResponse> Handle(DynamoDBEvent input, ILambdaContext context)
    {
        foreach (var record in input.Records)
        {
            try
            {
                var message = BuildMessage(record);
                if (message is null) continue;
                await sns.PublishAsync(new() { TopicArn = Settings.Get("EVENTS_TOPIC_ARN"), Message = message });
                context.Logger.LogInformation($"Published event {record.EventID}");
            }
            catch (Exception error)
            {
                context.Logger.LogError($"Could not route stream record {record.EventID}: {error}");
                // Lambda retries from this record onwards, which keeps changes in order.
                return new() { BatchItemFailures = [new() { ItemIdentifier = record.Dynamodb.SequenceNumber }] };
            }
        }
        return new() { BatchItemFailures = [] };
    }

    /// <summary>Returns the event for a new item or a status change, otherwise null.</summary>
    private static string? BuildMessage(DynamoDBEvent.DynamodbStreamRecord record)
    {
        if (record.EventName == "REMOVE") return null;
        var item = SurplusItem.FromJson(record.Dynamodb.NewImage.ToJson());
        var isNew = record.EventName == "INSERT";
        if (!isNew && record.Dynamodb.OldImage["status"].S == item.Status) return null;

        var message = JsonSerializer.SerializeToNode(new SurplusEvent(
            record.EventID,
            isNew ? "SURPLUS_CREATED" : "SURPLUS_STATUS_CHANGED",
            item.UpdatedAt,
            item), Api.Json)!;
        // The QR token proves who may collect the food, so it must not be broadcast.
        message["surplus"]!.AsObject().Remove("pickupQrToken");
        return message.ToJsonString();
    }
}
