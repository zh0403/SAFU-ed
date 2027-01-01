using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SafuEd.Api.Common;
using SafuEd.Api.Shell;
using SafuEd.Api.Surplus;

namespace SafuEd.Api.Alerts;

public record AlertPreferencesRequest(string? Email, List<string?>? Tags, bool? Enabled);
public record AlertPreferencesResponse(bool Subscribed, string Email, List<string> Tags);

[ApiController]
[Route("users/me/alert-preferences")]
[Authorize(Roles = "CharityNGO,SchoolAdmin")]
public class AlertsController(AlertService alerts, CurrentUser user) : ControllerBase
{
    [HttpPut]
    public async Task<AlertPreferencesResponse> Save(AlertPreferencesRequest request)
    {
        var email = request.Email?.Trim();
        if (email is not { Length: > 0 and <= 255 } || !new EmailAddressAttribute().IsValid(email))
            throw ApiException.Validation("email must be a valid address");
        if (request.Tags is null || request.Tags.Contains(null))
            throw ApiException.Validation("tags must be a list of text values");
        if (request.Enabled is not { } enabled)
            throw ApiException.Validation("enabled must be true or false");

        var tags = SurplusItem.CleanTags(request.Tags!);
        if (enabled) await alerts.TurnOnAsync(user.UserId, email, tags);
        else await alerts.TurnOffAsync(user.UserId, email, tags);
        return new AlertPreferencesResponse(enabled, email, tags);
    }
}
