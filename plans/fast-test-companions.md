# Fast test companions for Field-Sales work items

Use the smallest Docker-free test group that exercises the behavior being edited. Run the existing SQL or end-to-end companion when a change crosses its boundary and at work-item handoff. This plan covers the concrete candidates found in the December 2026 review.

## 1. Pricing test selection and quantity-break validation — complete in the working tree

- `FieldSales.Fast.slnx` includes the pricing unit project. `scripts/test.ps1 -Tier WorkItem -Area Pricing` selects pricing SQL tests in both the API and Web projects.
- `tests/Unit/FieldSales.Api/QuantityBreakRulesTests.cs` adds 13 in-memory cases for thresholds, duplicate quantities and prices. The SQL-backed `QuantityBreakApiTests` still checks HTTP errors, persisted breaks and the stored state after a rejected request.
- Verified in the previous run. The new cases compiled and passed. The work-item run with `-NoBuild` passed 2,431 tests including 19 pricing unit tests and 44 pricing SQL tests. A file lock in the Identity Admin integration output prevented verification of the full rebuild on that run.

## 2. Add fast price-tier validation tests — complete in the working tree

`tests/Unit/FieldSales.Api/TierTermsTests.cs` exercises both production predicates in `src/FieldSales.Api/Pricing/PriceTier.cs` directly using decimal theory data and the `Category=Unit` trait.

| Predicate | Accept | Reject |
|---|---|---|
| `TierTerms.IsValidPercent` | 0.01, 12.5, 99.99 | −5, 0, 8.125, 100 |
| `TierTerms.IsValidFixedPrice` | 0.01, 10.50, the supported maximum | Negative, zero, 10.505, one cent above the maximum |

Keep `PriceTierApiTests.Should_RefuseTheTerm_When_APercentageOrPriceIsOutsideTheLimits` for the HTTP field names, the both-or-neither override case, successful readback, and the empty override list after rejected writes. Keep the case-insensitive duplicate-name test on SQL Server, where database comparison and uniqueness matter.

**Verified.** All 14 focused cases passed. The normal Pricing work-item command built the solution and passed 2,445 tests, including 298 API unit cases, 40 API pricing SQL cases and four Web pricing SQL cases. The script reported 269.2 seconds across test steps, excluding the build.

## 3. Use the existing fast companions during editing — complete

