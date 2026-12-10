# WI-069: view orders on H-01, H-31 and the H-02 record

This covers T-7.1.2 and story HO-US-008 (scenarios 5 to 7). WI-069 merged in PR #63. WI-070 extended the record and status filters in PR #64.

Head office lands on a Worklist that reads "Nothing needs a decision." with a quiet "View orders >" link. The link opens
an order list filtered to today's Pending orders, and each order opens with its captured lines and the actions available in its current state.

## What it does

- **H-01 Worklist** (`/HeadOffice`). "Worklist" and the date, then "Nothing needs a decision." and the "View orders >" link (H1.8). When orders are held, a count above that link opens H-06. If the count is unavailable, the link reads "Couldn't check orders on hold >". H-06 lists orders across all days, oldest hold first. [Held orders](held-orders-delivery.md) Range proposals and duplicate matches arrive with
  E22 and E23. The catalogue and setup links that used to be the whole landing page follow under "Catalogue and setup".
- **H-31 Order list** (`/HeadOffice/Orders`). It opens on today's Pending orders (H31.1). Each row shows the order
  reference, the Location as "name, town", the rep's name, the status with its cut-off ("Pending - 4pm") and the value.
  The filters are status (Pending, Held, Accepted, Rejected, All), date, Location, rep and a search (H31.2), all in one GET form. A
  footer counts the day, for example "58 orders today · 41 Pending until 4pm" (H31.3). There are no actions, and the
  list pages 50 orders at a time.
- **H-02 Order record** (`/HeadOffice/Orders/{id}`). The header shows who captured the order, the date it was taken,
  when it was received and when it was accepted automatically; a Pending order also reads "Pending - accepted at 4pm".
  Below come "Notes on this order", the lines as captured (product, quantity and unit, price, where the price came from,
  amount), then "Total as captured" and "Total accepted", labelled separately (H2.3). Head office can Hold or Reject a Pending order, and Release or Reject a Held order. Accepted and Rejected records have no decision controls. [Decision rules and API](order-hold-reject-delivery.md)

## Decisions (agreed 2026-12-08)

| # | Decision |
| --- | --- |
| D1 | Orders have no number yet, so head office reads and searches a reference made of `O-` and the first eight characters of the order id, such as `O-1A2B3C4D`. A sequential number is a follow-up. |
| D2 | An order belongs to the business day (Dublin) of its cut-off, or to the day it was received while it has no cut-off. Today's Pending list therefore includes orders that arrived after yesterday's cut-off. |
| D3 | The status filter offers Pending, Held, Accepted, Rejected and All. |
| D4 | The footer counts the day's orders under every filter except status. It includes "· N Held" when the day has held orders. |
| D5 | The order contract has no capture time, so the header shows the date taken and the time received. |
| D6 | "Total accepted" equals the captured total once the order is accepted, because no line can be removed yet (E8). While the order is Pending it reads "— not accepted yet". |
| D7 | "Notes on this order" is always shown, reading "No notes on this order." until annotations arrive (T-7.4.1). |
| D8 | `/HeadOffice` became the Worklist, and the existing links are kept below it. |
| D9 | Rep names come from the staff directory, read with the caller's token. If it can't be read, the list and record answer 503. A rep the directory doesn't know reads as their subject. |

## API (`FieldSales.Api`, Head Office Users only, policy `HeadOfficeOrdering`)

| Endpoint | Returns |
| --- | --- |
| `GET /ordering/orders?date&status&location&rep&q&page` | `OrderListPage`: one page of the day's matching orders, newest first, the count that match, the day's counts and cut-off, and the Locations and reps with orders that day. `status` outside Pending, Held, Accepted, Rejected and All, or `q` over 100 characters, answers 400. |
| `GET /ordering/orders/{id}` | `OrderRecord`, or 404 for an unknown order. |

The list filters, counts and pages in SQL. Only the bodies of the orders on the page are read, to value them from their
lines as captured (each line's quantity × price, rounded to the cent). The search matches the reference, with or without
`O-`, or any part of a Location's name and town. The contracts are in
`src/Libraries/FieldSales.Ordering.Contracts/OrderViews.cs`.

## Not in this item

Hold and Reject (T-7.2.1, WI-070), held orders on H-06 (WI-071), the content of order notes (T-7.4.1, WI-073), removed
lines (E8), rep prices and free-of-charge working (E19), Worklist item types (E22, E23), orders placed online, and
reaching an order from the customer record or search.

## Tests

- `tests/Integration/FieldSales.Api/OrderViewApiTests.cs` (SQL Server): L1 today's Pending, L3 filters, L4 search, A1
  refusals, A2 values from the captured lines, and D9 staff directory outage.
- `tests/Integration/FieldSales.Web/Ordering/OrderViewPageTests.cs` (scripted API): W1 Worklist, L1, L2 cut-off in Dublin
  time, L5 footer, L6 no actions on the list, R1 record, R2 no decision or edit controls on an Accepted order, and R3 notes section.
