using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

// Pure rules + EF model/SQL translation only: never open a connection, create schema or run Program/Seeder.
if (args.Contains("--booking-cancellation-readonly")) { await BookingCancellationSqlReadChecks.RunAsync(); return; }
var checks = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new Exception(label);
    checks++;
}
void Reject(Action action, string label)
{
    try { action(); }
    catch (OrderValueException) { checks++; return; }
    throw new Exception("Expected rejection: " + label);
}

using var db = new KDContext(new DbContextOptionsBuilder<KDContext>()
    .UseSqlServer("Server=promotion-checks.invalid;Database=NeverConnect;Integrated Security=True;Connect Timeout=1")
    .Options);
var model = db.GetService<IDesignTimeModel>().Model;
var ddlPath = args.Single(a => !a.StartsWith("--", StringComparison.Ordinal));
var ddl = File.ReadAllText(ddlPath);
var mappedColumns = 0;
foreach (Match table in Regex.Matches(ddl, @"CREATE TABLE \[dbo\]\.\[(?<name>[^\]]+)\]\s*\((?<body>.*?)\r?\n\s*\);", RegexOptions.Singleline))
{
    var tableName = table.Groups["name"].Value;
    var entity = model.GetEntityTypes().Single(e => e.GetTableName() == tableName);
    Check((entity.GetSchema() ?? "dbo") == "dbo", tableName + " schema");
    foreach (Match column in Regex.Matches(table.Groups["body"].Value,
        @"^\s*\[(?<name>[^\]]+)\]\s+(?<type>\w+(?:\([^)]*\))?)\s+(?:COLLATE \w+\s+)?(?<null>NOT NULL|NULL)", RegexOptions.Multiline))
    {
        var property = entity.FindProperty(column.Groups["name"].Value)
            ?? throw new Exception(tableName + " missing mapped column " + column.Groups["name"].Value);
        checks++;
        string Normalize(string type) => Regex.Replace(type.ToLowerInvariant(), @"\s|(?<=datetime2)\(7\)", "");
        Check(Normalize(property!.GetColumnType()!) == Normalize(column.Groups["type"].Value), tableName + "." + property.Name + " type");
        Check(property!.IsNullable == (column.Groups["null"].Value == "NULL"), tableName + "." + property.Name + " nullable");
        mappedColumns++;
    }
}
Check(mappedColumns == 52, "all 52 deployed new-table columns mapped");
var orderEntity = model.FindEntityType(typeof(tblOrder))!;
Check(orderEntity.FindProperty(nameof(tblOrder.IsPristineDraft))!.ClrType == typeof(bool?), "draft remains nullable bool");
Check(orderEntity.FindProperty(nameof(tblOrder.OrderDate))!.ClrType == typeof(DateTime), "OrderDate mapping untouched");
Check(model.FindEntityType(typeof(tblOrder_detail))!.FindProperty("IdOrder")!.ClrType == typeof(int), "Detail.IdOrder mapping untouched");
Check(model.FindEntityType(typeof(tblOrder_detail))!.FindProperty("Amount")!.ClrType == typeof(int), "Detail.Amount mapping untouched");
var promo = model.FindEntityType(typeof(tblPromotion))!;
var applied = model.FindEntityType(typeof(tblOrderPromotion))!;
var branch = model.FindEntityType(typeof(tblPromotionBranch))!;
var momo = model.FindEntityType(typeof(tblMomoPayment))!;
Check(promo.GetCheckConstraints().Count() == 10 && applied.GetCheckConstraints().Count() == 10, "promotion CHECKs include quota, product scope and order type scope");
foreach (var check in promo.GetCheckConstraints().Concat(applied.GetCheckConstraints()))
{
    // Literal CHECK bodies are preserved from the reviewed migration; ignore doubled quotes in the SQL batch string.
    if (check.Name!.EndsWith("_ProductScope", StringComparison.Ordinal) || check.Name.EndsWith("_OrderTypeScope", StringComparison.Ordinal))
    {
        var scopeDdl = File.ReadAllText(check.Name.EndsWith("_ProductScope", StringComparison.Ordinal)
            ? "docs/sql/KD_Restaurant_Combo_Additive.sql" : "docs/sql/KD_Restaurant_DeliveryFoundation.sql");
        Check(Regex.Replace(scopeDdl, @"\s", "").Contains("CONSTRAINT" + check.Name + "CHECK(" + Regex.Replace(check.Sql!, @"\s", "") + ")"), "additive CHECK body " + check.Name);
        continue;
    }
    var checkDdl = check.Name is "CK_tblPromotion_MaxUsesPerCustomer" or "CK_tblPromotion_MaxTotalUses"
        ? File.ReadAllText("docs/sql/KD_Restaurant_PromotionFullQuota_FinalReview.sql") : ddl;
    Check(checkDdl.Contains("CONSTRAINT [" + check.Name + "] CHECK (" + check.Sql!.Replace("'", "''") + ")"), "CHECK body " + check.Name);
}
Check(promo.FindProperty("MinOrderAmount")!.GetDefaultValue() is 0, "minimum default 0");
Check(promo.FindProperty("IsActive")!.GetDefaultValue() is true, "active default true");
Check(promo.FindProperty("CreatedAtUtc")!.GetDefaultValueSql() == "SYSUTCDATETIME()", "UTC default");
Check(promo.FindProperty("Code")!.GetCollation() == "Latin1_General_100_CI_AS", "case-insensitive code collation");
Check(promo.FindProperty("IdPromotion")!.GetValueGenerationStrategy() == SqlServerValueGenerationStrategy.IdentityColumn, "promotion identity");
Check(momo.FindProperty("Id")!.GetValueGenerationStrategy() == SqlServerValueGenerationStrategy.IdentityColumn, "MoMo identity");
Check(applied.FindPrimaryKey()!.Properties.Single().Name == "IdOrder" && applied.FindProperty("IdOrder")!.ValueGenerated == ValueGenerated.Never, "one promotion per order, no identity");
Check(branch.FindPrimaryKey()!.Properties.Select(p => p.Name).SequenceEqual(new[] { "IdPromotion", "IdBranch" }), "branch composite PK");
foreach (var entity in new[] { promo, applied })
    Check(entity.FindProperty("RowVersion") is { IsConcurrencyToken: true, ValueGenerated: ValueGenerated.OnAddOrUpdate }, "SQL rowversion mapping");
