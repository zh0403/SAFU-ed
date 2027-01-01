using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SafuEd.Api.Alerts;
using SafuEd.Api.Common;
using SafuEd.Api.Shell;

namespace SafuEd.Api.Surplus;

// What the caller sends. Everything can be null here, so that we can explain what is missing.
public record CreateSurplusRequest(
    string? Title, string? FoodType, int? Portions, List<string?>? Tags,
    string? PickupPoint, DateTime? PickupDeadline, string? PhotoKey);
public record UpdateSurplusRequest(
    int? Portions, string? PickupPoint, DateTime? PickupDeadline, string? Status);

// The same data after it has been checked.
public record NewSurplus(
    string Title, string FoodType, int Portions, List<string> Tags,
    string PickupPoint, DateTime PickupDeadline, string? PhotoKey);
public record SurplusChanges(int? Portions, string? PickupPoint, DateTime? PickupDeadline, string? Status);

[ApiController]
[Route("surplus")]
[Authorize]
public class SurplusController(SurplusService surplus, AlertService alerts, CurrentUser user) : ControllerBase
{
    [HttpPost]
    [Authorize(Roles = "CanteenStaff")]
    public async Task<ActionResult<SurplusItem>> Create(CreateSurplusRequest request)
    {
        if (request.Tags?.Contains(null) == true)
            throw ApiException.Validation("tags must be a list of text values");
        if (request.PhotoKey?.Length > 512)
            throw ApiException.Validation("photoKey is too long");

        var item = await surplus.CreateAsync(new NewSurplus(
            CheckText(request.Title, "title"),
            CheckText(request.FoodType, "foodType"),
            CheckPortions(request.Portions),
            SurplusItem.CleanTags(request.Tags?.OfType<string>() ?? []),
            CheckText(request.PickupPoint, "pickupPoint"),
            CheckDeadline(request.PickupDeadline),
            string.IsNullOrWhiteSpace(request.PhotoKey) ? null : request.PhotoKey), user);
        await alerts.AnnounceAsync(item);
        return StatusCode(StatusCodes.Status201Created, item);
    }

    [HttpGet]
    public Task<SurplusList> List(
        [AllowedValues(null, "AVAILABLE", "CLAIMED", "ASSIGNED", "PICKED_UP", "DELIVERED", "EXPIRED", "CANCELLED")]
        string? status, string? tag, string? schoolId) =>
        surplus.ListAsync(status, tag, schoolId, user);

    [HttpGet("{surplusId}")]
    public Task<SurplusItem> Get(string surplusId) => surplus.GetAsync(surplusId, user);

    [HttpPatch("{surplusId}")]
    [Authorize(Roles = "CanteenStaff")]
    public Task<SurplusItem> Edit(string surplusId, UpdateSurplusRequest request)
    {
        if (request is { Portions: null, PickupPoint: null, PickupDeadline: null, Status: null })
            throw ApiException.Validation("Send at least one field to change");
        if (request.Status is not (null or "CANCELLED"))
            throw ApiException.Validation("status can only be changed to CANCELLED");

        return surplus.EditAsync(surplusId, new SurplusChanges(
            request.Portions is null ? null : CheckPortions(request.Portions),
            request.PickupPoint is null ? null : CheckText(request.PickupPoint, "pickupPoint"),
            request.PickupDeadline is null ? null : CheckDeadline(request.PickupDeadline),
            request.Status), user);
    }

    private static string CheckText(string? value, string name) =>
        value?.Trim() is { Length: > 0 and <= 255 } text
            ? text
            : throw ApiException.Validation($"{name} is required, with at most 255 characters");

    private static int CheckPortions(int? portions) =>
        portions is >= 1
            ? portions.Value
            : throw ApiException.Validation("portions must be a whole number of at least 1");

    private static DateTime CheckDeadline(DateTime? deadline) =>
        deadline > DateTime.UtcNow
            ? deadline.Value
            : throw ApiException.Validation("pickupDeadline must be a time in the future");
}
