try
{
    if (args.SequenceEqual(new[] { "--branch-coordinates" })) { await BranchCoordinatesChecks.RunAsync(); return; }
    if (args.SequenceEqual(new[] { "--branch-coordinates-sql-readonly" })) { await BranchCoordinatesChecks.SqlReadOnlyAsync(); return; }
    if (args.SequenceEqual(new[] { "--store-locator" })) { await CustomerLocalizationChecks.RunAsync(); await StoreLocatorChecks.RunAsync(); return; }
    if (args.SequenceEqual(new[] { "--checkout-localization" })) { await CustomerLocalizationChecks.RunAsync(); return; }
    if (args.SequenceEqual(new[] { "--localization-related" })) { await BookingDomainChecks.RunAsync(); return; }
    if (args.SequenceEqual(new[] { "--homepage" })) { await CustomerLocalizationChecks.RunAsync(); await HomePresentationChecks.RunAsync(); return; }
    if (args.SequenceEqual(new[] { "--homepage-sql-readonly" })) { await HomePresentationChecks.RunSqlReadOnlyAsync(); return; }
    if (args.Length == 1 && args[0] == "--browser-fixture") { await BookingBrowserFixture.RunAsync(); return; }
    if (args.Length == 1 && args[0] == "--isolated-table-concurrency") { await BookingSqlConcurrency.RunAsync(); return; }
    if (args.Length == 1 && args[0] == "--isolated-promotion-schema") { await PromotionSchemaChecks.RunAsync(); return; }
    if (args.Length == 1 && args[0] == "--enhancement-checks") { await RestaurantEnhancementChecks.RunAsync(); return; }
    if (args.Length == 1 && args[0] == "--enhancement-sql") { await RestaurantEnhancementChecks.RunSqlAsync(); return; }
    if (args.Length == 1 && args[0] == "--write-enhancement-review") { EnhancementReviewSql.Write(); return; }
    if (args.Length == 1 && args[0] == "--write-final-review") { FinalReviewSql.Write(); return; }
    if (args.Length == 1 && args[0] == "--final-ddl-fixture") { await FinalDdlFixture.RunAsync(); return; }
    if (args.Length != 0) throw new ArgumentException("Isolated fixtures only; no SQL/deployment/production modes.");
    await BookingDomainChecks.RunAsync();
    await PromotionCustomerUsageChecks.RunAsync();
    await BookingCancellationSourceFixChecks.RunAsync();
    await BookingCancellationReviewChecks.RunAsync();
    await PromotionIntegrationChecks.RunAsync();
    await SecurityIntegrationChecks.RunAsync();
    await UserBranchCoreChecks.RunAsync();
}
catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
