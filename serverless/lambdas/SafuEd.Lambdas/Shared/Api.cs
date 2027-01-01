using System.Text.Json;
using Amazon.Lambda.APIGatewayEvents;

namespace SafuEd.Lambdas.Shared;

/// <summary>An error to send back to the caller.</summary>
public class ApiException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>Request and response helpers for functions behind API Gateway.</summary>
public static class Api
{
    /// <summary>The contract's JSON style: camelCase names.</summary>
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static APIGatewayProxyResponse Respond(int status, object body) => new()
    {
        StatusCode = status,
        Headers = new Dictionary<string, string>
        {
            ["Content-Type"] = "application/json",
            // The website is on S3, which is a different origin from the API.
            ["Access-Control-Allow-Origin"] = "*",
        },
        Body = JsonSerializer.Serialize(body, Json),
    };

    public static APIGatewayProxyResponse Error(ApiException error) => Respond(error.Status, new
    {
        Error = new { error.Code, error.Message, Timestamp = SurplusRules.FormatTime(DateTimeOffset.UtcNow) },
    });

    public static ApiException Invalid(string message) => new(400, "VALIDATION_ERROR", message);

    /// <summary>Returns the caller's token claims if they have one of the given roles.</summary>
    public static IDictionary<string, string> RequireRole(APIGatewayProxyRequest request, params string[] roles)
    {
        var claims = request.RequestContext?.Authorizer?.Claims;
        if (claims is null || claims.Count == 0)
            throw new ApiException(401, "UNAUTHORIZED", "Sign in to continue");

        // API Gateway passes a user's groups as one comma-separated text value.
        var groups = claims.TryGetValue("cognito:groups", out var value) ? value.Split(',') : [];
        if (!groups.Intersect(roles).Any())
            throw new ApiException(403, "FORBIDDEN", "Your role cannot do this");
        return claims;
    }

    public static T ParseBody<T>(APIGatewayProxyRequest request) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(request.Body ?? "", Json)
                ?? throw Invalid("Request body must be a JSON object");
        }
        catch (JsonException error)
        {
            // error.Path names the field with the wrong type, such as $.portions.
            throw Invalid($"Request body is not valid JSON or has a wrong value at {error.Path ?? "$"}");
        }
    }
}
