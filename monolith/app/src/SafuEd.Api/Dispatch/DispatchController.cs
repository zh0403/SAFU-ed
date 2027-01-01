using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SafuEd.Api.Common;
using SafuEd.Api.Shell;
using SafuEd.Api.Surplus;

namespace SafuEd.Api.Dispatch;

public record UpdateDeliveryStatusRequest(string? Status, string? QrToken);

[ApiController]
[Route("surplus/{surplusId}/dispatch")]
public class DispatchController(DispatchService dispatch, CurrentUser user) : ControllerBase
{
    [HttpGet("/dispatches")] // The leading "/" ignores the route above.
    [Authorize]
    public Task<SurplusList> List(
        [AllowedValues(null, "CLAIMED", "ASSIGNED", "PICKED_UP", "DELIVERED")] string? status) =>
        dispatch.ListAsync(status, user);

    [HttpPost("accept")]
    [Authorize(Roles = "Volunteer")]
    public Task<SurplusItem> Accept(string surplusId) => dispatch.AcceptAsync(surplusId, user);

    [HttpPatch("status")]
    [Authorize(Roles = "Volunteer,CanteenStaff")]
    public Task<SurplusItem> UpdateStatus(string surplusId, UpdateDeliveryStatusRequest request) =>
        request.Status switch
        {
            "PICKED_UP" => dispatch.PickUpAsync(surplusId, request.QrToken, user),
            "DELIVERED" => dispatch.DeliverAsync(surplusId, user),
            _ => throw ApiException.Validation("status must be PICKED_UP or DELIVERED"),
        };
}
