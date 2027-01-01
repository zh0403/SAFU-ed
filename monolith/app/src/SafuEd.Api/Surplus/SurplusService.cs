using System.Text.Json;
using Dapper;
using SafuEd.Api.Common;
using SafuEd.Api.Data;
using SafuEd.Api.Shell;

namespace SafuEd.Api.Surplus;

/// <summary>Posts, lists and edits food batches.</summary>
public class SurplusService(Db db, IPhotoService photos, ILogger<SurplusService> logger)
{
    public async Task<SurplusItem> CreateAsync(NewSurplus batch, CurrentUser user)
    {
        // Before opening a connection, so a slow photo check does not hold one.
        var aiLabels = await DetectLabelsAsync(batch.PhotoKey);
        var surplusId = Guid.NewGuid().ToString();

        await using var connection = await db.OpenAsync();
        // The table's defaults fill in the AVAILABLE status and both timestamps.
        await connection.ExecuteAsync(
            """
            INSERT INTO surplus (surplus_id, school_id, created_by, title, food_type, portions,
                                 tags, ai_labels, pickup_point, pickup_deadline, photo_key)
            VALUES (@surplusId, @OrgId, @UserId, @Title, @FoodType, @Portions,
                    @tags, @aiLabels, @PickupPoint, @PickupDeadline, @PhotoKey)
            """,
            new
            {
                surplusId, user.OrgId, user.UserId, batch.Title, batch.FoodType, batch.Portions,
                tags = JsonSerializer.Serialize(batch.Tags), aiLabels = JsonSerializer.Serialize(aiLabels),
                batch.PickupPoint, batch.PickupDeadline, batch.PhotoKey,
            });
        return (await SurplusItem.FindAsync(connection, surplusId)).VisibleTo(user, photos);
    }

    /// <summary>A failed photo check never blocks the post: food matters more than labels.</summary>
    private async Task<List<string>> DetectLabelsAsync(string? photoKey)
    {
        if (photoKey is null) return [];
        try
        {
            return await photos.DetectLabels(photoKey);
        }
        catch (Exception error)
        {
            logger.LogError(error, "Photo check failed for {PhotoKey}", photoKey);
            return [];
        }
    }

    /// <summary>Newest first. A filter that is null is ignored.</summary>
    public async Task<SurplusList> ListAsync(string? status, string? tag, string? schoolId, CurrentUser user)
    {
        await using var connection = await db.OpenAsync();
        // shortcut: returns every match, because the contract has no paging. Add paging to the
        // contract if the list grows to thousands of batches.
        var items = await connection.QueryAsync<SurplusItem>(
            SurplusItem.SelectSql +
            """
            WHERE (@status IS NULL OR s.status = @status)
              AND (@schoolId IS NULL OR s.school_id = @schoolId)
              AND (@tag IS NULL OR JSON_CONTAINS(s.tags, JSON_QUOTE(@tag)))
            ORDER BY s.created_at DESC
            """, new { status, schoolId, tag = tag?.Trim().ToLowerInvariant() });
        return SurplusList.From(items, user, photos);
    }

    public async Task<SurplusItem> GetAsync(string surplusId, CurrentUser user)
    {
        await using var connection = await db.OpenAsync();
        return (await SurplusItem.FindAsync(connection, surplusId)).VisibleTo(user, photos);
    }

    /// <summary>Edits or cancels a listing that nobody has claimed yet. Null means "do not change".</summary>
    public async Task<SurplusItem> EditAsync(string surplusId, SurplusChanges changes, CurrentUser user)
    {
        await using var connection = await db.OpenAsync();
        // Checking first is safe here, because a batch never moves to another school.
        if ((await SurplusItem.FindAsync(connection, surplusId)).SchoolId != user.OrgId)
            throw ApiException.Forbidden("Another school posted this batch");

        // One statement, so an edit and a claim at the same moment cannot both succeed.
        // updated_at is set here because MySQL skips it when the new values equal the old ones.
        var rowsChanged = await connection.ExecuteAsync(
            """
            UPDATE surplus
            SET portions = COALESCE(@Portions, portions),
                pickup_point = COALESCE(@PickupPoint, pickup_point),
                pickup_deadline = COALESCE(@PickupDeadline, pickup_deadline),
                status = COALESCE(@Status, status),
                updated_at = NOW(6)
            WHERE surplus_id = @surplusId
              AND status = 'AVAILABLE'
              AND pickup_deadline > NOW(6)
            """,
            new { surplusId, changes.Portions, changes.PickupPoint, changes.PickupDeadline, changes.Status });

        var item = await SurplusItem.FindAsync(connection, surplusId);
        if (rowsChanged == 1) return item.VisibleTo(user, photos);

        throw item is { Status: "EXPIRED" } or { Status: "AVAILABLE", DeadlinePassed: true }
            ? ApiException.Conflict("SURPLUS_EXPIRED", "The pickup deadline has passed", item)
            : ApiException.Conflict("INVALID_STATE_TRANSITION", "Only an AVAILABLE batch can be changed", item);
    }
}
