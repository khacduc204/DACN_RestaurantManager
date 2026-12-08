using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services;

// Positive transport key = menu item; negative = Combo. Database IDs stay positive,
// stored separately, so product namespaces never collide. No synthetic item is persisted.
public sealed class ComboCatalog(KDContext db)
{
    public static string ScopeLabel(byte scope)=>scope switch{1=>"Chỉ ăn tại nhà hàng",2=>"Chỉ giao hàng",3=>"Cả hai hình thức",_=>"Phạm vi chưa hợp lệ"};
    public static bool Supports(byte scope,OrderType type)=>Enum.IsDefined(type)&&scope is >=1 and <=3&&(scope==3||scope==(byte)type);
    public static string ScopeWarning(tblCombo combo)=>combo.OrderTypeScope switch
    {
        1=>$"Combo {combo.Name} chỉ áp dụng khi ăn tại nhà hàng, không hỗ trợ giao hàng.",
        2=>$"Combo {combo.Name} chỉ áp dụng cho đơn giao hàng.",
        _=>$"Combo {combo.Name} không phù hợp hình thức phục vụ đã chọn."
    };
    public static void RequireScope(tblCombo combo,OrderType type)
    {
        if(!Supports(combo.OrderTypeScope,type))throw new OrderValueException(ScopeWarning(combo));
    }
    public static OrderType? SelectedType(ISession session)=>session.GetInt32("CartOrderType") is 1 or 2?(OrderType)session.GetInt32("CartOrderType")!.Value:null;
    public async Task SelectCartTypeAsync(ISession session,IEnumerable<CartItem> cart,OrderType type)
    {
        await RequireCartScopeAsync(cart,type);session.SetInt32("CartOrderType",(int)type);
    }
    public async Task RequireCartScopeAsync(IEnumerable<CartItem> cart,OrderType type)
    {
        if(!Enum.IsDefined(type))throw new OrderValueException("Hình thức phục vụ không hợp lệ.");
        var ids=cart.Where(c=>c.IdCombo.HasValue).Select(c=>c.IdCombo!.Value).Distinct().ToArray();
        var combos=await db.Combos.AsNoTracking().Where(c=>ids.Contains(c.IdCombo)).ToListAsync();
        if(combos.Count!=ids.Length)throw new OrderValueException("Có Combo không còn tồn tại; vui lòng cập nhật giỏ hàng.");
        var incompatible=combos.Where(c=>!Supports(c.OrderTypeScope,type)).ToList();
        if(incompatible.Count>0)throw new OrderValueException(string.Join(" ",incompatible.Select(ScopeWarning))+
            " Vui lòng chủ động sửa giỏ hàng hoặc đổi hình thức phục vụ; hệ thống không tự xóa món.");
    }
    public async Task<List<tblMenuItem>> ProductsAsync(int? branchId=null,OrderType? orderType=OrderType.DineIn)
    {
        var items=await db.tblMenuItem.AsNoTracking().Where(m=>m.IsActive&&m.Category!=null&&m.Category.IsActive).OrderBy(m=>m.Title).ToListAsync();
        items.AddRange((await Available(branchId,orderType).ToListAsync()).Select(AsProduct));return items;
    }
    // Browsing never filters by serving scope. Keep it distinct from purchase eligibility.
    public IQueryable<tblCombo> ForDisplay(int? branchId=null) => db.Combos.AsNoTracking()
        .Include(c=>c.Items).ThenInclude(i=>i.MenuItem).Include(c=>c.Branches)
        .Where(c=>c.IsActive&&c.Items.Any()&&c.Items.All(i=>i.Quantity>0&&i.MenuItem.IsActive&&i.MenuItem.Category!=null&&i.MenuItem.Category.IsActive)
            &&(!branchId.HasValue||c.ApplyToAllBranches||c.Branches.Any(b=>b.IdBranch==branchId)));

    public IQueryable<tblCombo> Available(int? branchId=null,OrderType? orderType=null) => ForDisplay(branchId)
        .Where(c=>c.OrderTypeScope>=1&&c.OrderTypeScope<=3&&(!orderType.HasValue||c.OrderTypeScope==3||c.OrderTypeScope==(byte)orderType.Value));

    public async Task<tblMenuItem?> ProductAsync(int key,int? branchId,OrderType? orderType=OrderType.DineIn)
    {
        if(key>0)return await db.tblMenuItem.AsNoTracking().SingleOrDefaultAsync(m=>m.IdMenuItem==key&&m.IsActive&&m.Category!=null&&m.Category.IsActive);
        if(key==int.MinValue||key==0)return null;
        var combo=await Available(branchId,orderType).SingleOrDefaultAsync(c=>c.IdCombo==-key);
        return combo==null?null:AsProduct(combo);
    }
    public static tblMenuItem AsProduct(tblCombo c) => new()
    {IdMenuItem=-c.IdCombo,Title="Combo: "+c.Name,Price=c.Price,Image=c.Image,IsActive=c.IsActive,Description=c.Description,
        Detail=string.Join("; ",c.Items.Select(i=>$"{i.MenuItem.Title} x {i.Quantity}"))};
    public async Task ValidateCartAsync(IEnumerable<CartItem> cart,int branchId,OrderType orderType=OrderType.DineIn)
    {
        await RequireCartScopeAsync(cart,orderType);
        foreach(var item in cart)
        {
            var product=await ProductAsync(item.ProductKey,branchId,orderType)??throw new OrderValueException("Món/Combo hoặc thành phần đã ngừng bán tại chi nhánh.");
            if(item.IdCombo.HasValue&&(item.Price!=product.Price||item.OriginalPrice!=product.Price))
                throw new OrderValueException("Giá Combo đã thay đổi. Vui lòng thêm lại Combo trước khi đặt.");
        }
    }
    public static tblOrder_detail Line(tblMenuItem product,int quantity) => new()
    {
        IdMenuItem=product.IdMenuItem>0?product.IdMenuItem:null,IdCombo=product.IdMenuItem<0?-product.IdMenuItem:null,
        ComboNameSnapshot=product.IdMenuItem<0?product.Title?.Replace("Combo: ",""):null,
        Quantity=quantity,PriceSale=OrderMoney.CatalogPrice(product.Price,product.PriceSale),OriginalPrice=product.Price,
        Amount=OrderMoney.Line(quantity,OrderMoney.CatalogPrice(product.Price,product.PriceSale))
    };
    public static tblOrder_detail Line(CartItem item) => new()
    {IdMenuItem=item.IdCombo.HasValue?null:item.IdMenuItem,IdCombo=item.IdCombo,ComboNameSnapshot=item.IdCombo.HasValue?item.Title:null,
        Quantity=item.Quantity,PriceSale=item.Price,OriginalPrice=item.OriginalPrice,Amount=OrderMoney.Line(item.Quantity,item.Price)};
}
