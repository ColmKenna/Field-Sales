# WI-068: change the unit of a product that has orders

This covers T-1.4.2 and PRD-US-003 S5. The work is on branch `feature/wi-068-warn-when-changing-unit-product`, created
from `main` at `e2dda18`. It is Agent-Assisted with Scenario Review: the developer approved the plan, decisions D1–D6
and scenarios U1–U7, then resumed past the checkpoint with "continue all tasks, commit between each".

## What changed

- **The block is gone (D5).** WI-007 left a guard in `Product.SetQuantityRules(rules, hasOrders)`. The API always
  passed `false`, because no orders existed then. The parameter and its guard are removed: a product with orders may
  change unit. The WI-062 rule still refuses a change while a quantity break wouldn't fit the new unit.
- **Orders keep their own unit.** Each order line carries the unit it was captured in, inside the order's stored body.
  The characterisation tests show the following stay the same when the product changes unit:
  - the stored order bodies, byte for byte;
  - the snapshot's recent-order quantities;
  - the warehouse release lines;
  - the tablet's In Progress lines.

  New orders use the new unit, step and minimum.
- **Order count (D1, D2).** `GET /catalogue/products/{id}/order-units` returns `[{unit, orders}]`, most orders first.
  It uses the Head Office catalogue policy, and answers 404 for an unknown product.
  - **How it counts:** a parameterised SQL query runs `OPENJSON` over `ReceivedWork.Body` joined to `Orders`. It counts
    distinct orders per line unit, in every status. An order with the product twice in one unit counts once.
  - **What it can't count:** orders still on tablets (In Progress or unsent) aren't on the server. The tablet already
    tells the rep "This product's unit changed since it was added. Start a new order for it."
- **Warning before saving (D3, D4).** The product record loads the count. While the selected unit differs from the
  saved one, the record names the orders taken in any other unit, beside the price-basis note:
  - "12 orders reference this product as Each — they are unchanged"
  - "1 order references this product as Each — it is unchanged"

  This shows in the no-script **Update preview** and as soon as the unit is chosen. Saving needs no extra step. If the
  count can't be read, the record shows the same failure as when the record itself can't be read, rather than
  silently leaving the warning out.
- **Stock counts (D6).** Earlier stock counts keep their own unit. They aren't converted or mentioned.

## Tests

| Scenario | Where |
| --- | --- |
| C1, and the replacement for D5 | `ProductTests.Should_ChangeTheUnitForNewOrdersAndKeepThePrice_When_TheUnitIsChanged` (unit) |
| C2 and C3 | `SuggestedListTests.Should_ChangeTheUnitAndKeepEveryOrderInItsOwnUnit_When_AProductWithEachOrdersChangesToKg` |
| C4 | `OrderModelTests.Should_PreserveCapturedUnit_When_OrderIsReloadedAndCatalogueUnitChanges` (existing) |
| U1, plus 404 and 403 | `SuggestedListTests.Should_CountEachOrderOncePerUnit_When_TheProductHasOrders` and `Should_RefuseTheOrderCount_When_…` |
| U2 (S5) | `ProductUnitIntegrationTests.Should_ShowOrdersReferenceThisProductAsEach_When_ChoosingKgOnAProductWith12EachOrders` |
| U3 | `SuggestedListTests.Should_KeepThe12OrdersInEachAndUseKgForNewOrders_When_TheUnitChangeIsSaved` |
| U4 and U5 | `ProductUnitIntegrationTests.Should_NameNoOrdersOrUseTheSingular_When_…` |
| U6 | `ProductUnitIntegrationTests.Should_MentionOnlyOrdersInOtherUnits_When_ChangingBackToAUnitSomeOrdersUse` |
| U7 | `QuantityBreakApiTests.Should_RefuseAUnitChange_When_ABreakWouldNoLongerFit` (existing) |

The script's show-and-hide behaviour has no browser test. The server-rendered preview covers the same text and rules.

## Notes

- **Cost.** The count scans every stored order body on each record load. That is fine at today's volumes. A table of
  order lines would make it cheap if it becomes slow.
- **Staleness.** The count is taken when the record loads. An order received between the preview and the save isn't
  named. The warning is informational, so that is acceptable.
- **Field names.** `OPENJSON` reads the camelCase field names the tablet sends (`lines`, `productId`, `unit`).
- **Out of scope:**
  - quantity breaks on the changed unit (T-6.3.1);
  - converting stock counts;
  - order views (WI-069).
