using Dapper;
using Microsoft.AspNetCore.Identity;

namespace SafuEd.Api.Data;

/// <summary>
/// Adds one demo account per role: dotnet run -- seed
/// Running it again is safe; it only resets the demo password.
/// </summary>
public class DemoSeeder(Db db, IConfiguration config)
{
    public const string SchoolId = "00000000-0000-4000-8000-000000000001";
    public const string CharityId = "00000000-0000-4000-8000-000000000002";
    public const string VolunteerOrgId = "00000000-0000-4000-8000-000000000003";

    private static readonly object[] Organisations =
    [
        new { Id = SchoolId, Name = "Demo School" },
        new { Id = CharityId, Name = "Demo Charity" },
        new { Id = VolunteerOrgId, Name = "Demo Volunteers" },
    ];

    private static readonly (string Id, string Email, string Name, string Role, string OrgId)[] Users =
    [
        ("00000000-0000-4000-8000-000000000011", "canteen@example.com", "Demo Canteen", "CanteenStaff", SchoolId),
        ("00000000-0000-4000-8000-000000000012", "charity@example.com", "Demo Charity", "CharityNGO", CharityId),
        ("00000000-0000-4000-8000-000000000013", "volunteer@example.com", "Demo Volunteer", "Volunteer", VolunteerOrgId),
        ("00000000-0000-4000-8000-000000000014", "admin@example.com", "Demo Admin", "SchoolAdmin", SchoolId),
    ];

    public async Task RunAsync()
    {
        var password = config["DEMO_PASSWORD"] ?? "";
        if (password.Length < 8)
            throw new InvalidOperationException("Set DEMO_PASSWORD to at least 8 characters first");
        var passwordHash = new PasswordHasher<object>().HashPassword(new object(), password);

        await using var connection = await db.OpenAsync();
        await connection.ExecuteAsync(
            """
            INSERT INTO organisations (org_id, org_name, approved) VALUES (@Id, @Name, TRUE)
            ON DUPLICATE KEY UPDATE approved = TRUE
            """, Organisations);
        await connection.ExecuteAsync(
            """
            INSERT INTO users (user_id, email, name, role, org_id, password_hash)
            VALUES (@Id, @Email, @Name, @Role, @OrgId, @passwordHash)
            ON DUPLICATE KEY UPDATE password_hash = @passwordHash
            """,
            Users.Select(user => new { user.Id, user.Email, user.Name, user.Role, user.OrgId, passwordHash }));
    }
}
