# CRAP Score Reduction & Coverage Plan

This plan is a self-contained handoff for continuing the `dotnet-coverage` CRAP-reduction work on branch `refactor/crap-reduction`.

## 1. Objective & Baseline

- **Goal:** Drive non-generated, non-Razor application methods under `src/` below **CRAP 30** using behavior-preserving refactors (for methods with IL cyclomatic complexity ≥ 30) and targeted tests (for uncovered branches), verified with `dotnet-coverage`.
- **Formula:**
  $$\text{CRAP}(m) = C(m)^2 \cdot (1 - \text{cov}(m))^3 + C(m)$$
  where $C(m)$ is compiled IL cyclomatic complexity and $\text{cov}(m) = \text{line\_coverage} / 100$ from `dotnet-coverage` XML.
- **Baseline artifacts:**
  - `artifacts/coverage/before-batch8/coverage.xml` — original `All`-tier baseline (4,059 tests, 95.6% line coverage)
  - `artifacts/coverage/before-batch8/crap.csv` — ranked baseline CRAP table
  - `artifacts/coverage/before-batch8/crap.html` — interactive baseline viewer

### Already Completed on This Branch

- `EfRoleAdministrationStore.DeleteRoleAsync` (756 → **27.00**, 100% cov)
- `EfRoleAdministrationStore.CreateRoleAsync` (650 → **25.00**, 100% cov)
- `CatalogueApiClient.HasRequiredContent` + all 19 validators & nested predicates (1,353.17 → **23.03** dispatcher; `<ValidProductSearch>b__44_0` 110 → **10**, `<ValidOrderRecord>b__55_1` 56 → **7**, `<ValidOrderList>b__53_0` 30 → **5**)
- `CoverageApiClient.ValidPreview` + group/location predicates (600 → **24**, 42 → **6**, 30 → **5**)
- `CoverageApiClient.ValidPermissions` + permission-group predicate (420 → **20**, 30 → **5**)
- `CoverageApiClient.IsUsable` + `<ValidReviewOptions>b__34_0` (64.83 → **< 29**, 90 → **9**)
- `CallCompetitorNote.IsWellFormed` (600 → **24**, 100% cov)
- `PermissionRemovalReviews.Valid` (240 → **14**, 100% cov)
- `ApiResourceEditorService.SaveBasicsAsync` (182 → **4**, 100% cov)
- `ClientDetailsService.ReadAuthenticationLists` (163.95 → **1**, all helpers ≤ 6, 100% cov)
- `ClientEndpoints.Normalize` (124 → **16**, 100% cov)
- `LocationChangeContext.Read` (108.87 → **23**, 100% cov)
- `SnapshotStore.Insert` (85.90 → **7.00**, verified in Batch 3)
- `ProductEndpoints.GetByIdAsync` (92.23, comp 32 → split into 4-await orchestrator + helpers)
- `EfIdentityUserAdministrationStore.RemoveRoleAsync` (79.36, comp 50 → split into `RemoveRoleInTransactionAsync`, `CheckProtectedRoleRemovalAsync`, `RollbackRemovalAsync`)
- `ClientDetailsService.UpdateClientBasicsCoreAsync` (66.29, comp 30 → extracted `ValidateBasicsInput` at 100% cov + `PersistBasicsChangesAsync`)

---

## 2. Operating Rules & Tooling Tips

