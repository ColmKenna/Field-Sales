# Upload snapshot check: tablet work is judged against the snapshot it was captured with

A security fix, made on 20 December 2026. It amends WI-039 D4 in [tablet-upload-delivery.md](tablet-upload-delivery.md).

## The problem

`TabletWorkReceiver` checked only an upload's structure and that its rep was the signed-in caller. Any signed-in rep
could therefore upload an order or a Call for any Location, for a restricted product, and at any price, including zero.
Orders went on to automatic acceptance and the warehouse release. A Call at another rep's shop changed that rep's next
snapshot (last Stock Check, last Call gaps).

## What changed

BR-NEW-006 still holds: work is judged as captured, never against today's territory, catalogue or prices. The server now
records each snapshot it serves, so it can judge work against the snapshot it was actually captured with.

| # | Decision |
| --- | --- |
| C1 | `GET /tablet/snapshot` records the snapshot in `ServedSnapshots` (OrderingDb) before sending it. The key is the rep and the snapshot's `BuiltUtc`, which every order, order line and Call carries in its snapshot reference. Only what the check needs is kept, gzipped: Location ids with their customers, product ids, base prices, tiers, tier terms, held tiers and quantity breaks. Names and contacts are not kept. |
| C2 | Each time a rep syncs, that rep's records older than `TabletSnapshot:ServedSnapshotDays` (default 30) are deleted. |
| C3 | An order's Location (and its ordered-by Location) must be in the snapshot the order names. A Call's Location must be in the snapshot the Call names. If not, the upload is refused with `not-yours` (400) and stays unsent on the tablet. |
| C4 | Each line's product must be in the line's snapshot or the order's snapshot. A restricted product the rep was never shown is refused with `not-yours`. |
| C5 | Each line's price must be one the price engine (`PriceResolver`) offers from that snapshot's pricing for the shop's customer, at the line's quantity, under any base price the snapshot holds. A break price the quantity reaches also counts, because the tablet keeps the captured price when more is added to a line. If any price doesn't match, the order is **received and held** in the same transaction. `HeldBy` is "Automatic price check", the hold note starts "Held as received." and names the product codes, and the lifecycle gets a step Pending → Held with cause `ReceiveCheck`. The cut-off never accepts it; head office releases or rejects it. |
| C6 | If the named snapshot was never recorded (work captured before this change) or has been deleted, the server builds a snapshot for the rep and checks against that. Naming a made-up snapshot therefore gains nothing. Uploads happen before the download in a Sync, so on the first Sync after deployment every item takes this path. |
| C7 | An item the server already holds is answered `AlreadyReceived` before any check runs, so a re-send is never refused because something changed afterwards. Told records are not affected: they were already checked against the stored order. |
| C8 | Orders already Pending when this change was deployed are judged at their cut-off instead. Each order records `ReceiveCheckedUtc` (migration `AddOrderReceiveChecked`); the receiver sets it, and existing rows are left empty. `OrderAcceptance` runs the same check on an order without it, using the rep who uploaded it. An order that passes is accepted as usual. A failure, whether it would have been refused or held, is **held**: `HeldBy` is "Automatic upload check", the note starts "Held at its cut-off." and says the order came in before uploads were checked (plus "Reject it unless the rep was entitled to it." when it would have been refused), and the lifecycle gets a step Pending → Held with cause `ReceiveCheck`. The order is marked checked either way, so it is judged once. Held orders do not count as accepted in the run's log line, which reports them separately. |

## Tests

- `CapturedWorkCheckTests` (SQL Server, 18 cases): the finding's proof script (rep A, rep B's shop, a restricted product at
  0.00 and a Call marking it Low, naming a made-up snapshot: both refused); a valid order; another rep's shop (order and Call); a restricted
  product; zero and arbitrary prices held; a percentage tier price; a price-list tier price; break prices with and without
  the quantity reaching them; a line from a later snapshot than its order; a shop reassigned after the snapshot still
  accepted; an unrecorded snapshot judged against the current one; a re-send after the snapshot is gone; two syncs at the
  same instant; retention.
- `CapturedWorkCheckTests` also covers C8 end to end: the forged order, received unjudged, is held at its cut-off with no
  release, while a genuine order received alongside it is accepted.
- `OrderAcceptanceTests` (`OrderAcceptanceTests.ReceiveCheck.cs`): an unchecked order that passes is accepted; one that
  fails (held or refused) is held with its note, step and no release, and a later run leaves it alone; an order checked
  on receipt is not judged again.
- Suites that test what happens after receipt use `PassingCapturedWorkCheck`, because their orders name no real Location
  or product. The shared `TabletSnapshotApplication` turns the real check on with `JudgeCapturedWork`, and every reset
  turns it off again.

## Not done

- The tablet shows `not-yours` with its existing "needs office help" wording (WI-042). No new wording was added.
- Calls received before this change are not judged again: a Call changes a snapshot when it is received, and that has
  already happened.
- A run that loses the race to hold an order (another run decided it first) is handled like the acceptance path's race,
  and like it has no test.
- A Call's stock entries and Competitor Notes are not checked against the snapshot's products. Only its Location is.
