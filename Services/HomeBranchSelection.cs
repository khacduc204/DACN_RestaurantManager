using KD_Restaurant.Extensions;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services;

// Presentation adapter: reuse the existing cart branch preference; never change a draft/order.
public sealed class HomeBranchSelection(KDContext db)
{
    public static int? Preferred(ISession? session)
    {
        if (session == null) return null;
        var cart = session.GetObjectFromJson<List<CartItem>>("Cart") ?? [];
        return session.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft")?.IdBranch
            ?? (cart.Count > 0 ? session.GetObjectFromJson<AiConversationContext>("AiDeliveryPreparation")?.BranchId : null)
            ?? (int.TryParse(session.GetString("CartPromotionBranch"), out var id) ? id : null);
    }
    public async Task<tblBranch> SelectAsync(ISession session, int branchId)
    {
        var branch = await db.tblBranch.AsNoTracking().SingleOrDefaultAsync(b => b.IdBranch == branchId && b.IsActive)
            ?? throw new OrderValueException("Chi nhánh không tồn tại hoặc đã ngừng hoạt động.");
        var draft = session.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft");
        if (draft != null && draft.IdBranch != branchId)
            throw new OrderValueException("Bản nháp đặt bàn đang gắn với chi nhánh khác. Vui lòng xử lý tại checkout; không tự đổi bản nháp.");
        var cart = session.GetObjectFromJson<List<CartItem>>("Cart") ?? [];
        var prepared = cart.Count > 0 ? session.GetObjectFromJson<AiConversationContext>("AiDeliveryPreparation") : null;
        if (prepared?.BranchId is int preparedBranch && preparedBranch != branchId)
            throw new OrderValueException("Bản nháp giao hàng đang gắn với chi nhánh khác. Vui lòng kiểm tra tại checkout.");
        if (session.GetString("DeliveryQuote") != null && Preferred(session) != branchId)
            throw new OrderValueException("Đang có báo giá giao hàng. Vui lòng đổi chi nhánh tại checkout để được tính lại.");
        var type = ComboCatalog.SelectedType(session);
        if (type.HasValue) await new ComboCatalog(db).ValidateCartAsync(cart, branchId, type.Value);
        else foreach (var item in cart)
            if (await new ComboCatalog(db).ProductAsync(item.ProductKey, branchId, null) == null)
                throw new OrderValueException($"Món/Combo {item.Title} không khả dụng tại chi nhánh này.");
        var code = session.GetString("CartPromotionCode");
        if (!string.IsNullOrWhiteSpace(code) && cart.Count > 0)
            await new PromotionCatalogService(db).QuoteAsync(branchId, OrderMoney.CartTotal(cart), code,
                OrderMoney.CartTotal(cart.Where(i => i.IdCombo.HasValue)), type ?? OrderType.DineIn);
        session.SetString("CartPromotionBranch", branchId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return branch;
    }
}
