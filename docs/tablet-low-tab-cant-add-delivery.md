# WI-079 — CAN'T ADD on the Low tab

T-8.3.2 covers REP-US-012 scenarios 7, 8, 11 and 19 for Low items whose products are directly retired or temporarily unavailable.

## Derived Low tab state

`LowItems.Of`, `LowItems.Carried` and `CallDraft.Low` derive `LowItemState.CantAdd` directly from the active `ProductSearchIndex` (using snapshot 1.8's `Orderability` from `ProductOrderability.Of`); nothing new is stored on the Call or snapshot.

| State | Counted in `Low (n)` | Controls & label |
| --- | --- | --- |
| `not added` | Yes | `Add` button (opens quantity popover) |
| `ADDED - n` | No | No `Add` button; if the product became unorderable after capture, shows `ⓧ Unavailable since you added it — will still be sent` |
| `REMOVED` | No | `Add` button when orderable |
| `CAN'T ADD` | Yes | No `Add` button or quantity control; shows `ⓧ Unavailable — retired`, `ⓧ Back in stock around 25 Oct`, or `ⓧ Temporarily out of stock` (with `(as of ddd d MMM)` when last synced before today) |

If the rep removes a pre-sync captured order line while the product is unorderable, the item moves to `CAN'T ADD` instead of `REMOVED`. When a subsequent sync restores the product to `Active`, both Call Low items and carried gaps return to `not added` with `Add` restored.

## Out of scope

- `REPLACED` state and `Find replacement` action (E10 / WI-095)
- Range-derived `"Unavailable — no longer in an active range"` (E9 / WI-088)
- `Discontinuing` and `Run-out` labels (E10 / WI-094)
