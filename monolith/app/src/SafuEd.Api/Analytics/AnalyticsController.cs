using System.ComponentModel.DataAnnotations;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SafuEd.Api.Data;

namespace SafuEd.Api.Analytics;

public record SchoolMeals
{
    public string SchoolId { get; init; } = "";
    public string SchoolName { get; init; } = "";
    public long MealsSaved { get; init; }
}

public record AnalyticsSummary(
    long MealsSaved, decimal EstimatedKgSaved, int ExpiredCount, long ForecastNextDayPortions,
    List<SchoolMeals> BySchool);

[ApiController]
[Route("analytics")]
[Authorize(Roles = "SchoolAdmin,CanteenStaff")]
public class AnalyticsController(Db db) : ControllerBase
{
    /// <summary>Our assumption for the weight of one school meal.</summary>
    private const decimal KgPerMeal = 0.4m;

    /// <summary>Totals for the last "days" days. The formulas are in db/README.md.</summary>
    [HttpGet("summary")]
    public async Task<AnalyticsSummary> Summary([Range(1, 90)] int days = 7)
    {
        await using var connection = await db.OpenAsync();

        // A meal counts as saved once it has been delivered.
        var bySchool = (await connection.QueryAsync<SchoolMeals>(
            """
            SELECT o.org_id AS school_id, o.org_name AS school_name,
                   CAST(SUM(s.portions) AS SIGNED) AS meals_saved
            FROM surplus s JOIN organisations o ON o.org_id = s.school_id
            WHERE s.status = 'DELIVERED' AND s.delivered_at >= NOW(6) - INTERVAL @days DAY
            GROUP BY o.org_id, o.org_name
            ORDER BY meals_saved DESC, o.org_name
            """, new { days })).ToList();

        var expiredCount = await connection.ExecuteScalarAsync<int>(
            """
            SELECT COUNT(*) FROM surplus
            WHERE status = 'EXPIRED' AND pickup_deadline >= NOW(6) - INTERVAL @days DAY
            """, new { days });

        var portionsPosted = await connection.ExecuteScalarAsync<decimal>(
            """
            SELECT COALESCE(SUM(portions), 0) FROM surplus
            WHERE created_at >= NOW(6) - INTERVAL @days DAY
            """, new { days });

        var mealsSaved = bySchool.Sum(school => school.MealsSaved);
        // A simple forecast: tomorrow will be like an average recent day.
        var forecast = (long)Math.Round(portionsPosted / days, MidpointRounding.AwayFromZero);
        return new AnalyticsSummary(mealsSaved, mealsSaved * KgPerMeal, expiredCount, forecast, bySchool);
    }
}
