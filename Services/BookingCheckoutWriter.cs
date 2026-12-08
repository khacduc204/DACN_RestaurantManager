using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services;

// Shared persistence portion of Cart's checkout. Caller owns authorization,
// customer contact validation and transaction; this never assigns or checks in a table.
public static class BookingCheckoutWriter
{
    public static async Task RequireAvailabilityAsync(KDContext db,int branchId,DateTime date,string slot,int guests,int? ignore=null,int? tableId=null)
    {
        BookingSchedule.RequireFuture(date,slot);
        if(guests is <1 or >100||!await db.tblBranch.AnyAsync(b=>b.IdBranch==branchId&&b.IsActive))throw new OrderValueException("Chi nhánh hoặc số khách không hợp lệ.");
        var ids=await db.tblTables.Where(t=>t.isActive&&t.Area!=null&&t.Area.isActive&&t.Area.IdBranch==branchId&&
            (!tableId.HasValue||t.IdTable==tableId)&& (t.Type==null||!t.Type.MaxSeats.HasValue||t.Type.MaxSeats>=guests)).Select(t=>t.IdTable).ToArrayAsync();
        var bookings=await TableAvailability.ReadAsync(db,ids);
        if(!ids.Any(id=>TableAvailability.Fits(bookings.Where(b=>b.IdTable==id),date,slot,ignore)))throw new OrderValueException("Chưa còn bàn phù hợp trong khoảng sử dụng. Vui lòng chọn giờ khác.");
    }
    public static async Task<(tblBooking Booking,tblOrder? Order)> StageAsync(KDContext db,BookingCheckoutDraft draft,tblCustomer customer,MomoSettlementService settlement,int redeemUnit)
    {
        if(db.Database.CurrentTransaction==null)throw new InvalidOperationException("Booking checkout requires a transaction.");
        if(draft.RequestKey==Guid.Empty)throw new OrderValueException("Thiếu mã Checkout.");
        if(db.Database.IsSqlServer())await db.Database.ExecuteSqlInterpolatedAsync($"SELECT IdBooking FROM dbo.tblBooking WITH(UPDLOCK,HOLDLOCK) WHERE CheckoutRequestKey={draft.RequestKey}");
        var existing=await db.tblBooking.Include(b=>b.tblOrder).SingleOrDefaultAsync(b=>b.CheckoutRequestKey==draft.RequestKey);
        if(existing!=null)
        {
            if(existing.IdCustomer!=customer.IdCustomer)throw new UnauthorizedAccessException();
            if(!existing.CheckoutCompleted&&existing.tblOrder.Count>1)throw new InvalidOperationException("Checkout có nhiều Order; cần kiểm tra dữ liệu.");
            return(existing,existing.tblOrder.OrderBy(o=>o.IdOrder).FirstOrDefault());
        }
        await new ComboCatalog(db).ValidateCartAsync(draft.Cart,draft.IdBranch);
        await RequireAvailabilityAsync(db,draft.IdBranch,draft.BookingDate,draft.TimeSlot,draft.NumberGuests);
        var booking=new tblBooking{IdBranch=draft.IdBranch,BookingDate=draft.BookingDate.Date,TimeSlot=draft.TimeSlot.Trim(),NumberGuests=draft.NumberGuests,
            Note=string.IsNullOrWhiteSpace(draft.Note)?"Khách chưa để lại ghi chú":draft.Note.Trim(),isActive=true,CheckoutCompleted=false,CheckoutRequestKey=draft.RequestKey,IdCustomer=customer.IdCustomer,Customer=customer,IdStatus=1,Email=draft.Email};
        db.tblBooking.Add(booking);
        if(draft.Cart.Count==0){await db.SaveChangesAsync();return(booking,null);}
        var order=BookingOrderCreation.StageForNewBooking(db,booking,DateTime.Now);order.IsPristineDraft=false;order.PaymentMethod="Chưa xác định";order.Notes=booking.Note;
        await db.SaveChangesAsync();
        foreach(var item in draft.Cart){var line=ComboCatalog.Line(item);line.IdOrder=order.IdOrder;db.tblOrder_detail.Add(line);}
        order.OriginalAmount=OrderMoney.CartOriginalTotal(draft.Cart);order.TotalAmount=OrderMoney.CartTotal(draft.Cart);await db.SaveChangesAsync();
        if(!string.IsNullOrWhiteSpace(draft.PromotionCode))
        {
            booking.Branch=await db.tblBranch.SingleAsync(b=>b.IdBranch==draft.IdBranch);
            await OrderPromotionService.StageSnapshotAsync(db,order,draft.PromotionCode);
            if(draft.PromotionPreviewDiscount!=order.PromotionDiscountAmount)throw new OrderValueException("Giá trị khuyến mãi đã thay đổi. Vui lòng kiểm tra lại Checkout trước khi đặt bàn.");
            await new PromotionUsageService(db,settlement).CheckAvailableAsync(order.Promotion!.IdPromotion,customer.IdCustomer,order.IdOrder);
            OrderMoney.AssertInvariant(order,order.tblOrder_detail,redeemUnit);await db.SaveChangesAsync();
        }
        return(booking,order);
    }
}
