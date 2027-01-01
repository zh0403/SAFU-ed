// TEMPORARY – M1 (WF) will replace this file
using System.Security.Claims;

namespace SafuEd.Api.Shell;

/// <summary>The signed-in user, read from the JWT. Use only on endpoints with [Authorize].</summary>
public class CurrentUser(IHttpContextAccessor http)
{
    public string UserId => Read("sub");
    public string Email => Read("email");
    public string Name => Read("name");
    public string Role => Read("cognito:groups");
    public string OrgId => Read("custom:orgId");
    public string OrgName => Read("custom:orgName");

    private string Read(string claim) =>
        http.HttpContext?.User.FindFirstValue(claim)
        ?? throw new InvalidOperationException($"The token has no {claim} claim");
}
