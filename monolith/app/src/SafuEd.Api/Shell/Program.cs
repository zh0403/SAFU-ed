// TEMPORARY – M1 (WF) will replace this file
using SafuEd.Api;
using SafuEd.Api.Shell;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSafuEd();
builder.AddJwtAuth();
builder.Services.AddSingleton<IPhotoService, PhotoService>();

var app = builder.Build();
await app.MigrateDatabaseAsync();

// "dotnet run -- seed" adds the demo accounts, then stops.
if (args.Contains("seed"))
{
    await app.SeedDemoAccountsAsync();
    Console.WriteLine("Demo accounts ready");
    return;
}

// "dotnet run -- dev-token CharityNGO" prints a test JWT, then stops.
if (args is ["dev-token", var role])
{
    Console.WriteLine(await DevToken.ForDemoAccountAsync(app, role));
    return;
}

AuthSetup.SigningKey(app.Configuration["JWT_SECRET"]); // Stop now if the secret is missing.
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();
