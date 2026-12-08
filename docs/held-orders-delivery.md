# WI-071: list held orders for release or rejection

This covers T-7.2.2, H2.9 and story HO-US-006 (scenarios 1 and 4). The work is on branch
`feature/wi-071-list-held-orders-release-rejection`, created from `main` at `3902733`. It builds on WI-070's Hold, Reject
and Release (`docs/order-hold-reject-delivery.md`) and adds no new rules.

## What it does

- **H-06 Held orders** (`/HeadOffice/Orders/Held`):
  - The page is headed "Held orders (2)". It lists every held order whatever its day, oldest hold first.
  - Each row shows the order number (opening H-02), the Location, the internal hold note and how long the order has been
    held: "2d 3h", "2d", "5h" or "35m".
  - **Release** on a row accepts the order at once and creates its warehouse release, as on H-02.
  - **Reject...** on a row opens a reason field with the BR-NEW-006 help text. A refused reason reopens that row's field
    with the error.
  - An order that changed first is reported, and the list reloads.
  - With nothing held, the page reads "No orders on hold."
  - The list pages at 50.
- **H-01 Worklist:** "2 orders on hold >" (or "1 order on hold >") sits above "View orders >" and opens H-06. There is no line
  when none are held. If the count can't be read, the Worklist still opens and reads "Couldn't check orders on hold >".

## Decisions (agreed 2026-12-08)

| # | Decision |
| --- | --- |
| Q1 | H-01 reads "2 orders on hold >", not "(H-06)", which is a wireframe screen code. |
| Q2 | Time held follows the wireframe: "2d 3h", "5h", "35m". |
| Q3 | Release is one click from the row, which already shows which order it releases. |
| Q4 | When the count can't be read, H-01 says so rather than hiding held orders. |

## API (`FieldSales.Api`, Head Office Users only)

`GET /ordering/orders/held?page=N` returns:
- `page` and `total`.
- `orders`: each with `id`, `reference`, `location`, `note` and `heldUtc`, oldest hold first.
- `nowUtc`: the API's time, so the time held agrees with the hold times.

## Not in this item

- Short products and the "Allocate" link (E29).
- The "(!) Location closed" flag (E17).
- Who held each order; H-02 shows it.

## Tests

- **API:** `OrderViewApiTests.Held`:
  - holds on three business days are listed oldest hold first, with their notes;
  - an empty list once the hold is released;
  - 403 for reps and sales managers.
- **Pages:** `OrderViewPageTests.Held`:
  - rows, the empty state, Release from a row, and a refused then accepted reason;
  - the H-01 line in singular and plural;
  - H-01 when the API is down.
- **Unit:** `OrderDisplayTests`: the time-held wording.
- **Test host:** `ProductApplication` now registers the directory database, because H-01 asks the API for the held count.
