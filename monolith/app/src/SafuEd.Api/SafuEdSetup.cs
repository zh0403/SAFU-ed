using SafuEd.Api.Data;

namespace SafuEd.Api;

/// <summary>Everything Program.cs needs to call to use the data and logic layer.</summary>
public static class SafuEdSetup
{
    public static void AddSafuEd(this IServiceCollection services)
    {
        services.AddSingleton<Db>();
        services.AddSingleton<Migrator>();
        services.AddSingleton<DemoSeeder>();
    }

    /// <summary>Call before app.Run(), so the tables exist before the first request.</summary>
    public static Task MigrateDatabaseAsync(this WebApplication app) =>
        app.Services.GetRequiredService<Migrator>().RunAsync();

    public static Task SeedDemoAccountsAsync(this WebApplication app) =>
        app.Services.GetRequiredService<DemoSeeder>().RunAsync();
}
