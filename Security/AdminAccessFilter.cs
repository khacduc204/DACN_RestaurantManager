using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace KD_Restaurant.Security;

// Global registration protects new Admin controllers too; unregistered actions fail closed.
public sealed class AdminAccessFilter(AccessControl access, KD_Restaurant.Models.KDContext db) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var descriptor = context.ActionDescriptor as Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor;
        if (descriptor == null || !descriptor.RouteValues.TryGetValue("area", out var area) || area != "Admin") { await next(); return; }
        if (context.HttpContext.User.Identity?.IsAuthenticated != true) { context.Result = new ChallengeResult(); return; }
        var controller = descriptor.ControllerName;
        var action = descriptor.ActionName;
        if (!await access.RouteAsync(context.HttpContext.User, controller, action)) { context.Result = new ForbidResult(); return; }
        if (!await new AdminResourceAccess(db, access).AllowedAsync(context, controller, action)) { context.Result = new ForbidResult(); return; }
        await next();
    }
}