Check(applied.GetForeignKeys().All(f => f.DeleteBehavior == DeleteBehavior.Restrict), "snapshot restrictive FKs");
Check(branch.GetForeignKeys().All(f => f.DeleteBehavior == DeleteBehavior.Restrict), "branch restrictive FKs");
var finishFk = model.FindEntityType(typeof(tblBooking))!.GetForeignKeys().Single(f => f.Properties.SingleOrDefault()?.Name == "FinishedByUserId");
Check(finishFk.PrincipalEntityType.GetTableName() == "tblUser" && finishFk.PrincipalKey.Properties.Single().Name == "IdUser" && finishFk.DeleteBehavior == DeleteBehavior.Restrict, "finished-by exact FK");
foreach (var (entityType, names) in new[] {
    (typeof(tblBooking), new[] { "ServiceStartedAtUtc", "ServiceEndedAtUtc", "FinishedByUserId" }),
    (typeof(tblOrder), new[] { "IsPristineDraft", "VoidedAtUtc", "VoidedByUserId", "VoidReason" }) })
    foreach (var name in names)
    {
        var property = model.FindEntityType(entityType)!.FindProperty(name)!;
        Check(property.IsNullable && property.GetDefaultValue() == null && property.GetDefaultValueSql() == null, "added column nullable/no default: " + name);
    }
