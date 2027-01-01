// TEMPORARY – M1 (WF) will replace this file
using SafuEd.Api;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSafuEd();

var app = builder.Build();
await app.MigrateDatabaseAsync();

// "dotnet run -- seed" adds the demo accounts, then stops.
if (args.Contains("seed"))
{
    await app.SeedDemoAccountsAsync();
    Console.WriteLine("Demo accounts ready");
    return;
}

app.Run();
