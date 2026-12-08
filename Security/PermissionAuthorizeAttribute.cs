using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using KD_Restaurant.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KD_Restaurant.Security
{
    public sealed class PermissionAuthorizeAttribute : TypeFilterAttribute
    {
        public PermissionAuthorizeAttribute(string permissionKey) : base(typeof(PermissionAuthorizationFilter))
        {
            Arguments = new object[] { permissionKey };
        }
    }

    public sealed class PermissionAuthorizationFilter : IAsyncAuthorizationFilter
    {
        private readonly KDContext _context;
        private readonly ILogger<PermissionAuthorizationFilter> _logger;
        private readonly string _permissionKey;

        public PermissionAuthorizationFilter(KDContext context, ILogger<PermissionAuthorizationFilter> logger, string permissionKey)
        {
            _context = context;
            _logger = logger;
            _permissionKey = permissionKey;
        }

        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            var principal = context.HttpContext.User;
            if (principal?.Identity?.IsAuthenticated != true)
            {
                context.Result = new ChallengeResult();
                return;
            }

            var authorization = context.HttpContext.RequestServices.GetRequiredService<Microsoft.AspNetCore.Authorization.IAuthorizationService>();
            if (!(await authorization.AuthorizeAsync(principal, null, new Microsoft.AspNetCore.Authorization.IAuthorizationRequirement[] { new PermissionRequirement(_permissionKey) })).Succeeded)
                context.Result = new ForbidResult();
        }
    }
}
