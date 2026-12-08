using System.Collections.Frozen;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
namespace KD_Restaurant.Localization;

public sealed class CustomerText(IStringLocalizer<SharedResources> text, IHttpContextAccessor accessor)
{
    private static readonly ResourceManager Resources = new("KD_Restaurant.Resources.SharedResources", typeof(SharedResources).Assembly);
    private static readonly Lazy<FrozenDictionary<string,string>> Sources = new(() => Resources.GetResourceSet(CultureInfo.InvariantCulture, true, true)!
        .Cast<System.Collections.DictionaryEntry>().Where(e => e.Value is string).GroupBy(e => Normalize((string)e.Value!))
        .ToFrozenDictionary(g => g.Key, g => (string)g.First().Key));
    private static readonly Lazy<FrozenDictionary<string,string>> EnglishSources = new(() => Resources.GetResourceSet(new CultureInfo("en-US"),true,true)!
        .Cast<System.Collections.DictionaryEntry>().Where(e=>e.Value is string).GroupBy(e=>Normalize((string)e.Value!))
        .ToFrozenDictionary(g=>g.Key,g=>(string)g.First().Key));
    private static readonly Lazy<(Regex Pattern, string Key, int Count)[]> Templates = new(() => Sources.Value
        .Where(p => Regex.IsMatch(p.Key, @"\{\d+\}"))
        .Select(p =>
        {
            var indexes = Regex.Matches(p.Key, @"\{(\d+)\}").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();
            var pattern = Regex.Escape(p.Key);
            foreach (var index in indexes.Distinct()) pattern = pattern.Replace(@"\{" + index + "}", "(?<p" + index + ">.{0,1000}?)");
            return (new Regex("^" + pattern + "$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(30)), p.Value, indexes.Max() + 1);
        }).ToArray());
    public bool Active => accessor.HttpContext?.Items.ContainsKey(CustomerLanguage.EnabledKey) == true;
    public string Language => Active && CultureInfo.CurrentUICulture.Name == "en-US" ? "en-US" : "vi-VN";
    public string this[string key] => Get(key);
    public string Navigation(string? path, string? title)
    {
        if(string.IsNullOrWhiteSpace(path))return Message(title);
        var fragment=(path??"").Split('#').Skip(1).FirstOrDefault()?.ToLowerInvariant();
        var anchor=fragment switch {"hero" or "home"=>"Ui.Home","about"=>"Ui.AboutUs","contact"=>"Ui.ContactUs","menu"=>"Ui.Menu",_=>null};
        if(anchor!=null)return Get(anchor);
        var route=(path??"").Split('?', '#')[0].TrimEnd('/').ToLowerInvariant();
        if(fragment!=null&&route=="")return Message(title);
        var key=route switch { "" or "/home" or "/home/index"=>"Ui.Home", "/about" or "/about/index"=>"Ui.AboutUs", "/contact" or "/contact/index"=>"Ui.ContactUs", "/menu" or "/menu/index" or "/home/menu"=>"Ui.Menu", "/combo" or "/combo/index"=>"Promotion.Combos", "/home/storelocator"=>"Ui.FindARestaurant", _=>null };
        return key==null?Message(title):Get(key);
    }
    public string Category(string? title)
    {
        var key=Normalize(title??"").ToLowerInvariant() switch { "món chính"=>"Category.Main", "món phụ" or "món ăn kèm"=>"Category.Side", "đồ uống"=>"Category.Drinks", "tráng miệng" or "món tráng miệng"=>"Category.Dessert", _=>null };
        return key==null?title??"":Get(key);
    }
    public string ValidationMessage(string value,string? field)
    {
        if(Regex.IsMatch(value,@"^The .+ field is required\.$"))return Get("Validation.RequiredField",Field(field));
        if(Regex.IsMatch(value,@"^(The (?:attempted )?value '.*' is (?:not valid|invalid)|A value is required|The field .+ must be a number)"))return InvalidField(field);
        if(Regex.IsMatch(value,@"^The .+ field is not a valid e-mail address\.$"))return Get("Validation.Email");
        return Message(value);
    }
    public string InvalidField(string? field)=>Get("Validation.InvalidField",Field(field));
    private string Field(string? name)=>Get("Field."+((name??"").Split('.').Last().ToLowerInvariant() switch
    {
        "idbranch" or "branchid"=>"Branch", "fullname" or "recipientname"=>"Name", "phone" or "phonenumber"=>"Phone", "email"=>"Email", "address"=>"Address", "bookingdate"=>"Date", "timeslot"=>"Time", "scheduledlocal"=>"Schedule", "numberguests"=>"Guests", "paymentmethod" or "paymentchoice"=>"Payment", "username"=>"UserName", "password"=>"Password", "confirmpassword"=>"ConfirmPassword", "firstname"=>"FirstName", "lastname"=>"LastName", _=>"Value"
    }));
    public string Get(string key, params object?[] args)
    {
        var fallback = Resources.GetString(key, CultureInfo.InvariantCulture) ?? "";
        var localized = Active ? text[key] : new LocalizedString(key, fallback);
        var value = localized.ResourceNotFound ? fallback : localized.Value;
        return args.Length == 0 ? value : string.Format(CultureInfo.CurrentCulture, value, args);
    }
    public string Message(string? value)
    {
        if (value == null) return "";
        if(Resources.GetString(value,CultureInfo.InvariantCulture)!=null)return Get(value);
        var normalized = Normalize(value);
        if (Sources.Value.TryGetValue(normalized, out var key)) return Get(key);
        if (Active&&EnglishSources.Value.TryGetValue(normalized,out key))return Get(key);
        if (Language != "en-US" || normalized.Length > 4000) return value;
        var parts=Regex.Split(value,@"(?<=\.)\s+(?=Combo |Vui lòng )");
        if(parts.Length>1)return string.Join(" ",parts.Select(Message));
        foreach (var template in Templates.Value)
        {
            Match match;
            try { match = template.Pattern.Match(normalized); }
            catch (RegexMatchTimeoutException) { continue; }
            if (match.Success) return Get(template.Key, Enumerable.Range(0, template.Count).Select(i => (object?)match.Groups["p" + i].Value).ToArray());
        }
        return value;
    }
    public object ClientData() => new { language = Language, strings = Resources.GetResourceSet(CultureInfo.InvariantCulture,true,true)!
        .Cast<System.Collections.DictionaryEntry>().ToDictionary(e=>(string)e.Key,e=>Get((string)e.Key)), aliases = Sources.Value };
    private static string Normalize(string value) => Regex.Replace(System.Net.WebUtility.HtmlDecode(value).Trim(), @"\s+", " ");
}
