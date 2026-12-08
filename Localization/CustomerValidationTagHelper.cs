using Microsoft.AspNetCore.Razor.TagHelpers;
namespace KD_Restaurant.Localization;

[HtmlTargetElement("input", Attributes = "asp-for")]
[HtmlTargetElement("textarea", Attributes = "asp-for")]
[HtmlTargetElement("select", Attributes = "asp-for")]
[HtmlTargetElement("label", Attributes = "asp-for")]
public sealed class CustomerValidationTagHelper(CustomerText text) : TagHelper
{
    public override int Order => 1000;
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (!text.Active) return;
        foreach (var attribute in output.Attributes.ToArray())
            if (attribute.Name.StartsWith("data-val-", StringComparison.Ordinal) && attribute.Value is string value && !attribute.Name.EndsWith("-min") && !attribute.Name.EndsWith("-max"))
                output.Attributes.SetAttribute(attribute.Name, text.ValidationMessage(value,output.Attributes["name"]?.Value?.ToString()));
        if (output.TagName == "label" && output.Content.IsModified)
            output.Content.SetContent(text.Message(System.Net.WebUtility.HtmlDecode(output.Content.GetContent())));
    }
}
