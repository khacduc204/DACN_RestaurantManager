using KD_Restaurant.Models;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Security;

public sealed class AdminResourceAccess(KDContext db, AccessControl access)
{
    public async Task<bool> AllowedAsync(ActionExecutingContext context, string controller, string action)
    {
        if (PermissionCatalog.GlobalOnly(controller)) return true;
        var scope = await access.BranchesAsync(context.HttpContext.User);
        var values = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, object? value)
        {
            if (value is int id && id > 0) { if (!values.TryGetValue(name, out var list)) values[name] = list = new(); list.Add(id); }
        }
        foreach (var pair in context.ActionArguments)
        {
            Add(pair.Key, pair.Value);
            if (pair.Value?.GetType().Namespace == "KD_Restaurant.ViewModels")
                foreach (var property in pair.Value.GetType().GetProperties()) Add(property.Name, property.GetValue(pair.Value));
        }
        IEnumerable<int> Ids(params string[] names) => names.Where(values.ContainsKey).SelectMany(n => values[n]).Distinct();
        foreach (var id in Ids("BranchId", "IdBranch")) if (!await scope.AnyAsync(b => b.IdBranch == id)) return false;
        foreach (var id in Ids("BookingId").Concat(controller == "Bookings" ? Ids("id") : []))
            if (!await db.tblBooking.AnyAsync(b => b.IdBooking == id && scope.Any(br => br.IdBranch == b.IdBranch))) return false;
        foreach (var id in Ids("OrderId").Concat(controller=="Delivery"?Ids("id"):[]))
            if (!await db.tblOrder.AnyAsync(o => o.IdOrder == id &&
                (o.OrderType==OrderType.Delivery ? o.Delivery!=null && scope.Any(b=>b.IdBranch==o.Delivery.IdBranch) :
                o.Booking!=null && scope.Any(b=>b.IdBranch==o.Booking.IdBranch)))) return false;
        foreach (var id in Ids("DetailId"))
            if (!await db.tblOrder_detail.AnyAsync(d => d.Id == id && d.Order != null && d.Order.Booking != null && scope.Any(b => b.IdBranch == d.Order.Booking.IdBranch))) return false;
        foreach (var id in Ids("TableId").Concat(controller == "Tables" && action is "Edit" or "Delete" ? Ids("Id") : []))
            if (!await db.tblTables.AnyAsync(t => t.IdTable == id && t.Area != null && scope.Any(b => b.IdBranch == t.Area.IdBranch))) return false;
        foreach (var id in Ids("AreaId"))
            if (!await db.tblArea.AnyAsync(a => a.IdArea == id && scope.Any(b => b.IdBranch == a.IdBranch))) return false;
        if(controller=="Tables" && action is "EditArea" or "DeleteArea")
            foreach(var id in Ids("Id")) if(!await db.tblArea.AnyAsync(a=>a.IdArea==id&&scope.Any(b=>b.IdBranch==a.IdBranch)))return false;
        if (controller == "Branch") foreach (var id in Ids("id")) if (!await scope.AnyAsync(b => b.IdBranch == id)) return false;
        if ((controller=="VnpayTransactions" || controller=="PaymentLedger" && (action is "VnpayQr" or "VnpayQuery")) &&
            context.ActionArguments.TryGetValue("id",out var reference) && reference is Guid vnpayPaymentId)
        {
            if(!await db.VnpayPayments.AnyAsync(p=>p.Id==vnpayPaymentId && db.tblOrder.Any(o=>o.IdOrder==p.IdOrder &&
                (o.OrderType==OrderType.Delivery ? o.Delivery!=null && scope.Any(b=>b.IdBranch==o.Delivery.IdBranch) :
                o.Booking!=null && scope.Any(b=>b.IdBranch==o.Booking.IdBranch))))) return false;
        }
        if (controller == "MomoPayments" && action == "Reconcile")
        {
            // Payment IDs are bigint, unlike Booking/Order IDs. Resolve their branch on the server.
            if (!context.ActionArguments.TryGetValue("id", out var input) || input is not long paymentId || paymentId <= 0) return false;
            if (!await db.tblMomoPayment.AnyAsync(p => p.Id == paymentId && p.Order.Booking != null &&
                scope.Any(b => b.IdBranch == p.Order.Booking.IdBranch))) return false;
        }
        if (controller == "Bookings") foreach (var id in Ids("CustomerId"))
        {
            if (action is "Create" or "CounterQuote" && await access.RouteAsync(context.HttpContext.User, "Customer", "Index"))
            {
                if (!await db.tblCustomer.AnyAsync(c => c.IdCustomer == id && c.IsActive)) return false;
                continue;
            }
            if (!await db.tblBooking.AnyAsync(b => b.IdCustomer == id && scope.Any(br => br.IdBranch == b.IdBranch))) return false;
        }
        return true;
    }
}
