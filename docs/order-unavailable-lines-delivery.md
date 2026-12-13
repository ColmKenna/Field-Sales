# WI-080 — Remove unavailable lines at the cut-off with their reason

T-8.4.1 covers HO-US-008 scenario 3. An order can be accepted at its cut-off, or when head office releases it from hold.
At that point, every line whose product is gone for good is removed with its reason, and the rest of the order is
accepted and released to the warehouse. H-02 shows each removed line, a note naming the rep, and both totals.
Decisions D1–D10 are recorded in `plan_docs/.agent-notes/decisions.md`.

## Which lines are removed (MI-46)

A line is judged once, when its order is accepted, by `OrderRemovedLine.ReasonToRemove` over `ProductOrderability.Of`.

| Product at acceptance | Line |
| --- | --- |
| Unavailable (retired) | Removed, reason "no longer available" |
| No active range (every range archived) | Removed, reason "no longer in an active range". E9 can't put a product in this state yet. |
| Temporarily unavailable | Kept and released in full. The warehouse short-ships, and the shortfall comes back as a partial despatch (US-008b S6). |
| Run-out with none left | Kept. Routing an oversold line is WI-096. |
| Active, Discontinuing, Run-out with stock left | Kept |
| Not in the catalogue | Kept, and a warning is logged |

Nothing is removed while an order is Pending or Held. A product that was retired after capture but reinstated before the
cut-off removes nothing.

## What acceptance records

- `OrderAcceptanceRecords` is shared by the cut-off job (`OrderAcceptance`) and Release from hold (`OrderDecisions`). It
  reads availability from the catalogue (`IOrderProductAvailability`), records the removed lines, builds the release from
  the lines that remain, and records the notes. The caller saves all of this with the acceptance in one transaction.
- CatalogueDb and OrderingDb are separate databases, so availability is read before the ordering save. A product retired
  between that read and the save keeps its line.
- If the catalogue can't be read, the order isn't accepted, because a release can't be recalled once sent. The cut-off
  job leaves the order Pending and tries again on its next run. Release from hold returns an error (500), and the order
  stays Held.
- Each removed line is a row in `OrderRemovedLines` (migration `AddOrderRemovedLines`). The row holds the order, line,
  product, the reason as a kind and in words, when the line was removed, and `ToldUtc`. `ToldUtc` is null until the rep
  confirms they told the customer, which WI-081 records. The quantity and value are read from the captured line, which
  never changes. The trigger `TR_OrderRemovedLines_Record` (error 51074) refuses a delete or a change to anything except
  `ToldUtc`.
- The release carries only the remaining lines. When every line is removed, the order is still Accepted and nothing is
  sent: a rejection must concern the order itself (H2.9, BR-NEW-006).
- Overlapping runs record a removal once, because the order's status is a concurrency token.

## What head office sees

- **H-02 lines:**
  - A removed line reads "✕ Not supplied — no longer available. Removed automatically." in place of its price, price
    source and amount.
  - A removed line has no despatch figures.
- **H-02 note:**
  - It reads "1 line could not be supplied and was removed — Colm Kenna prompted to tell the customer", or "2 lines could
    not be supplied and were removed — …".
  - It is written when the record is read, because the cut-off job has no signed-in user to look the rep's name up with.
  - It is placed at rank 20 among the notes recorded at acceptance: after Oversold, before Large.
- **H-02 totals:** "Total as captured" includes removed lines; "Total accepted" doesn't.
- **Despatch:**
  - H-03, despatch recording and the sent and outstanding figures count only the lines still to supply
    (`OrderRemovedLine.Supplied`), so the rest of the order can reach All sent.
  - A despatch naming a removed line is refused.
- **Every line removed:**
  - The order reads "Accepted", not "all sent", and offers no Record despatch.
  - H-03 says "Nothing is left to send: every line on this order was removed when it was accepted."

## Scenarios and where they are tested

| # | Scenario | Test |
| --- | --- | --- |
| 1 | A retired product's line is removed with its reason; the rest is accepted | `OrderLineRemovalTests` |
| 2 | The release leaves out the removed line | `OrderLineRemovalTests` |
| 3 | A temporarily unavailable line is kept and released | `OrderLineRemovalTests` |
| 4 | Every line removed: accepted with nothing to send | `OrderLineRemovalTests` |
| 5 | A held order's line is removed when it is released | `OrderLineRemovalTests` |
| 6 | Reinstated before the cut-off: nothing removed | `OrderLineRemovalTests` |
| 7 | Catalogue unreadable: stays Pending, accepted on the next run | `OrderLineRemovalTests` |
| 8 | Product unknown to the catalogue: line kept | `OrderLineRemovalTests` |
| 9 | Each removed line is recorded as not yet told | `OrderLineRemovalTests` |
| 10 | Overlapping runs record a removal once | `OrderLineRemovalTests` |
| 11 | Both totals with none, one or every line removed | `OrderViewApiTests.RemovedLines` |
| 12 | Removed line not offered for despatch; the rest reaches All sent | `OrderViewApiTests.RemovedLines` |
| 13 | The note names the rep and sits at its rank | `OrderViewApiTests.RemovedLines` |
| 14 | H-02 shows the not-supplied row, the note and both totals | `OrderViewPageTests.RemovedLines` |

The record guard, which refuses deletes and rewording, is also in `OrderLineRemovalTests`. The rules are unit tested in
`OrderRemovedLineTests`, `OrderDespatchRulesTests` and `OrderDisplayTests`.

## Not covered here

- On the tablet, the "not supplied" count and "Told them" are WI-081, and the sent-order wording is WI-082. Until WI-082,
  the tablet's sent order shows a removed line as outstanding.
- Routing an oversold line is WI-096. Returning a free-of-charge allowance when a line is removed is BR-NEW-003 item 5.
- These readers still count removed lines as ordered:
  - the H-31 order list, which values orders as captured;
  - the tablet snapshot's recent orders;
  - the last-call gaps;
  - the tier endpoint's order counts.
