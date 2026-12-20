using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Text.Json;
using System.Security.Cryptography;

namespace KD_Restaurant.Services;

public sealed record BookingRefundPreview(BookingRefundObligation? Absence, BookingRefundObligation Restaurant)
{
    public static long FeeFor(long basis) => (long)decimal.Round(basis*.20m,0,MidpointRounding.AwayFromZero);
    public string Token => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Absence, Restaurant })));
}

public sealed partial class VnpayRefundService
{
    internal static async Task<bool> HasBookingStoreAsync(KDContext context) =>
        context.Database.IsSqlServer() && await context.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN OBJECT_ID(N'dbo.tblBookingRefundObligation', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]").SingleAsync()==1;

    // Only the separate Booking journal is written. No provider request or provider-success evidence.
    internal async Task<BookingRefundPreview?> PreviewBookingAsync(ClaimsPrincipal caller, tblBooking booking,
        IReadOnlyCollection<tblOrder> orders, bool sandbox)
    {
        if (orders.Count==0 || !await HasBookingStoreAsync(db) ||
            !await PaymentLedgerStore.AvailableAsync(db) || !await VnpayRefundStore.AvailableAsync(db) ||
            !await VnpayStore.AvailableAsync(db) || !await access.RouteAsync(caller,"BookingWorkflow","ProcessRefund")) return null;
        var ids=orders.Select(o=>o.IdOrder).ToArray();
        if (orders.Any(o=>o.IdBooking!=booking.IdBooking || o.IdCustomer!=booking.IdCustomer || o.OrderType!=OrderType.DineIn ||
            o.HasVoidMarker || o.TimeIn!=null || o.TimeOut!=null || o.DeliveryFeeAmount!=0 || o.TotalAmount==null) ||
            await db.tblMomoPayment.AnyAsync(m=>ids.Contains(m.IdOrder)) ||
            await db.Set<BookingRefundObligation>().AnyAsync(x=>x.BookingId==booking.IdBooking)) return null;
        var rows=await db.OrderPayments.AsNoTracking().Where(p=>ids.Contains(p.IdOrder)).OrderBy(p=>p.CreatedAtUtc).ThenBy(p=>p.Id).ToListAsync();
        var providers=await db.VnpayPayments.AsNoTracking().Where(v=>ids.Contains(v.IdOrder)).ToListAsync();
        if (providers.Any(v=>v.ReviewReason!=null || v.Environment!="Sandbox" || !rows.Any(p=>VnpayStore.Matches(p,v))) ||
            rows.Any(p=>p.IsDisputed || p.RefundedAtUtc!=null || p.Status is not (LedgerStatus.Confirmed or LedgerStatus.Failed or LedgerStatus.Cancelled))) return null;
        var refunds=await db.VnpayRefunds.AsNoTracking().Where(r=>ids.Contains(r.IdOrder)).ToListAsync();
        if (refunds.Any(r=>r.State is VnpayRefundState.Pending or VnpayRefundState.Unknown) || refunds.Any(r=>!providers.Any(v=>v.Id==r.VnpayPaymentId && v.IdOrder==r.IdOrder && v.OrderPaymentId==r.OrderPaymentId &&
                v.State==VnpayState.Succeeded && v.Amount==r.CapturedSnapshot)) ||
            await db.VnpayRefunds.AnyAsync(r=>ids.Contains(r.IdOrder) && r.State==VnpayRefundState.Succeeded &&
                !db.VnpayRefundAudits.Any(a=>a.RefundId==r.Id && a.Outcome=="SUCCEEDED" && a.AmountDelta==-r.Amount))) return null;
        var adjustments=await db.OrderPaymentAdjustments.AsNoTracking().Where(a=>ids.Contains(a.IdOrder)).ToListAsync();
        var points=await db.tblPointHistory.AsNoTracking().Where(h=>h.ReferenceId.HasValue && ids.Contains(h.ReferenceId.Value))
            .Select(h=>new {h.ReferenceId,h.Points,h.ChangeType,h.IdCard,Owner=h.MembershipCard!.IdCustomer}).ToListAsync();
        if(points.Any(h=>h.Owner!=booking.IdCustomer || h.ChangeType is not ("Use" or "Earn") || h.Points<=0) ||
            points.Select(h=>h.IdCard).Distinct().Count()>1) return null;
        if(points.Count!=0 && await db.tblMembershipCard.CountAsync(c=>c.IdCustomer==booking.IdCustomer)!=1)return null;
        var sources=new List<BookingRefundSource>();
        long basis=0, used=0, value=0, earned=0;
        foreach(var order in orders.OrderBy(o=>o.IdOrder))
        {
            var lines=rows.Where(p=>p.IdOrder==order.IdOrder).ToArray();
            var paid=order.PaymentTime.HasValue;
            var history=points.Where(p=>p.ReferenceId==order.IdOrder).ToArray();
            if (history.Where(h=>h.ChangeType=="Use").Sum(h=>(long)h.Points)!=(paid?order.PointsRedeemed??0:0) ||
                history.Where(h=>h.ChangeType=="Earn").Sum(h=>(long)h.Points)!=(paid?order.PointsEarned??0:0)) return null;
            basis+=order.AmountAfterPromotion;
            if(paid){used+=order.PointsRedeemed??0; value+=order.RedeemAmount??0; earned+=order.PointsEarned??0;}
            if(lines.Length==0)
            {
                if(!paid)continue;
                if(order.PaymentMethod==BookingFinancialEvidence.Cash && order.TotalCost>0 && order.TotalCost==order.PayableAmount)
                    sources.Add(new(order.IdOrder,null,LedgerMethod.Cash,order.TotalCost.Value,0,0,0));
                else if(order.PayableAmount!=0 || order.PointsRedeemed is not >0)return null;
                continue;
            }
            var summary=PaymentLedgerSummary.Calculate(order,lines,providerEvidence:providers);
            if (!summary.Verified || summary.Held!=0 || summary.FullyCollected!=paid ||
                lines.Any(p=>p.Status!=LedgerStatus.Confirmed && (p.PaymentProvider!=LedgerProvider.Vnpay ||
                    !providers.Any(v=>v.OrderPaymentId==p.Id && v.TransactionStatus=="02" && v.ResponseCode is "00" or "09" or "10" or "11" or "12" or "13" or "24" or "51" or "65" or "75" or "79"))))return null;
            foreach(var row in lines.Where(p=>p.Status==LedgerStatus.Confirmed))
            {
                if(row.ClosedAtUtc!=null || row.ReconciledAtUtc!=null)return null;
                var method=adjustments.Where(a=>a.IdOrderPayment==row.Id).OrderByDescending(a=>a.Revision).FirstOrDefault()?.AfterMethod??row.PaymentMethod;
                if(method==LedgerMethod.Vnpay && (!sandbox || !options.Value.RefundEnabled ||
                    !await access.RouteAsync(caller,"VnpayTransactions","Refund")))return null;
                var balance=VnpayRefundBalance.Calculate(row.Amount,refunds.Where(r=>r.OrderPaymentId==row.Id));
                sources.Add(new(order.IdOrder,row.Id,method,row.Amount,balance.Refunded,balance.Held,0));
            }
        }
        if(sources.Count==0 && used==0)return null;
        var captured=sources.Sum(s=>(long)s.Captured);
        BookingRefundObligation? Quote(bool noShow)
        {
            var fee=noShow?BookingRefundPreview.FeeFor(basis):0;
            var deducted=Math.Min(captured,Math.Max(0,fee-value));
            var remaining=captured-deducted-sources.Sum(s=>s.AlreadyRefunded+s.Held);
            if(remaining<0)return null;
            var due=remaining;
            var available=sources.Sum(s=>s.Captured-s.AlreadyRefunded-s.Held);
            var allocation=new List<BookingRefundSource>();
            foreach(var s in sources)
            {
                var cap=s.Captured-s.AlreadyRefunded-s.Held;
                available-=cap;
                var share=(long)decimal.Round((decimal)due*s.Captured/captured,0,MidpointRounding.AwayFromZero);
                var amount=Math.Clamp(share,Math.Max(0,remaining-available),Math.Min(cap,remaining));
                allocation.Add(s with { Due=amount });
                remaining-=amount;
            }
            return new(){BookingId=booking.IdBooking,NoShow=noShow,Basis=basis,Fee=fee,PointValue=value,UsedPoints=used,
                ReversedEarn=earned,Captured=captured,Deducted=deducted,Due=due,SourcesJson=JsonSerializer.Serialize(allocation)};
        }
        return Quote(false) is {} restaurant ? new(Quote(true),restaurant) : null;
    }
}
