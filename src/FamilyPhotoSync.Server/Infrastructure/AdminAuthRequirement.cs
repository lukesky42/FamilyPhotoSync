using FamilyPhotoSync.Core.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Infrastructure;

/// <summary>
/// Requirement that only applies when <c>AdminAuth</c> is configured, so an unconfigured
/// deployment (tests, first start) stays open instead of locking the operator out.
/// </summary>
public sealed class AdminAuthRequirement : IAuthorizationRequirement;

public sealed class AdminAuthHandler(IOptionsMonitor<AdminAuthOptions> adminAuth)
    : AuthorizationHandler<AdminAuthRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AdminAuthRequirement requirement)
    {
        if (!adminAuth.CurrentValue.IsConfigured || context.User.Identity?.IsAuthenticated == true)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
