using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace KD_Restaurant.Security;

[HtmlTargetElement("a", Attributes = "asp-action")]
[HtmlTargetElement("a", Attributes = "href")]
[HtmlTargetElement("form", Attributes = "asp-action")]
[HtmlTargetElement("button", Attributes = "security-action")]
public sealed class PermissionTagHelper(AccessControl access) : TagHelper
{
    [ViewContext, HtmlAttributeNotBound] public ViewContext ViewContext { get; set; } = null!;
    [HtmlAttributeName("security-action")] public string? SecurityAction { get; set; }
    public override int Order => -2000;
    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        string? Attribute(string name) => context.AllAttributes.TryGetAttribute(name, out var value) ? value.Value?.ToString() : null;
        var area = Attribute("asp-area") ?? ViewContext.RouteData.Values["area"]?.ToString();
        var controller = Attribute("asp-controller") ?? ViewContext.RouteData.Values["controller"]?.ToString() ?? "";
        var action = SecurityAction ?? Attribute("asp-action") ?? "";
        if (Attribute("asp-action") == null && SecurityAction == null)
        {
            var href = Attribute("href");
            if (href == null || !href.StartsWith("/Admin/", StringComparison.OrdinalIgnoreCase)) return;
            var path = href.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (path.Length < 2) return;
            controller = PermissionCatalog.Modules.Keys.FirstOrDefault(c => c.Equals(path[1], StringComparison.OrdinalIgnoreCase)) ?? "";
            action = path.Length > 2 ? path[2] : "Index";
            if (controller == "MenuCategory" && href.EndsWith("#category-create", StringComparison.Ordinal)) action = "Create";
            area = "Admin";
        }
        if (area != "Admin") return;
        if (!await access.RouteAsync(ViewContext.HttpContext.User, controller, action)) output.SuppressOutput();
    }
}
