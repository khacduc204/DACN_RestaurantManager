using Microsoft.AspNetCore.Mvc.ViewFeatures;
using System.Collections;
namespace KD_Restaurant.Localization;

// The underlying dictionary alone owns consumption/Keep and cookie persistence.
// No translated text is ever written back by presentation code.
internal sealed class CustomerTempData(ITempDataDictionary source,CustomerText text):ITempDataDictionary
{
    private object? Display(string key,object? value)=>value is string s&&new[]{"Error","Message","Success","Warning","Notice"}.Any(k=>key.Contains(k,StringComparison.OrdinalIgnoreCase))?text.Message(s):value;
    public object? this[string key]{get=>Display(key,source[key]);set=>source[key]=value;}
    public ICollection<string> Keys=>source.Keys;
    public ICollection<object?> Values=>Keys.Select(k=>Display(k,source.Peek(k))).ToArray();
    public int Count=>source.Count;
    public bool IsReadOnly=>source.IsReadOnly;
    public void Add(string key,object? value)=>source.Add(key,value);
    public void Add(KeyValuePair<string,object?> item)=>source.Add(item);
    public void Clear()=>source.Clear();
    public bool Contains(KeyValuePair<string,object?> item)=>source.Contains(item);
    public bool ContainsKey(string key)=>source.ContainsKey(key);
    public void CopyTo(KeyValuePair<string,object?>[] array,int index){foreach(var pair in this)array[index++]=pair;}
    public IEnumerator<KeyValuePair<string,object?>> GetEnumerator()=>source.Select(p=>new KeyValuePair<string,object?>(p.Key,Display(p.Key,p.Value))).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
    public bool Remove(string key)=>source.Remove(key);
    public bool Remove(KeyValuePair<string,object?> item)=>source.Remove(item);
    public bool TryGetValue(string key,out object? value){var found=source.TryGetValue(key,out var raw);value=Display(key,raw);return found;}
    public void Load()=>source.Load();
    public void Save()=>source.Save();
    public void Keep()=>source.Keep();
    public void Keep(string key)=>source.Keep(key);
    public object? Peek(string key)=>Display(key,source.Peek(key));
}
