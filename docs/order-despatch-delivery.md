# WI-072: record what the warehouse despatched, in one or several goes

This covers T-7.3.1, H-03 (H3.1, H3.2) and story HO-US-004 (scenarios 1 to 4). Scenario 5, the rep's and customer's view, is
delivered on the tablet by WI-075.

Head office records what the warehouse actually sent against an Accepted order, from the warehouse's report, as many times as
needed. An order is never split and its lines are never edited: only despatch records are added.

## What it does

- **H-02 Order record** (`/HeadOffice/Orders/{id}`). An Accepted order reads "Accepted" until anything has gone, then
  "Accepted — partly sent" or "Accepted — all sent". Its lines gain a "Despatched" column: "36 outstanding",
  "24 sent 12 Oct, 12 outstanding" or "24 sent 12 Oct · 12 sent 19 Oct". While anything is outstanding the record offers
  **Record despatch...**.
- **H-03 Despatch recording** (`/HeadOffice/Orders/{id}/Despatch`). The date defaults to today, and every line with something
  outstanding is pre-filled at that quantity (H3.1), so "everything shipped" is one action; head office corrects the short
  lines. "Already sent" lists each earlier despatch of the line on its own line (H3.2). A fully sent line has no input. A
  refused entry is shown against its line with what was typed, such as "Only 36 outstanding".

## Decisions (agreed 2026-12-08)

| # | Decision |
| --- | --- |
| Q1 | "Accepted" before anything is sent, "Accepted — partly sent", "Accepted — all sent". The lifecycle status stays Accepted; how much has gone is derived. |
| Q2 | No "Record everything remaining" button: the pre-fill already makes "Record despatch" do that. |
| Q3 | The date defaults to today (Dublin). It may be in the past, but not before the day the order was accepted, and never in the future. |
| Q4 | No corrections in this item: recorded despatches can't be changed. A follow-up can add a reversing entry to the same model. |
| Q5 | Any Accepted order can take a despatch, whatever its warehouse release status. |
| Q6 | H-31's order list is unchanged; showing fulfilment there is a follow-up. |
| Q7 | Quantities are in the line's unit, with up to 3 decimal places; the whole outstanding quantity is always allowed. |

Rules for an entry: a line with 0 is left out, but at least one line needs a quantity; no quantity may be negative or exceed
the line's outstanding ("Only 36 outstanding"); a line must be on the order and named once. An order whose captured lines
share an id can't take a despatch, because a despatch couldn't say which line it means.

## Model (feed-ready)

`OrderingDb` gains, from migration `AddOrderDespatches`:

- `OrderDespatches`: the order, its despatch number (1, 2, 3…), the day despatched, when and by whom it was recorded, and its
  source (`HeadOffice`).
- `OrderDespatchLines`: the order, despatch number, the captured line's id and the quantity sent (more than 0).

Both are append-only: a trigger refuses any change or removal with error 51072, so a line's history is never overwritten.
Outstanding is the captured quantity less everything sent, worked out each time and never stored.

A despatch is checked against the order's saved despatches and saved under the next number after them. Two despatches recorded
at once take the same number, and the key refuses the second, which answers 409 so the person sees the order as it is now. So
outstanding never goes below zero and always agrees with the history.

A warehouse feed fits without change: each despatch is a dated set of quantities per line, keyed by the line id the warehouse
already receives in each release. A feed would add a source value and record through `OrderDespatches.RecordAsync`.

## API (`FieldSales.Api`, Head Office Users only, policy `HeadOfficeOrdering`)

| Endpoint | Body | Answers |
| --- | --- | --- |
| `GET /ordering/orders/{id}/despatch` | none | `DespatchForm`: status, fulfilment, today, the acceptance day and each line with ordered, sent and outstanding; 404 |
| `POST /ordering/orders/{id}/despatches` | `{ "despatchedOn": "2026-10-12", "lines": [{ "lineId": "…", "quantity": 24 }] }` | 204; 400 with problems keyed by `despatchedOn`, `lines` or the line id; 404; 409 when the order isn't Accepted or another despatch was saved first |

`GET /ordering/orders/{id}` now also returns `fulfilment`, and each line's `sent` and `outstanding`, for an Accepted order,
and `actions` includes `Despatch` while anything is outstanding.

## Not in this item

The rep's and customer's view (WI-075, WI-207), allocation of short stock (WI-219, WI-224), a warehouse feed integration,
corrections (Q4) and fulfilment on H-31 (Q6).

## Tests

- **Rules:** `OrderDespatchRulesTests` (unit): outstanding from the history, the three states, S4, measure-based lines, a zero
  line, an all-zero entry, negative and unknown lines, dates, and lines sharing an id.
- **Stored behaviour and race:** `OrderDespatchTests` (SQL Server): S1, S2, S3 with the first despatch kept, the append-only
  trigger, two despatches for the full outstanding at once (20 rounds, exactly one saved) and orders that aren't Accepted.
- **API:** `OrderViewApiTests.Despatch`: recording and the record's lines, the 400 refusals, 409 and 404, and 403.
- **Pages:** `OrderViewPageTests.Despatch`: S1 pre-fill and post, S2 and S3 on H-02, S4 shown against its line, the link
  only while something is outstanding, and fully sent lines without an input.
- **Wording:** `OrderDisplayTests`: the despatched text and the three statuses.
