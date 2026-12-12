# WI-078 — Product availability on the tablet

T-8.3.1 covers REP-US-010 scenarios 2, 3, 5b and 6 and REP-US-007 scenario 2 for direct retirement
and temporary unavailability. The developer approved D1–D8, all 19 scenarios and the 1.8 snapshot checkpoint.

## What the rep sees

| Product | Tablet wording |
| --- | --- |
| Active | No label |
| Retired | ⓧ Unavailable — retired |
| Temporarily unavailable with a date | ⓧ Back in stock around 25 Oct |
| Temporarily unavailable without a date | ⓧ Temporarily out of stock |
| Previously captured line on an In Progress or Ready to Send order | ⓧ Unavailable since you added it — will still be sent |

The rep can find and count the stock, including a count of zero. The controls for adding it to an order
are disabled. A successful sync before today adds the date to the label, for example
“Back in stock around 25 Oct (as of Mon 21 Sep)”. The cutoff is midnight in Ireland. A failed download
leaves the previous active snapshot in place. A later successful download of Active restores ordering.

## Snapshot 1.8

The API applies the existing rep visibility filter and adds two fields to each eligible product as needed.

- `availabilityState` is `Unavailable` or `TemporarilyUnavailable`. An omitted state means Active, including
  on 1.7 and earlier snapshots.
- `expectedBack` is an optional ISO date for temporary unavailability. The date alone never reinstates stock.

The tablet keeps non-Active facts in the staged generation's local metadata, alongside contact replacements.
Activation switches the facts together with products and prices. No migration or online product lookup is needed.
Older clients that ignore the fields need the updated tablet app to enforce these restrictions.

## Captured lines

Search, the Order Pad and stock checks share the catalogue's `ProductOrderability.Of` result.
The order store checks the current snapshot again on save. Adding another line, adding to an existing line
and raising its quantity are blocked. A rep can still reduce the quantity or remove the line. A reduction
keeps the original price, unit and snapshot reference. A product becoming unavailable never blocks sending
a previously captured line.

The Low tab's dedicated CAN'T ADD presentation belongs to WI-079. Cut-off processing, range-derived reasons,
replacements, Discontinuing and Run-out are separate work items.