1. **Follow repo & skill rules:**
   - Read `AGENTS.md` (Zero-Grep Policy for C# symbols — use MCP/LSP semantic tools for C# references; targeted line reads only).
   - Apply `csharp-razor-guardrails` on every C# edit and run its diff checker (`check_diff.py`) on touched files before finishing each batch.
   - Keep every refactor **strictly behavior-preserving** (same routes, status codes, validation keys/messages, transaction boundaries, and SQL).
2. **Building & running `dotnet-coverage` cleanly (including in sandboxed Windows environments):**
   - Build without shared compilation or restore:
     ```powershell
     dotnet build <TestProject.csproj> --no-restore -m:1 -nr:false /p:UseSharedCompilation=false
     ```
   - Collect XML coverage against the built binary:
     ```powershell
     dotnet-coverage collect --output artifacts/coverage/<batch-name>.xml --output-format xml "dotnet test <TestProject.csproj> --no-build --filter <Filter>"
     ```
3. **Key `dotnet-coverage` / Roslyn gotchas discovered in earlier batches:**
   - **Partial-line coverage = 0% line coverage:** `dotnet-coverage` only counts *fully* covered lines in `lines_covered`. A multi-line expression-bodied boolean chain with even 1 uncovered short-circuit branch on each line reports `0.00%` line coverage and explodes CRAP to $C^2 + C$. Check `blocks_covered / (blocks_covered + blocks_not_covered)` in the XML to see how close a method actually is.
   - **Async state-machine complexity:** Each `await` adds 2–3 IL branches to `MoveNext()`. Splitting an 8–12 `await` method into 2–3 cohesive async helpers + a pure mapping/validation helper reliably cuts complexity from 35–55 down to 12–20.
   - **Shared Roslyn `<>O` method-group delegate cache:** When two methods in the same class both pass the same method group (e.g. `char.IsControl`), Roslyn shares one static `<>O` field and emits `??= new Func<...>(...)` in *both* methods — whichever runs second can never hit the `null` branch. Extract a tiny private helper (`HasControlCharacter`) so the method group appears once.

---

## 3. Remaining Backlog (Prioritized Batches)

**Next up is Batch 11.** Start with the 11 remaining Identity Admin Services methods. Targeted runs in Batches 9 and 10 cleared seven of the 33 entries from Batch 8. The other 26 are the working backlog until the next All-tier refresh.

### Batch 3 — `FieldSales.Tablet.Core` completed 2026-12-11

The Fast tier passed all 2,190 tests, including 84 Tablet Core unit tests, 405 Tablet Core SQLite integration tests and 250 tablet component tests. Tablet Core reached 90.00% line coverage and 91.24% block coverage. All 640 scored methods outside generated output are below 30. The highest score is 29.53 for `SnapshotDocumentReader.Read`.

| Method | Baseline CRAP | Final CRAP | Final IL complexity | Lines | Blocks |
| --- | ---: | ---: | ---: | ---: | ---: |
| `TabletSync.DownloadAsync` | 59.15 | 25.11 | 25 | 94.44% | 98.33% |
| `HomeRecordReader.Read` | 48.11 | 21.16 | 21 | 92.86% | 95.50% |
| `WorkUploader.SendAsync` | 39.50 | 26.51 | 26 | 90.91% | 93.75% |
| `SnapshotStore.Validate` | 38.10 | 11.06 | 11 | 92.31% | 97.56% |
| `TabletSignInFlow.CompleteAsync` | 33.24 | 23.00 | 23 | 100% | 100% |
| `OrderPad.Build` | 33.01 | 23.01 | 23 | 97.30% | 99.22% |
| `StoredTokenSource.GetAccessTokenAsync` | 30.38 | 12.00 | 12 | 100% | 100% |
| `SnapshotStore.Insert` | 85.90 | 7.00 | 7 | 100% | 100% |

- The previous `Insert` split still scored 35.12 in compiled IL. Separating reference data from history rows brought `Insert` to 7.00 and `PrepareReferenceInsert` to 22.22.
- The optional tests brought `OrderStore.LinkToCall` from 72 to 8, `CallDrafts.ReadCall` from 72 to 8 and the `ReadLocationPrices` projection from 56 to 7. All three reached 100% line and block coverage.
- Additional tests cover corrections and follow-ups, missing order lines, session cleanup failures, interrupted upload refusals, repeated snapshot fields and contact replacements, and shops with no prior call.
- The final Fast run produced `artifacts/coverage/tablet-batch3.xml` and the Tablet Core scores are in `artifacts/coverage/tablet-batch3-crap.csv`. The original All-tier artifacts remain the baseline. Collect all participating projects in a single session to retain method tokens and block counts. Merging XML with `dotnet-coverage merge` lost both in this environment.
- Rider reported no file errors. The C# guardrail checker and `git diff --check` passed for the batch.

---

### Batch 4 — `FieldSales.Web` API clients and authentication completed 2026-12-12

The web unit suite passed all 643 tests, up from 528. The Fast tier passed all 2,305 tests, including the web unit suite. The table compares the original All-tier baseline with the new web unit run.

| Method | Baseline CRAP | Final CRAP | Final IL complexity | Lines | Blocks |
| --- | ---: | ---: | ---: | ---: | ---: |
| `DirectoryApiClient.IsUsable` | 37.07 | 27.00 | 27 | 100% | 100% |
| `DirectoryApiClient.ValidLocationContacts` | 90.00 | 9.00 | 9 | 100% | 100% |
| `DirectoryApiClient.ValidContactDetails` | 72.00 | 8.00 | 8 | 100% | 100% |
| `ValidContactDetails` location predicate | 56.00 | 7.00 | 7 | 100% | 100% |
| `DirectoryApiClient.ValidLocation` | 56.00 | 7.00 | 7 | 100% | 100% |
| `CoverageApiClient.SaveAsync` | 45.79 | 21.00 | 21 | 100% | 100% |
| `CatalogueApiClient.ChangePriceTierAsync` | 72.00 | 8.00 | 8 | 100% | 100% |
| `CatalogueApiClient.RemovePriceTierOverrideAsync` | 72.00 | 8.00 | 8 | 100% | 100% |
| `StaffCookieEvents.RefreshTokenAsync` | 33.00 | 20.00 | 20 | 100% | 100% |

- New helpers scored at most 14.00. The tests cover malformed directory replies, territory and transfer checks, conflict previews, receipts, timeouts, caller cancellation, price-tier HTTP contracts and token renewal.
- Local reports are in `artifacts/coverage/web-batch4.xml` and `artifacts/coverage/web-batch4-crap.csv`. These results cover the web unit suite only. Keep the original All-tier baseline for methods exercised by integration tests.
- Rider reported no file errors. The C# guardrail checker and `git diff --check` passed. The build still reports NU1903 for `Microsoft.Bcl.Cryptography` 10.0.2.

---

### Batch 5 — `FieldSales.Api` completed 2026-12-12

All 2,323 Fast-tier tests passed, including 555 API unit tests. SQL Server runs passed all 365 API integration tests and 946 web integration tests. The table compares the original All-tier baseline with the suite exercising each method. For methods that run a transaction callback, the score follows the same callback as the baseline.

| Method | Baseline CRAP | Final CRAP | Final IL complexity | Lines | Blocks | Coverage run |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| `PostcoderEircodeLookup.LookupAsync` | 56.28 | 22.00 | 22 | 100% | 100% | Unit |
| `RepTerritoryReader.ReadAsync` | 53.43 | 18.00 | 18 | 100% | 100% | Web |
| `ContactStore.RemoveAsync` | 37.50 | 27.04 | 26 | 88.46% | 94.90% | Web |
| `OrderViewEndpoints.ListAsync` | 37.01 | 27.01 | 27 | 97.62% | 99.45% | API |
| `OrderViewEndpoints.ReadAsync` | 31.00 | 23.00 | 23 | 100% | 100% | API |
| `LocationCoverageReader.ReadContextAsync` | 31.00 | 27.00 | 27 | 100% | 100% | Web |
| `AssignmentTransferStore.ExecuteAsync` | 31.00 | 24.00 | 24 | 100% | 100% | Web |
| `GeographyStore.PageAsync` | 30.90 | 20.18 | 20 | 92.31% | 98.89% | Web |
| `AssignmentTransferPlanner.Calculate` | 30.38 | 18.00 | 18 | 100% | 100% | Unit |
| `ReceivedOrder.TextProblem` | 90.00 | 9.00 | 9 | 100% | 100% | Unit |
| `OrderAnnotations.IsUsable` | 56.00 | 7.00 | 7 | 100% | 100% | Unit |

- All new helpers scored at most 23.67 (`RepTerritoryReader.BuildTerritory`, 89.19% lines and 99.10% blocks). The refactors preserve transaction boundaries, query ordering and the single Eircode request with its five-second timeout.
- The 18 new unit cases cover decision text, annotation limits, invalid coordinates, responses with no declared length at and above 64 KiB, and invalid transfers from a town.
- Under `artifacts/coverage/`, Unit uses `api-batch5-unit.xml`, API uses `api-batch5.xml` (API unit and integration tests before the last five unit cases), and Web uses `api-batch5-web.xml` (web integration tests). The three runs used identical API binaries. The web suite exercises directory and territory operations missed by the API suite.
- `artifacts/coverage/api-batch5-targets.csv` records the report for each scored method. Keep the original All-tier baseline until Batch 8.
- Rider reported no file errors. The C# guardrail checker and `git diff --check` passed. The builds still report NU1903 for `Microsoft.Bcl.Cryptography` 10.0.2.

---

### Batch 6 — `FieldSales.Identity.Admin.Services` completed 2026-12-12

The Fast tier passed all 2,357 tests, including 390 Identity Admin unit tests. The Identity Admin integration suite passed all 748 tests, including SQL Server. The combined unit and integration coverage run measured 84.46% lines and 87.99% blocks for the services assembly.

| Method | Baseline CRAP | Final CRAP | Final IL complexity | Lines | Blocks |
| --- | ---: | ---: | ---: | ---: | ---: |
| `UserDetailsService.AddClaimCoreAsync` | 50.01 | 18.19 | 18 | 91.67% | 97.87% |
| `UserDetailsService.RemoveClaimCoreAsync` | 47.80 | 15.26 | 15 | 89.47% | 97.56% |
| `ApiResourceEditorService.CreateScopeCoreAsync` | 39.34 | 28.08 | 28 | 95.24% | 94.34% |
| `ApiResourceEditorService.RemoveClaimCoreAsync` | 109.30 | 16.75 | 16 | 85.71% | 89.47% |
| `ApiResourceEditorService.IsUniqueConstraintViolation` | 55.87 | 4.00 | 4 | 100% | 100% |
| `IdentityResourceEditorService.CreateCoreAsync` | 96.99 | 11.00 | 11 | 100% | 100% |
| `ClientDetailsService.UpdateClientTokenSettingsCoreAsync` | 77.91 | 24.54 | 23 | 85.71% | 90% |
| `ClientDetailsService.GetClientAuthenticationAsync` | 42.82 | 14.00 | 14 | 100% | 100% |
| `UserDetailsService.AddRoleCoreAsync` | 58.65 | 15.00 | 15 | 100% | 100% |
| `UserDetailsService.RemoveRoleCoreAsync` | 53.46 | 25.07 | 25 | 95.24% | 97.26% |

- All new helpers scored at most 20.00. The public identity resource creation method already supplies an empty list when claims are missing. Removing a redundant null check in the private method brought the entire initializer to full coverage.
- Added 34 unit cases and 16 integration cases covering validation and audit reasons, removal of legacy reserved claims, client defaults, name collisions, API claim persistence and SQL Server errors 2601, 2627 and 515. A competing write verifies that scope creation rolls back the link and audits the conflict once.
- Local reports are in `artifacts/coverage/admin-batch6.xml` and `artifacts/coverage/admin-batch6-crap.csv`. Eleven other methods in this assembly scored at least 30 in this run. Recheck them against the All tier in Batch 8, starting with `SecretRevealService.IssueAsync` (38.59), the transaction callback in `UpdateClientPermissionsCoreAsync` (34.91), `GetDiagnosticsAsync` (34.87) and `EvaluatePresetDrift` (30.89).
- Rider reported no file errors. The C# guardrail checker and `git diff --check` passed. Builds still report NU1902 for `Microsoft.AspNetCore.Identity.EntityFrameworkCore` and `Microsoft.Extensions.Identity.Core` 10.0.10 and NU1903 for `Microsoft.Bcl.Cryptography` 10.0.2.

---

### Batch 7 — PageModels and directory store completed 2026-12-12

The Fast tier passed all 2,385 tests, including 398 Identity Admin unit tests and 663 web unit tests. All 950 web integration tests passed with SQL Server. This batch added 28 unit cases and four integration cases.

| Method | Baseline CRAP | Final CRAP | Final IL complexity | Lines | Blocks |
| --- | ---: | ---: | ---: | ---: | ---: |
| `Consent/IndexModel.OnPostAsync` | 240.00 | 20.85 | 15 | 70.37% | 98.44% |
| `Consent/IndexModel.OnGetAsync` | 56.00 | 7.00 | 7 | 100% | 100% |
| `HeadOffice/Tiers/DetailModel.OnPostTermsAsync` | 132.00 | 11.00 | 11 | 100% | 100% |
| `DirectoryTypeListStore.SaveAsync` | 110.00 | 10.00 | 10 | 100% | 100% |
| `HeadOffice/Geography/IndexModel.OnPostImportAsync` | 58.50 | 20.00 | 20 | 100% | 100% |
| `GroupPermissionsModel.OnPostRemoveAsync` | 31.76 | 19.16 | 19 | 92.31% | 98.11% |
| `DirectoryTypeListStore.RetireAsync` | 42.00 | 6.00 | 6 | 100% | 100% |
| `HeadOffice/Tiers/DetailModel.OnPostRemoveAsync` | 42.00 | 6.00 | 6 | 100% | 100% |

- The only production change extracted `GroupPermissionsModel.ReviewRemoval`, which scored 12.01 with 95.45% line and 98.61% block coverage. The handler reloads permissions before checking selected reps and creating the review.
- Tests cover consent decisions and events, tier edits and override removal, CSV import limits and errors, and permission review guards. SQL Server tests exercise the directory store directly for creates, renames, stale versions, duplicate names, validation and retirement.
- `artifacts/coverage/pages-batch7.xml` and `artifacts/coverage/pages-batch7-crap.csv` cover the targeted files from the combined Identity Admin unit, web unit and web integration run. Use `artifacts/coverage/pages-batch7-tiers.xml` and `artifacts/coverage/pages-batch7-tiers-crap.csv` for the additional tier removal cases. Both runs used the same web binary.
- Rider reported no file errors. The C# guardrail checker and `git diff --check` passed. The existing NU1902 and NU1903 package warnings remain.

---

### Batch 8 — All-tier verification completed 2026-12-12

All **4,517 tests** passed across 13 projects with zero skips. Fast ran 2,385 tests, API 365, Identity Admin 748, Web 950, DemoData 5, SnapshotSpike 23 and TabletSpike 41. The run used one coverage session with Docker and SQL Server.

ReportGenerator line coverage rose from **95.6% to 96.0%** (61,058 of 63,544 lines across 20 assemblies). The raw XML counts fully covered lines separately from partially covered lines. Across those assemblies, 93.94% of XML lines were fully covered and 92.23% of blocks were covered. Scores use each compiled method's XML line coverage.

All 63 named targets, including the three optional Tablet Core targets, scored below 30. The highest was `ApiResourceEditorService.CreateScopeCoreAsync` at 28.08. **Three extracted helpers still exceed the threshold** and need follow-up. The other 30 outstanding methods have the same scores as in the original baseline, accounting for compiler renumbering of callbacks and state machines.

| Application assembly | Baseline ≥ 30 | Batch 8 ≥ 30 |
| --- | ---: | ---: |
| FieldSales.Identity.Admin.Services | 26 | 11 |
| FieldSales.Web | 41 | 10 |
| FieldSales.Api | 19 | 6 |
| FieldSales.Identity | 9 | 5 |
| FieldSales.Calls.Contracts | 2 | 1 |
| FieldSales.Tablet.Core | 20 | 0 |
| **All application methods** | **117 of 4,629** | **33 of 4,716** |

- The full ranking includes 8,410 compiled methods. Of the 153 scoring at least 30, the exclusions account for 86 Razor markup methods, 18 tool methods, 14 generated methods and two composition roots. PageModels remain in scope.
- Local results under `artifacts/coverage/` include `coverage.xml`, `report/index.html`, `crap.csv`, `crap.html`, `batch8-targets.csv` (63 targets and 14 selected helpers) and `batch8-remaining.csv` (all 33 with source locations and block coverage). The viewer initially shows outstanding application methods. The scoring check reproduced all 8,323 original rows using the baseline complexities.
- The guardrail checker reviewed 75 C# and Razor paths against `main`, including untracked files. Its one contract warning was reviewed. `RemoveRoleAsync` still returns `Task<RoleRemovalOutcome>` and the caller awaits it. The serializable transaction and rollback outcomes are preserved. `git diff --check main` passed.
- The solution build succeeded with 24 NuGet warnings, including NU1904 for `Aspire.Dashboard.Sdk.win-x64` 13.4.6 and NU1902/NU1903 warnings. See `batch8-build-host.log`. No dependency versions changed in this verification pass.

### Batch 9 — Three extracted helpers completed 2026-12-12

All 2,395 Fast-tier tests passed, including 673 Web unit tests. Targeted integration runs passed 130 Identity Admin user and role tests and 16 API product price and attribute tests. This batch added ten Web cases, seven Identity SQL Server cases and one API SQL Server case.

| Method | Batch 8 CRAP | Final CRAP | Final IL complexity | Lines | Blocks |
| --- | ---: | ---: | ---: | ---: | ---: |
| `EfIdentityUserAdministrationStore.RemoveRoleInTransactionAsync` | 84.66 | 27.00 | 27 | 100% | 100% |
| `CoverageApiClient.ValidReportingLines` | 90.00 | 7.00 | 7 | 100% | 100% |
| `ProductEndpoints.BuildProductDetails` | 33.28 | 7.00 | 7 | 100% | 100% |

- The retry and serializable transaction still surround both lookups and the membership change. `RemoveMembershipAsync` scored 15, `CheckProtectedRoleRemovalAsync` 6 and `RollbackRemovalAsync` 3. Tests verify missing records, repeat removal, both protected-role denials, removal when another holder remains and rollback of a conflicting stamp write.
- The reporting-line tests initially reached 84.62% blocks but no fully covered lines. Sharing `ValidStaffChoices` (score 2) across rep and manager checks and review options removed duplicate delegate cache checks. A future first price now has a test for a null current price with preserved price history.
- All 18 compiled methods and callbacks in `artifacts/coverage/batch9-targets.csv` reached 100% line and block coverage. The inputs are `batch9-identity.xml`, `batch9-web.xml` and `batch9-api.xml` in the same directory. The repository-wide reports still reflect Batch 8.
- Indexed diagnostics reported zero errors. The guardrail review confirmed the same earlier `RemoveRoleAsync` warning as Batch 8. This batch changed only private production code. `git diff --check main` passed. Existing NU1902 and NU1903 warnings remain.

### Batch 10 — Identity stores completed 2026-12-12

All 2,395 Fast-tier tests and 149 Identity Admin user and role integration tests passed. The 19 new SQLite cases use the real Identity stores. No production code changed. For the two mutations, the table follows the transaction callback scored in Batch 8.

| Method | Batch 8 CRAP | Final CRAP | IL complexity | Lines | Blocks |
| --- | ---: | ---: | ---: | ---: | ---: |
| `EfIdentityUserAdministrationStore.FindUserDetailsAsync` | 47.34 | 15.00 | 15 | 100% | 100% |
| `EfIdentityUserAdministrationStore.RotateSecurityStampAsync` | 42.29 | 28.00 | 28 | 100% | 100% |
| `EfRoleAdministrationStore.FindRoleAsync` | 42.00 | 6.00 | 6 | 100% | 100% |
| `EfIdentityUserAdministrationStore.AddRoleAsync` | 41.88 | 25.00 | 25 | 100% | 100% |

- Tests cover missing IDs, unnamed users and roles, active and expired lockouts, sorted memberships, claims, protected roles, repeated grants, self-action denial and persisted security stamps. Failed Identity updates leave the stored stamp or membership unchanged.
- All ten scored methods and callbacks reached full line and block coverage. See `artifacts/coverage/batch10-identity.xml` and `artifacts/coverage/batch10-targets.csv`. The repository-wide reports still reflect Batch 8.
- Indexed diagnostics reported zero errors. The guardrail checker and `git diff --check` passed. The build still reports NU1902 and NU1903 package warnings.

### Batch 11 — Identity Admin Services

Start with `SecretRevealService.IssueAsync` (38.59), the `UpdateClientPermissionsCoreAsync` callback (34.91), `DiagnosticsService.GetDiagnosticsAsync` (34.87) and `ClientDetailsService.EvaluatePresetDrift` (30.89). The seven other entries for this assembly in `batch8-remaining.csv` scored exactly 30. Check uncovered branches first. After this assembly, the working backlog has nine Web methods, five API methods and one in Calls.Contracts.

---

## 4. Explicit Exclusions (Do Not Refactor for CRAP)

- **EF Core Migrations & Model Snapshots** (`**/Migrations/**/*.cs`) — generated schema code.
- **Source-generated files** (`**/obj/**/*.g.cs`, e.g. `SnapshotJsonContext.*.g.cs`).
- **Composition roots & route tables** (`Program.cs`, `CoverageEndpoints.MapCoverageEndpoints`) — linear DI/endpoint registration with high branch count only from fluent/builder wiring; only split if genuinely hard to read.
- **Razor `.cshtml` compiled `ExecuteAsync` methods** — compiler-generated HTML/TagHelper branches inflate IL complexity; only tackle if explicitly requested by the user.

---

## 5. Definition of Done (Per Batch)

1. Zero observable behavior changes (verified by existing tests + new unit/integration tests).
2. Targeted `dotnet-coverage` run confirms line/block coverage and CRAP < 30 for refactored/tested methods (note any SQL Server-only paths deferred to Batch 8).
3. `check_diff.py` from `csharp-razor-guardrails` passes with no unresolved findings.
4. Concise summary reported with before/after CRAP, line/block coverage, test counts, and coverage XML paths.
