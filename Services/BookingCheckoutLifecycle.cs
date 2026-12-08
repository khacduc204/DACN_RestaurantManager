using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services;

// No network, payment result fabrication, table assignment or email. Caller owns the SQL transaction.
public static class BookingCheckoutLifecycle
{
    public static async Task ValidateAsync(KDContext db,tblBooking booking,tblOrder? order,int redeemUnit)
    {
        if(booking.CheckoutCompleted)return;
        if(db.Database.CurrentTransaction==null)throw new InvalidOperationException("Checkout completion requires a transaction.");
        if(!booking.isActive||booking.IdStatus!=1||booking.IdTable.HasValue||booking.ServiceStartedAtUtc.HasValue||booking.ServiceEndedAtUtc.HasValue)
            throw new OrderValueException("Checkout không còn hợp lệ; vui lòng liên hệ nhà hàng.");
        if(db.Database.IsSqlServer())await db.Database.ExecuteSqlInterpolatedAsync($"SELECT IdBranch FROM dbo.tblBranch WITH(UPDLOCK,HOLDLOCK) WHERE IdBranch={booking.IdBranch}");
        await BookingCheckoutWriter.RequireAvailabilityAsync(db,booking.IdBranch??0,booking.BookingDate,booking.TimeSlot??"",booking.NumberGuests??0,booking.IdBooking);
        if(order==null)return;
        if(order.IdBooking!=booking.IdBooking||order.IdCustomer!=booking.IdCustomer||order.OrderType!=OrderType.DineIn)
            throw new OrderValueException("Quan hệ Checkout/khách hàng không hợp lệ.");
        var lines=await db.tblOrder_detail.Include(d=>d.ComboComponents).Where(d=>d.IdOrder==order.IdOrder).ToListAsync();
        var catalog=new ComboCatalog(db);
        foreach(var line in lines)
        {
            var product=await catalog.ProductAsync(line.IdCombo.HasValue?-line.IdCombo.Value:line.IdMenuItem??0,booking.IdBranch,OrderType.DineIn);
            if(product==null||OrderMoney.CatalogPrice(product.Price,product.PriceSale)!=line.PriceSale)
                throw new OrderValueException("Món/Combo hoặc giá đã thay đổi. Vui lòng liên hệ nhà hàng; không tự sửa snapshot.");
            if(line.IdCombo.HasValue)
            {
                var current=await db.Set<tblComboItem>().Where(c=>c.IdCombo==line.IdCombo.Value).OrderBy(c=>c.IdMenuItem).Select(c=>new{c.IdMenuItem,c.Quantity}).ToListAsync();
                var frozen=line.ComboComponents.OrderBy(c=>c.IdMenuItem).Select(c=>new{c.IdMenuItem,Quantity=c.QuantityPerCombo}).ToList();
                if(!current.SequenceEqual(frozen))throw new OrderValueException("Thành phần Combo đã thay đổi; cần xác nhận lại Checkout.");
            }
        }
        OrderMoney.AssertInvariant(order,lines,redeemUnit);
    }
    public static async Task CompleteAsync(KDContext db,tblBooking booking,tblOrder? order,int redeemUnit)
    {
        await ValidateAsync(db,booking,order,redeemUnit);
        booking.CheckoutCompleted=true;
        await db.SaveChangesAsync();
    }
    public static async Task SelectRestaurantMethodAsync(KDContext db,tblOrder order,string method)
    {
        if(db.Database.CurrentTransaction==null||method is not("Thanh toán tại nhà hàng" or "Chuyển khoản ngân hàng"))throw new InvalidOperationException("Invalid checkout method transition.");
        // Exact header-only transition after verified failed provider evidence; receipts remain immutable.
        var rows=await db.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==order.IdOrder).ToListAsync();
        var summary=PaymentLedgerSummary.Calculate(order,rows,providerEvidence:await VnpayStore.EvidenceAsync(db,rows));
        if(!summary.Verified||summary.Confirmed!=0||summary.Held!=0||rows.Any(p=>p.Status!=LedgerStatus.Failed)||order.PaymentTime.HasValue||order.TotalCost.HasValue||order.PointsRedeemed.GetValueOrDefault()!=0||order.RedeemAmount.GetValueOrDefault()!=0)
            throw new OrderValueException("Chưa đủ bằng chứng đổi phương thức; không thanh toán thêm.");
        db.LedgerCheckoutMethodOrderId=order.IdOrder;
        try{order.PaymentMethod=method;await db.SaveChangesAsync();}
        finally{db.LedgerCheckoutMethodOrderId=null;}
    }
}
