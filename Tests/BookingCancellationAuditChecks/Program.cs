// No production SQL modes or relational initialization are included in this executable.
if(args.Length != 0) throw new ArgumentException("This isolated runner accepts no arguments or SQL modes.");
await BookingCancellationSourceFixChecks.RunAsync();
await BookingCancellationReviewChecks.RunAsync();
await PromotionIntegrationChecks.RunAsync();
await SecurityIntegrationChecks.RunAsync();
await UserBranchCoreChecks.RunAsync();
