using System.Security.Cryptography;
using System.Text;
namespace KD_Restaurant.Services.Ai;

// The application uses DistributedMemoryCache (one process). Serialize all Cart,
// Delivery and AI session users, load AFTER the gate, commit BEFORE releasing it.
// Bounded stripes avoid an unbounded session-lock dictionary. SQL applock also
// protects Action journal across connections; this is not a distributed cart store.
public sealed class AiCartSessionMiddleware(RequestDelegate next)
{
    private static readonly SemaphoreSlim[] Gates=Enumerable.Range(0,128).Select(_=>new SemaphoreSlim(1,1)).ToArray();
    public async Task InvokeAsync(HttpContext http)
    {
        if(!new[]{"/Cart","/Delivery","/AiChat"}.Any(p=>http.Request.Path.StartsWithSegments(p))) {await next(http);return;}
        var key=http.Request.Cookies[".AspNetCore.Session"]??http.Session.Id;
        var hash=SHA256.HashData(Encoding.UTF8.GetBytes(key));var gate=Gates[hash[0]%Gates.Length];
        await gate.WaitAsync(http.RequestAborted);
        try{await http.Session.LoadAsync(http.RequestAborted);await next(http);await http.Session.CommitAsync(http.RequestAborted);}
        finally{gate.Release();}
    }
}
