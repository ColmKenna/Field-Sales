# WI-070: hold or reject a Pending order before the cut-off

This covers T-7.2.1, H2.9 and story HO-US-006 (scenario 4). WI-070 merged to main in PR #64.

Orders wait as Pending until the order cut-off (BR-NEW-009). While an order is still Pending, head office can step in on the order record
(H-02). Nothing flags an order for this: it is a person's deliberate choice, such as a credit stop or a suspected mistake.

## What it does

| Status | H-02 shows | Decisions offered |
| --- | --- | --- |
| Pending | "Pending - accepted at 4pm unless held" | **Hold...** and **Reject...** |
| Held | "On hold since 1 Oct 14:00 by Orla Byrne", then the hold note under "Hold note (internal)" | **Release...** and **Reject...** |
| Accepted | The capture and acceptance times; "accepted when released" for an order released from a hold | None |
| Rejected | "Rejected — Account on hold (Orla Byrne, 1 Oct 14:30)" | None |

- **Hold** needs a note, which stays internal. A held order isn't accepted at the cut-off until someone releases or
  rejects it.
- **Reject** needs a reason, which the rep and customer see. The help text says the reason must concern the order itself,
  never a rule or price that changed after capture (BR-NEW-006). Rejected is final.
- **Release** accepts a held order at once, whatever its cut-off, and creates its warehouse release due now. When enabled, the release
  job picks it up on its next one-minute run, with the same retries as any release.
- **Order list (H-31):** the status filter offers Pending, Held, Accepted, Rejected and All. The footer adds the day's held
  count once there are any, such as "58 orders today · 41 Pending until 4pm · 2 Held".
- **Rep and customer wording:** `OrderStatusWording.ForRepAndCustomer` in `FieldSales.Ordering.Contracts` gives "On hold —
  we'll be in touch" and "Rejected — <reason>", ready for the status views in WI-075. It takes no hold note, so the note
  can't reach them.

## Decisions (agreed 2026-12-08)

| # | Decision |
| --- | --- |
| Q1 | Release accepts at once and creates the release due now; the existing release job sends it within a minute. |
| Q2 | Reject may follow Hold. Nothing follows Release, because the order is Accepted. Rejected is final. |
| Q3, Q4 | Hold is allowed while the order is still Pending, even after its cut-off time if the job hasn't reached it. The order's status decides: a hold at 15:59:59 always wins; at 16:00:01 it wins only if the job hasn't accepted the order, and is otherwise refused. |
| Q5 | The rep learns of a hold or rejection at their next sync, through WI-075. |
| Q6 | "On hold — we'll be in touch" and "Rejected — <reason>"; the hold note is never shown to the rep or customer. |
| Q7 | The BR-NEW-006 rule is help text under the reason field; the system can't check it. |
| Q8 | Note up to 500 characters and reason up to 200, both required and trimmed, without control characters. Who decided and when are kept on the order and in its lifecycle history. |
| Q9 | Release follows H2.9. It accepts a Held order immediately and queues the warehouse hand-off. |
| Q10 | Additive migration `AddOrderHoldAndReject`: nullable columns on `Orders` and `OrderLifecycleEvents`, and two check constraints. Existing rows stay valid. |

## How a hold and the cut-off can't both happen

Each decision saves the order, its lifecycle step and, for a release, its warehouse release in one transaction, as the
acceptance job does. The order's status is a concurrency token, so whichever of the two saves first wins and the other's
save fails: the job skips that order, or the decision answers 409 ("the order changed before it could be held; it may have
reached its cut-off"). A 50-order race test runs a hold against the job for each order at its cut-off and checks every order
ends either Held with no acceptance step or release, or Accepted with exactly one of each and no hold.

## API (`FieldSales.Api`, Head Office Users only, policy `HeadOfficeOrdering`)

| Endpoint | Body | Answers |
| --- | --- | --- |
| `POST /ordering/orders/{id}/hold` | `{ "note": "..." }` | 204; 400 for a missing or unusable note; 404; 409 unless Pending |
| `POST /ordering/orders/{id}/reject` | `{ "reason": "..." }` | 204; 400 for a missing or unusable reason; 404; 409 unless Pending or Held |
| `POST /ordering/orders/{id}/release` | none | 204; 404; 409 unless Held |

`GET /ordering/orders/{id}` now also returns `hold` and `rejection` (text, who, when) and `actions`, the decisions the
order's status allows. `GET /ordering/orders` accepts `status=Held` and `status=Rejected` and returns `dayHeld`.

## Not in this item

WI-071 subsequently added the [H-06 held-orders list](held-orders-delivery.md). Later work covers showing status to the rep or customer (WI-075), allocation and "Location closed" flags
(HO-US-006 scenarios 1 to 3), and customer self-service. The server already keeps the first version of an order and ignores
later re-sends, so a held order can't be edited by the rep.

## Tests

- **Characterisation:** `OrderAcceptanceTests`: an order is due at its cut-off and not before; a stale status save fails.
- **Rules:** `OrderDecisionRulesTests` (unit): H1 to H3, R1 to R3, L1, L2 and the lifecycle step.
- **Stored behaviour and race:** `OrderDecisionTests` (SQL Server): H1, H4, H5, R1, L1 and L2.
- **API:** `OrderViewApiTests.Decisions`: A1, the 400 and 409 refusals, the record's decisions and actions, and P2.
- **Pages:** `OrderViewPageTests.Decisions`: P1 for Pending, Held and Rejected, sending a decision, a refused reason, a
  moved order, and P2. WI-069's R2 page test now covers only an accepted order, which has no controls.
- **Wording:** `OrderStatusWordingTests`: W1.
