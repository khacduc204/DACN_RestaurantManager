using KD_Restaurant.Models;
using KD_Restaurant.Services;
namespace KD_Restaurant.ViewModels;

public sealed record VnpayAdminRow(VnpayPayment Payment,string Customer,string Branch,VnpayRefundBalance? Balance,bool CapturedVerified);
public sealed record VnpayAdminList(IReadOnlyList<VnpayAdminRow> Rows,int Page,int TotalPages,string? Search,VnpayState? State,DateTime? From,DateTime? To,bool RefundSchemaReady);
public sealed record VnpayAdminDetail(VnpayAdminRow Row,IReadOnlyList<VnpayIpnEvent> Events,IReadOnlyList<VnpayRefund> Refunds,IReadOnlyList<VnpayRefundAudit> Audit,bool CanQuery,bool CanRefund,string RefundNotice,bool RefundSchemaReady = false)
{public bool IsDelivery {get;init;} public int DeliveryFee {get;init;}}
