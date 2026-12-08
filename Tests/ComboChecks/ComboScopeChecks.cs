using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Mvc;
using KD_Restaurant.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

internal static class ComboScopeChecks
{
    public static async Task<int> RunAsync(KDContext db,int comboId,int branchId,int historicalOrderId)
    {
        var cs=new SqlConnectionStringBuilder(db.Database.GetConnectionString());
        if(cs.DataSource!=@"(localdb)\MSSQLLocalDB"||!cs.InitialCatalog.StartsWith("KD_Combo_Test_"))throw new Exception("Scope tests require isolated Combo fixture");
        int count=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);count++;Console.WriteLine("PASS: "+label);}
        async Task Deny(Func<Task> action,string label){try{await action();}catch(OrderValueException){Check(true,label);return;}throw new Exception("Expected scope rejection: "+label);}
        var catalog=new ComboCatalog(db);var combo=await db.Combos.Include(c=>c.Items).ThenInclude(i=>i.MenuItem).SingleAsync(c=>c.IdCombo==comboId);
        var cart=new List<CartItem>{new(){IdCombo=comboId,Quantity=1,Price=combo.Price,OriginalPrice=combo.Price}};
        KD_Restaurant.Controllers.CartController CartController(ISession session)
        {
            var membership=new MembershipService(db);var network=new NoNetwork();
            return new(db,network,membership,NullLogger<KD_Restaurant.Controllers.CartController>.Instance,new MomoSettlementService(db,network,membership))
                {ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{Session=session}}};
        }
        foreach(byte scope in new byte[]{1,2,3})
        {
            combo.OrderTypeScope=scope;await db.SaveChangesAsync();
            Check(await catalog.ProductAsync(-comboId,branchId,null)!=null,$"unselected service type permits adding scope {scope}");
            var unselectedSession=new ScopeSession();await CartController(unselectedSession).AddToCart(-comboId,1);
            Check(unselectedSession.GetObjectFromJson<List<CartItem>>("Cart").Single().IdCombo==comboId&&ComboCatalog.SelectedType(unselectedSession)==null,
                $"Cart action adds scope {scope} without choosing a service type");
            foreach(var type in Enum.GetValues<OrderType>())
            {
                var browsingSession=new ScopeSession();browsingSession.SetInt32("CartOrderType",(int)type);
                var context=new ControllerContext{HttpContext=new DefaultHttpContext{Session=browsingSession}};
                var menu=new KD_Restaurant.Controllers.MenuController(db){ControllerContext=context};
                var menuResult=(ViewResult)await menu.Index(combosOnly:true);
                var menuModel=(MenuPageViewModel)menuResult.Model!;
                Check(menuModel.Combos.Any(c=>c.IdCombo==comboId&&c.OrderTypeScope==scope)&&menuModel.Items.Any(m=>m.IdMenuItem==-comboId),
                    $"Menu card and details remain visible for scope {scope} while selected {type}");
                var comboPage=new KD_Restaurant.Controllers.ComboController(db){ControllerContext=context};
                var comboResult=(ViewResult)await comboPage.Index(branchId);
                Check(((List<tblCombo>)comboResult.Model!).Any(c=>c.IdCombo==comboId&&c.OrderTypeScope==scope),
                    $"Combo catalog remains visible for scope {scope} while selected {type}");
                Check(ComboCatalog.SelectedType(browsingSession)==type,$"browsing scope {scope} never changes selected {type}");
                var allowed=ComboCatalog.Supports(scope,type);
                var beforeAdd=browsingSession.GetString("Cart");
                var add=(JsonResult)await CartController(browsingSession).AddToCart(-comboId,1);
                Check((bool)add.Value!.GetType().GetProperty("success")!.GetValue(add.Value)! == allowed,
                    $"Cart action enforces scope {scope} while selected {type}");
                if(!allowed)
                {
                    Check(((string)add.Value!.GetType().GetProperty("message")!.GetValue(add.Value)!).Contains(ComboCatalog.ScopeWarning(combo)),"JSON response contains exact customer-facing scope warning");
                    var normalPost=CartController(browsingSession);
                    normalPost.TempData=new TempDataDictionary(normalPost.HttpContext,new ScopeTempData());
                    var redirect=(RedirectToActionResult)await normalPost.AddCombo(comboId,1,branchId);
                    Check(redirect.ActionName=="Index"&&((string?)normalPost.TempData["BookingError"])?.Contains(ComboCatalog.ScopeWarning(combo))==true,"Combo form POST redirects with rendered Alert message instead of raw HTTP error");
                    Check(browsingSession.GetString("Cart")==beforeAdd&&ComboCatalog.SelectedType(browsingSession)==type,
                        "rejected add never changes cart or serving selection");
                }
                Check((await catalog.ProductAsync(-comboId,branchId,type)!=null)==allowed,$"SQL product scope {scope} / {type}");
                Check(await catalog.Available(branchId,type).AnyAsync(c=>c.IdCombo==comboId)==allowed,$"SQL catalog scope {scope} / {type}");
                if(allowed){await catalog.ValidateCartAsync(cart,branchId,type);Check(true,$"checkout accepts scope {scope} / {type}");}
                else await Deny(()=>catalog.ValidateCartAsync(cart,branchId,type),$"checkout rejects scope {scope} / {type}");
            }
        }
        Check(await catalog.ProductAsync(-comboId,branchId+999,OrderType.Delivery)==null,"Combo serving and branch scopes enforced independently");
        Check(!await catalog.ForDisplay(branchId+999).AnyAsync(c=>c.IdCombo==comboId),"display retains branch restrictions independently of serving scope");
        var session=new ScopeSession();session.SetObjectAsJson("Cart",cart);var originalCart=session.GetString("Cart");
        combo.OrderTypeScope=1;await db.SaveChangesAsync();await catalog.SelectCartTypeAsync(session,cart,OrderType.DineIn);
        await Deny(()=>catalog.SelectCartTypeAsync(session,cart,OrderType.Delivery),"switch to delivery rejects dine-in-only Combo");
        Check(ComboCatalog.SelectedType(session)==OrderType.DineIn&&session.GetString("Cart")==originalCart&&cart.Count==1,"rejected switch preserves selected type and complete cart");
        combo.OrderTypeScope=2;await db.SaveChangesAsync();await catalog.SelectCartTypeAsync(session,cart,OrderType.Delivery);
        await Deny(()=>catalog.SelectCartTypeAsync(session,cart,OrderType.DineIn),"switch to restaurant rejects delivery-only Combo");
        Check(ComboCatalog.SelectedType(session)==OrderType.Delivery&&session.GetString("Cart")==originalCart,"delivery selection preserved after rejected restaurant switch");
        await Deny(()=>catalog.ValidateCartAsync(cart,branchId),"default Admin POS/Booking availability rejects delivery-only Combo");
        var historical=await db.tblOrder.Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==historicalOrderId);
        OrderMoney.AssertInvariant(historical,historical.tblOrder_detail,1000);
        Check(historical.PaymentTime.HasValue&&historical.tblOrder_detail.Single().ComboNameSnapshot=="Combo snapshot"&&historical.PayableAmount==180000&&
            historical.tblOrder_detail.Single().UnitCostSnapshot==50000&&historical.tblOrder_detail.Single().ComboComponents.Single().QuantityPerCombo==2,
            "old paid Order retains snapshots and money after Combo scope changes");
        await using(var writer=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options))
        {
            await using var tx=await PaymentTransaction.BeginAsync(writer);
            var booking=await writer.tblBooking.FindAsync(historical.IdBooking);
            var order=new tblOrder{Booking=booking!,IdBooking=booking!.IdBooking,IdCustomer=historical.IdCustomer,OrderDate=DateTime.Now,
                TotalAmount=combo.Price,OriginalAmount=combo.Price,Status=1};
            order.tblOrder_detail.Add(ComboCatalog.Line(ComboCatalog.AsProduct(combo),1));writer.Add(order);
            bool rejected=false;try{await writer.SaveChangesAsync();}catch(OrderValueException){rejected=true;}
            await tx.RollbackAsync();Check(rejected,"SQL writer rejects new delivery-only Combo line on restaurant Order even if catalog API bypassed");
        }
        var promotion=new PromotionCatalogService(db);
        Check((await promotion.QuoteAsync(branchId,500000,"TESTCOMBO",400000,OrderType.DineIn)).DiscountAmount==40000,"Combo scope does not rewrite Promotion product/channel scope");
        await Deny(()=>promotion.QuoteAsync(branchId,500000,"TESTCOMBO",400000,OrderType.Delivery),"restaurant-only Promotion remains invalid for delivery");
        combo.OrderTypeScope=3;await db.SaveChangesAsync();
        await catalog.SelectCartTypeAsync(session,cart,OrderType.DineIn);await catalog.SelectCartTypeAsync(session,cart,OrderType.Delivery);
        Check(ComboCatalog.SelectedType(session)==OrderType.Delivery&&session.GetString("Cart")==originalCart,"both-scope Combo switches service type without removing cart lines");
        var other=new tblCombo{Name="Another restaurant-only Combo",Price=combo.Price,OrderTypeScope=1,Items=[new(){IdMenuItem=combo.Items.First().IdMenuItem,Quantity=1}]};
        db.Combos.Add(other);combo.OrderTypeScope=1;await db.SaveChangesAsync();
        var mixedCart=cart.Concat([new CartItem{IdCombo=other.IdCombo,Quantity=1,Price=other.Price,OriginalPrice=other.Price}]).ToList();
        session.SetObjectAsJson("Cart",mixedCart);var beforeWarning=session.GetString("Cart");
        try{await catalog.SelectCartTypeAsync(session,mixedCart,OrderType.Delivery);throw new Exception("Mixed invalid cart allowed");}
        catch(OrderValueException e){Check(e.Message.Contains(combo.Name)&&e.Message.Contains(other.Name),"switch warning names every incompatible Combo");}
        Check(session.GetString("Cart")==beforeWarning&&mixedCart.Count==2,"multi-Combo warning never deletes or modifies cart lines");
        combo.OrderTypeScope=3;await db.SaveChangesAsync();
        foreach(var invalid in new[]{0,4})
        {
            await using var tx=await db.Database.BeginTransactionAsync();bool denied=false;
            try{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblCombo SET OrderTypeScope={invalid} WHERE IdCombo={comboId}");}
            catch(SqlException e)when(e.Number==547){denied=true;}
            await tx.RollbackAsync();Check(denied,$"real SQL CHECK rejects scope {invalid}");
        }
        var marker="ScopeDefault_"+Guid.NewGuid().ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.tblCombo(Name,Price) VALUES({marker},100000)");
        Check(await db.Combos.AsNoTracking().Where(c=>c.Name==marker).Select(c=>c.OrderTypeScope).SingleAsync()==3,"SQL default scope is 3 when omitted by caller");
        return count;
    }
    private sealed class ScopeSession:ISession
    {
        private readonly Dictionary<string,byte[]> values=new();
        public bool IsAvailable=>true;public string Id=>"scope-fixture";public IEnumerable<string> Keys=>values.Keys;
        public void Clear()=>values.Clear();public void Remove(string key)=>values.Remove(key);public void Set(string key,byte[] value)=>values[key]=value;
        public bool TryGetValue(string key,out byte[] value)=>values.TryGetValue(key,out value!);
        public Task LoadAsync(CancellationToken cancellationToken=default)=>Task.CompletedTask;
        public Task CommitAsync(CancellationToken cancellationToken=default)=>Task.CompletedTask;
    }
    private sealed class ScopeTempData:ITempDataProvider
    {
        public IDictionary<string,object> LoadTempData(HttpContext context)=>new Dictionary<string,object>();
        public void SaveTempData(HttpContext context,IDictionary<string,object> values){}
    }
}
