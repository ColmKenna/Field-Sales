# Upload snapshot check (2026-12-20)

Source: security finding "Tablet uploads skip territory, restriction and price checks". Any signed-in rep could upload
orders and Calls for another rep's customers, restricted products and zero prices.
Committed as f2afe22 (merged and pushed). The cut-off re-check below is a follow-up. Design: [docs/tablet-upload-snapshot-check.md](../../docs/tablet-upload-snapshot-check.md).
Not a console work item. WI-083 is already taken by "Create a Range", so the code calls this the "upload snapshot check".

## User decisions (2026-12-20)
- Check basis: a **served-snapshot record**, so BR-NEW-006 (judged as captured) holds.
- On failure: a Location or product outside the snapshot is **refused** (`not-yours`). A price mismatch is **received and
  held** for head office.

## Agent decisions
- An unrecorded or deleted snapshot is checked against one built for the rep now. The first Sync after deployment
  uploads before it downloads, so without this every item would fail.
- Prices: an amount counts if `PriceResolver` offers it as any candidate at the line's quantity, under any base price in the
  snapshot, or if it is a break price the quantity reaches. This is lenient because the tablet keeps captured prices when a
  quantity is added to.
- A re-send is answered from the ledger before the check runs.
- Retention: 30 days (`TabletSnapshot:ServedSnapshotDays`), deleted per rep as they sync.
- Tests: `ICapturedWorkCheck` is replaced by `PassingCapturedWorkCheck` in suites that don't test the check.
  `TabletSnapshotApplication.JudgeCapturedWork` turns the real check on and is reset to off.

## State
- Code, migration `20261220123006_AddServedSnapshots`, tests and docs are written.
- `CapturedWorkCheckTests`: 17 of 17 pass, including one mirroring the Stitch proof script.
- Full API integration suite: 403 of 403 pass (run before the last 6 cases were added). API unit tests: 590 of 590 pass.
  Web `ProductUnitIntegrationTests`: 28 of 28 pass.
- Coverage (dotnet-coverage): `CapturedWorkCheck.cs` 74 of 75 lines, `ServedSnapshot.cs` 45 of 45 lines. One line is
  uncovered: the mapping of a percentage tier's per-product overrides, which mirrors the tablet's mapping.

## Follow-up: cut-off re-check for orders already Pending (2026-12-20)
- The user said yes to re-checking orders that were Pending before the fix (design decision C8).
- `ReceivedOrder.ReceiveCheckedUtc` is a new nullable column (migration `20261220181239_AddOrderReceiveChecked`). The
  receiver sets it, and existing rows stay NULL.
- `OrderAcceptance` takes `ICapturedWorkCheck`. Before accepting an order without `ReceiveCheckedUtc`, it judges the order
  for the rep in `ReceivedWork.RepSubject`, then marks it checked.
- A failure, whether Refused or Held, is **held**, not refused: the order is already received, so head office decides.
  `HeldBy` is `CutOffCheckActor` ("Automatic upload check"), the step is `HeldAtCutOff` (cause `ReceiveCheck`), and the
  run reports a new `Held` count (it defaults to 0, so existing asserts still hold).
- The receive-time hold note now reads "Held as received. ...". `CapturedWorkCheck` no longer adds the prefix itself.
- Calls are not re-checked: their effect on snapshots happened when they were received.
- Tests: `OrderAcceptanceTests.ReceiveCheck.cs` (4 cases) and one end-to-end case in `CapturedWorkCheckTests` (18 cases
  now). With the check disabled, the 4 cases that need it fail.
- Results: API integration 416 of 416 pass, API unit 590 of 590 pass. Coverage of changed lines is 53 of 56. The
  uncovered lines are the hold's lost-race catch, which matches the accept path's untested catch.
- Diff checker: no findings.

## Next step
- The follow-up is committed as 8ecdeba and merged locally as c54d448. Not pushed: wait for the user. When it is
  deployed, run the `AddOrderReceiveChecked` migration before the API starts.
