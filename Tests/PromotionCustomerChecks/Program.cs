try
{
    if (args.Length == 1 && args[0] == "--write-review-sql") { ReviewSql.Write(); return; }
    if (args.Length == 1 && args[0] == "--isolated-sql-concurrency") { await IsolatedSqlConcurrency.RunAsync(); return; }
    if (args.Length != 0) throw new ArgumentException("Only explicit isolated modes are accepted; no connection strings or production SQL modes.");
    await PromotionCustomerUsageChecks.RunAsync();
    await PromotionIntegrationChecks.RunAsync();
    await SecurityIntegrationChecks.RunAsync();
    await UserBranchCoreChecks.RunAsync();
}
catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
