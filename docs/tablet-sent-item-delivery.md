# WI-075: show a sent call or order's status and despatch on the tablet

This covers T-7.5.1 and REP-US-014. A rep can see where each order sent from the tablet stands, and what has been
despatched of each line, from the day downloaded at the last Sync. The tablet never asks the server between Syncs.

## Decisions (agreed 2026-12-08)

| # | Decision |
| --- | --- |
| D1 | The snapshot carries statuses for the rep's own orders received in the last 30 days (`TabletSnapshot:SentOrderDays`, 1–365), at their assigned Locations. |
| D2 | The shop screen (T-05) lists this shop's sent orders and calls from this tablet, newest five: "Order · 2 lines · Accepted, partly sent" and "Call 3 Sep · In person · Pitch notes". Both open read-only. With none: "No recent calls or orders." |
| D3 | Wording: "Pending", "On hold — we'll be in touch", "Rejected", "Accepted", "Accepted, partly sent", "Accepted, sent in full". |
| D4 | Each line reads "24 sent to customer 12 Oct · 12 outstanding". Several despatches are listed oldest first. Nothing shows until something is sent. |
| D5 | A rejected order shows the reason on its own line below the status. |
| D6 | The status line ends " — as of Mon 21 Sep" only when the last Sync's day in Ireland is before today. |
| D7 | An order the last Sync didn't carry reads "Sent 12 Oct 07:42. Its status comes with your next Sync." The Recent list shows it as "Sent". |
| D8 | "Open on website" is always shown and disabled: "Needs a connection" offline, "Not on the website yet" with signal, until the website's order and call pages exist (MI-50, R-04). |
| D9 | The sent order (T-08) shows inside the existing order route. |

The internal hold note never leaves the server.

## How it works

- **Snapshot 1.7** (a minor bump, so older tablets ignore it) adds two families, both omitted from older versions:
  - `sentOrders`: order id, location id, status (`Pending`, `Held`, `Accepted`, `Rejected`), and `rejectionReason` only
    on a Rejected order.
  - `orderDespatches`: order id, line id, day and quantity, summed per line and day, for Accepted orders.
  `TabletSnapshotBuilder.ReadSentOrdersAsync` reads them with the rest of the rep's day.
- **Tablet storage** moves to format 7 with `sent_orders` and `order_despatches`. A snapshot is refused when a count is
  wrong, a status is unknown, a reason sits on an order that isn't Rejected or runs past 200 characters, a despatch
  belongs to an unknown or non-Accepted order, an order is at a shop the snapshot doesn't carry, a row repeats, or
  statuses arrive in a 1.6 snapshot. The day already downloaded stays the rep's day.
- **Wording** lives in `SentOrderText` (Tablet.Core); the Recent list in `RecentSentWork`.
- **Screens:** `SentItemPanel.For` renders the status, the reason and "Open on website" inline on the sent order
  (`NewOrder.razor`) and the sent call (`SavedCall.razor`, beside "Record a follow-up call"). `LocationDetail.razor`
  lists the Recent items.

## Not in this item

The website's order and call pages (R-04, E13), live status between Syncs, statuses of orders sent from another tablet
in the Recent list, and showing the rep flag back on the sent order.

## Tests

- **Server snapshot:** `TabletSentOrderSnapshotTests` (SQL Server): each status with the rejection reason and despatches
  summed per day, the hold note never included, and other reps' and older orders left out.
- **Tablet storage:** `SnapshotSentOrderTests` (Tablet.Core): statuses kept, a 1.6 snapshot with none, and each refusal.
- **Wording:** `SentOrderTextTests` (unit): Pending today and as of an earlier day, On hold, Rejected, Accepted, partly
  sent and sent in full, several despatches, and a measured unit.
- **Recent list:** `RecentSentWorkTests` (Tablet.Core) and `LocationDetailComponentTests`: newest first, five at most,
  another shop's and unsent work left out, the empty state, and links that open read-only.
- **Screens:** `NewOrderComponentTests.Sent` and `CallCorrectionScreenTests`: each status on T-08, read-only lines, the
  next-Sync sentence, and "Open on website" offline and online on orders and calls.