Check(promo.GetIndexes().Single().IsUnique && promo.GetIndexes().Single().Properties.Single().Name == "Code", "promotion unique Code");
Check(applied.GetIndexes().Count() == 2 && applied.GetIndexes().All(i => !i.IsUnique), "two snapshot lookup indexes");
Check(branch.GetIndexes().Single().Properties.Select(p => p.Name).SequenceEqual(new[] { "IdBranch", "IdPromotion" }), "reverse branch lookup index");
Check(momo.GetIndexes().Count() == 4 && momo.GetIndexes().All(i => i.IsUnique), "four MoMo unique indexes");
Check(momo.GetIndexes().Single(i => i.Properties.Count == 1 && i.Properties[0].Name == "IdOrder").GetFilter() == "[State] = 0", "pending filter");
Check(momo.GetIndexes().Single(i => i.Properties.Count == 2).GetFilter() == "[TransId] IS NOT NULL", "receipt filter");
Check(db.Model.FindEntityType(typeof(tblOrder))!.FindNavigation("Promotion")!.IsEagerLoaded, "snapshot always loaded with Order");
Check(db.tblOrder.AsNoTracking().Where(o => o.IdOrder == 1).ToQueryString().Contains("tblOrderPromotion"), "actual Order SQL includes snapshot, no connection opened");
Check(db.tblOrder.FromSqlRaw("SELECT * FROM [tblOrder]").AsNoTracking().ToQueryString().Contains("tblOrderPromotion"), "raw Order readers also include the snapshot");
var snapshotModel = db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
var initializedSnapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshotModel, designTime: true);
// Combo/Delivery and payment tables were deployed additively without rewriting migration history.
// Preserve the original promotion snapshot contract, rather than demanding zero whole-model drift.
foreach (var entityType in new[] { typeof(tblPromotion), typeof(tblOrderPromotion), typeof(tblPromotionBranch), typeof(tblMomoPayment) })
{
    var historical = initializedSnapshot.FindEntityType(entityType.FullName!)!;
    var current = model.FindEntityType(entityType)!;
    Check(historical != null && historical.GetTableName() == current.GetTableName(), "historical promotion table retained: " + entityType.Name);
    foreach (var property in historical!.GetProperties())
    {
        var mapped = current.FindProperty(property.Name);
        Check(mapped != null && mapped.GetColumnType() == property.GetColumnType() && mapped.IsNullable == property.IsNullable, "historical promotion column retained: " + property.Name);
    }
}
var usageModel = model.FindEntityType(typeof(tblPromotionUsage))!;
Check(usageModel.FindPrimaryKey()!.Properties.Select(p => p.Name).SequenceEqual(new[] { "IdOrder", "IdPromotion" }), "usage unique Order/Promotion pair");
Check(usageModel.GetForeignKeys().Count() == 3 && usageModel.GetForeignKeys().All(f => f.DeleteBehavior == DeleteBehavior.Restrict), "usage restrictive FKs");
Check(usageModel.GetIndexes().Any(i => i.IsUnique && i.GetFilter() == "[State] < 2"), "one active promotion usage per Order");
Check(usageModel.GetIndexes().Any(i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "IdPromotion", "IdCustomer", "State" })), "chain-wide quota lookup index");
Check(promo.FindProperty("MaxUsesPerCustomer")!.IsNullable && promo.FindProperty("MaxUsesPerCustomer")!.GetDefaultValue() == null, "unlimited default without backfill");
var assignmentModel = model.FindEntityType(typeof(tblUserBranch))!;
Check(assignmentModel.FindPrimaryKey()!.Properties.Select(p=>p.Name).SequenceEqual(new[]{"IdUser","IdBranch"}), "UserBranch exact composite PK");
Check(assignmentModel.GetForeignKeys().Count()==2 && assignmentModel.GetForeignKeys().All(f=>f.DeleteBehavior==DeleteBehavior.NoAction), "UserBranch two NO ACTION relationships");
Check(assignmentModel.FindProperty("IsActive")!.GetDefaultValue() is true && !assignmentModel.FindProperty("IsActive")!.IsNullable, "UserBranch active default and nullability");
Check(assignmentModel.FindProperty("AssignedAtUtc")!.GetColumnType()=="datetime2(7)" && assignmentModel.FindProperty("AssignedAtUtc")!.GetDefaultValueSql()=="SYSUTCDATETIME()", "UserBranch UTC database default");
Check(assignmentModel.GetIndexes().Single().Properties.Select(p=>p.Name).SequenceEqual(new[]{"IdBranch","IsActive","IdUser"}), "UserBranch reverse scope index order");

Check(PromotionMoney.Discount(500000, PromotionDiscountType.Percentage, 10m, null, 0, null) == 50000, "10 percent");
Check(PromotionMoney.Discount(500000, PromotionDiscountType.Percentage, 20m, null, 0, 50000) == 50000, "percentage cap");
Check(PromotionMoney.Discount(999, PromotionDiscountType.Percentage, 12.34m, null, 0, null) == 123, "floor to whole VND");
Check(PromotionMoney.Discount(500000, PromotionDiscountType.FixedAmount, null, 50000, 500000, null) == 50000, "fixed and threshold equality");
Reject(() => PromotionMoney.Discount(499999, PromotionDiscountType.FixedAmount, null, 50000, 500000, null), "minimum");
Reject(() => PromotionMoney.Discount(100, PromotionDiscountType.Percentage, 100m, null, 0, null), "no free promotion-only order");
Reject(() => PromotionMoney.Discount(100, PromotionDiscountType.FixedAmount, null, 100, 0, null), "fixed free order");
Reject(() => PromotionMoney.Discount(1000, PromotionDiscountType.Percentage, 10m, 1, 0, null), "invalid mixed rule");
Check(OrderMoney.Payable(100, 100, 50) == 0, "payable nonnegative");

var now = DateTime.UtcNow;
var order = new tblOrder { IdOrder = 1, IdBooking = 1, TotalAmount = 500000, OriginalAmount = 500000, PointsRedeemed = 20, RedeemAmount = 20000,
    Booking = new tblBooking { IdBooking = 1, IdBranch = 1, isActive = true, IdStatus = 2, Branch = new tblBranch { IdBranch = 1, IsActive = true } } };
