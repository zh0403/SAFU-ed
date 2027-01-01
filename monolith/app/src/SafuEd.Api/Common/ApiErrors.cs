using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using SafuEd.Api.Surplus;

namespace SafuEd.Api.Common;

/// <summary>Throw one of these anywhere to send the contract's ErrorResponse.</summary>
public class ApiException(int status, string code, string message, SurplusItem? surplus = null)
    : Exception(message)
{
    public int Status => status;

    public ErrorResponse ToResponse() =>
        new(new ErrorDetail(code, Message, surplus?.SurplusId, surplus?.Status, DateTime.UtcNow));

    public static ApiException Validation(string message) => new(400, "VALIDATION_ERROR", message);
    public static ApiException Unauthorized() => new(401, "UNAUTHORIZED", "Sign in to continue");
    public static ApiException Forbidden(string message) => new(403, "FORBIDDEN", message);
    public static ApiException NotFound(string message) => new(404, "NOT_FOUND", message);

    /// <summary>409: the batch is not in the right state for this action.</summary>
    public static ApiException Conflict(string code, string message, SurplusItem surplus) =>
        new(409, code, message, surplus);
}

public record ErrorResponse(ErrorDetail Error);

/// <summary>The two surplus fields are left out of the JSON when they do not apply.</summary>
public record ErrorDetail(
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SurplusId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CurrentStatus,
    DateTime Timestamp);

/// <summary>Turns an ApiException from any controller into its JSON response.</summary>
public class ApiExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is ApiException error)
            context.Result = new ObjectResult(error.ToResponse()) { StatusCode = error.Status };
    }
}
