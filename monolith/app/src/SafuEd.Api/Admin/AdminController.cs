using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SafuEd.Api.Common;
using SafuEd.Api.Data;

namespace SafuEd.Api.Admin;

public record Organisation(string OrgId, string OrgName, bool Approved);
public record OrganisationList(IEnumerable<Organisation> Items);
public record ApproveOrganisationRequest(bool? Approved);

[ApiController]
[Route("admin/organisations")]
[Authorize(Roles = "SchoolAdmin")]
public class AdminController(Db db) : ControllerBase
{
    /// <summary>Lists organisations: PENDING, APPROVED, or all of them if no status is given.</summary>
    [HttpGet]
    public async Task<OrganisationList> List(string? status)
    {
        bool? approved = status switch
        {
            null => null,
            "PENDING" => false,
            "APPROVED" => true,
            _ => throw ApiException.Validation("status must be PENDING or APPROVED"),
        };
        await using var connection = await db.OpenAsync();
        return new OrganisationList(await connection.QueryAsync<Organisation>(
            """
            SELECT org_id, org_name, approved FROM organisations
            WHERE @approved IS NULL OR approved = @approved
            ORDER BY org_name
            """, new { approved }));
    }

    /// <summary>Approves an organisation, or takes approval away. Claims it already made are kept.</summary>
    [HttpPatch("{orgId}/approve")]
    public async Task<Organisation> Approve(string orgId, ApproveOrganisationRequest request)
    {
        if (request.Approved is not { } approved)
            throw ApiException.Validation("approved must be true or false");

        await using var connection = await db.OpenAsync();
        await connection.ExecuteAsync(
            "UPDATE organisations SET approved = @approved WHERE org_id = @orgId", new { approved, orgId });
        return await connection.QuerySingleOrDefaultAsync<Organisation>(
                "SELECT org_id, org_name, approved FROM organisations WHERE org_id = @orgId", new { orgId })
            ?? throw ApiException.NotFound("Organisation not found");
    }
}
