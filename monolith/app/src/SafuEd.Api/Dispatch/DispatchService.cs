using Dapper;
using SafuEd.Api.Common;
using SafuEd.Api.Data;
using SafuEd.Api.Shell;
using SafuEd.Api.Surplus;

namespace SafuEd.Api.Dispatch;

/// <summary>
/// Moves a claimed batch to the charity: CLAIMED -> ASSIGNED -> PICKED_UP -> DELIVERED.
/// Each step is one UPDATE that only matches the status before it.
/// </summary>
public class DispatchService(Db db, IPhotoService photos)
{
    /// <summary>Claimed batches on their way to a charity, most urgent first.</summary>
    public async Task<SurplusList> ListAsync(string? status, CurrentUser user)
    {
        await using var connection = await db.OpenAsync();
        // Volunteers do not see batches that the charity collects itself.
        var items = await connection.QueryAsync<SurplusItem>(
            SurplusItem.SelectSql +
            """
            WHERE s.status IN ('CLAIMED', 'ASSIGNED', 'PICKED_UP', 'DELIVERED')
              AND (@status IS NULL OR s.status = @status)
              AND (s.request_delivery = TRUE OR NOT @isVolunteer)
            ORDER BY s.pickup_deadline
            """, new { status, isVolunteer = user.Role == "Volunteer" });
        return SurplusList.From(items, user, photos);
    }

    /// <summary>CLAIMED -> ASSIGNED. If several volunteers accept at once, only one wins.</summary>
    public async Task<SurplusItem> AcceptAsync(string surplusId, CurrentUser user)
    {
        await using var connection = await db.OpenAsync();
        var rowsChanged = await connection.ExecuteAsync(
            """
            UPDATE surplus
            SET status = 'ASSIGNED', volunteer_id = @UserId, assigned_at = NOW(6)
            WHERE surplus_id = @surplusId
              AND status = 'CLAIMED'
              AND request_delivery = TRUE
              AND pickup_deadline > NOW(6)
            """, new { surplusId, user.UserId });

        var item = await SurplusItem.FindAsync(connection, surplusId);
        return rowsChanged == 1 ? item.VisibleTo(user, photos) : throw WhyAcceptFailed(item);
    }

    private static ApiException WhyAcceptFailed(SurplusItem item) => item switch
    {
        { VolunteerId: not null } =>
            ApiException.Conflict("ALREADY_ASSIGNED", "Another volunteer has already accepted this delivery", item),
        { Status: "CLAIMED", RequestDelivery: false } =>
            ApiException.Conflict("INVALID_STATE_TRANSITION", "The charity is collecting this batch itself", item),
        { Status: "EXPIRED" } or { Status: "CLAIMED", DeadlinePassed: true } =>
            ApiException.Conflict("SURPLUS_EXPIRED", "The pickup deadline has passed", item),
        _ => ApiException.Conflict("INVALID_STATE_TRANSITION", "This batch is not waiting for a volunteer", item),
    };

    /// <summary>
    /// ASSIGNED -> PICKED_UP, if the QR token matches. A batch the charity collects itself
    /// has no volunteer, so it goes straight from CLAIMED to PICKED_UP.
    /// </summary>
    public async Task<SurplusItem> PickUpAsync(string surplusId, string? qrToken, CurrentUser user)
    {
        await using var connection = await db.OpenAsync();
        CheckMayUpdate(await SurplusItem.FindAsync(connection, surplusId), user);

        var rowsChanged = await connection.ExecuteAsync(
            """
            UPDATE surplus
            SET status = 'PICKED_UP', picked_up_at = NOW(6)
            WHERE surplus_id = @surplusId
              AND pickup_qr_token = @qrToken
              AND (status = 'ASSIGNED' OR (status = 'CLAIMED' AND request_delivery = FALSE))
            """, new { surplusId, qrToken });

        var item = await SurplusItem.FindAsync(connection, surplusId);
        if (rowsChanged == 1) return item.VisibleTo(user, photos);

        var readyForPickup = item is { Status: "ASSIGNED" } or { Status: "CLAIMED", RequestDelivery: false };
        throw readyForPickup
            ? ApiException.Validation("The QR code does not match this batch")
            : ApiException.Conflict("INVALID_STATE_TRANSITION", "This batch is not ready for pickup", item);
    }

    /// <summary>PICKED_UP -> DELIVERED.</summary>
    public async Task<SurplusItem> DeliverAsync(string surplusId, CurrentUser user)
    {
        await using var connection = await db.OpenAsync();
        CheckMayUpdate(await SurplusItem.FindAsync(connection, surplusId), user);

        var rowsChanged = await connection.ExecuteAsync(
            """
            UPDATE surplus
            SET status = 'DELIVERED', delivered_at = NOW(6)
            WHERE surplus_id = @surplusId AND status = 'PICKED_UP'
            """, new { surplusId });

        var item = await SurplusItem.FindAsync(connection, surplusId);
        return rowsChanged == 1
            ? item.VisibleTo(user, photos)
            : throw ApiException.Conflict("INVALID_STATE_TRANSITION", "Only a PICKED_UP batch can be delivered", item);
    }

    /// <summary>
    /// Allows only the assigned volunteer and staff of the school that posted the batch.
    /// Checking before the UPDATE is safe, because neither ever changes once it is set.
    /// </summary>
    private static void CheckMayUpdate(SurplusItem item, CurrentUser user)
    {
        var allowed = user.Role == "Volunteer"
            ? item.VolunteerId == user.UserId
            : item.SchoolId == user.OrgId;
        if (!allowed) throw ApiException.Forbidden("This is not your delivery");
    }
}
