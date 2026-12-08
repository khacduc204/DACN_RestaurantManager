using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
namespace KD_Restaurant.Localization;

public sealed class CustomerPresentationFilter(CustomerText text, IOptions<JsonOptions> json) : IAsyncResultFilter
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        if (text.Active)
        {
            foreach (var (field,entry) in context.ModelState)
                for (var i = 0; i < entry.Errors.Count; i++)
                    if (entry.Errors[i].Exception == null) entry.Errors[i] = new ModelError(text.ValidationMessage(entry.Errors[i].ErrorMessage,field));
                    else if(entry.Errors[i].Exception is FormatException or OverflowException)entry.Errors[i]=new ModelError(text.InvalidField(field));
            if (context.Controller is Controller controller)
            {
                // Redirects persist source text/keys. Translate only reads during Razor rendering.
                if(context.Result is ViewResult view)
                    view.TempData=new CustomerTempData(view.TempData??controller.TempData,text);
                foreach (var key in controller.ViewData.Keys.ToArray())
                    if (controller.ViewData[key] is string value && (key == "Title" || key.Contains("Error", StringComparison.OrdinalIgnoreCase))) controller.ViewData[key] = text.Message(value);
            }
            // Preserve JSON property names/contracts; never translate AI answers/history or catalog data.
            if (context.Result is JsonResult result && result.Value != null)
            {
                var node = JsonSerializer.SerializeToNode(result.Value, json.Value.JsonSerializerOptions);
                if (node is JsonObject obj)
                {
                    foreach (var key in new[] { "message", "error" })
                        if (obj[key] is JsonValue value && value.TryGetValue<string>(out var message)) obj[key] = text.Message(message);
                    TranslateErrors(obj);
                    result.Value = obj;
                }
            }
            else if (context.Result is ObjectResult error && error.StatusCode >= 400 && error.Value != null)
            {
                var node = JsonSerializer.SerializeToNode(error.Value, json.Value.JsonSerializerOptions);
                if (node is JsonObject obj)
                {
                    if(obj["message"] is JsonValue val && val.TryGetValue<string>(out var message))obj["message"]=text.Message(message);
                    TranslateErrors(obj);error.Value=obj;
                }
            }
        }
        await next();
    }
    private void TranslateErrors(JsonObject obj)
    {
        if(obj["errors"] is not JsonObject errors)return;
        foreach(var (field,value) in errors.ToArray())
        {
            if(value is JsonArray messages)
                for(var i=0;i<messages.Count;i++)
                    if(messages[i] is JsonValue item&&item.TryGetValue<string>(out var source))messages[i]=text.ValidationMessage(source,field);
        }
    }
}