var lines = new[] { new tblOrder_detail { Quantity = 1, PriceSale = 500000, OriginalPrice = 500000, Amount = 500000 } };
Check(order.PayableAmount == 480000, "legacy Order with no promotion unchanged");
order.Promotion = new tblOrderPromotion { IdOrder = 1, IdPromotion = 1, IdBranchSnapshot = 1, PromotionCodeSnapshot = "PROMO10", PromotionNameSnapshot = "Ten percent",
    DiscountTypeSnapshot = PromotionDiscountType.Percentage, PercentValueSnapshot = 10m, EligibleAmount = 500000, DiscountAmount = 50000,
    AppliedAtUtc = now.AddMinutes(-1), QuoteExpiresAtUtc = now.AddMinutes(10) };
OrderMoney.AssertInvariant(order, lines, 1000);
Check(order.AmountAfterPromotion == 450000 && order.PayableAmount == 430000 && order.TotalAmount == 500000 && order.RedeemAmount == 20000, "separate gross/promotion/points/payable");
Check(new MembershipService(db).CalculateEarnablePoints(order.PayableAmount) == 43, "earn on actual payable");
order.PointsRedeemed = 451; order.RedeemAmount = 451000;
Reject(() => OrderMoney.AssertInvariant(order, lines, 1000), "points cannot exceed post-promotion subtotal");
order.PointsRedeemed = 450; order.RedeemAmount = 450000;
OrderMoney.AssertInvariant(order, lines, 1000);
Check(order.PayableAmount == 0, "points can pay the remainder");
order.PointsRedeemed = 20; order.RedeemAmount = 20000;
var request = new tblMomoPayment { OrderTotal = 500000, RedeemPoints = 20, RedeemAmount = 20000, Amount = 430000 };
Check(!PromotionMoney.MatchesPayment(request, order), "unfrozen promotion cannot match a request");
PromotionMoney.ConfirmForPayment(order, now);
Check(PromotionMoney.MatchesPayment(request, order), "MoMo uses identical amount and derived discount");
var frozenAt = order.Promotion.ConfirmedAtUtc;
PromotionMoney.ConfirmForPayment(order, now.AddHours(1), acceptFrozenQuote: true);
Check(order.Promotion.ConfirmedAtUtc == frozenAt, "late callback honors immutable quote");
Reject(() => PromotionMoney.ConfirmForPayment(order, now.AddHours(1)), "new cash/payment attempt must reject expired quote");
request.Amount++;
Check(!PromotionMoney.MatchesPayment(request, order), "tampered receipt amount");
request.Amount--;
order.Promotion.DiscountAmount++;
Reject(() => OrderMoney.AssertInvariant(order, lines, 1000), "tampered discount snapshot");
order.Promotion.DiscountAmount--;
order.Promotion.IdBranchSnapshot = 2;
Reject(() => PromotionMoney.AssertSnapshot(order), "snapshot branch mismatch");
order.Promotion.IdBranchSnapshot = 1;
var program = new tblPromotion { IdPromotion = 1, Code = "PROMO10", Name = "Ten percent", StartAtUtc = now.AddDays(-1), EndAtUtc = now.AddDays(1), IsActive = true, ApplyToAllBranches = true };
OrderPromotionService.AssertEligibleProgram(program, order, now);
program.IsActive = false;
Reject(() => OrderPromotionService.AssertEligibleProgram(program, order, now), "inactive program");
program.IsActive = true; program.ApplyToAllBranches = false;
Reject(() => OrderPromotionService.AssertEligibleProgram(program, order, now), "empty branch scope is not global");
program.Branches.Add(new tblPromotionBranch { IdBranch = 1 });
OrderPromotionService.AssertEligibleProgram(program, order, now);
program.ApplyToAllBranches = true;
Reject(() => OrderPromotionService.AssertEligibleProgram(program, order, now), "global scope cannot have branch rows");
var open = new OrderFinancialEvidence(OrderFinancialState.Open, false, true, true, []);
OrderPromotionService.RequireEditable(order, open);
foreach (var state in new[] { MomoPaymentState.Pending, MomoPaymentState.PaymentReceived, MomoPaymentState.NeedsReview, MomoPaymentState.Succeeded })
    Reject(() => OrderPromotionService.RequireEditable(order, open with { Payments = [state] }), "payment locks promotion " + state);
order.PaymentTime = DateTime.Now;
Reject(() => OrderPromotionService.RequireEditable(order, open), "paid promotion immutable");
order.PaymentTime = null; order.VoidedAtUtc = now;
Reject(() => OrderPromotionService.RequireEditable(order, open), "void immutable");
Console.WriteLine($"PASS: {checks} promotion core/model assertions; 0 database connections, 0 DDL, 0 data writes.");
try { await BookingCancellationReviewChecks.RunAsync(); await PromotionIntegrationChecks.RunAsync(); await SecurityIntegrationChecks.RunAsync(); await UserBranchCoreChecks.RunAsync(); if (args.Contains("--userbranch-sql")) await UserBranchSqlChecks.RunAsync(); }
catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
