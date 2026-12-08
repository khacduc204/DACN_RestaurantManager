using System.Collections.Concurrent;
using KD_Restaurant.Options;
using Microsoft.Extensions.Options;
namespace KD_Restaurant.Services.Ai;
// Bounded sliding window per account. No identity or permission is supplied by AI.
public sealed class AiRequestGate(IOptions<GeminiOptions>? options=null,TimeProvider? clock=null)
{
    private readonly ConcurrentDictionary<int,Queue<DateTime>> users=new();
    private readonly ConcurrentDictionary<int,Queue<DateTime>> management=new();
    private readonly ConcurrentDictionary<Guid,byte> running=new();
    public int ChatLimit=>Math.Clamp(options?.Value.ChatRequestsPerMinute??15,1,60);
    public bool Admit(int user)=>Admit(users,user,ChatLimit);
    public bool AdmitManagement(int user)=>Admit(management,user,Math.Clamp(options?.Value.ConversationRequestsPerMinute??10,1,60));
    private bool Admit(ConcurrentDictionary<int,Queue<DateTime>> bucket,int user,int limit)
    {
        var now=(clock??TimeProvider.System).GetUtcNow().UtcDateTime;
        foreach(var p in bucket)lock(p.Value)if(p.Value.Count==0||p.Value.Last()<now.AddMinutes(-2))bucket.TryRemove(p.Key,out _);
        var q=bucket.GetOrAdd(user,_=>new());lock(q){while(q.TryPeek(out var t)&&t<=now.AddMinutes(-1))q.Dequeue();if(q.Count>=limit)return false;q.Enqueue(now);return true;}
    }
    public bool Enter(Guid id)=>running.TryAdd(id,0);
    public void Exit(Guid id)=>running.TryRemove(id,out _);
}
