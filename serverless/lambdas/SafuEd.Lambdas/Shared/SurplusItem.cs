using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2.DocumentModel;
using Amazon.DynamoDBv2.Model;

namespace SafuEd.Lambdas.Shared;

/// <summary>A batch of surplus food: the SurplusItem in docs/openapi.yaml.</summary>
public record SurplusItem
{
    public required string SurplusId { get; init; }
    public required string Status { get; init; }
    public required string UpdatedAt { get; init; }
    public string CreatedAt { get; init; } = "";
    public string SchoolId { get; init; } = "";
    public string SchoolName { get; init; } = "";
    public string CreatedBy { get; init; } = "";
    public string Title { get; init; } = "";
    public string FoodType { get; init; } = "";
    public int Portions { get; init; }
    public List<string> Tags { get; init; } = [];
    public List<string> AiLabels { get; init; } = [];
    public string PickupPoint { get; init; } = "";
    public string PickupDeadline { get; init; } = "";
    public string? PhotoKey { get; init; }
    public string? PhotoUrl { get; init; }
    public string? ClaimedByOrgId { get; init; }
    public string? ClaimedByUserId { get; init; }
    public string? ClaimedAt { get; init; }
    public string? PickupQrToken { get; init; }
    public string? VolunteerId { get; init; }
    public string? AssignedAt { get; init; }
    public string? PickedUpAt { get; init; }
    public string? DeliveredAt { get; init; }

    // Empty fields are not saved, because DynamoDB rejects a null in an index
    // key such as claimedByOrgId.
    private static readonly JsonSerializerOptions StorageJson = new(Api.Json)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public Dictionary<string, AttributeValue> ToAttributes() =>
        Document.FromJson(JsonSerializer.Serialize(this, StorageJson)).ToAttributeMap();

    public static SurplusItem FromAttributes(Dictionary<string, AttributeValue> attributes) =>
        FromJson(Document.FromAttributeMap(attributes).ToJson());

    public static SurplusItem FromJson(string json) => JsonSerializer.Deserialize<SurplusItem>(json, Api.Json)!;
}

/// <summary>The message sent through SNS, SQS and WebSockets when surplus changes.</summary>
public record SurplusEvent(string EventId, string EventType, string OccurredAt, SurplusItem Surplus);
