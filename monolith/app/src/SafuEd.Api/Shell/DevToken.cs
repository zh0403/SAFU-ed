// TEMPORARY – M1 (WF) will replace this file
using Dapper;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SafuEd.Api.Data;

namespace SafuEd.Api.Shell;

/// <summary>Development only: makes a test JWT, because /auth/login does not exist yet.</summary>
public static class DevToken
{
    public static string Create(string? secret, string userId, string email, string name,
        string role, string orgId, string orgName) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Claims = new Dictionary<string, object>
            {
                ["sub"] = userId,
                ["email"] = email,
                ["name"] = name,
                ["cognito:groups"] = new[] { role },
                ["custom:orgId"] = orgId,
                ["custom:orgName"] = orgName,
            },
            Expires = DateTime.UtcNow.AddHours(8),
            SigningCredentials = new SigningCredentials(
                AuthSetup.SigningKey(secret), SecurityAlgorithms.HmacSha256),
        });

    /// <summary>Makes a token for the demo account with this role.</summary>
    public static async Task<string> ForDemoAccountAsync(WebApplication app, string role)
    {
        if (!app.Environment.IsDevelopment())
            throw new InvalidOperationException("dev-token needs ASPNETCORE_ENVIRONMENT=Development");

        await using var connection = await app.Services.GetRequiredService<Db>().OpenAsync();
        var user = await connection.QuerySingleOrDefaultAsync<(string Id, string Email, string Name, string OrgId, string OrgName)?>(
            """
            SELECT u.user_id, u.email, u.name, o.org_id, o.org_name
            FROM users u JOIN organisations o ON o.org_id = u.org_id
            WHERE u.role = @role AND u.email IN
                ('canteen@example.com', 'charity@example.com', 'volunteer@example.com', 'admin@example.com')
            """, new { role })
            ?? throw new InvalidOperationException($"No demo account for role '{role}'. Run the seed command first");
        return Create(app.Configuration["JWT_SECRET"], user.Id, user.Email, user.Name, role, user.OrgId, user.OrgName);
    }
}
