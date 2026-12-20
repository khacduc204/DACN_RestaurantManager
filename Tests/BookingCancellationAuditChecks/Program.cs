// No production SQL modes or relational initialization are included in this executable.
if(args.SequenceEqual(new[]{"--tables-customers"})) { await TableCustomerManagementChecks.RunAsync(); return; }
if(args.SequenceEqual(new[]{"--rbac"})) { await RbacBranchHotfixChecks.RunAsync(); await UserBranchCoreChecks.RunAsync(); await BookingCancellationReviewChecks.RunAsync(); await SecurityIntegrationChecks.RunAsync(); return; }
if(args.SequenceEqual(new[]{"--hotfix"})) { await BookingHotfixChecks.RunAsync(); await BookingCancellationSourceFixChecks.RunAsync(); return; }
if(args.SequenceEqual(new[]{"--unicode-sql"})) { await BookingHotfixChecks.UnicodeSqlAsync(); return; }
if(args.Length != 0) throw new ArgumentException("Only isolated hotfix modes are supported.");
await BookingCancellationSourceFixChecks.RunAsync();
await BookingCancellationReviewChecks.RunAsync();
await PromotionIntegrationChecks.RunAsync();
await SecurityIntegrationChecks.RunAsync();
await UserBranchCoreChecks.RunAsync();
