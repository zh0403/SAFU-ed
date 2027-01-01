using Dapper;
using SafuEd.Api.Data;

namespace SafuEd.Api.Expiry;

/// <summary>Runs inside the app and, every minute, expires food that nobody claimed in time.</summary>
public class ExpiryService(Db db, ILogger<ExpiryService> logger) : BackgroundService
{
    /// <summary>
    /// THE EXPIRY RULE: which batches become EXPIRED. Change it only here.
    /// It matches the serverless ExpireSurplus, so change both stacks together.
    /// </summary>
    private const string ExpiryRule = "status = 'AVAILABLE' AND pickup_deadline <= NOW(6)";

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>Runs once when the app starts, then every minute until it stops.</summary>
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await ExpireOverdueAsync();
            }
            catch (Exception error)
            {
                // For example, the database is restarting. Keep going and try again next minute.
                logger.LogError(error, "The expiry job failed");
            }
        } while (await timer.WaitForNextTickAsync(stopping));
    }

    /// <summary>Returns how many batches expired, or null if another EC2 instance is doing it.</summary>
    public async Task<int?> ExpireOverdueAsync()
    {
        await using var connection = await db.OpenAsync();

        // A named lock that only one connection can hold. Waiting 0 seconds means: if another
        // instance has it, skip this run. MySQL frees the lock if that instance crashes.
        var locked = await connection.ExecuteScalarAsync<int?>(
            "SELECT GET_LOCK(CONCAT(DATABASE(), '.expiry'), 0)");
        if (locked != 1) return null;

        try
        {
            // First list the overdue batches, without locking any rows.
            var overdueIds = (await connection.QueryAsync<string>(
                $"SELECT surplus_id FROM surplus WHERE {ExpiryRule}")).ToList();

            // Then expire them one by one. Each UPDATE checks the rule again, so a batch
            // that changed in the meantime is skipped. One big UPDATE would lock rows in a
            // different order from a claim, and the two could deadlock.
            var expired = 0;
            foreach (var surplusId in overdueIds)
                expired += await connection.ExecuteAsync(
                    $"UPDATE surplus SET status = 'EXPIRED' WHERE surplus_id = @surplusId AND {ExpiryRule}",
                    new { surplusId });

            if (overdueIds.Count > 0)
                logger.LogInformation("Expired {Expired} of {Overdue} overdue batches", expired, overdueIds.Count);
            return expired;
        }
        finally
        {
            await connection.ExecuteAsync("SELECT RELEASE_LOCK(CONCAT(DATABASE(), '.expiry'))");
        }
    }
}
