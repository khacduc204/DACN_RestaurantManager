using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace KD_Restaurant.Security;

[HtmlTargetElement("a", Attributes = "asp-action")]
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
        if (area != "Admin") return;
        var controller = Attribute("asp-controller") ?? ViewContext.RouteData.Values["controller"]?.ToString() ?? "";
        var action = SecurityAction ?? Attribute("asp-action") ?? "";
        if (!await access.RouteAsync(ViewContext.HttpContext.User, controller, action)) output.SuppressOutput();
    }
}
