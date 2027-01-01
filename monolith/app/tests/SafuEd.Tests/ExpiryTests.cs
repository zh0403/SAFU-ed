using System.Net;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using SafuEd.Api.Expiry;

namespace SafuEd.Tests;

/// <summary>Step d: the job that expires unclaimed batches every minute.</summary>
[Collection("api")]
public class ExpiryTests(TestApp app) : IAsyncLifetime
{
    private ExpiryService _job = null!;

    public async Task InitializeAsync()
    {
        await app.ResetAsync();
        _job = ActivatorUtilities.CreateInstance<ExpiryService>(app.Services);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Overdue_available_batch_expires_and_updated_at_changes()
    {
        var id = await app.AddSurplusAsync(minutesToDeadline: -1);
        var before = await ColumnAsync<DateTime>(id, "updated_at");

        Assert.Equal(1, await _job.ExpireOverdueAsync());

        Assert.Equal("EXPIRED", await ColumnAsync<string>(id, "status"));
        Assert.True(await ColumnAsync<DateTime>(id, "updated_at") > before);
        Assert.Equal(0, await _job.ExpireOverdueAsync()); // Nothing is left to do.
    }

    [Fact]
    public async Task Batch_before_its_deadline_is_left_alone()
    {
        var id = await app.AddSurplusAsync(minutesToDeadline: 1);

        Assert.Equal(0, await _job.ExpireOverdueAsync());
        Assert.Equal("AVAILABLE", await ColumnAsync<string>(id, "status"));
    }

    [Theory]
    [InlineData("CLAIMED")]
    [InlineData("ASSIGNED")]
    [InlineData("PICKED_UP")]
    [InlineData("DELIVERED")]
    [InlineData("CANCELLED")]
    public async Task Overdue_batch_in_any_other_status_never_expires(string status)
    {
        var id = await app.AddSurplusAsync(status, minutesToDeadline: -1);

        Assert.Equal(0, await _job.ExpireOverdueAsync());
        Assert.Equal(status, await ColumnAsync<string>(id, "status"));
    }

    [Fact]
    public async Task Job_does_nothing_while_another_instance_holds_the_lock()
    {
        var id = await app.AddSurplusAsync(minutesToDeadline: -1);
        await using var otherInstance = await app.Db.OpenAsync();
        const string lockName = "CONCAT(DATABASE(), '.expiry')";
        Assert.Equal(1, await otherInstance.ExecuteScalarAsync<int>($"SELECT GET_LOCK({lockName}, 0)"));

        Assert.Null(await _job.ExpireOverdueAsync());
        Assert.Equal("AVAILABLE", await ColumnAsync<string>(id, "status"));

        await otherInstance.ExecuteAsync($"SELECT RELEASE_LOCK({lockName})");
        Assert.Equal(1, await _job.ExpireOverdueAsync());
        // The job gives the lock back, so another instance can run next time.
        Assert.Equal(1, await otherInstance.ExecuteScalarAsync<int>($"SELECT IS_FREE_LOCK({lockName})"));
    }

    [Fact]
    public async Task Claims_at_the_deadline_are_never_overwritten()
    {
        var charity = app.ClientFor(await app.AddUserAsync("CharityNGO"));
        for (var i = 0; i < 30; i++)
        {
            var id = await app.AddSurplusAsync();
            await using (var connection = await app.Db.OpenAsync())
                await connection.ExecuteAsync(
                    """
                    UPDATE surplus SET pickup_deadline = NOW(6) + INTERVAL 8000 MICROSECOND
                    WHERE surplus_id = @id
                    """, new { id });

            // Keep running the job while the claim is made, right around the deadline.
            var jobs = Task.Run(async () =>
            {
                for (var run = 0; run < 10; run++) await _job.ExpireOverdueAsync();
            });
            await Task.Delay(i % 10);
            var claim = await charity.CallAsync("POST", $"/surplus/{id}/claim");
            await jobs;
            await _job.ExpireOverdueAsync();

            Assert.Contains(claim.Status, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            var expected = claim.Status == HttpStatusCode.OK ? "CLAIMED" : "EXPIRED";
            Assert.Equal(expected, await ColumnAsync<string>(id, "status"));
        }
    }

    [Fact]
    public async Task Background_service_runs_the_job_as_soon_as_it_starts()
    {
        var id = await app.AddSurplusAsync(minutesToDeadline: -1);

        await _job.StartAsync(CancellationToken.None);
        for (var i = 0; i < 100 && await ColumnAsync<string>(id, "status") != "EXPIRED"; i++)
            await Task.Delay(50);
        await _job.StopAsync(CancellationToken.None);

        Assert.Equal("EXPIRED", await ColumnAsync<string>(id, "status"));
    }

    private async Task<T?> ColumnAsync<T>(string id, string column)
    {
        await using var connection = await app.Db.OpenAsync();
        return await connection.ExecuteScalarAsync<T>(
            $"SELECT {column} FROM surplus WHERE surplus_id = @id", new { id });
    }
}
