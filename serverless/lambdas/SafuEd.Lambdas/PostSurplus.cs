using Amazon.DynamoDBv2;
using Amazon.Lambda.APIGatewayEvents;
using Amazon.Lambda.Core;
using Amazon.Lambda.Serialization.SystemTextJson;
using Amazon.Rekognition;
using Amazon.Rekognition.Model;
using SafuEd.Lambdas.Shared;

// Tells Lambda how to turn JSON events into C# objects, for every function here.
[assembly: LambdaSerializer(typeof(DefaultLambdaJsonSerializer))]

namespace SafuEd.Lambdas;

/// <summary>POST /surplus: canteen staff post a new batch of surplus food.</summary>
public class PostSurplus(IAmazonDynamoDB database, IAmazonRekognition rekognition, TimeProvider clock)
{
    /// <summary>Gives up on a slow photo check before the function's own timeout.</summary>
    public static readonly AmazonRekognitionConfig PhotoCheckLimits = new()
    {
        Timeout = TimeSpan.FromSeconds(6),
        MaxErrorRetry = 0,
    };

    // Lambda uses this constructor. Tests use the one above to pass in fakes.
    public PostSurplus()
        : this(new AmazonDynamoDBClient(), new AmazonRekognitionClient(PhotoCheckLimits), TimeProvider.System) { }

    public record Request(
        string? Title, string? FoodType, int? Portions, List<string?>? Tags,
        string? PickupPoint, string? PickupDeadline, string? PhotoKey);

    public async Task<APIGatewayProxyResponse> Handle(APIGatewayProxyRequest request, ILambdaContext context)
    {
        try
        {
            var claims = Api.RequireRole(request, "CanteenStaff");
            var now = SurplusRules.FormatTime(clock.GetUtcNow());
            var item = Validate(Api.ParseBody<Request>(request), now) with
            {
                SchoolId = claims["custom:orgId"],
                SchoolName = claims["custom:orgName"],
                CreatedBy = claims["sub"],
            };
            item = item with { AiLabels = await DetectLabels(item.PhotoKey, context) };

            await database.PutItemAsync(Settings.Get("SURPLUS_TABLE"), item.ToAttributes());
            context.Logger.LogInformation($"Created surplus {item.SurplusId}");
            return Api.Respond(201, item);
        }
        catch (ApiException error)
        {
            return Api.Error(error);
        }
    }

    private static SurplusItem Validate(Request body, string now)
    {
        if (body.Portions is not >= 1) throw Api.Invalid("portions must be a whole number of at least 1");
        var tags = body.Tags ?? [];
        if (tags.Contains(null)) throw Api.Invalid("tags must be a list of text values");
        var deadline = SurplusRules.ToUtc(body.PickupDeadline)
            ?? throw Api.Invalid("pickupDeadline must be a date and time with a timezone");
        if (string.CompareOrdinal(deadline, now) <= 0) throw Api.Invalid("pickupDeadline must be in the future");

        return new SurplusItem
        {
            SurplusId = Guid.NewGuid().ToString(),
            Status = "AVAILABLE",
            CreatedAt = now,
            UpdatedAt = now,
            Title = RequireText(body.Title, "title"),
            FoodType = RequireText(body.FoodType, "foodType"),
            Portions = body.Portions.Value,
            Tags = SurplusRules.NormaliseTags(tags!),
            PickupPoint = RequireText(body.PickupPoint, "pickupPoint"),
            PickupDeadline = deadline,
            PhotoKey = string.IsNullOrEmpty(body.PhotoKey) ? null : body.PhotoKey,
        };
    }

    private static string RequireText(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw Api.Invalid($"{name} is required") : value.Trim();

    /// <summary>Asks Rekognition what is in the photo. A failure never blocks the post.</summary>
    private async Task<List<string>> DetectLabels(string? photoKey, ILambdaContext context)
    {
        if (photoKey is null) return [];
        try
        {
            var result = await rekognition.DetectLabelsAsync(new DetectLabelsRequest
            {
                Image = new Image { S3Object = new S3Object { Bucket = Settings.Get("S3_PHOTO_BUCKET"), Name = photoKey } },
                MaxLabels = 10,
                MinConfidence = 70,
            });
            return [.. (result.Labels ?? []).Select(label => label.Name)];
        }
        catch (Exception error)
        {
            context.Logger.LogError($"Photo check failed for {photoKey}: {error}");
            return [];
        }
    }
}
