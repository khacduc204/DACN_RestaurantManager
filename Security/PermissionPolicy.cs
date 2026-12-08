using Microsoft.AspNetCore.Authorization;

namespace KD_Restaurant.Security;

public sealed record PermissionRequirement(string Key) : IAuthorizationRequirement;
public sealed class PermissionHandler(AccessControl access) : AuthorizationHandler<PermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (await access.AllowedAsync(context.User, requirement.Key)) context.Succeed(requirement);
    }
}
