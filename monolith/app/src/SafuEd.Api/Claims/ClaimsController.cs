using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SafuEd.Api.Alerts;
using SafuEd.Api.Shell;
using SafuEd.Api.Surplus;

namespace SafuEd.Api.Claims;

public record ClaimSurplusRequest(bool RequestDelivery = true);

[ApiController]
[Route("surplus/{surplusId}")]
[Authorize(Roles = "CharityNGO")]
public class ClaimsController(ClaimService claims, AlertService alerts, CurrentUser user) : ControllerBase
{
    // The body is optional. Without one, the charity gets the default: delivery.
    [HttpPost("claim")]
    public Task<SurplusItem> Claim(
        string surplusId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ClaimSurplusRequest? request) =>
        claims.ClaimAsync(surplusId, request?.RequestDelivery ?? true, user);

    [HttpPost("cancel-claim")]
    public async Task<SurplusItem> Cancel(string surplusId)
    {
        var item = await claims.CancelAsync(surplusId, user);
        // The food is available again, so tell the other charities.
        await alerts.AnnounceAsync(item);
        return item;
    }
}
