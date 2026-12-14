# WI-081 — Prompt the rep about lines not supplied until they've told the shop

T-8.5.1 covers REP-US-003 scenarios 8–16. When the cut-off removes a line from a rep's order (WI-080), the tablet counts
the order on Home until the rep has told the shop. The rep tells the shop by tapping Told them on the Not supplied list
or by logging a Call there. Decisions D1–D10 are recorded in `plan_docs/.agent-notes/decisions.md`.

## What the rep sees

- **Home:**
  - The exception strip shows "Not supplied: N" after Unsent. N is the number of orders with at least one line the shop
    hasn't been told about.
  - With none, the count isn't shown. Unsent still shows "Unsent: 0".
  - Tapping the count opens `/not-supplied`.
- **Not supplied list:**
  - The heading reads "Not supplied (N)". It shows one card per order, oldest taken first, titled "Quinn's Centra · Order
    Tue 22 Sep".
  - Each card lists only the untold lines, as "✕ SPF30 Sun Lotion 200ml — no longer available". When this tablet sent
    the order, the title links to its sent order (T-08).
- **Told them:**
  - Tapping it records every untold line on the order as told now.
  - The card stays on the list, greyed, with "Told 14:20" and Undo, until the rep leaves the list.
  - Undo takes the record back, and the order counts again.
- **Call backstop:** saving a Call at a shop, by visit or phone, records every untold line on the shop's orders as told
  at the Call's save time. A correction to the Call leaves those records alone. A Call at another shop changes nothing.
- **A later removal:** if another line is removed from an order the rep has already told the shop about, the order
  counts again with only the new line listed. The earlier lines keep their told record.
- **Viewing only:** opening an order from the list records nothing.

## How a told record travels

- **Server to tablet (snapshot 1.9):**
  - The snapshot adds the family `removedLines`. Each entry carries the order, line, product name, reason, removed time
    and `ToldUtc`, for the Accepted orders among the sent orders the snapshot already carries.
  - `SnapshotSentOrder` gains `TakenOn`.
  - The tablet requires the family from minor 9 onwards and stores it in `removed_lines` (snapshot database format 8).
- **On the tablet:**
  - Told and Undo records live in the `told` table of the work database (format 5). A download never writes to that
    database, so an offline Told them can't be lost or overwritten before it uploads.
  - The newest local record naming a line decides whether it is told. When no local record names it, the snapshot's
    `ToldUtc` decides.
  - Told records aren't Unsent work: Home's Unsent count and the Sync report never count them.
- **Undo:**
  - Undo before upload deletes the waiting record, so nothing is sent.
  - Undo after upload adds an Undo record that names the one it takes back.
  - If the rep taps Undo while the record is uploading, the tablet adds the Undo once the server confirms the record.
- **Tablet to server (at Sync):**
  - After the Calls and orders, each waiting told record goes as `PUT /tablet/uploads/told/{id}`, in the order it was
    made.
  - A 200 or 201 receipt naming the record marks it sent.
  - A 400, 409 or 413 refusal is kept with the record for support. The record still stands on the tablet and is never
    sent again.
  - A 401 or 403 stops the Sync, as it does for work.
  - Any other failure leaves the record for the next Sync.
- **On the server:**
  - The record is stored as `ReceivedWork` kind `Told`, so a re-send applies once.
  - It is refused if it names another rep, another rep's order, or a Location the order isn't at.
  - A Told sets `ToldUtc` on the named lines that are still untold.
  - An Undo clears `ToldUtc` only on lines whose time came from the Told record it names.

## Scenarios and where they are tested

| # | Scenario | Test |
| --- | --- | --- |
| C1 | Home's counters before the count exists | `HomeRecordTests.NotSupplied` |
| C2 | The strip shows zero without a link and non-zero as a link | `HomeRecordComponentTests` |
| 1 | A Sync that brings a removed line counts the order (S8) | `NotSuppliedTests` |
| 2 | No removed line, or all told: no count (S11) | `NotSuppliedTests` |
| 3 | The list shows each order with its Location, lines and reason (S9) | `NotSuppliedScreenTests` |
| 4 | Told them records every untold line and stops the count (S12) | `NotSuppliedTests.ToldThem`, `NotSuppliedScreenTests` |
| 5 | A just-told card stays greyed with "Told HH:mm" and Undo (S13) | `NotSuppliedScreenTests` |
| 6 | Undo counts the order again, before and after upload (S13) | `NotSuppliedTests.ToldThem`, `NotSuppliedTests.Upload`, `NotSuppliedScreenTests` |
| 7 | A Call at the shop, by visit or phone, tells its orders (S14) | `NotSuppliedTests.Calls` |
| 8 | A Call elsewhere leaves other shops counting (S14) | `NotSuppliedTests.Calls` |
| 9 | A later removal counts again with only the new line (S15) | `NotSuppliedTests.ToldThem` |
| 10 | Viewing the order records nothing (S16) | `NotSuppliedTests.ToldThem` |
| 11 | An offline Told them uploads at the next Sync | `NotSuppliedTests.Upload` |
| 12 | A download before the server has the record leaves it told | `NotSuppliedTests.Upload` |
| 13 | A snapshot older than 1.9 gives no count | `NotSuppliedTests` |
| 14 | The snapshot carries each removed line with its reason and told time | `TabletToldApiTests` |
| 15 | A told record sets `ToldUtc` on its lines | `TabletToldApiTests` |
| 16 | A re-sent told record applies once | `TabletToldApiTests` |
| 17 | An undo clears only its record's lines | `TabletToldApiTests` |
| 18 | A told record naming another rep's order is refused | `TabletToldApiTests` |

Other tests:

- `NotSuppliedTests` also covers the format 8 upgrade and malformed rows.
- `NotSuppliedTests.Calls` checks that a Call correction keeps the told records and that a shop already told gets no
  second record.
- `NotSuppliedTests.Upload` covers a refused record, Undo during upload, and upload order (after Calls).
- `TabletToldApiTests` also covers an unknown order and the wrong Location.
- The rules are unit tested in `OrderRemovedLineTests` (Tell and Untell) and `TabletWorkPayloadTests` (told payload
  faults).

## Not covered here

- Told them and Undo on the sent order (T-08), and the removed line's wording there ("Not supplied — reason. Removed from
  the order. Let the customer know."), are WI-082.
- An order older than the snapshot's 30-day sent-order window drops out of the count (D10).
- A refused told record leaves the tablet showing the line as told while the server has it as untold. The refusal is
  kept with the record for support.
- Coming back to the app refreshes the list. A card the rep has just told then leaves the list, rather than staying
  greyed until the rep leaves the page.
- The Android app couldn't be built on the delivery machine, because the `wasm-tools` workload (NETSDK1147) isn't
  installed. The Not supplied page is covered by the component tests, which compile the production `.razor` page.
