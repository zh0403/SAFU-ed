// TEMPORARY – M1 (WF) will replace this file
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using SafuEd.Api.Common;

namespace SafuEd.Api.Shell;

/// <summary>Checks the JWT on each request and uses its "cognito:groups" claim as the role.</summary>
public static class AuthSetup
{
    public static void AddJwtAuth(this WebApplicationBuilder builder)
    {
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<CurrentUser>();
        builder.Services.AddAuthorization();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false; // Keep claim names exactly as the contract has them.
            options.TokenValidationParameters = new TokenValidationParameters
            {
                IssuerSigningKey = SigningKey(builder.Configuration["JWT_SECRET"]),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                // The contract does not define an issuer or audience.
                ValidateIssuer = false,
                ValidateAudience = false,
                RoleClaimType = "cognito:groups",
                NameClaimType = "name",
            };
            options.Events = new JwtBearerEvents
            {
                // ASP.NET Core sends 401 and 403 with an empty body, so write the contract's error.
                OnChallenge = context =>
                {
                    context.HandleResponse();
                    return WriteErrorAsync(context.Response, ApiException.Unauthorized());
                },
                OnForbidden = context =>
                    WriteErrorAsync(context.Response, ApiException.Forbidden("Your role cannot do this")),
            };
        });
    }

    public static SymmetricSecurityKey SigningKey(string? secret) =>
        secret is { Length: >= 32 }
            ? new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret))
            : throw new InvalidOperationException("Set JWT_SECRET to at least 32 characters");

    private static Task WriteErrorAsync(HttpResponse response, ApiException error)
    {
        response.StatusCode = error.Status;
        return response.WriteAsJsonAsync(error.ToResponse());
    }
}
