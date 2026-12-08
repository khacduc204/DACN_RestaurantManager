using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
namespace KD_Restaurant.Utilities;

// Scoped to the two Admin coordinate fields; never changes global money/date binding culture.
public sealed class BranchCoordinateBinder:IModelBinder
{
    public Task BindModelAsync(ModelBindingContext context)
    {
        var value=context.ValueProvider.GetValue(context.ModelName);
        if(value==ValueProviderResult.None)return Task.CompletedTask;
        context.ModelState.SetModelValue(context.ModelName,value);
        var input=value.FirstValue?.Trim();
        if(string.IsNullOrEmpty(input)){context.Result=ModelBindingResult.Success(null);return Task.CompletedTask;}
        if(value.Values.Count!=1||!Regex.IsMatch(input,@"^[+-]?\d+(?:[.,]\d+)?$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50))||
            !double.TryParse(input.Replace(',','.'),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var parsed)||!double.IsFinite(parsed))
            context.ModelState.TryAddModelError(context.ModelName,"Tọa độ phải là số hữu hạn, dùng dấu chấm hoặc phẩy thập phân; không dùng dấu phân cách hàng nghìn.");
        else context.Result=ModelBindingResult.Success(parsed);
        return Task.CompletedTask;
    }
}
