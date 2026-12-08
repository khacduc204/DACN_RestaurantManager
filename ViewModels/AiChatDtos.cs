using System.ComponentModel.DataAnnotations;
using KD_Restaurant.Models;
namespace KD_Restaurant.ViewModels;
public sealed class AiChatRequest
{
    public Guid ConversationId { get; set; }
    public Guid RequestId { get; set; }
    [Required,StringLength(2000,MinimumLength=1)] public string Text { get; set; }="";
    public int? BranchId { get; set; }
    public OrderType? OrderType { get; set; }
    [Range(1,50)] public int? People { get; set; }
    [Range(1,100000000)] public int? Budget { get; set; }
    public DateTime? BookingDate { get; set; }
    [StringLength(5)] public string? TimeSlot { get; set; }
}
public sealed record AiProduct(int Key,string Name,int Price,string? Image,bool Combo,string Scope,bool Eligible,string Url)
{
    public IReadOnlyList<AiComboPart> Components { get; init; }=[];
    public IReadOnlyList<AiComboBranch> Branches { get; init; }=[];
    public bool AllBranches { get; init; }
    public string? UnavailableReason { get; init; }
}
public sealed record AiComboPart(int MenuItemId,string Name,int Quantity);
public sealed record AiComboBranch(int Id,string Name);
public sealed record AiPromotion(string Code,string Name,int DiscountAmount);
public sealed record AiReply(string Text,IReadOnlyList<AiProduct> Products,bool Replay=false,IReadOnlyList<AiPromotion>? Promotions=null)
{
    public Guid ConversationId { get; init; }
    public Guid RequestId { get; init; }
    public AiConversationContext? Context { get; init; }
    public IReadOnlyList<KD_Restaurant.Services.Ai.AiActionPreview> Actions { get; init; }=[];
}
public sealed class AiConversationContext
{
    public int? Budget { get; set; }
    public int? People { get; set; }
    public int? BranchId { get; set; }
    public OrderType? OrderType { get; set; }
    public DateTime? BookingDate { get; set; }
    public string? TimeSlot { get; set; }
    public bool BookingRequested { get; set; }
    public string? PaymentChoice { get; set; }
}
