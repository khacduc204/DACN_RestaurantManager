using System.Net;
using System.Text.Json;
using KD_Restaurant.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

internal static class BookingIntegrationChecks
{
    public static async Task RunAsync(string url, Fixture fixture)
    {
        var db = fixture.Db;
        db.ChangeTracker.Clear();
        var otherBranch = new tblBranch { IsActive = true, BranchName = "Integration unassigned" };
        var dish = await db.tblMenuItem.AsNoTracking().Where(m => m.IsActive).Select(m => m.IdMenuItem).FirstAsync();
        var date = DateTime.Today.AddDays(131);
        db.Add(otherBranch);
        await db.SaveChangesAsync();
        var foreignTable = new tblTable { Area = new tblArea { IdBranch = otherBranch.IdBranch, isActive = true }, isActive = true };
        var servingTable = new tblTable { Area = new tblArea { IdBranch = 1, isActive = true }, isActive = true };
        db.AddRange(foreignTable, servingTable);
        await db.SaveChangesAsync();
        tblBooking Booking(int branch = 1, int status = 1) => new()
        {
            IdBranch = branch, IdCustomer = 1, IdStatus = status, isActive = true, BookingDate = date, TimeSlot = "18:00 - 20:00"
        };
        (tblOrder Order, tblOrder_detail Detail) Order(tblBooking booking)
        {
            var order = new tblOrder { Booking = booking, IdCustomer = 1, OrderDate = date, Status = 1,
                TotalAmount = 100000, OriginalAmount = 100000 };
            var detail = new tblOrder_detail { Order = order, IdMenuItem = dish, Quantity = 1,
                PriceSale = 100000, OriginalPrice = 100000, Amount = 100000 };
            db.Add(detail);
            return (order, detail);
        }
        tblMomoPayment Payment(tblOrder order, MomoPaymentState state)
        {
            var key = Guid.NewGuid().ToString("N");
            var payment = new tblMomoPayment { Order = order, PartnerCode = "test-partner", MomoOrderId = key, RequestId = key,
                OrderInfo = "Test order", Amount = 100000, OrderTotal = 100000, PaymentMethod = "Ví MoMo", State = state };
            db.Add(payment);
            return payment;
        }

        var foreign = Order(Booking(otherBranch.IdBranch));
        var foreignPayment = Payment(Order(Booking(otherBranch.IdBranch)).Order, MomoPaymentState.Pending);
        var ambiguous = Order(Booking());
        var contradicted = Payment(ambiguous.Order, MomoPaymentState.Failed);
        contradicted.TransId = 19830424;
        var received = Payment(ambiguous.Order, MomoPaymentState.Pending);
        var unknownPayment = Payment(Order(Booking()).Order, (MomoPaymentState)99);
        var serving = Booking(status: 2);
        serving.IdTable = servingTable.IdTable;
        serving.ServiceStartedAtUtc = DateTime.UtcNow.AddHours(-1);
        var open = Order(serving);
        var paid = Order(serving);
        paid.Order.PaymentTime = DateTime.Now;
        paid.Order.PaymentMethod = "Tiền mặt";
        paid.Order.TotalCost = 100000;
        var reserved = Booking();
        db.Add(reserved);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var admin = await BookingCancellationChecks.LoginAsync(url, 3);
        var token = await BookingCancellationChecks.TokenAsync(admin);
        var before = await Counts();
        using (var denied = await Post("/Admin/Bookings/Create", ("branchId", "1"), ("tableId", foreignTable.IdTable.ToString()),
            ("bookingDate", date.ToString("yyyy-MM-dd")), ("timeSlot", "18:00 - 20:00"), ("customerName", "Must not persist")))
            Require(denied.StatusCode == HttpStatusCode.Conflict && before == await Counts(), "admin Create rejects wrong-branch table atomically");
        using (var denied = await Post("/Admin/Bookings/Create", ("branchId", otherBranch.IdBranch.ToString()),
            ("bookingDate", date.ToString("yyyy-MM-dd")), ("timeSlot", "18:00 - 20:00")))
            Require(denied.StatusCode == HttpStatusCode.Forbidden && before == await Counts(), "admin Create requires the assigned branch");
        using (var created = await Post("/Admin/Bookings/Create", ("branchId", "1"), ("bookingDate", date.ToString("yyyy-MM-dd")),
            ("timeSlot", "16:00 - 17:00"), ("customerName", "Integration new customer")))
            Require(await Success(created) && await db.tblBooking.AnyAsync(b => b.BookingDate == date &&
                b.Customer.FullName == "Integration new customer" && b.IdBranch == 1), "authorized Create saves Booking and Customer together");

        using (var denied = await Post("/Admin/Bookings/UpdateOrderItem", ("detailId", foreign.Detail.Id.ToString()), ("quantity", "2")))
            Require(denied.StatusCode == HttpStatusCode.Forbidden &&
                await db.tblOrder_detail.AnyAsync(d => d.Id == foreign.Detail.Id && d.Quantity == 1), "legacy detail-only edit cannot bypass branch/evidence guard");
        using (var denied = await Post("/Admin/Bookings/AddMenuItem", ("bookingId", foreign.Order.IdBooking.ToString()!),
            ("orderId", foreign.Order.IdOrder.ToString()), ("menuItemId", dish.ToString()), ("quantity", "1")))
            Require(denied.StatusCode == HttpStatusCode.Forbidden && await db.tblOrder_detail.CountAsync(d => d.IdOrder == foreign.Order.IdOrder) == 1,
                "Add cannot mutate a sibling branch");
        using (var denied = await Post("/Admin/Bookings/UpdateOrderItem", ("detailId", ambiguous.Detail.Id.ToString()), ("quantity", "2")))
            Require(denied.StatusCode == HttpStatusCode.Conflict &&
                await db.tblOrder_detail.AnyAsync(d => d.Id == ambiguous.Detail.Id && d.Quantity == 1),
                "contradictory receipt blocks edits without rewriting evidence");
        var momoIndex = await admin.GetStringAsync("/Admin/MomoPayments");
        using (var denied = await Post("/Admin/MomoPayments/Reconcile", ("id", foreignPayment.Id.ToString())))
            Require(denied.StatusCode == HttpStatusCode.Redirect &&
                denied.Headers.Location?.OriginalString.Contains("AccessDenied", StringComparison.Ordinal) == true &&
                !momoIndex.Contains($"""value="{foreignPayment.Id}" """.TrimEnd(), StringComparison.Ordinal),
                "admin MoMo view and POST enforce branch scope");

        var cart = MembershipLockChecks.Controller(db, guestOrderId: ambiguous.Order.IdOrder);
        Require(await cart.ConfirmPayment(ambiguous.Order.IdOrder, "MOMO", 0)
            is RedirectToActionResult { ActionName: "Checkout" } &&
            await db.tblMomoPayment.CountAsync(p => p.IdOrder == ambiguous.Order.IdOrder) == 2, "Confirm fails closed before a gateway request");
        Require(await cart.ReconcilePayment(ambiguous.Order.IdOrder) is RedirectToActionResult { ActionName: "Checkout" } &&
            cart.TempData["PaymentError"] is string reconcileError && reconcileError.Contains("Có nhiều giao dịch", StringComparison.Ordinal),
            "customer reconciliation does not select arbitrarily among unresolved attempts");
        var callback = Fixture.Callback();
        callback.OrderId = received.MomoOrderId;
        callback.RequestId = received.RequestId;
        callback.TransId = 19830425;
        callback.Signature = Fixture.Sign(callback);
        Require(await fixture.Settlement.ProcessAsync(callback) && await fixture.Settlement.ProcessAsync(callback) &&
            await db.tblMomoPayment.AnyAsync(p => p.Id == received.Id && p.State == MomoPaymentState.NeedsReview) &&
            await db.tblOrder.AnyAsync(o => o.IdOrder == ambiguous.Order.IdOrder && o.PaymentTime == null) &&
            !await db.tblPointHistory.AnyAsync(h => h.ReferenceId == ambiguous.Order.IdOrder),
            "signed callback preserves receipt, fails closed and replay adds no Earn/Use");
        callback.OrderId = unknownPayment.MomoOrderId;
        callback.RequestId = unknownPayment.RequestId;
        callback.TransId++;
        callback.Signature = Fixture.Sign(callback);
        Require(!await fixture.Settlement.ProcessAsync(callback) && !await fixture.Settlement.ReconcileAsync(unknownPayment.Id) &&
            await db.tblMomoPayment.AnyAsync(p => p.Id == unknownPayment.Id && p.State == (MomoPaymentState)99 && p.TransId == null),
            "unknown payment state cannot be rewritten by callback or reconciliation");
        // Inject an inconsistent legacy receipt with no Order settlement.
        await db.tblMomoPayment.Where(p => p.Id == unknownPayment.Id).ExecuteUpdateAsync(row => row
            .SetProperty(p => p.State, MomoPaymentState.Succeeded).SetProperty(p => p.TransId, callback.TransId));
        Require(await cart.MomoReturn(callback) is RedirectToActionResult { ActionName: "Checkout" } &&
            await db.tblOrder.AnyAsync(o => o.IdOrder == unknownPayment.IdOrder && o.PaymentTime == null),
            "Return does not show success for an unverified Succeeded receipt or mutate the order");

        var html = await admin.GetStringAsync($"/Admin/Bookings/CurrentOrder?bookingId={serving.IdBooking}&orderId={paid.Order.IdOrder}");
        Require(html.Contains($"Đơn #{paid.Order.IdOrder}") && html.Contains($"Đơn #{open.Order.IdOrder}") &&
            !html.Contains("""id="finishBookingForm""") && !html.Contains("""id="completeOrderBtn"""),
            "paid Order view lists both identities and hides Finish while another Order is outstanding");
        using var customer = await BookingCancellationChecks.LoginAsync(url, 1);
        html = await customer.GetStringAsync($"/Cart/Checkout/{paid.Order.IdOrder}");
        Require(!html.Contains("""id="paymentForm"""), "paid Checkout offers no payment form");
        html = await customer.GetStringAsync($"/Cart/Checkout/{open.Order.IdOrder}");
        Require(html.Contains("""id="paymentForm"""), "verified Open Order retains its Checkout form");
        html = await admin.GetStringAsync($"/Admin/Bookings/Invoice?bookingId={ambiguous.Order.IdBooking}&orderId={ambiguous.Order.IdOrder}&autoPrint=true");
        Require(html.Contains("""data-financial-state="Unknown""") && html.Contains("const autoPrint = false"),
            "unverified Invoice is flagged and does not auto-print");
        html = await admin.GetStringAsync($"/Admin/Bookings?date={date:yyyy-MM-dd}&statusId=1");
        Require(System.Text.RegularExpressions.Regex.IsMatch(html,
            $"""data-action="cancel-booking"\s+data-booking-id="{reserved.IdBooking}" """.TrimEnd()) &&
            !System.Text.RegularExpressions.Regex.IsMatch(html,
                $"""data-action="cancel-booking"\s+data-booking-id="{ambiguous.Order.IdBooking}" """.TrimEnd()),
            "booking list only offers Cancel when obligations allow it");

        async Task<HttpResponseMessage> Post(string path, params (string Key, string Value)[] fields)
        {
            using var form = new FormUrlEncodedContent(fields.Append((Key: "__RequestVerificationToken", Value: token))
                .Select(x => KeyValuePair.Create(x.Key, x.Value)));
            return await admin.PostAsync(path, form);
        }
        async Task<(int Bookings, int Customers)> Counts() => (await db.tblBooking.CountAsync(), await db.tblCustomer.CountAsync());
    }

    private static async Task<bool> Success(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) return false;
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("success").GetBoolean();
    }

    private static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException("INTEGRATION FAIL: " + message);
        Console.WriteLine("INTEGRATION PASS: " + message);
    }
}
