using System.Data;
using System.Data.Common;
using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Data.SqlClient;
using KD_Restaurant.Services.Models;

internal static class AdditionalOrderSqlChecks
{
    private sealed record PendingRead(tblMomoPayment Payment, AdditionalOrderSqlTrace.TransactionIdentity Reader,
        AdditionalOrderSqlTrace.Stamp Visible, AdditionalOrderSqlTrace.CommitEvidence WriterCommit);

    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(12);

    public static async Task RunAsync(DbContextOptions<KDContext> options)
    {
        await using var db = new KDContext(options);
        await db.Database.OpenConnectionAsync();
        await using (var metadata = db.Database.GetDbConnection().CreateCommand())
        {
            metadata.CommandText = """
                SELECT @@SERVERNAME, DB_NAME(), compatibility_level, is_read_committed_snapshot_on, snapshot_isolation_state_desc
                FROM sys.databases WHERE database_id = DB_ID()
                """;
            await using var row = await metadata.ExecuteReaderAsync();
            Require(await row.ReadAsync(), "fixture database metadata");
            AdditionalOrderSqlTrace.Write(new { server = row.GetString(0), database = row.GetString(1),
                compatibility = row.GetByte(2), rcsi = row.GetBoolean(3), snapshot = row.GetString(4),
                version = db.Database.GetDbConnection().ServerVersion });
        }
        await db.Database.CloseConnectionAsync();

        db.AddRange(new tblBooking_status(), new tblBooking_status(), new tblBooking_status(), new tblBooking_status());
        var branch = new tblBranch { IsActive = true };
        var area = new tblArea { Branch = branch, isActive = true };
        var role = new tblRole { RoleName = RoleNames.Admin };
        var employees = new[] { new tblUser { Role = role, UserName = "p31-first", IsActive = true },
            new tblUser { Role = role, UserName = "p31-second", IsActive = true } };
        var free = new tblTable_status { StatusName = "Bàn trống", isActive = true };
        var dish = new tblMenuItem { Category = new tblMenuCategory { Title = "P31 fixture" }, Title = "P31 dish",
            IsActive = true, Price = 100000, CreatedDate = DateTime.UtcNow, ModifiedDate = DateTime.UtcNow };
        var otherDish = new tblMenuItem { Category = dish.Category, Title = "P311 alternate dish",
            IsActive = true, Price = 120000, PriceSale = 80000, CreatedDate = DateTime.UtcNow, ModifiedDate = DateTime.UtcNow };
        var customer = new tblCustomer { FullName = "P311 fixture customer", IsActive = true };
        var card = new tblMembershipCard { Customer = customer, CardNumber = "P311-TEST" };
        db.AddRange(area, dish, free, new tblRolePermission
            { Role = role, PermissionKey = PermissionKeys.BookingManagement, IsAllowed = true });
        db.AddRange(employees);
        db.AddRange(otherDish, card);
        await db.SaveChangesAsync();
        var config = new Dictionary<string, string?>();
        foreach (var employee in employees)
        foreach (var section in new[] { "BookingOrderCreation", "BookingFinish", "OrderSettlement" })
            config[$"{section}:AllowedBranchesByUser:{employee.IdUser}:0"] = branch.IdBranch.ToString();
        var grants = new ConfigurationBuilder().AddInMemoryCollection(config).Build();
        using var services = new ServiceCollection().AddSingleton<IConfiguration>(grants).BuildServiceProvider();

        var runId = ((SqlConnection)db.Database.GetDbConnection()).Database;
        async Task<(int BookingId, int OrderId, DateTime Clock)> SeedAsync(bool paid, bool voidDraft = false,
            DateTime? fixtureClock = null)
        {
            var clock = fixtureClock ?? DateTime.UtcNow.AddHours(-1);
            var booking = new tblBooking { IdBranch = branch.IdBranch, IdStatus = 2, isActive = true, BookingDate = DateTime.Today,
                Customer = customer, ServiceStartedAtUtc = clock, Table = new tblTable { Area = area, isActive = true } };
            var order = new tblOrder { Booking = booking, Customer = customer,
                OrderDate = fixtureClock.HasValue ? clock.ToLocalTime() : DateTime.Now, TimeIn = clock, Status = 1, OriginalAmount = 100000,
                TotalAmount = 100000, PaymentTime = paid ? clock.AddMinutes(5) : null, TotalCost = paid ? 100000 : null,
                PaymentMethod = paid ? "Tiền mặt" : null };
            if (voidDraft)
            {
                order.TotalAmount = order.OriginalAmount = 0;
                order.IsPristineDraft = true;
                order.VoidedAtUtc = DateTime.UtcNow;
                order.VoidedByUserId = employees[0].IdUser;
                order.VoidReason = "Synthetic audited empty draft";
                db.Add(order);
            }
            else
                db.Add(new tblOrder_detail { Order = order, IdMenuItem = dish.IdMenuItem, Quantity = 1, OriginalPrice = 100000,
                    PriceSale = 100000, Amount = 100000 });
            await db.SaveChangesAsync();
            return (booking.IdBooking, order.IdOrder, clock);
        }

        async Task<int> InvokeAsync(string action, int bookingId, int orderId = 0, int employee = 0, int quantity = 1,
            IInterceptor? interceptor = null, int? menuItemId = null, AdditionalOrderSqlTrace? trace = null,
            MomoCallbackModel? callback = null, bool forceLockTimeout = false,
            AdditionalOrderEvidenceProbe? evidenceProbe = null,
            Func<PendingRead, Task>? atFakeGateway = null, string paymentMethod = "MOMO", int redeemPoints = 0,
            Action<string?>? onRedirect = null, Action? onGatewayRequest = null)
        {
            var factory = new DbContextOptionsBuilder<KDContext>(options);
            if (interceptor != null) factory.AddInterceptors(interceptor);
            if (evidenceProbe != null) factory.AddInterceptors(evidenceProbe, AdditionalOrderEvidenceProbe.Materializer);
            trace ??= new AdditionalOrderSqlTrace(action);
            factory.AddInterceptors(trace, trace.Saves);
            await using var unit = new KDContext(factory.Options);
            evidenceProbe?.Attach(unit, trace);
            await unit.Database.OpenConnectionAsync();
            async Task<int> FinishInvocationAsync(int status)
            {
                var connection = (SqlConnection)unit.Database.GetDbConnection();
                await using var command = connection.CreateCommand();
                command.CommandTimeout = 8;
                command.CommandText = "SELECT @@TRANCOUNT";
                var openTransactions = Convert.ToInt32(await command.ExecuteScalarAsync());
                AdditionalOrderSqlTrace.Write(new { runId, action, bookingId, spid = connection.ServerProcessId, status,
                    connection.ClientConnectionId, contextId = unit.ContextId.InstanceId, trace.Current,
                    kind = "application-result", utc = DateTimeOffset.UtcNow, openTransactions, commits = trace.Commits });
                Require(openTransactions == 0, "writer connection has no open transactions after action");
                return status;
            }
            if (forceLockTimeout)
            {
                await unit.Database.ExecuteSqlRawAsync("SET LOCK_TIMEOUT 4000");
            }
            var context = new DefaultHttpContext { RequestServices = services,
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, employees[employee].IdUser.ToString()),
                    new Claim(ClaimTypes.Role, RoleNames.Admin)], "p31-fixture")) };
            var gateway = Fixture.Gateway(new StubNetwork(async request =>
            {
                Require(action == "confirm", "only Confirm may call the fake gateway");
                onGatewayRequest?.Invoke();
                using var input = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                var readerTrace = new AdditionalOrderSqlTrace($"pending-reader-{bookingId}", captureSqlIdentity: true);
                var readerOptions = new DbContextOptionsBuilder<KDContext>(options).AddInterceptors(readerTrace).Options;
                tblMomoPayment pending;
                AdditionalOrderSqlTrace.Stamp visible;
                await using var read = new KDContext(readerOptions);
                await read.Database.OpenConnectionAsync();
                await using (var transaction = await read.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
                {
                    pending = await read.tblMomoPayment.AsNoTracking().SingleAsync(p => p.IdOrder == orderId);
                    visible = AdditionalOrderSqlTrace.Stamp.Now();
                    await transaction.CommitAsync();
                }
                Require(pending.State == MomoPaymentState.Pending &&
                    pending.RequestId == input.RootElement.GetProperty("requestId").GetString() &&
                    pending.MomoOrderId == input.RootElement.GetProperty("orderId").GetString() &&
                    pending.Amount == long.Parse(input.RootElement.GetProperty("amount").GetString()!,
                        System.Globalization.CultureInfo.InvariantCulture),
                    "observer sees durable Pending before fake HTTP response");
                AdditionalOrderSqlTrace.Write(new { runId, bookingId, phase = "independent-pending-read", visible,
                    reader = readerTrace.Current, pending.Id, pending.IdOrder, pending.State, pending.Amount,
                    pending.RequestId, pending.MomoOrderId });
                if (atFakeGateway != null)
                {
                    Require(trace.FirstCommit is { } && readerTrace.Current is { }, "Pending read and writer commit identities exist");
                    var reader = readerTrace.Current!;
                    var writer = trace.FirstCommit!;
                    Require(reader.Spid != writer.Identity.Spid && reader.ClientConnectionId != writer.Identity.ClientConnectionId &&
                        reader.ContextId != writer.Identity.ContextId && reader.SqlTransactionId != writer.Identity.SqlTransactionId &&
                        writer.After.Ticks < visible.Ticks && unit.Database.CurrentTransaction == null,
                        "Pending read is independent and the Confirm transaction ended before fake HTTP");
                    await atFakeGateway(new(pending, reader, visible, writer));
                }
                return Fixture.QueryResponse(new { partnerCode = pending.PartnerCode, requestId = pending.RequestId,
                    orderId = pending.MomoOrderId, amount = pending.Amount, resultCode = 0, payUrl = "https://sandbox.invalid/pay" });
            }));
            var settlement = new MomoSettlementService(unit, gateway, new MembershipService(unit));
            var controller = new BookingsController(unit, new EvidenceLogger<BookingsController>(action), new NoNotifications(), settlement)
                { ControllerContext = new ControllerContext { HttpContext = context }, Url = new TestUrlHelper() };
            if (action == "apply") return await FinishInvocationAsync(await settlement.ProcessAsync(callback!) ? 200 : 409);
            if (action == "confirm")
            {
                var cart = MembershipLockChecks.Controller(unit, orderId, gateway);
                var confirmation = await cart.ConfirmPayment(orderId, paymentMethod, redeemPoints);
                if (onRedirect != null && confirmation is not RedirectResult)
                    Require(confirmation is RedirectToActionResult { ActionName: "Checkout" } &&
                        cart.TempData.Peek("PaymentError") is string message && message.Contains("Đang có giao dịch MoMo"),
                        "Confirm rejects the mismatched Pending with the expected checkout message");
                onRedirect?.Invoke((confirmation as RedirectResult)?.Url);
                return await FinishInvocationAsync(confirmation is RedirectResult ? 200 : 409);
            }
            if (action == "hold")
            {
                await using var tx = await PaymentTransaction.BeginAsync(unit);
                await unit.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT [IdBooking] FROM [tblBooking] WITH (UPDLOCK, HOLDLOCK) WHERE [IdBooking] = {bookingId}");
                await tx.CommitAsync();
                return await FinishInvocationAsync(200);
            }
            var result = action switch
            {
                "finish" => await controller.FinishBooking(bookingId),
                "settle" => await controller.SettleOrder(new() { BookingId = bookingId, OrderId = orderId,
                    AmountGiven = 100000, PaymentMethod = "Tiền mặt" }),
                "create" => await controller.CreateAdditionalOrder(new() { BookingId = bookingId,
                    MenuItemId = menuItemId ?? dish.IdMenuItem, Quantity = quantity }),
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };
            var resultStatus = result switch
            {
                JsonResult json when JsonSerializer.SerializeToElement(json.Value).GetProperty("success").GetBoolean() => 200,
                ObjectResult { StatusCode: int status } => status,
                StatusCodeResult status => status.StatusCode,
                _ => throw new InvalidOperationException($"Unexpected action result: {result.GetType().Name}")
            };
            return await FinishInvocationAsync(resultStatus);
        }

        async Task<string> SnapshotAsync(string name, string stage, int bookingId, int? originalOrder = null,
            bool excludePayment = false, bool excludeConfirmFields = false,
            bool includeFixtureOrders = false, long? ignorePayUrlFor = null)
        {
            await using var read = new KDContext(options);
            async Task<object[]> Rows<T>(IQueryable<T> query) where T : class =>
                (await query.AsNoTracking().ToListAsync()).Select(entity => read.Entry(entity).Properties
                    .Where(p => (!excludeConfirmFields || entity is not tblOrder order || order.IdBooking != bookingId ||
                            p.Metadata.Name is not (nameof(tblOrder.PaymentMethod) or nameof(tblOrder.PointsRedeemed) or nameof(tblOrder.RedeemAmount))) &&
                        (entity is not tblMomoPayment payment || payment.Id != ignorePayUrlFor || p.Metadata.Name != nameof(tblMomoPayment.PayUrl)))
                    .ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))
                    .OrderBy(row => JsonSerializer.Serialize(row), StringComparer.Ordinal).Cast<object>().ToArray();
            var data = new {
                bookings = await Rows(read.tblBooking.Where(b => b.IdBooking == bookingId)),
                orders = await Rows(read.tblOrder.Where(o =>
                    (includeFixtureOrders && (o.IdBooking == null || o.IdBooking != bookingId)) ||
                    (o.IdBooking == bookingId && (!originalOrder.HasValue || o.IdOrder == originalOrder)))),
                details = await Rows(read.tblOrder_detail.Where(d =>
                    (includeFixtureOrders && (d.Order.IdBooking == null || d.Order.IdBooking != bookingId)) ||
                    (d.Order.IdBooking == bookingId && (!originalOrder.HasValue || d.IdOrder == originalOrder)))),
                payments = await Rows(read.tblMomoPayment.Where(p =>
                    (includeFixtureOrders && (p.Order.IdBooking == null || p.Order.IdBooking != bookingId)) ||
                    (!excludePayment && p.Order.IdBooking == bookingId))),
                cards = await Rows(read.tblMembershipCard),
                points = await Rows(read.tblPointHistory),
                tables = await Rows(read.tblTables.Where(t => read.tblBooking.Any(b => b.IdBooking == bookingId && b.IdTable == t.IdTable))),
                occupants = await Rows(read.tblBooking.Where(b => b.isActive && b.IdTable != null &&
                    read.tblBooking.Any(target => target.IdBooking == bookingId && target.IdTable == b.IdTable)))
            };
            AdditionalOrderSqlTrace.Write(new { name, stage, data });
            return JsonSerializer.Serialize(data);
        }

        async Task<(int First, int Second)> ContendAsync(string first, string second, int bookingId, int orderId,
            int? firstDish = null, int firstQuantity = 1, int? secondDish = null, int secondQuantity = 1,
            MomoCallbackModel? callback = null, Func<Task>? whileBlocked = null, bool beforeCreateCommit = false,
            bool forceLockTimeout = false)
        {
            var name = $"{first}-{second}-{bookingId}";
            await SnapshotAsync(name, "before", bookingId);
            var since = DateTimeOffset.UtcNow;
            var paymentPair = second is "confirm" or "apply" || first is "confirm" or "apply";
            string Marker(string action) => action is "confirm" or "apply" || (paymentPair && action == "create")
                ? "FROM [tblOrder] WITH (UPDLOCK, HOLDLOCK)" : "FROM [tblBooking] WITH (UPDLOCK, HOLDLOCK)";
            var holder = new BookingLockProbe(pause: !beforeCreateCommit, marker: Marker(first), skip: first == "apply" ? 1 : 0);
            var waiter = new BookingLockProbe(pause: false, marker: Marker(second));
            async Task VerifyCaptured()
            {
                await using var read = new KDContext(options);
                Require(await read.tblMomoPayment.AnyAsync(p => p.IdOrder == orderId &&
                    p.State == MomoPaymentState.PaymentReceived && p.TransId == callback!.TransId) &&
                    await read.tblOrder.AnyAsync(o => o.IdOrder == orderId && o.PaymentTime == null) &&
                    !await read.tblPointHistory.AnyAsync(h => h.ReferenceId == orderId),
                    "receipt committed before Apply and points");
                if (first == "apply")
                    Require(await InvokeAsync("create", bookingId, orderId, employee: 1) == 409,
                        "create refuses a committed PaymentReceived while Apply is paused");
            }
            var firstTrace = new AdditionalOrderSqlTrace(name + "-holder", first == "apply" ? VerifyCaptured : null,
                beforeCreateCommit ? holder.PauseAsync : null);
            var secondTrace = new AdditionalOrderSqlTrace(name + "-waiter", second == "apply" ? VerifyCaptured : null);
            var a = InvokeAsync(first, bookingId, orderId, quantity: firstQuantity, interceptor: holder,
                menuItemId: firstDish, trace: firstTrace, callback: callback);
            Task<int>? b = null;
            await using var observer = new SqlConnection(db.Database.GetConnectionString());
            try
            {
                await observer.OpenAsync();
                var aSession = await holder.Held.Task.WaitAsync(Deadline);
                b = InvokeAsync(second, bookingId, orderId, employee: 1, quantity: secondQuantity, interceptor: waiter,
                    menuItemId: secondDish, trace: secondTrace, callback: callback, forceLockTimeout: forceLockTimeout);
                var bSession = await waiter.Attempt.Task.WaitAsync(Deadline);
                Require(aSession != bSession && observer.ServerProcessId != aSession && observer.ServerProcessId != bSession,
                    "three independent SQL sessions");
                AdditionalOrderSqlTrace.Write(new { name, holder = aSession, waiter = bSession, observer = observer.ServerProcessId });
                await MembershipSqlEvidence.ObserveBlockingAsync(observer, name, aSession, bSession, b, requireLockEvidence: true);
                if (whileBlocked != null) await whileBlocked();
                if (forceLockTimeout)
                    Require(await b.WaitAsync(Deadline) == 503 && waiter.SqlNumbers.Contains(1222),
                        "waiter reports SQL lock timeout 1222");
            }
            finally
            {
                holder.Release.TrySetResult();
                try
                {
                    // SQL command and probe timeouts are bounded. Drain writers even on observer failure.
                    await Task.WhenAll(a, b ?? Task.FromResult(0));
                }
                finally
                {
                    if (observer.State == ConnectionState.Open && firstTrace.Spid > 0 && secondTrace.Spid > 0)
                    {
                        Require(await MembershipSqlEvidence.AssertNoTransactionsAsync(observer, firstTrace.Spid, secondTrace.Spid),
                            "no writer transactions remain");
                        await MembershipSqlEvidence.ReportDeadlocksAsync(observer, name, firstTrace.Spid, secondTrace.Spid, since,
                            requireEvidence: true);
                    }
                    await SnapshotAsync(name, "after", bookingId);
                }
            }
            return (await a, await b!);
        }

        // A controlled fixture assertion: pair Open evidence with a retry through the production guard.
        Task<int> OpenCount(int id) => db.tblOrder.CountAsync(o => o.IdBooking == id && o.Status == 1 &&
            o.PaymentTime == null && o.TimeOut == null && o.VoidedAtUtc == null && o.VoidedByUserId == null &&
            o.VoidReason == null && !db.tblMomoPayment.Any(p => p.IdOrder == o.IdOrder));
        async Task<bool> HasOnlySeedOrder(int id) => await db.tblOrder.CountAsync(o => o.IdBooking == id) == 1 &&
            await db.tblOrder_detail.CountAsync(d => d.Order.IdBooking == id) == 1;
        async Task AssertCreatedAsync(int bookingId, int seedId, int menuId, int quantity, int sale, int original)
        {
            var winner = await db.tblOrder.AsNoTracking().Include(o => o.tblOrder_detail)
                .SingleAsync(o => o.IdBooking == bookingId && o.IdOrder != seedId);
            var detail = winner.tblOrder_detail.Single();
            Require(detail.IdOrder == winner.IdOrder && detail.IdMenuItem == menuId && detail.Quantity == quantity &&
                detail.PriceSale == sale && detail.OriginalPrice == original && detail.Amount == sale * quantity &&
                winner.TotalAmount == detail.Amount && winner.OriginalAmount == original * quantity &&
                winner.TimeIn == null && winner.TimeOut == null && await OpenCount(bookingId) == 1 &&
                !await db.tblMomoPayment.AnyAsync(p => p.IdOrder == winner.IdOrder) &&
                !await db.tblPointHistory.AnyAsync(h => h.ReferenceId == winner.IdOrder),
                "winner owns a single correct detail, financial snapshot and no payment/points");
        }

        var same = await SeedAsync(true);
        Require(await ContendAsync("create", "create", same.BookingId, same.OrderId) == (200, 409) &&
            await OpenCount(same.BookingId) == 1, "two real SQL sessions contend and persist one Open Order");
        await AssertCreatedAsync(same.BookingId, same.OrderId, dish.IdMenuItem, 1, 100000, 100000);
        Require(await InvokeAsync("create", same.BookingId) == 409 && await OpenCount(same.BookingId) == 1,
            "retry while the Open Order exists inserts nothing");
        var clockAfter = await db.tblBooking.AsNoTracking().SingleAsync(b => b.IdBooking == same.BookingId);
        Require(clockAfter.ServiceStartedAtUtc == same.Clock && clockAfter.ServiceEndedAtUtc == null &&
            await db.tblOrder.AnyAsync(o => o.IdBooking == same.BookingId && o.PaymentTime == null && o.TimeIn == null && o.TimeOut == null) &&
            await db.tblOrder.AnyAsync(o => o.IdOrder == same.OrderId && o.TimeIn == same.Clock),
            "additional Order preserves Booking and legacy Order clocks");

        foreach (var swap in new[] { false, true })
        {
            var pair = await SeedAsync(true);
            var first = swap ? otherDish : dish;
            var second = swap ? dish : otherDish;
            var quantity = swap ? 3 : 2;
            Require(await ContendAsync("create", "create", pair.BookingId, pair.OrderId, first.IdMenuItem, quantity,
                second.IdMenuItem, swap ? 2 : 3) == (200, 409), "one distinct-payload winner");
            await AssertCreatedAsync(pair.BookingId, pair.OrderId, first.IdMenuItem, quantity,
                swap ? 80000 : 100000, first.Price);
        }

        var finishFirst = await SeedAsync(true);
        Require(await ContendAsync("finish", "create", finishFirst.BookingId, finishFirst.OrderId) == (200, 409) &&
            await HasOnlySeedOrder(finishFirst.BookingId), "finish first prevents any additional Order");
        var finished = await db.tblBooking.AsNoTracking().Include(b => b.Table).SingleAsync(b => b.IdBooking == finishFirst.BookingId);
        Require(finished.IdStatus == 4 && !finished.isActive && finished.ServiceEndedAtUtc.HasValue &&
            finished.FinishedByUserId == employees[0].IdUser && finished.Table?.IdStatus == free.IdStatus,
            "Finish commits terminal Booking and releases its table");
        var createFirst = await SeedAsync(true);
        Require(await ContendAsync("create", "finish", createFirst.BookingId, createFirst.OrderId) == (200, 409) &&
            await OpenCount(createFirst.BookingId) == 1, "create first leaves an obligation that blocks finish");
        var serving = await db.tblBooking.AsNoTracking().Include(b => b.Table).SingleAsync(b => b.IdBooking == createFirst.BookingId);
        Require(serving.IdStatus == 2 && serving.isActive && serving.ServiceEndedAtUtc == null &&
            serving.FinishedByUserId == null && serving.Table?.IdStatus == null, "blocked Finish preserves service and table");
        var lateFinish = await SeedAsync(true);
        Require(await ContendAsync("create", "finish", lateFinish.BookingId, lateFinish.OrderId, beforeCreateCommit: true)
            == (200, 409), "Finish waits even after Create flush and before commit");
        await AssertCreatedAsync(lateFinish.BookingId, lateFinish.OrderId, dish.IdMenuItem, 1, 100000, 100000);
        var settleFirst = await SeedAsync(false);
        Require(await ContendAsync("settle", "create", settleFirst.BookingId, settleFirst.OrderId) == (200, 200) &&
            await OpenCount(settleFirst.BookingId) == 1 &&
            await db.tblOrder.AnyAsync(o => o.IdOrder == settleFirst.OrderId && o.PaymentTime != null),
            "settle first validates the old Order before the new one opens");
        var openFirst = await SeedAsync(false);
        Require(await ContendAsync("create", "settle", openFirst.BookingId, openFirst.OrderId) == (409, 200) &&
            await HasOnlySeedOrder(openFirst.BookingId) && await OpenCount(openFirst.BookingId) == 0,
            "create first cannot skip the unpaid Order");
        foreach (var seed in new[] { settleFirst, openFirst })
        {
            var paid = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == seed.OrderId);
            Require(paid.PaymentTime.HasValue && paid.TotalCost == 100000 && paid.PointsEarned == 10 &&
                await db.tblPointHistory.CountAsync(h => h.ReferenceId == seed.OrderId && h.ChangeType == "Earn" && h.Points == 10) == 1 &&
                !await db.tblPointHistory.AnyAsync(h => h.ReferenceId == seed.OrderId && h.ChangeType == "Use") &&
                !await db.tblMomoPayment.AnyAsync(p => p.IdOrder == seed.OrderId), "cash settlement recorded exactly once");
            var beforeReplay = await SnapshotAsync("settle-replay", "before", seed.BookingId);
            Require(await InvokeAsync("settle", seed.BookingId, seed.OrderId) == 200 &&
                beforeReplay == await SnapshotAsync("settle-replay", "after", seed.BookingId), "cash replay leaves snapshot unchanged");
        }
        Require(await db.tblMembershipCard.Where(c => c.IdCard == card.IdCard).Select(c => c.Points).SingleAsync() == 20,
            "cash settlement and replay preserve the shared balance");

        async Task AssertClassificationAsync(string name, int bookingId, int orderId,
            OrderFinancialState financialState, OrderReadiness readiness, MomoPaymentState? paymentState)
        {
            await using var read = new KDContext(options);
            var evidence = await AdditionalOrderEvidenceProbe.ClassifyFixtureAsync(read, bookingId, orderId);
            var actual = BookingOrderGuards.GetOrderReadiness(evidence);
            Require(evidence.State == financialState && actual == readiness &&
                evidence.HasPaymentTime == (financialState == OrderFinancialState.Paid) &&
                evidence.HasItems == (financialState != OrderFinancialState.Voided) &&
                evidence.Payments != null && evidence.Payments.SequenceEqual(paymentState.HasValue
                    ? new[] { paymentState.Value } : Array.Empty<MomoPaymentState>()), name + " financial evidence");
            AdditionalOrderSqlTrace.Write(new { runId, fixture = name, orderId, phase = "independent-classification",
                financialState = evidence.State.ToString(), readiness = actual.ToString() });
        }

        async Task<tblMomoPayment> ReadPendingAsync(int orderId)
        {
            await using var read = new KDContext(options);
            var row = await read.tblMomoPayment.AsNoTracking().SingleAsync(p => p.IdOrder == orderId);
            Require(row.State == MomoPaymentState.Pending && row.TransId == null && row.Amount == 100000 &&
                !string.IsNullOrWhiteSpace(row.RequestId) && !string.IsNullOrWhiteSpace(row.MomoOrderId), "one valid Pending");
            return row;
        }

        async Task<AdditionalOrderEvidenceProbe> AssertCreateEvidenceAsync(string name, int bookingId, int orderId, int expectedStatus,
            tblMomoPayment? expectedPayment = null, bool positiveControl = false)
        {
            var probe = new AdditionalOrderEvidenceProbe(runId, name);
            var trace = new AdditionalOrderSqlTrace($"{name}-create", captureSqlIdentity: true);
            int? originalOrder = positiveControl ? orderId : null;
            var before = await SnapshotAsync(name, "before", bookingId, originalOrder, includeFixtureOrders: true);
            var status = await InvokeAsync("create", bookingId, orderId, trace: trace, evidenceProbe: probe);
            AssertObservedPayment(name, probe, expectedPayment);
            Require(status == expectedStatus && trace.Commits == (positiveControl ? 1 : 0), name + " Create decision");
            Require(before == await SnapshotAsync(name, "after", bookingId, originalOrder, includeFixtureOrders: true),
                name + " preserves pre-existing rows across fixture Bookings");
            if (positiveControl) await AssertCreatedAsync(bookingId, orderId, dish.IdMenuItem, 1, 100000, 100000);
            return probe;
        }

        static void AssertObservedPayment(string name, AdditionalOrderEvidenceProbe probe, tblMomoPayment? expected)
        {
            Require(probe.Transaction is { } && probe.ReadStarted is { } started && probe.ReadReturned is { } returned &&
                probe.ReadCompleted is { } completed && started.Ticks <= returned.Ticks && returned.Ticks <= completed.Ticks &&
                (probe.LastMaterialized == null ||
                    probe.LastMaterialized.Ticks >= returned.Ticks && probe.LastMaterialized.Ticks <= completed.Ticks),
                name + " Create evidence reader completed with a correlated transaction trace");
            Require(expected == null ? probe.Payments.Count == 0 : probe.Payments.Count == 1 &&
                probe.Payments[0] == new AdditionalOrderEvidenceProbe.PaymentRead(expected.Id, expected.IdOrder,
                    expected.State, expected.Amount, expected.RequestId, expected.MomoOrderId, expected.TransId),
                name + " Create materialized exactly the expected receipt evidence");
        }

        async Task SeedReceiptAsync(int orderId, MomoPaymentState state)
        {
            var id = Guid.NewGuid().ToString("N");
            var hasCapture = state is MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview;
            db.tblMomoPayment.Add(new tblMomoPayment
            {
                IdOrder = orderId, RequestId = id, MomoOrderId = "case-e-" + id,
                PartnerCode = "test-partner", Amount = 100000, OrderTotal = 100000, PaymentMethod = "Ví MoMo",
                State = state, TransId = hasCapture ? 3000000000L + orderId : null,
                ResultCode = hasCapture ? 0 : null, CompletedAt = hasCapture ? DateTime.UtcNow : null
            });
            await db.SaveChangesAsync();
        }

        static async Task RunDiagnosticsAsync(string name, Exception? originalError,
            params (string Phase, Func<Task> Collect)[] steps)
        {
            Exception? diagnosticError = null;
            foreach (var (phase, collect) in steps)
            {
                try { await collect(); }
                catch (Exception error)
                {
                    diagnosticError ??= error;
                    AdditionalOrderSqlTrace.ReportError(name + "-" + phase, error);
                }
            }
            if (originalError == null && diagnosticError != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(diagnosticError).Throw();
        }

        static async Task<int[]> DrainWritersAsync(params Task<int>[] writers)
        {
            try { return await Task.WhenAll(writers).WaitAsync(Deadline); }
            catch (TimeoutException)
            {
                Exception? writerFailure = null;
                for (var i = 0; i < writers.Length; i++)
                {
                    AdditionalOrderSqlTrace.Write(new { phase = "drain-timeout", writer = i, status = writers[i].Status.ToString() });
                    if (writers[i].Exception is { } error)
                    {
                        writerFailure ??= error.InnerException;
                        AdditionalOrderSqlTrace.ReportError($"writer-{i}", error);
                    }
                    else if (!writers[i].IsCompleted)
                    {
                        var name = $"late-writer-{i}";
                        _ = writers[i].ContinueWith(task => AdditionalOrderSqlTrace.ReportError(name, task.Exception!),
                            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                            TaskScheduler.Default);
                    }
                }
                if (writerFailure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(writerFailure).Throw();
                throw;
            }
        }

        static bool SavedBeforeCommit(AdditionalOrderSqlTrace trace, PendingRead visibility) =>
            trace.FirstSave is { } save && save.TransactionId == visibility.WriterCommit.Identity.EfTransactionId &&
            save.Saved.Ticks <= visibility.WriterCommit.Before.Ticks;

        var fixtureClock = DateTime.UtcNow.AddHours(-1);
        var f1 = await SeedAsync(false, fixtureClock: fixtureClock);
        // Match the three header fields written by Confirm so the Create fixtures differ only in payment evidence.
        const string momoMethod = "Ví MoMo";
        await db.tblOrder.Where(o => o.IdOrder == f1.OrderId).ExecuteUpdateAsync(p => p
            .SetProperty(o => o.PaymentMethod, momoMethod)
            .SetProperty(o => o.PointsRedeemed, (int?)0)
            .SetProperty(o => o.RedeemAmount, (int?)0));

        // E2: checkpoint is reached inside fake HTTP only after transaction commit and an independent read.
        var f2 = await SeedAsync(false, fixtureClock: fixtureClock);
        var f2Before = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == f2.OrderId);
        Require(f2Before.PaymentMethod == null && f2Before.PointsRedeemed == 0 && f2Before.RedeemAmount == 0,
            "F2 starts with no payment method and zero redemption");
        await AssertClassificationAsync("E2-F2-before", f2.BookingId, f2.OrderId, OrderFinancialState.Open, OrderReadiness.Open, null);
        var e2Protected = await SnapshotAsync("E2-F2", "before-confirm", f2.BookingId,
            excludePayment: true, excludeConfirmFields: true, includeFixtureOrders: true);
        var gatewayEntered = new TaskCompletionSource<PendingRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGateway = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmTrace = new AdditionalOrderSqlTrace("E2-F2-confirm", captureSqlIdentity: true);
        string? firstRedirect = null;
        var confirmation = InvokeAsync("confirm", f2.BookingId, f2.OrderId, trace: confirmTrace,
            onRedirect: url => firstRedirect = url, atFakeGateway: async row =>
            {
                gatewayEntered.TrySetResult(row);
                await releaseGateway.Task.WaitAsync(Deadline + Deadline);
            });
        Exception? e2Error = null;
        tblMomoPayment pending;
        try
        {
            var visibility = await gatewayEntered.Task.WaitAsync(Deadline);
            pending = visibility.Payment;
            Require(confirmTrace.Commits == 1 && pending.State == MomoPaymentState.Pending && SavedBeforeCommit(confirmTrace, visibility),
                "E2 Pending SaveChanges and commit precede Create");
            AdditionalOrderSqlTrace.Write(new { runId, fixture = "E2-F2", phase = "pending-visible", utc = DateTimeOffset.UtcNow,
                pending.Id, pending.IdOrder, pending.State });
            await AssertClassificationAsync("E2-F2", f2.BookingId, f2.OrderId, OrderFinancialState.Open,
                OrderReadiness.Pending, MomoPaymentState.Pending);
            var evidence = await AssertCreateEvidenceAsync("E2-F2", f2.BookingId, f2.OrderId, 409, pending);
            Require(!confirmation.IsCompleted && evidence.Transaction is { } create &&
                create.Spid != visibility.Reader.Spid && create.ClientConnectionId != visibility.Reader.ClientConnectionId &&
                create.Spid != visibility.WriterCommit.Identity.Spid &&
                create.ClientConnectionId != visibility.WriterCommit.Identity.ClientConnectionId &&
                evidence.ReadStarted is { } started && visibility.Visible.Ticks < started.Ticks,
                "E2 Create read after independent Pending visibility while fake HTTP was paused");
        }
        catch (Exception error) { e2Error = error; throw; }
        finally
        {
            releaseGateway.TrySetResult();
            await RunDiagnosticsAsync("E2", e2Error,
                ("drain", async () => Require((await DrainWritersAsync(confirmation)).Single() == 200,
                    "E2 Confirm completes successfully")),
                ("snapshot", async () => { await SnapshotAsync("E2-F2", "after-drain", f2.BookingId, includeFixtureOrders: true); }));
        }
        Require(firstRedirect == "https://sandbox.invalid/pay", "E2 Confirm uses fake PayUrl");
        var persisted = await ReadPendingAsync(f2.OrderId);
        Require(persisted.Id == pending.Id && persisted.RequestId == pending.RequestId &&
            persisted.MomoOrderId == pending.MomoOrderId, "E2 result transaction preserves attempt identity");
        Require(e2Protected == await SnapshotAsync("E2-F2", "after-confirm", f2.BookingId,
            excludePayment: true, excludeConfirmFields: true, includeFixtureOrders: true),
            "E2 Confirm preserves booking, table, orders, items and points");
        await using (var read = new KDContext(options))
        {
            var control = await read.tblOrder.AsNoTracking().Include(o => o.tblOrder_detail).SingleAsync(o => o.IdOrder == f1.OrderId);
            var candidate = await read.tblOrder.AsNoTracking().Include(o => o.tblOrder_detail).SingleAsync(o => o.IdOrder == f2.OrderId);
            object Shape<TEntity>(TEntity entity, params string[] excluded) where TEntity : class =>
                read.Entry(entity).Properties.Where(p => !excluded.Contains(p.Metadata.Name))
                    .ToDictionary(p => p.Metadata.Name, p => p.CurrentValue);
            object FixtureShape(tblOrder order) => new
            {
                header = Shape(order, nameof(tblOrder.IdOrder), nameof(tblOrder.IdBooking), nameof(tblOrder.IdTable)),
                detail = Shape(order.tblOrder_detail.Single(), nameof(tblOrder_detail.Id), nameof(tblOrder_detail.IdOrder))
            };
            Require(candidate.PaymentMethod == momoMethod && candidate.PointsRedeemed == 0 && candidate.RedeemAmount == 0 &&
                JsonSerializer.Serialize(FixtureShape(control)) == JsonSerializer.Serialize(FixtureShape(candidate)),
                "F1/F2 have equivalent Order and detail data including all three Confirm fields");
            AdditionalOrderSqlTrace.Write(new { runId, fixture = "F1-F2", before = new { f2Before.PaymentMethod,
                f2Before.PointsRedeemed, f2Before.RedeemAmount }, after = new { candidate.PaymentMethod,
                candidate.PointsRedeemed, candidate.RedeemAmount } });
        }
        await AssertClassificationAsync("F1", f1.BookingId, f1.OrderId, OrderFinancialState.Open, OrderReadiness.Open, null);
        await AssertCreateEvidenceAsync("F1", f1.BookingId, f1.OrderId, 409);

        // E3: the fake transport also checks that each request carries the persisted identifiers.
        foreach (var variant in new[] { "existing-url", "missing-url", "different-method", "different-points", "different-amount" })
        {
            var name = "E3-" + variant;
            var seed = await SeedAsync(false);
            Require(await InvokeAsync("confirm", seed.BookingId, seed.OrderId) == 200, name + " establishes Pending");
            if (variant == "missing-url")
                await db.tblMomoPayment.Where(p => p.IdOrder == seed.OrderId).ExecuteUpdateAsync(p => p.SetProperty(r => r.PayUrl, (string?)null));
            if (variant == "different-amount")
                await db.tblMomoPayment.Where(p => p.IdOrder == seed.OrderId).ExecuteUpdateAsync(p => p.SetProperty(r => r.Amount, 99000L));
            var attempt = await db.tblMomoPayment.AsNoTracking().SingleAsync(p => p.IdOrder == seed.OrderId);
            var before = await SnapshotAsync(name, "before", seed.BookingId, excludePayment: true, includeFixtureOrders: true);
            var beforeFull = await SnapshotAsync(name, "before-full", seed.BookingId);
            var permittedUrlChange = variant == "missing-url" ? (long?)attempt.Id : null;
            var beforePayments = await SnapshotAsync(name, "before-replay", seed.BookingId,
                includeFixtureOrders: true, ignorePayUrlFor: permittedUrlChange);
            var gatewayCalls = 0;
            string? redirect = null;
            var status = await InvokeAsync("confirm", seed.BookingId, seed.OrderId,
                trace: new AdditionalOrderSqlTrace(name + "-confirm", captureSqlIdentity: true),
                paymentMethod: variant == "different-method" ? "CASH" : "MOMO",
                redeemPoints: variant == "different-points" ? 1 : 0, onRedirect: value => redirect = value,
                onGatewayRequest: () => gatewayCalls++,
                atFakeGateway: visibility =>
                {
                    var row = visibility.Payment;
                    Require(row.Id == attempt.Id && row.RequestId == attempt.RequestId &&
                        row.MomoOrderId == attempt.MomoOrderId && row.Amount == attempt.Amount, name + " same attempt sent");
                    return Task.CompletedTask;
                });
            var accepted = variant is "existing-url" or "missing-url";
            Require(status == (accepted ? 200 : 409) &&
                redirect == (accepted ? "https://sandbox.invalid/pay" : null) &&
                gatewayCalls == (variant == "missing-url" ? 1 : 0), name + " redirect and transport outcome");
            var after = await db.tblMomoPayment.AsNoTracking().SingleAsync(p => p.IdOrder == seed.OrderId);
            Require(after.Id == attempt.Id && after.RequestId == attempt.RequestId &&
                after.MomoOrderId == attempt.MomoOrderId && after.Amount == attempt.Amount && after.State == MomoPaymentState.Pending,
                name + " Pending identity preserved");
            Require(before == await SnapshotAsync(name, "after", seed.BookingId, excludePayment: true, includeFixtureOrders: true),
                name + " no other mutation");
            if (variant != "missing-url")
                Require(beforeFull == await SnapshotAsync(name, "after-full", seed.BookingId), name + " no payment mutation");
            else
                Require(attempt.PayUrl == null && after.PayUrl == "https://sandbox.invalid/pay", name + " stores the new PayUrl");
            Require(beforePayments == await SnapshotAsync(name, "after-replay", seed.BookingId,
                includeFixtureOrders: true, ignorePayUrlFor: permittedUrlChange), name + " only the permitted PayUrl may change");
            await AssertCreateEvidenceAsync(name, seed.BookingId, seed.OrderId, 409, after);
        }

        // E1: observe either a durable Pending milestone or a real SQL wait, then release the holder.
        var e1 = await SeedAsync(false);
        await AssertClassificationAsync("E1-before", e1.BookingId, e1.OrderId, OrderFinancialState.Open, OrderReadiness.Open, null);
        await SnapshotAsync("E1", "before", e1.BookingId, includeFixtureOrders: true);
        var e1Protected = await SnapshotAsync("E1", "before-protected", e1.BookingId,
            excludePayment: true, excludeConfirmFields: true, includeFixtureOrders: true);
        var firstProbe = new BookingLockProbe(pause: true, afterOrderRange: true, holdDeadline: Deadline + Deadline);
        var createEvidence = new AdditionalOrderEvidenceProbe(runId, "E1");
        var createTrace = new AdditionalOrderSqlTrace("E1-create", captureSqlIdentity: true);
        var waiter = new BookingLockProbe(pause: false, afterOrderRange: true);
        var confirmE1Trace = new AdditionalOrderSqlTrace("E1-confirm", captureSqlIdentity: true);
        var durablePending = new TaskCompletionSource<PendingRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var e1Observer = new SqlConnection(db.Database.GetConnectionString());
        await e1Observer.OpenAsync();
        var sinceE1 = DateTimeOffset.UtcNow;
        var createE1 = InvokeAsync("create", e1.BookingId, e1.OrderId, interceptor: firstProbe,
            trace: createTrace, evidenceProbe: createEvidence);
        Task<int>? confirmE1 = null;
        Task<int[]>? e1Drain = null;
        Exception? e1Error = null;
        try
        {
            var holder = await firstProbe.Held.Task.WaitAsync(Deadline);
            confirmE1 = InvokeAsync("confirm", e1.BookingId, e1.OrderId, interceptor: waiter,
                trace: confirmE1Trace, atFakeGateway: visibility =>
                {
                    durablePending.TrySetResult(visibility);
                    return Task.CompletedTask;
                });
            var waitingSpid = await waiter.Attempt.Task.WaitAsync(Deadline);
            var holderIdentity = createTrace.FirstTransaction;
            var waiterIdentity = confirmE1Trace.FirstTransaction;
            var outcome = holderIdentity?.Spid == holder && waiterIdentity?.Spid == waitingSpid
                ? await MembershipSqlEvidence.ObserveCaseEAsync(e1Observer, runId + "/E1", holderIdentity, waiterIdentity, confirmE1)
                : MembershipSqlEvidence.CaseEObservation.EVIDENCE_INCOMPLETE;
            AdditionalOrderSqlTrace.Write(new { runId, fixture = "E1", holder, waitingSpid,
                observer = e1Observer.ServerProcessId, outcome = outcome.ToString() });
            if (createE1.IsFaulted) await createE1;
            if (confirmE1.IsFaulted) await confirmE1;
            Require(outcome != MembershipSqlEvidence.CaseEObservation.EVIDENCE_INCOMPLETE, "E1 EVIDENCE_INCOMPLETE: observer");
            if (outcome == MembershipSqlEvidence.CaseEObservation.CONTENDER_COMPLETED_WITHOUT_OBSERVED_BLOCKING)
                await durablePending.Task.WaitAsync(Deadline);
            var release = AdditionalOrderSqlTrace.Stamp.Now();
            firstProbe.Release.TrySetResult();
            var result = await (e1Drain = DrainWritersAsync(createE1, confirmE1));
            var visibility = await durablePending.Task.WaitAsync(Deadline);
            var observed = createEvidence.Payments.Count == 1 ? visibility.Payment : null;
            AssertObservedPayment("E1 EVIDENCE_INCOMPLETE", createEvidence, observed);
            var hasOrdering = createEvidence.Transaction == holderIdentity &&
                visibility.WriterCommit.Identity == waiterIdentity &&
                SavedBeforeCommit(confirmE1Trace, visibility) &&
                createEvidence.ReadStarted is { } started && release.Ticks <= started.Ticks &&
                (outcome != MembershipSqlEvidence.CaseEObservation.CONTENDER_COMPLETED_WITHOUT_OBSERVED_BLOCKING ||
                    observed != null && visibility.Visible.Ticks < release.Ticks) &&
                (observed == null
                    ? createEvidence.ReadCompleted is { } empty && empty.Ticks < visibility.WriterCommit.Before.Ticks
                    : createEvidence.LastMaterialized is { } materialized &&
                      visibility.WriterCommit.After.Ticks < materialized.Ticks);
            AdditionalOrderSqlTrace.Write(new { runId, fixture = "E1", phase = "evidence-ordering",
                ordering = hasOrdering ? "CORRELATED" : "EVIDENCE_INCOMPLETE", release, visibility.WriterCommit,
                visibility.Reader, createEvidence.Transaction, createEvidence.ReadStarted, createEvidence.ReadReturned,
                createEvidence.ReadCompleted, createEvidence.LastMaterialized,
                materializedPending = observed != null, status = result[0] });
            Require(hasOrdering, "E1 EVIDENCE_INCOMPLETE: Create reader and Confirm commit ordering");
            await AssertClassificationAsync("E1-after", e1.BookingId, e1.OrderId, OrderFinancialState.Open,
                OrderReadiness.Pending, MomoPaymentState.Pending);
            Require(result.SequenceEqual(new[] { 409, 200 }) && createTrace.Commits == 0 &&
                await HasOnlySeedOrder(e1.BookingId) && await ReadPendingAsync(e1.OrderId) is not null &&
                !await db.tblOrder.AnyAsync(o => o.IdOrder == e1.OrderId && o.PaymentTime != null) &&
                !await db.tblPointHistory.AnyAsync(h => h.ReferenceId == e1.OrderId), "E1 preserves the financial obligation");
            Require(e1Protected == await SnapshotAsync("E1", "after-protected", e1.BookingId,
                excludePayment: true, excludeConfirmFields: true, includeFixtureOrders: true),
                "E1 preserves booking, table, order details and points");
            Require(await MembershipSqlEvidence.AssertNoTransactionsAsync(e1Observer, holder, waitingSpid), "E1 no open writer transaction");
        }
        catch (Exception error)
        {
            e1Error = error;
            if (error is TimeoutException or OperationCanceledException)
                AdditionalOrderSqlTrace.Write(new { runId, fixture = "E1", outcome = "EVIDENCE_INCOMPLETE",
                    reason = error.GetType().Name });
            throw;
        }
        finally
        {
            firstProbe.Release.TrySetResult();
            await RunDiagnosticsAsync("E1", e1Error,
                ("drain", async () => { await (e1Drain ??= DrainWritersAsync(createE1, confirmE1 ?? Task.FromResult(0))); }),
                ("snapshot", async () => { await SnapshotAsync("E1", "after", e1.BookingId, includeFixtureOrders: true); }),
                ("deadlock", async () =>
                {
                    if (createTrace.Spid <= 0 && confirmE1Trace.Spid <= 0)
                        throw new InvalidOperationException("E1 EVIDENCE_INCOMPLETE: no writer SPID for deadlock diagnostics.");
                    await MembershipSqlEvidence.ReportDeadlocksAsync(e1Observer, runId + "/E1", createTrace.Spid,
                        confirmE1Trace.Spid, sinceE1, requireEvidence: true);
                }));
        }

        foreach (var (name, financial, readiness, paymentState, allowed) in new[]
        {
            ("F3-synthetic-capture", OrderFinancialState.Open, OrderReadiness.PaymentReceived, (MomoPaymentState?)MomoPaymentState.PaymentReceived, false),
            ("F4-synthetic-review", OrderFinancialState.Open, OrderReadiness.NeedsReview, (MomoPaymentState?)MomoPaymentState.NeedsReview, false),
            ("F5-anomalous-header", OrderFinancialState.Unknown, OrderReadiness.Unknown, (MomoPaymentState?)null, false),
            ("F6-cash-paid", OrderFinancialState.Paid, OrderReadiness.Paid, (MomoPaymentState?)null, true),
            ("F7-synthetic-audited-void", OrderFinancialState.Voided, OrderReadiness.Voided, (MomoPaymentState?)null, true),
            ("F8a-legacy-open", OrderFinancialState.Open, OrderReadiness.Open, (MomoPaymentState?)MomoPaymentState.Failed, false),
            ("F8b-legacy-paid", OrderFinancialState.Paid, OrderReadiness.Paid, (MomoPaymentState?)MomoPaymentState.Failed, true)
        })
        {
            var seed = await SeedAsync(financial == OrderFinancialState.Paid, voidDraft: financial == OrderFinancialState.Voided);
            if (financial == OrderFinancialState.Unknown)
                await db.tblOrder.Where(o => o.IdOrder == seed.OrderId).ExecuteUpdateAsync(p => p.SetProperty(o => o.TotalAmount, (int?)99999));
            if (paymentState.HasValue) await SeedReceiptAsync(seed.OrderId, paymentState.Value);
            var row = await db.tblMomoPayment.AsNoTracking().SingleOrDefaultAsync(p => p.IdOrder == seed.OrderId);
            await AssertClassificationAsync(name, seed.BookingId, seed.OrderId, financial, readiness, paymentState);
            await AssertCreateEvidenceAsync(name, seed.BookingId, seed.OrderId, allowed ? 200 : 409, row, positiveControl: allowed);
            if (paymentState == MomoPaymentState.Failed)
                AdditionalOrderSqlTrace.Write(new { runId, fixture = name, result = "KNOWN_LEGACY_GAP_PHASE_3_10_1" });
        }

        foreach (var applyFirst in new[] { false, true })
        {
            var seed = await SeedAsync(false);
            var callback = Fixture.Callback();
            callback.OrderId = "p311-" + seed.OrderId;
            callback.RequestId = Guid.NewGuid().ToString("N");
            callback.TransId = 2000000000L + seed.OrderId;
            callback.Signature = Fixture.Sign(callback);
            db.tblMomoPayment.Add(new tblMomoPayment { IdOrder = seed.OrderId, MomoOrderId = callback.OrderId!,
                RequestId = callback.RequestId!, PartnerCode = callback.PartnerCode!, OrderInfo = callback.OrderInfo!,
                ExtraData = callback.ExtraData!, Amount = 100000, OrderTotal = 100000, PaymentMethod = "MoMo",
                State = MomoPaymentState.Pending });
            await db.SaveChangesAsync();
            var result = applyFirst ? await ContendAsync("apply", "create", seed.BookingId, seed.OrderId, callback: callback)
                : await ContendAsync("create", "apply", seed.BookingId, seed.OrderId, callback: callback);
            var receipt = await db.tblMomoPayment.AsNoTracking().SingleAsync(p => p.IdOrder == seed.OrderId);
            Require(result == (applyFirst ? (200, 200) : (409, 200)) && receipt.State == MomoPaymentState.Succeeded &&
                receipt.TransId == callback.TransId && receipt.CompletedAt.HasValue &&
                await db.tblOrder.AnyAsync(o => o.IdOrder == seed.OrderId && o.PaymentTime != null) &&
                await db.tblPointHistory.CountAsync(h => h.ReferenceId == seed.OrderId && h.ChangeType == "Earn" && h.Points == 10) == 1 &&
                !await db.tblPointHistory.AnyAsync(h => h.ReferenceId == seed.OrderId && h.ChangeType == "Use"), "MoMo Apply commits once");
            if (applyFirst) await AssertCreatedAsync(seed.BookingId, seed.OrderId, dish.IdMenuItem, 1, 100000, 100000);
            else Require(await HasOnlySeedOrder(seed.BookingId), "Create leaves pending attempt alone");
            var beforeReplay = await SnapshotAsync("momo-replay", "before", seed.BookingId);
            Require(await InvokeAsync("apply", seed.BookingId, seed.OrderId, callback: callback) == 200 &&
                beforeReplay == await SnapshotAsync("momo-replay", "after", seed.BookingId), "MoMo replay preserves receipt and points");
        }
        Require(await db.tblMembershipCard.Where(c => c.IdCard == card.IdCard).Select(c => c.Points).SingleAsync() == 40,
            "MoMo and cash settlements contribute exactly four Earn entries to the shared balance");

        var permission = await db.tblRolePermission.SingleAsync(p => p.IdRole == role.IdRole &&
            p.PermissionKey == PermissionKeys.BookingManagement);
        var grantKey = $"BookingOrderCreation:AllowedBranchesByUser:{employees[1].IdUser}:0";
        foreach (var revokeDb in new[] { true, false })
        {
            var seed = await SeedAsync(true);
            var beforeRevoke = await SnapshotAsync("revoke", "before", seed.BookingId);
            try
            {
                Require(await ContendAsync("hold", "create", seed.BookingId, seed.OrderId, whileBlocked: async () =>
                {
                    if (revokeDb)
                    {
                        permission.IsAllowed = false;
                        await db.SaveChangesAsync();
                    }
                    else grants[grantKey] = null;
                    AdditionalOrderSqlTrace.Write(new { phase = revokeDb ? "permission-db-commit" : "configuration-grant-removed" });
                }) == (200, 403) && beforeRevoke == await SnapshotAsync("revoke", "after", seed.BookingId),
                    "revocation while waiting prevents all business writes");
            }
            finally
            {
                permission.IsAllowed = true;
                await db.SaveChangesAsync();
                grants[grantKey] = branch.IdBranch.ToString();
            }
        }

        var independentA = await SeedAsync(true);
        var independentB = await SeedAsync(true);
        var independentProbe = new BookingLockProbe(pause: true, afterOrderRange: true);
        await SnapshotAsync("independent-A", "before", independentA.BookingId);
        await SnapshotAsync("independent-B", "before", independentB.BookingId);
        var held = InvokeAsync("create", independentA.BookingId, interceptor: independentProbe);
        Task<int>? independent = null;
        try
        {
            await independentProbe.Held.Task.WaitAsync(Deadline);
            independent = InvokeAsync("create", independentB.BookingId, employee: 1);
            Require(await independent.WaitAsync(Deadline) == 200 &&
                await OpenCount(independentB.BookingId) == 1, "another Booking commits while the first holds its Order range");
        }
        finally
        {
            independentProbe.Release.TrySetResult();
            await Task.WhenAll(held, independent ?? Task.FromResult(0));
            await SnapshotAsync("independent-A", "after", independentA.BookingId);
            await SnapshotAsync("independent-B", "after", independentB.BookingId);
        }
        Require(await held.WaitAsync(Deadline) == 200 && await OpenCount(independentA.BookingId) == 1,
            "both independent Bookings preserve the invariant");

        await db.Database.ExecuteSqlRawAsync("ALTER TABLE [tblOrder_detail] ADD CONSTRAINT [CK_p31_fixture_quantity] CHECK ([Quantity] <> 7)");
        var detailFailure = await SeedAsync(true);
        var brokenBefore = await SnapshotAsync("check-failure", "before", detailFailure.BookingId);
        var detailProbe = new BookingLockProbe(pause: false);
        var detailTrace = new AdditionalOrderSqlTrace("check-failure");
        Require(await InvokeAsync("create", detailFailure.BookingId, quantity: 7, interceptor: detailProbe, trace: detailTrace) == 503 &&
            detailTrace.Commits == 0 &&
            detailProbe.SqlNumbers.Contains(547) && !detailProbe.SqlNumbers.Any(n => n is -2 or 1205 or 1222) &&
            brokenBefore == await SnapshotAsync("check-failure", "after", detailFailure.BookingId) &&
            await HasOnlySeedOrder(detailFailure.BookingId), "SQL detail constraint failure rolls back header and detail");
        Require(await InvokeAsync("create", detailFailure.BookingId, quantity: 6) == 200,
            "corrected payload succeeds after a confirmed constraint rollback");
        var commitFailure = await SeedAsync(true);
        var commitBefore = await SnapshotAsync("commit-failure", "before", commitFailure.BookingId);
        var fault = new BeforeCommitFailure();
        var commitTrace = new AdditionalOrderSqlTrace("commit-failure");
        Require(await InvokeAsync("create", commitFailure.BookingId, interceptor: fault, trace: commitTrace) == 503 &&
            fault.Fired && commitTrace.Commits == 0 &&
            await HasOnlySeedOrder(commitFailure.BookingId) &&
            commitBefore == await SnapshotAsync("commit-failure", "after", commitFailure.BookingId),
            "failure after flush and before commit rolls back all writes");
        Require(await InvokeAsync("create", commitFailure.BookingId) == 200 && await OpenCount(commitFailure.BookingId) == 1,
            "retry after confirmed rollback creates exactly one Open Order");

        var timeout = await SeedAsync(true);
        var timeoutBefore = await SnapshotAsync("lock-timeout", "before", timeout.BookingId);
        Require(await ContendAsync("hold", "create", timeout.BookingId, timeout.OrderId, forceLockTimeout: true) == (200, 503) &&
            timeoutBefore == await SnapshotAsync("lock-timeout", "after", timeout.BookingId),
            "lock timeout leaves no business writes");
        Require(await InvokeAsync("create", timeout.BookingId) == 200,
            "after lock timeout, retry succeeds once holder has committed");
    }

    private sealed class BookingLockProbe(bool pause, bool afterOrderRange = false, string? marker = null, int skip = 0,
        TimeSpan? holdDeadline = null)
        : DbCommandInterceptor
    {
        private int completed;
        private int spid;
        public List<int> SqlNumbers { get; } = [];
        public TaskCompletionSource<int> Attempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string Marker => marker ?? (afterOrderRange
            ? "FROM [tblOrder] WITH (UPDLOCK, HOLDLOCK)" : "FROM [tblBooking] WITH (UPDLOCK, HOLDLOCK)");

        public async Task PauseAsync()
        {
            if (Held.TrySetResult(spid)) await Release.Task.WaitAsync(holdDeadline ?? Deadline);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(Marker, StringComparison.Ordinal))
            {
                Require(command.Transaction?.IsolationLevel == IsolationLevel.Serializable, "provider transaction is Serializable");
                spid = ((SqlConnection)command.Connection!).ServerProcessId;
                Attempt.TrySetResult(spid);
                AdditionalOrderSqlTrace.Write(new { spid, isolation = command.Transaction?.IsolationLevel.ToString(), sql = command.CommandText });
            }
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (pause && command.CommandText.Contains(Marker, StringComparison.Ordinal) && ++completed > skip)
                await PauseAsync();
            return result;
        }

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            SqlNumbers.AddRange(MembershipSqlHarness.SqlErrors(eventData.Exception));
            AdditionalOrderSqlTrace.ReportError($"command-{((SqlConnection)command.Connection!).ServerProcessId}", eventData.Exception);
            return Task.CompletedTask;
        }
    }

    private sealed class EvidenceLogger<T>(string action) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (exception != null) AdditionalOrderSqlTrace.ReportError(action, exception);
        }
    }

    private sealed class BeforeCommitFailure : DbTransactionInterceptor
    {
        public bool Fired { get; private set; }
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Fired = true;
            throw new InvalidOperationException("Phase 3.1 fixture failed before commit.");
        }
    }

    private static void Require(bool condition, string name)
    {
        if (!condition)
        {
            AdditionalOrderSqlTrace.Write(new { kind = "assertion-failure", name });
            throw new InvalidOperationException("Additional Order SQL assertion failed: " + name);
        }
        AdditionalOrderSqlTrace.Write(new { kind = "assertion-pass", name });
    }
}
