using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

internal static class BranchReadChecks
{
    public static async Task RunAsync(string url, Fixture fixture)
    {
        var db = fixture.Db;
        db.ChangeTracker.Clear();
        async Task<tblRole> EmployeeRole(string name)
        {
            var role = await db.tblRole.SingleOrDefaultAsync(r => r.RoleName == name);
            if (role == null)
            {
                role = new tblRole { IdRole = await db.tblRole.MaxAsync(r => r.IdRole) + 1, RoleName = name };
                db.Add(role);
                await db.SaveChangesAsync();
            }
            foreach (var key in new[] { PermissionKeys.BookingManagement, PermissionKeys.OrderManagement })
            {
                var grant = await db.tblRolePermission.FindAsync(role.IdRole, key);
                if (grant == null) db.Add(new tblRolePermission { IdRole = role.IdRole, PermissionKey = key, IsAllowed = true });
                else grant.IsAllowed = true;
            }
            return role;
        }

        var staffRole = await EmployeeRole(RoleNames.Staff);
        var managerRole = await EmployeeRole(RoleNames.Manager);
        void Employee(int id, tblRole role) => db.Add(new tblUser { IdUser = id, Role = role,
            UserName = $"branch-read-{id}", Password = "test-only", IsActive = true });
        Employee(381, staffRole);
        Employee(382, managerRole);
        Employee(383, managerRole);
        var branchB = new tblBranch { BranchName = "ScopeBranchB", IsActive = true };
        db.Add(branchB);
        await db.SaveChangesAsync();
        var date = DateTime.Today.AddYears(1);
        var dish = await db.tblMenuItem.AsNoTracking().FirstAsync(m => m.IsActive);
        tblOrder Serving(int branch, string name, string phone, int price)
        {
            var customer = new tblCustomer { FullName = name, PhoneNumber = phone, IsActive = true };
            var booking = new tblBooking { IdBranch = branch, Customer = customer, isActive = true, IdStatus = 2,
                BookingDate = date, ServiceStartedAtUtc = DateTime.UtcNow };
            var order = new tblOrder { Booking = booking, Customer = customer, OrderDate = date, Status = 1,
                TotalAmount = price, OriginalAmount = price, IsPristineDraft = false };
            db.Add(new tblOrder_detail { Order = order, IdMenuItem = dish.IdMenuItem, OriginalPrice = price,
                PriceSale = price, Amount = price, Quantity = 1 });
            return order;
        }
        var a = Serving(1, "ScopeGuestA", "0813810001", 38001);
        var b = Serving(branchB.IdBranch, "ScopeGuestB", "0813810002", 8739165);
        await db.SaveChangesAsync();
        var list = $"/Admin/Bookings?date={date:yyyy-MM-dd}&statusId=2";
        var serving = $"/Admin/Book?highlightBookingId={a.IdBooking}";
        var endpoints = new[] { "CurrentOrder", "Invoice" };
        string Page(string action, tblOrder order) => $"/Admin/Bookings/{action}?bookingId={order.IdBooking}&orderId={order.IdOrder}";
        using var staff = await BookingCancellationChecks.LoginAsync(url, 381);
        using var manager = await BookingCancellationChecks.LoginAsync(url, 382);
        using var admin = await BookingCancellationChecks.LoginAsync(url, 3);
        using var noGrant = await BookingCancellationChecks.LoginAsync(url, 383);

        async Task<string> Read(HttpClient client, string path, HttpStatusCode expected, bool allowA = false)
        {
            using var response = await client.GetAsync(path);
            var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Require(response.StatusCode == expected, $"{path} expected {expected}, got {response.StatusCode}");
            if (expected == HttpStatusCode.Redirect)
                Require(response.Headers.Location?.AbsolutePath == "/Account/AccessDenied", "permission denial");
            Require(!html.Contains("ScopeGuestB") && !html.Contains("0813810002") && !html.Contains("ScopeBranchB") &&
                !Regex.IsMatch(html, @"8[.,\s]?739[.,\s]?165"), "response exposed foreign branch data");
            if (!allowA)
                Require(!html.Contains("ScopeGuestA") && !html.Contains("0813810001") &&
                    !Regex.IsMatch(html, @"38[.,\s]?001"), "denial exposed local customer or invoice data");
            return html;
        }

        foreach (var client in new[] { staff, manager, admin })
        {
            foreach (var path in new[] { list, serving, Page("CurrentOrder", a), Page("Invoice", a) })
                Require((await Read(client, path, HttpStatusCode.OK, true)).Contains("ScopeGuestA"), "authorized A data visible");
            foreach (var action in endpoints)
            {
                await Read(client, Page(action, b), HttpStatusCode.NotFound);
                await Read(client, $"/Admin/Bookings/{action}?orderId={b.IdOrder}", HttpStatusCode.NotFound);
                await Read(client, $"/Admin/Bookings/{action}?bookingId={b.IdBooking}", HttpStatusCode.NotFound);
                await Read(client, $"/Admin/Bookings/{action}?bookingId={a.IdBooking}&orderId={b.IdOrder}", HttpStatusCode.NotFound);
            }
            await Read(client, $"{list}&branchId={branchB.IdBranch}", HttpStatusCode.Redirect);
        }
        foreach (var path in new[] { list, serving })
            await Read(noGrant, path, HttpStatusCode.Redirect);
        foreach (var action in endpoints) await Read(noGrant, Page(action, a), HttpStatusCode.NotFound);

        var tokenPattern = new Regex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        async Task PostItem(HttpClient actor, tblOrder order, bool allowed)
        {
            var token = tokenPattern.Match(await Read(actor, list, HttpStatusCode.OK, true)).Groups[1].Value;
            Require(token.Length > 0, "antiforgery token on authorized page");
            var before = await db.tblOrder_detail.CountAsync(d => d.IdOrder == order.IdOrder);
            using var response = await actor.PostAsync("/Admin/Bookings/AddMenuItem",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["BookingId"] = order.IdBooking!.Value.ToString(),
                    ["OrderId"] = order.IdOrder.ToString(), ["MenuItemId"] = dish.IdMenuItem.ToString(),
                    ["Quantity"] = "1", ["__RequestVerificationToken"] = token }));
            Require(response.StatusCode == (allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden), "POST permission");
            var body = await response.Content.ReadAsStringAsync();
            if (allowed)
                Require(JsonSerializer.Deserialize<JsonElement>(body).GetProperty("success").GetBoolean(), "authorized POST");
            else Require(!body.Contains("ScopeGuest") && !body.Contains("081381") && !body.Contains("8739165"), "POST denial body");
            Require(await db.tblOrder_detail.CountAsync(d => d.IdOrder == order.IdOrder) == before + (allowed ? 1 : 0),
                "POST database result");
        }
        await PostItem(staff, a, false);
        await PostItem(manager, b, false);
        await PostItem(manager, a, true);

        var pastA = Serving(1, "ScopeGuestA-History", "0813810101", 38001);
        var pastB = Serving(branchB.IdBranch, "ScopeGuestB-History", "0813810002", 8739165);
        foreach (var past in new[] { pastA, pastB })
        {
            past.Booking.IdStatus = 4;
            past.Booking.isActive = false;
        }
        tblTable Table(int branch, string suffix) => new() { TableName = "ScopeTable" + suffix, isActive = true,
            Area = new tblArea { IdBranch = branch, AreaName = "ScopeArea" + suffix, isActive = true } };
        var tableA = Table(1, "A");
        var tableB = Table(branchB.IdBranch, "B");
        var hiddenDate = new DateTime(2047, 8, 23);
        db.Add(new tblBooking { IdBranch = branchB.IdBranch, Customer = pastA.Customer, BookingDate = hiddenDate });
        db.AddRange(tableA, tableB);
        await db.SaveChangesAsync();
        var details = $"/Admin/Bookings/Details/{pastA.IdBooking}?orderId={pastA.IdOrder}";
        var foreignDetails = $"/Admin/Bookings/Details/{pastB.IdBooking}";
        var histories = new[] { "/Admin/Bookings/History", "/Admin/Book/History" };
        var tables = $"/Admin/Bookings/AvailableTables?date={date:yyyy-MM-dd}&timeSlot=18:00";
        foreach (var actor in new[] { admin, manager, staff })
        {
            foreach (var history in histories)
            {
                var html = await Read(actor, history + "?search=ScopeGuest", HttpStatusCode.OK, true);
                Require(html.Contains("ScopeGuestA-History") &&
                    Regex.IsMatch(html, @"Tất cả\s*<span class=""badge bg-light text-dark"">1</span>"),
                    "authorized history rows and tab count");
            }
            var detailPage = await Read(actor, details, HttpStatusCode.OK, true);
            Require(detailPage.Contains("ScopeGuestA-History") && !detailPage.Contains("23/08/2047") &&
                Regex.IsMatch(detailPage, @"Tổng lượt đặt</span>\s*<span class=""fw-semibold"">1</span>"), "customer history scoped");
            var denied = await Read(actor, foreignDetails, HttpStatusCode.NotFound);
            Require(!denied.Contains("data-selected-order-id"), "denied Details has no Order projection");
            await Read(actor, $"/Admin/Bookings/Details/{pastA.IdBooking}?orderId={pastB.IdOrder}", HttpStatusCode.NotFound);
            await Read(actor, histories[0] + "?branchId=" + branchB.IdBranch, HttpStatusCode.Redirect);
            foreach (var query in new[] { tables, tables + "&branchId=1&bookingId=" + a.IdBooking })
            {
                var body = await Read(actor, query, HttpStatusCode.OK, true);
                var rows = JsonSerializer.Deserialize<JsonElement>(body).EnumerateArray().ToArray();
                Require(rows.All(t => t.GetProperty("branchId").GetInt32() == 1) &&
                    rows.Any(t => t.GetProperty("id").GetInt32() == tableA.IdTable &&
                        t.GetProperty("area").GetString() == "ScopeAreaA") && !body.Contains("ScopeTableB") && !body.Contains("ScopeAreaB"),
                    "table selector returns only authorized JSON rows and area metadata");
            }
            foreach (var (query, status) in new[] { ("&branchId=" + branchB.IdBranch, HttpStatusCode.Redirect),
                ("&branchId=1&bookingId=" + b.IdBooking, HttpStatusCode.NotFound) })
                Require(string.IsNullOrWhiteSpace(await Read(actor, tables + query, status)), "table denial has empty body");
        }
        foreach (var path in histories.Append(tables)) await Read(noGrant, path, HttpStatusCode.Redirect);
        await Read(noGrant, details, HttpStatusCode.NotFound);
        pastA.IdTable = tableB.IdTable;
        await db.SaveChangesAsync();
        await Read(staff, details, HttpStatusCode.NotFound);
        Console.WriteLine("BRANCH HISTORY PASS: scoped history, customer statistics, Details, table JSON, mismatched identities and grants for all three roles.");

        var bookingPermission = await db.tblRolePermission.FindAsync(staffRole.IdRole, PermissionKeys.BookingManagement);
        bookingPermission!.IsAllowed = false;
        await db.SaveChangesAsync();
        foreach (var path in new[] { histories[0], tables, details }) await Read(staff, path, HttpStatusCode.Redirect);
        var orderOnly = await Read(staff, serving, HttpStatusCode.OK, true);
        Require(orderOnly.Contains("ScopeGuestA") && !orderOnly.Contains("/Bookings/CurrentOrder", StringComparison.OrdinalIgnoreCase),
            "order.manage alone lists A without a CurrentOrder link");
        foreach (var path in new[] { list, Page("Invoice", a), Page("CurrentOrder", a) })
            await Read(staff, path, HttpStatusCode.Redirect);
        bookingPermission.IsAllowed = true;
        var orderPermission = await db.tblRolePermission.FindAsync(staffRole.IdRole, PermissionKeys.OrderManagement);
        orderPermission!.IsAllowed = false;
        await db.SaveChangesAsync();
        await Read(staff, histories[1], HttpStatusCode.Redirect);
        await Read(staff, serving, HttpStatusCode.Redirect);
        Require((await Read(staff, Page("CurrentOrder", a), HttpStatusCode.OK, true)).Contains("ScopeGuestA"),
            "booking.manage does not require order.manage on CurrentOrder");
        var managerAccount = await db.tblUser.SingleAsync(user => user.IdUser == 382);
        managerAccount.IsActive = false;
        await db.SaveChangesAsync();
        foreach (var path in new[] { list, serving }) await Read(manager, path, HttpStatusCode.Redirect);
        foreach (var action in endpoints) await Read(manager, Page(action, a), HttpStatusCode.NotFound);
        Console.WriteLine("BRANCH READ PASS: scoped lists, detail and invoice identities, response data, roles, permission revocation, navigation and POST isolation.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Branch read check failed: {message}");
    }
}
