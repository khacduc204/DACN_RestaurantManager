using System.Globalization;
using System.Resources;
using KD_Restaurant;
using KD_Restaurant.Localization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class CustomerLocalizationChecks
{
    public static async Task RunAsync()
    {
        var checks = 0;
        void Check(bool ok, string label) { if (!ok) throw new Exception(label); checks++; }
        var manager = new ResourceManager("KD_Restaurant.Resources.SharedResources", typeof(SharedResources).Assembly);
        var vi = manager.GetResourceSet(CultureInfo.InvariantCulture, true, true)!.Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        var en = manager.GetResourceSet(new CultureInfo("en-US"), true, false)!.Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        Check(vi.Count > 700 && vi.Keys.ToHashSet().SetEquals(en.Keys), "VI/EN keys complete");
        foreach (var (key, value) in vi)
        {
            var placeholders = System.Text.RegularExpressions.Regex.Matches(value, @"\{\d+\}").Select(m => m.Value).Order().ToArray();
            var translated = System.Text.RegularExpressions.Regex.Matches(en[key], @"\{\d+\}").Select(m => m.Value).Order().ToArray();
            Check(placeholders.SequenceEqual(translated), "placeholder mismatch: " + key);
        }
        Check(vi.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() == vi.Count, "resource keys unique case-insensitively");
        using var services = new ServiceCollection().AddLogging().AddLocalization(o => o.ResourcesPath = "Resources").AddHttpContextAccessor().AddScoped<CustomerText>().BuildServiceProvider();
        var culture = CultureInfo.CurrentCulture; var ui = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var business in new[] { "vi-VN", "en-US", "" })
            foreach (var selected in new[] { "vi-VN", "en-US", "fr-FR", "<script>" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(business); CultureInfo.CurrentUICulture = new CultureInfo("ja-JP");
                var http = new DefaultHttpContext(); http.Request.Path = "/Cart/BookingCheckout"; http.Request.Headers.Cookie = CustomerLanguage.CookieName + "=" + selected;
                services.GetRequiredService<IHttpContextAccessor>().HttpContext = http;
                var middleware = new CustomerUiCultureMiddleware(context =>
                {
                    Check(CultureInfo.CurrentCulture.Name == business, "business culture unchanged");
                    Check(CultureInfo.CurrentUICulture.Name == (CustomerLanguage.Supported(selected) ? selected : "vi-VN"), "UI cookie whitelist/default");
                    var text = services.GetRequiredService<CustomerText>();
                    Check(text["Language.Label"] == (selected == "en-US" ? "Language" : "Ngôn ngữ"), "real IStringLocalizer resource lookup");
                    Check(text.Message("not in resources") == "not in resources", "unknown source retained, not raw resource key");
                    Check(text.Message("Combo Mua 3 tặng 1 chỉ áp dụng cho đơn giao hàng.") == (selected == "en-US" ? "Combo Mua 3 tặng 1 is available for delivery orders only." : "Combo Mua 3 tặng 1 chỉ áp dụng cho đơn giao hàng."), "presentation template translates warning without translating Combo name");
                    Check(text.Get("Money.Points", 1234).Contains(1234.ToString(CultureInfo.CurrentCulture)), "display arguments retain business number formatting");
                    Check(decimal.Parse("1.5", CultureInfo.InvariantCulture) == 1.5m, "protocol decimal unaffected");
                    return Task.CompletedTask;
                }, services.GetRequiredService<ILoggerFactory>());
                await middleware.InvokeAsync(http);
                Check(CultureInfo.CurrentCulture.Name == business && CultureInfo.CurrentUICulture.Name == "ja-JP", "culture restored after request");
            }
            foreach (var path in new[] { "/Admin", "/Admin/PaymentLedger", "/Vnpay/Ipn", "/Momo/Callback", "/api/orders" })
            {
                var http = new DefaultHttpContext(); http.Request.Path = path; http.Request.Headers.Cookie = CustomerLanguage.CookieName + "=en-US";
                var before = CultureInfo.CurrentUICulture;
                await new CustomerUiCultureMiddleware(context => { Check(!context.Items.ContainsKey(CustomerLanguage.EnabledKey) && CultureInfo.CurrentUICulture.Equals(before), "excluded Admin/provider culture unchanged"); return Task.CompletedTask; }, services.GetRequiredService<ILoggerFactory>()).InvokeAsync(http);
            }
            var gateway = new KD_Restaurant.Services.VnpayProtocol(Microsoft.Extensions.Options.Options.Create(new KD_Restaurant.Options.VnpayOptions
            {
                Enabled = true,
                Sandbox = new() { TmnCode = "FIXTURE1", HashSecret = "synthetic-localization-secret", PaymentUrl = "https://sandbox.vnpayment.vn/paymentv2/vpcpay.html", ReturnUrl = "https://merchant.example/Vnpay/Return", IpnUrl = "https://merchant.example/Vnpay/Ipn" }
            }));
            var request = new KD_Restaurant.Services.VnpayRequest(new string('a', 32), 331000, "Order 1", new DateTime(2026, 12, 7, 5, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 7, 5, 15, 0, DateTimeKind.Utc), "127.0.0.1");
            string? expected = null;
            foreach (var business in new[] { "vi-VN", "en-US" })
            foreach (var language in new[] { "vi-VN", "en-US" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(business); CultureInfo.CurrentUICulture = new CultureInfo(language);
                var paymentUrl = gateway.BuildUrl(request); expected ??= paymentUrl;
                Check(paymentUrl == expected && paymentUrl.Contains("vnp_Amount=33100000") && paymentUrl.Contains("vnp_CreateDate=20261207120000"), "payment amount/date/signature identical for VI/EN UI and business cultures");
            }
            var displayHttp=new DefaultHttpContext();displayHttp.Items[CustomerLanguage.EnabledKey]=true;
            services.GetRequiredService<IHttpContextAccessor>().HttpContext=displayHttp;
            var display=services.GetRequiredService<CustomerText>();
            foreach(var language in new[]{"vi-VN","en-US"})
            {
                CultureInfo.CurrentUICulture=new CultureInfo(language);var english=language=="en-US";
                await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(),"KD_LocalizationFinal_"+language+".json"),System.Text.Json.JsonSerializer.Serialize(display.ClientData()));
                Check(System.Text.Json.JsonSerializer.SerializeToElement(display.ClientData()).GetProperty("strings").EnumerateObject().Count()==vi.Count,"JavaScript receives all resource keys, including keys sharing the same source text");
                Check(display.Navigation("/Home/Index","Trang chủ")== (english?"Home":"Trang chủ"),"database navbar Home mapped by stable route");
                Check(display.Navigation("/About/Index","Giới thiệu")==display["Ui.AboutUs"]&&display.Navigation("/Contact","Liên hệ")==display["Ui.ContactUs"],"About/Contact and mobile shared navigation mapped");
                Check(display.Navigation("/#about","Giới thiệu")==display["Ui.AboutUs"]&&display.Navigation("#contact","Liên hệ")==display["Ui.ContactUs"],"landing-page anchors retain correct navigation labels");
                Check(display.Category("Món chính")== (english?"Main courses":"Món chính")&&display.Category("Đồ uống")== (english?"Drinks":"Đồ uống"),"known category labels localized");
                Check(display.Category("New custom category")=="New custom category"&&display.Message("Unmapped product name")=="Unmapped product name","catalog/customer data retained verbatim");
                Check(display.Message("Đã thêm vào giỏ hàng")== (english?"Added to cart":"Đã thêm vào giỏ hàng"),"cart message localized at display");
                Check(display.Message("Added to cart")== (english?"Added to cart":"Đã thêm vào giỏ hàng"),"legacy translated exact system notice follows the current language");
                Check(display.Message("Combo Mua 3 tặng 1 chỉ áp dụng khi ăn tại nhà hàng, không hỗ trợ giao hàng.").Contains(english?"dine":"nhà hàng"),"Combo warning preserves name and localizes service scope");
                Check(display.ValidationMessage("The BranchId field is required.","Form.BranchId")==display.Get("Validation.RequiredField",display["Field.Branch"]),"server required validation uses selected website language and field");
                Check(display.ValidationMessage("The value 'bad' is not valid for NumberGuests.","NumberGuests")==display.Get("Validation.InvalidField",display["Field.Guests"]),"server binding validation localized without altering binding culture");
                var source=new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(displayHttp,new MemoryTempData());
                source["SuccessMessage"]="Đã thêm vào giỏ hàng";
                var controller=new DisplayController{TempData=source};
                var filter=new CustomerPresentationFilter(display,Microsoft.Extensions.Options.Options.Create(new Microsoft.AspNetCore.Mvc.JsonOptions()));
                var action=new Microsoft.AspNetCore.Mvc.ActionContext(displayHttp,new Microsoft.AspNetCore.Routing.RouteData(),new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
                async Task Apply(Microsoft.AspNetCore.Mvc.IActionResult result)
                {
                    var context=new Microsoft.AspNetCore.Mvc.Filters.ResultExecutingContext(action,[],result,controller);
                    await filter.OnResultExecutionAsync(context,()=>Task.FromResult(new Microsoft.AspNetCore.Mvc.Filters.ResultExecutedContext(action,[],result,controller)));
                }
                await Apply(new Microsoft.AspNetCore.Mvc.RedirectResult("/Cart"));
                Check((string?)source.Peek("SuccessMessage")=="Đã thêm vào giỏ hàng","redirect never persists translated TempData");
                var view=new Microsoft.AspNetCore.Mvc.ViewResult{TempData=source};await Apply(view);
                Check((string?)view.TempData.Peek("SuccessMessage")==display.Message("Đã thêm vào giỏ hàng")&&(string?)source.Peek("SuccessMessage")=="Đã thêm vào giỏ hàng","view translates TempData reads while preserving original cookie value");
                view.TempData.Keep("SuccessMessage");
                var ajax=new Microsoft.AspNetCore.Mvc.JsonResult(new{message="Đã thêm vào giỏ hàng",name="Món chính",errors=new Dictionary<string,string[]>{{"Form.BranchId",["The BranchId field is required."]}}});await Apply(ajax);
                var node=(System.Text.Json.Nodes.JsonObject)ajax.Value!;
                Check(node["message"]!.GetValue<string>()==display.Message("Đã thêm vào giỏ hàng")&&node["name"]!.GetValue<string>()=="Món chính","AJAX system message translated; business data untouched");
                Check(node["errors"]!["Form.BranchId"]![0]!.GetValue<string>()==display.Get("Validation.RequiredField",display["Field.Branch"]),"AJAX validation errors translated using field metadata");
                var attrs=new Microsoft.AspNetCore.Razor.TagHelpers.TagHelperAttributeList{ {"name","Form.BranchId"},{"data-val-required","The BranchId field is required."},{"data-val-range-min","1"} };
                var tag=new Microsoft.AspNetCore.Razor.TagHelpers.TagHelperOutput("select",attrs,(_,_)=>Task.FromResult<Microsoft.AspNetCore.Razor.TagHelpers.TagHelperContent>(new Microsoft.AspNetCore.Razor.TagHelpers.DefaultTagHelperContent()));
                new CustomerValidationTagHelper(display).Process(new Microsoft.AspNetCore.Razor.TagHelpers.TagHelperContext([],new Dictionary<object,object>(),"validation"),tag);
                Check(tag.Attributes["data-val-required"].Value.ToString()==display.Get("Validation.RequiredField",display["Field.Branch"])&&tag.Attributes["data-val-range-min"].Value.ToString()=="1","unobtrusive validation localized without changing constraints");
            }
        }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = ui; services.GetRequiredService<IHttpContextAccessor>().HttpContext = null; }
        Console.WriteLine($"PASS: {checks} resource/culture/fallback/placeholder/Admin/callback localization checks; no database/provider.");
    }
    private sealed class DisplayController:Microsoft.AspNetCore.Mvc.Controller { }
    private sealed class MemoryTempData:Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string,object> LoadTempData(HttpContext context)=>new Dictionary<string,object>();
        public void SaveTempData(HttpContext context,IDictionary<string,object> values) { }
    }
}
