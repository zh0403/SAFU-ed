using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using MySqlConnector;
using SafuEd.Api.Common;
using SafuEd.Api.Shell;

namespace SafuEd.Api.Surplus;

/// <summary>One food batch. Dapper fills it from a row, and it becomes the contract's SurplusItem JSON.</summary>
public class SurplusItem
{
    /// <summary>Add a WHERE clause to this. The alias "s" is the surplus table.</summary>
    public const string SelectSql =
        """
        SELECT s.*, o.org_name AS school_name, s.pickup_deadline <= NOW(6) AS deadline_passed
        FROM surplus s JOIN organisations o ON o.org_id = s.school_id

        """;

    public string SurplusId { get; init; } = "";
    public string SchoolId { get; init; } = "";
    public string SchoolName { get; init; } = "";
    public string CreatedBy { get; init; } = "";
    public string Title { get; init; } = "";
    public string FoodType { get; init; } = "";
    public int Portions { get; init; }
    public List<string> Tags { get; init; } = [];
    public List<string> AiLabels { get; init; } = [];
    public string PickupPoint { get; init; } = "";
    public string Status { get; init; } = "";
    public DateTime PickupDeadline { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }
    public string? PhotoKey { get; init; }
    public string? PhotoUrl { get; set; }
    public string? ClaimedByOrgId { get; init; }
    public string? ClaimedByUserId { get; init; }
    public DateTime? ClaimedAt { get; init; }
    public string? PickupQrToken { get; set; }
    public string? VolunteerId { get; init; }
    public DateTime? AssignedAt { get; init; }
    public DateTime? PickedUpAt { get; init; }
    public DateTime? DeliveredAt { get; init; }

    // Used by our code only. They are not in the contract, so they stay out of the JSON.
    [JsonIgnore] public bool RequestDelivery { get; init; }
    [JsonIgnore] public bool DeadlinePassed { get; init; }

    /// <summary>Reads one batch, or throws 404. It still holds the QR token: call VisibleTo before returning it.</summary>
    public static async Task<SurplusItem> FindAsync(MySqlConnection connection, string surplusId) =>
        await connection.QuerySingleOrDefaultAsync<SurplusItem>(
            SelectSql + "WHERE s.surplus_id = @surplusId", new { surplusId })
        ?? throw ApiException.NotFound("Surplus batch not found");

    /// <summary>Trims and lowercases tags, and drops blanks and repeats, so alert filters always match.</summary>
    public static List<string> CleanTags(IEnumerable<string> tags) =>
        [.. tags.Select(tag => tag.Trim().ToLowerInvariant()).Where(tag => tag != "").Distinct()];

    /// <summary>
    /// Prepares the batch for the response. Adds the photo link, and hides the QR token from
    /// everyone except the claiming charity and the assigned volunteer.
    /// </summary>
    public SurplusItem VisibleTo(CurrentUser user, IPhotoService photos)
    {
        PhotoUrl = PhotoKey is null ? null : photos.GetPhotoUrl(PhotoKey);
        var isClaimingCharity = user.Role == "CharityNGO" && ClaimedByOrgId == user.OrgId;
        var isAssignedVolunteer = user.Role == "Volunteer" && VolunteerId == user.UserId;
        if (!isClaimingCharity && !isAssignedVolunteer) PickupQrToken = null;
        return this;
    }
}

/// <summary>The contract's SurplusListResponse.</summary>
public record SurplusList(List<SurplusItem> Items, int Count)
{
    public static SurplusList From(IEnumerable<SurplusItem> found, CurrentUser user, IPhotoService photos)
    {
        var items = found.Select(item => item.VisibleTo(user, photos)).ToList();
        return new SurplusList(items, items.Count);
    }
}

/// <summary>Lets Dapper read a MySQL JSON column such as ["halal","rice"] into a list.</summary>
public class JsonListHandler : SqlMapper.TypeHandler<List<string>>
{
    public override List<string> Parse(object value) =>
        JsonSerializer.Deserialize<List<string>>((string)value) ?? [];

    public override void SetValue(IDbDataParameter parameter, List<string>? value) =>
        parameter.Value = JsonSerializer.Serialize(value ?? []);
}
