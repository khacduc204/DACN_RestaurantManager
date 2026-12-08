# Additional Order SQL Server checks

Run from the repository root in the separately authorized execution phase. Use the owning Windows account, .NET 8 and SQL Server 2019 LocalDB. The runner uses its own private instance and a GUID-named fixture catalog. Production configuration and the Phase 3.6 catalog are outside its scope.

```powershell
dotnet build Tests/PaymentChecks/PaymentChecks.csproj --framework net8.0
& ./Tests/PaymentChecks/Run-AdditionalOrderSqlChecks.ps1 -Mode Provision
$runId = '<32 lowercase hex printed by Provision>'
& ./Tests/PaymentChecks/Run-AdditionalOrderSqlChecks.ps1 -Mode Preflight -RunId $runId
& ./Tests/PaymentChecks/Run-AdditionalOrderSqlChecks.ps1 -Mode Run -RunId $runId
```

Preflight verifies engine identity, owner, an empty instance and observer diagnostics. Run checks the same engine identity and repeats preflight before creating a catalog. An engine restart before Run requires a fresh preflight while the instance is empty. The fixture is created from the EF model. It does not validate deployment migrations.

Keep the catalog and logs under `Tests/PaymentChecks/.artifacts/additional-orders/<runId>` after success or failure. For each paired race, check the writer SPIDs, independent observer, blocking graph, isolation, transaction events and snapshots. A successful process exit alone is insufficient. If diagnostics are missing, preserve the catalog and investigate.

After evidence retention has been confirmed, authorized cleanup is an explicit operation.

```powershell
& ./Tests/PaymentChecks/Run-AdditionalOrderSqlChecks.ps1 -Mode Cleanup -RunId $runId
```

Cleanup checks the provisioning record, original runtime identity, catalog GUID, and both exact file paths. It does not evict active sessions or delete the instance or logs. Missing proof or an engine restart after catalog creation requires separate operator review. An interrupted provision or run may leave an unmarked resource that the cleanup command intentionally refuses.

Phase 3.6 provides the shared-card concurrency baseline. The new suite exercises Booking and Order lock interactions and carries the existing Membership rules into its assertions. Separate coverage for two distinct command keys requires the Phase 3.9 idempotency contract and implementation.

## Case E evidence

E2 pauses the fake gateway after an independent read observes committed Pending. E3 checks replay with and without PayUrl and rejects changed inputs. The missing-URL and mismatched-amount branches are seeded fixture variants. E1 releases Create after the observer captures a SQL wait or Confirm completes. The transaction and business assertions decide the outcome independently of the observer's classification.

The Create evidence probe records the actual payment entities initialized by EF Core on the writer context. The fixture classifier calls the internal production reader in a different context and labels its output as independent classification. It does not instrument the local readiness variable inside Create. Use the materialized rows, fixture classifier and action result together. F3, F4 and F7 are synthetic representations of valid evidence shapes. F5 is intentionally inconsistent and F8a/F8b represent legacy Failed attempts missing provenance. F8b characterizes the current gap. It does not validate the Phase 3.10.1 remediation.

The Phase 3.11.2 baseline log remains a failed run. A later execution must use a new isolated run and review E1/E2/E3 independently before interpreting the rest of the suite.
