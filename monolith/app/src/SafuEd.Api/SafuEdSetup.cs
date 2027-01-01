using Amazon;
using Amazon.SimpleNotificationService;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using SafuEd.Api.Alerts;
using SafuEd.Api.Claims;
using SafuEd.Api.Common;
using SafuEd.Api.Data;
using SafuEd.Api.Dispatch;
using SafuEd.Api.Expiry;
using SafuEd.Api.Surplus;

namespace SafuEd.Api;

/// <summary>Everything Program.cs needs to call to use the data and logic layer.</summary>
public static class SafuEdSetup
{
    public static void AddSafuEd(this IServiceCollection services)
    {
        // Lets Dapper match columns like pickup_point to properties like PickupPoint.
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        SqlMapper.AddTypeHandler(new JsonListHandler());

        services.AddSingleton<Db>();
        services.AddSingleton<Migrator>();
        services.AddSingleton<DemoSeeder>();
        services.AddSingleton<SurplusService>();
        services.AddSingleton<ClaimService>();
        services.AddSingleton<DispatchService>();
        services.AddHostedService<ExpiryService>();
        services.AddSingleton<AlertService>();
        // AWS finds the credentials itself: on EC2 they come from the LabRole instance profile.
        // A slow SNS gets two tries of 1 second each. AlertService also stops waiting after 2 seconds.
        services.AddSingleton<IAmazonSimpleNotificationService>(provider =>
            new AmazonSimpleNotificationServiceClient(new AmazonSimpleNotificationServiceConfig
            {
                RegionEndpoint = RegionEndpoint.GetBySystemName(
                    provider.GetRequiredService<IConfiguration>()["AWS_REGION"] ?? "us-east-1"),
                Timeout = TimeSpan.FromSeconds(1),
                MaxErrorRetry = 1,
            }));

        services.AddControllers(options => options.Filters.Add<ApiExceptionFilter>())
            .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new UtcJson()))
            // A body that is not valid JSON, or has a wrong type, gets the contract's 400.
            .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = _ =>
                new BadRequestObjectResult(ApiException.Validation("The request is not valid").ToResponse()));
        // The same time format for responses written outside controllers, such as 401.
        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new UtcJson()));
    }

    /// <summary>Call before app.Run(), so the tables exist before the first request.</summary>
    public static Task MigrateDatabaseAsync(this WebApplication app) =>
        app.Services.GetRequiredService<Migrator>().RunAsync();

    public static Task SeedDemoAccountsAsync(this WebApplication app) =>
        app.Services.GetRequiredService<DemoSeeder>().RunAsync();
}