The [README testing guide](../README.md#focused-tests-during-a-work-item) lists the three focused commands and the SQL handoff criteria.

| Work item | Run after each edit | Run at the integration boundary |
|---|---|---|
| Price calculation and quantity-break selection | `PriceResolverTests` covers the list price and winning breaks at quantities 9, 12 and 30, plus measured products. | `QuantityBreakPricingTests` verifies that EF saves and reloads the break rows and supplies the expected inputs to the engine. Run for mapping, persistence or conversion changes. |
| Quantity-break Razor page | `QuantityBreakPageTests` uses scripted API replies and checks rendered warnings, field names and submitted values. | `QuantityBreakIntegrationTests` verifies the save, warning and correction through Web, API and SQL. Run for form-to-API contract or persistence changes. |
| Tablet order quantity marker | `QuantityMarkerTests` checks the 480-versus-48 warning, the exact threshold and missing history in memory. | The quantity scenarios in `SuggestedListTests.Quantities.cs` verify accepted orders reaching the snapshot and the tablet consuming that history after sync. Run for changes to upload, history selection, snapshot shape or sync. |

**Verified.** With `DOCKER_HOST` pointed at a missing named pipe and `docker info` confirming the endpoint was unreachable, all three README commands passed. The runner reported 18 price calculation cases, two quantity-break page cases and 12 tablet marker cases, with zero skipped.

### Commands from the repository root

```powershell
# Select just the behavior being edited.
dotnet test tests/Unit/FieldSales.Api --filter "FullyQualifiedName~QuantityBreakRulesTests"
dotnet test tests/Unit/FieldSales.Api --filter "FullyQualifiedName~TierTermsTests"
dotnet test tests/Unit/FieldSales.Pricing --filter "FullyQualifiedName~PriceResolverTests"
dotnet test tests/Integration/FieldSales.Web --filter "FullyQualifiedName~QuantityBreakPageTests"
dotnet test tests/Unit/FieldSales.Tablet.Core --filter "FullyQualifiedName~QuantityMarkerTests"

# Broader verification. Select the area touched for handoff.
./scripts/test.ps1 -Tier Fast
./scripts/test.ps1 -Tier WorkItem -Area Pricing
./scripts/test.ps1 -Tier WorkItem -Area TabletSync
```

## 4. Measure the work-item loop and close verification — complete

### Workstation timings, 7 December 2026

All 18 timed commands passed. Each used `dotnet test <project> --filter <selection>` in Debug, with restore and build enabled. The stopwatch covered command startup through exit. Before each group's first run, the selected test source file's timestamp was advanced to trigger an incremental test-project build with identical source content. Two immediate repeats followed with no edits. Commands ran sequentially on the same workstation. Each SQL invocation had its own container lifecycle. The stopwatch includes that cost alongside restore, build, discovery, tests and teardown.

| Group and selection | Passed per run | After simulated test edit | Warm repeat 1 | Warm repeat 2 |
|---|---:|---:|---:|---:|
| Pricing unit · `PriceResolverTests` | 18 | 3.96 s | 3.18 s | 3.14 s |
| API SQL · `QuantityBreakPricingTests` | 3 | 34.86 s | 29.45 s | 29.90 s |
| Web Docker-free · `QuantityBreakPageTests` | 2 | 35.82 s | 17.45 s | 14.61 s |
| Web SQL · `QuantityBreakIntegrationTests` | 1 | 26.61 s | 27.42 s | 22.50 s |
| Tablet.Core unit · `QuantityMarkerTests` | 12 | 5.64 s | 5.46 s | 4.82 s |
| API SQL · two quantity-history methods listed below | 2 | 26.96 s | 27.06 s | 36.52 s |

| Time saved by running the focused command during editing | After simulated edit | Average across the two warm repeats |
|---|---:|---:|
| Price calculation | 30.90 s | 26.52 s |
| Quantity-break page | 9.21 s slower | 8.93 s saved |
| Tablet quantity marker | 21.32 s | 26.65 s |

Savings are the SQL command's wall time minus the focused command's wall time. These groups cover complementary behavior, so budget for the SQL handoff run separately. The single after-edit observation is the closest proxy here for editing the test project. Changes to production dependencies can have different rebuild costs. The two Web selections share a project and were measured in sequence, with the SQL group second. The first page comparison warrants more samples before predicting a saving after each page edit.

### TabletSync handoff verification

Ran `./scripts/test.ps1 -Tier WorkItem -Area TabletSync` with TRX logging and the normal build. All 2,493 cases passed. The script took 135.8 s end to end, including 110.1 s in test steps. The [local API SQL result](../artifacts/test-speed/tabletsync-item4-20261207-124145/Api-SQL--TabletSync-/colmk_COLMLENOVOLAPTO_2026-12-07_12_43_30_net10.0.trx) records 92 of 92 passing and both quantity-history methods under `FieldSales.Api.Tests.SuggestedListTests`:

| Method in the area-filtered SQL run | Outcome | Case duration |
|---|---|---:|
| `Should_SendEachRecentAcceptedOrdersQuantity_When_TheSnapshotIsBuilt` | Passed | 0.196 s |
| `Should_MarkTheLine_When_TheShopsLast3AcceptedOrdersAreSyncedAndAnOrderOf10TimesIsReviewed` | Passed | 0.398 s |

### Remaining bottlenecks

- **SQL startup and shared fixture work.** The 92-case TabletSync SQL step took 42.9 s. Its Testcontainers log shows 4.90 s from SQL container start to readiness (1.51–6.41 s), including the SQL connection probe. That startup cost is shared within the run and recurs when launching a separate SQL command. This observation excludes image download and does not isolate database migration or reset time.
- **The broad Docker-free selections.** Identity Admin took 29.1 s for 693 cases. Fast took 26.1 s overall, with Tablet.Core integration the longest project at 19 s for 360 cases. If reducing the whole Fast tier is the next goal, profile the tablet storage fixtures first. Its three longest cases in this run were each about 5 s and involved location details after sync, adding low-stock products to a call order, and summarising unsent orders. Their times overlap under parallel execution.
- **The Web edit loop.** Even on warm repeats, the scripted page tests took 14.61–17.45 s wall-clock for about 3 s of runner-reported tests. Measure Web build, discovery and host startup separately before changing the page fixtures. That overhead survives removal of SQL.

### Quantity-break page profile

On 7 December 2026 the median of three warm, instrumented runs of the README command was 12.43 s. In that run, timestamped console output and temporary per-test probes gave this breakdown:

| Phase | Wall time |
|---|---:|
| CLI startup through restore reporting all projects up to date | 2.72 s |
| Incremental project build and handoff to VSTest after restore | 6.55 s |
| xUnit adapter discovery | 0.21 s |
| Web factory and first browser client, including host and SQLite initialization | 1.10 s (0.99 s first host, 0.11 s second) |
| Sign-in and first page GET, across both tests | 0.70 s |
| Remaining runner startup, form POSTs, assertions, cleanup and exit | 1.16 s |

**Smallest change:** add `--no-restore` to the page-test command after the project has been restored. It still builds the Razor page and test project. Run the normal command after dependency or SDK changes. The median of three warm runs dropped from 12.43 to 8.74 s. With the probes removed and the real product detail Razor file's timestamp advanced before each run to simulate an edit, the ordinary command took 18.38 and 15.67 s. The same command with `--no-restore` took 17.56 and 13.94 s. The observed mean saving after a simulated edit was 1.28 s, with overlapping ranges. Both tests passed on every run. Sharing the web host would address only the second startup and would require isolating the mutable scripted API replies.
