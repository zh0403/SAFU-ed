using System.Security.Cryptography;
using Dapper;
using SafuEd.Api.Common;
using SafuEd.Api.Data;
using SafuEd.Api.Shell;
using SafuEd.Api.Surplus;

namespace SafuEd.Api.Claims;

/// <summary>Lets a charity claim a batch. However many try at once, only one can win.</summary>
public class ClaimService(Db db, IPhotoService photos)
{
    public async Task<SurplusItem> ClaimAsync(string surplusId, bool requestDelivery, CurrentUser user)
    {
        await using var connection = await db.OpenAsync();

        var approved = await connection.ExecuteScalarAsync<bool>(
            "SELECT approved FROM organisations WHERE org_id = @OrgId", new { user.OrgId });
        if (!approved)
            throw ApiException.Forbidden("Your organisation has not been approved yet");

        // The check and the change are ONE statement. MySQL locks the row while it runs, so
        // claims happen one at a time. The first sets CLAIMED; the rest no longer match.
        var rowsChanged = await connection.ExecuteAsync(
            """
            UPDATE surplus
            SET status = 'CLAIMED',
                claimed_by_org_id = @OrgId,
                claimed_by_user_id = @UserId,
                claimed_at = NOW(6),
                pickup_qr_token = @qrToken,
                request_delivery = @requestDelivery
            WHERE surplus_id = @surplusId
              AND status = 'AVAILABLE'
              AND pickup_deadline > NOW(6)
            """,
            new { surplusId, user.OrgId, user.UserId, qrToken = NewQrToken(), requestDelivery });

        var item = await SurplusItem.FindAsync(connection, surplusId);
        return rowsChanged == 1 ? item.VisibleTo(user, photos) : throw WhyClaimFailed(item);
    }

    /// <summary>Puts a claimed batch back to AVAILABLE, so that another charity can claim it.</summary>
    public async Task<SurplusItem> CancelAsync(string surplusId, CurrentUser user)
    {
        await using var connection = await db.OpenAsync();
        // One statement again, so a volunteer accepting at the same moment cannot be overwritten.
        var rowsChanged = await connection.ExecuteAsync(
            """
            UPDATE surplus
            SET status = 'AVAILABLE',
                claimed_by_org_id = NULL,
                claimed_by_user_id = NULL,
                claimed_at = NULL,
                pickup_qr_token = NULL,
                request_delivery = TRUE
            WHERE surplus_id = @surplusId
              AND status = 'CLAIMED'
              AND claimed_by_org_id = @OrgId
              AND pickup_deadline > NOW(6)
            """, new { surplusId, user.OrgId });

        var item = await SurplusItem.FindAsync(connection, surplusId);
        return rowsChanged == 1 ? item.VisibleTo(user, photos) : throw WhyCancelFailed(item, user);
    }

    private static ApiException WhyCancelFailed(SurplusItem item, CurrentUser user)
    {
        if (item.ClaimedByOrgId is not null && item.ClaimedByOrgId != user.OrgId)
            return ApiException.Forbidden("Another charity claimed this batch");
        if (item is { Status: "CLAIMED", DeadlinePassed: true })
            return ApiException.Conflict("SURPLUS_EXPIRED", "The pickup deadline has passed", item);
        return ApiException.Conflict("INVALID_STATE_TRANSITION", "Only a CLAIMED batch can be released", item);
    }

    /// <summary>The claim UPDATE matched nothing, so look at the batch to explain why.</summary>
    private static ApiException WhyClaimFailed(SurplusItem item) => item switch
    {
        // The deadline can pass up to a minute before the expiry job changes the status.
        { Status: "EXPIRED" } or { Status: "AVAILABLE", DeadlinePassed: true } =>
            ApiException.Conflict("SURPLUS_EXPIRED", "The pickup deadline has passed", item),
        { Status: "CANCELLED" } =>
            ApiException.Conflict("INVALID_STATE_TRANSITION", "The canteen cancelled this batch", item),
        _ => ApiException.Conflict("ALREADY_CLAIMED", "Another charity has already claimed this batch", item),
    };

    /// <summary>A random code that cannot be guessed: 16 bytes, written as 32 characters.</summary>
    private static string NewQrToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
}
