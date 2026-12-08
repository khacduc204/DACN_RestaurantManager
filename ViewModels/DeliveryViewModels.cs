using System.ComponentModel.DataAnnotations;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
namespace KD_Restaurant.ViewModels;

public sealed class DeliveryCheckoutForm
{
    public Guid RequestKey { get; set; }
    [Range(1,int.MaxValue,ErrorMessage="Chọn chi nhánh giao hàng.")] public int BranchId { get; set; }
    [Required(ErrorMessage="Nhập tên người nhận."),StringLength(200,ErrorMessage="Tên người nhận tối đa 200 ký tự.")] public string RecipientName { get; set; }="";
    [Required(ErrorMessage="Nhập số điện thoại."),RegularExpression(@"[+0-9 ()\-]{8,30}",ErrorMessage="Số điện thoại không hợp lệ.")] public string Phone { get; set; }="";
    [Required(ErrorMessage="Nhập địa chỉ giao hàng."),StringLength(1000,ErrorMessage="Địa chỉ tối đa 1000 ký tự.")] public string Address { get; set; }="";
    [StringLength(1000,ErrorMessage="Ghi chú tối đa 1000 ký tự.")] public string? Note { get; set; }
    public DeliveryMode Mode { get; set; }=DeliveryMode.Immediate;
    public DateTime? ScheduledLocal { get; set; }
    [StringLength(50,ErrorMessage="Mã khuyến mãi tối đa 50 ký tự.")] public string? PromotionCode { get; set; }
    [Range(0,int.MaxValue,ErrorMessage="Điểm sử dụng phải là số nguyên không âm.")] public int Points { get; set; }
    public bool ConfirmOrder { get; set; }
    public DeliveryPaymentChoice PaymentChoice { get; set; }=DeliveryPaymentChoice.Cod;
}
public sealed class DeliveryCheckoutPage
{
    public DeliveryCheckoutForm Form { get; set; }=new();
    public List<tblBranch> Branches { get; set; }=[];
    public List<CartItem> Items { get; set; }=[];
    public List<PromotionOffer> Offers { get; set; }=[];
    public DeliveryQuote? Quote { get; set; }
}
public sealed class DeliveryDetailsPage
{
    public List<VnpayPayment> Attempts { get; set; }=[];
    public List<VnpayRefund> Refunds { get; set; }=[];
    public tblOrder Order { get; set; }=null!;
    public List<tblOrderDeliveryEvent> Events { get; set; }=[];
    public PaymentLedgerSummary? Ledger { get; set; }
    public List<DeliveryState> NextStates { get; set; }=[];
    public bool CanCollect { get; set; }
    public bool CanCancel { get; set; }
}
public sealed class DeliverySettingForm
{
    [Range(1,int.MaxValue,ErrorMessage="Chọn chi nhánh cần cấu hình.")] public int BranchId { get; set; }
    public bool IsEnabled { get; set; }
    [Range(0,int.MaxValue,ErrorMessage="Phí giao phải là số nguyên không âm.")] public int FlatFee { get; set; }
    [Range(0,int.MaxValue,ErrorMessage="Ngưỡng miễn phí phải là số nguyên không âm hoặc để trống.")] public int? FreeShippingThreshold { get; set; }
    public string? RowVersion { get; set; }
}
