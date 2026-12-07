# WI-067: accept orders at the cut-off and release them to the warehouse

This covers T-7.1.1, BR-NEW-009 and stories HO-US-008, HO-US-001 and HO-US-003. The work is on branch
`feature/wi-067-accept-orders-automatically-cut-off`, created from `main` at `5453dee`.

**Status: done (2026-12-07), with both switches off.** The warehouse has confirmed the release contract below,
including de-duplication by release id (MI-04). Orders wait as Pending, and nothing is sent, until Operations carries
out [Before switching on](#before-switching-on).

## What it does

1. **Receipt.** When an order arrives from a tablet it becomes Pending, and an audit event records the step. While
   acceptance is on, the order is also given the next cut-off strictly after its first receipt, stored in UTC. A later
   schedule change doesn't move that cut-off.
2. **Acceptance.** Once a minute, and once at start-up to catch up, the acceptance job does two things:
   - it gives each Pending order that has no cut-off the next one. This is how the backlog is picked up at activation.
   - it accepts every Pending order whose cut-off has passed.

   Each order is handled in one transaction, which commits three things together: the order becomes Accepted, its
   lifecycle event is added, and its release request is saved with a new release id and the order's lines exactly as
   received. One failed order stays Pending and the others go ahead. Overlapping runs still produce one event and one
   release per order.
3. **Release.** Once a minute, the release job claims each due release and POSTs it to the warehouse, then records the
   outcome.
   - **Confirmed:** the warehouse's reference and the time are kept, and the release is not sent again.
   - **Transient failure:** the release is tried again after 1, 5 and 15 minutes, then hourly. Every attempt uses the
     same id and body.
   - **Refused:** the release waits for Operations.

   Every outcome is written to an append-only release log. The order stays Accepted whatever happens to its release.
4. **Operations.** On **Head office → Warehouse releases**, a Head Office User sees refused releases first, each with
   the warehouse's reason, and then releases that are still waiting. "Send again" replays a refused release under the
   same release id after the cause is corrected. The replay records who asked for it.

## Settings (`FieldSales.Api`)

| Key | Shipped | Meaning |
| --- | --- | --- |
| `OrderCutOff:TimeZone` | `Europe/Dublin` | The zone the cut-off times are read in. |
| `OrderCutOff:Days:<Day>` | Mon–Thu `16:00`, Fri `13:00` | An exact `HH:mm` value per English day name. Leave a day empty or out for no cut-off that day. At least one day needs a cut-off. |
| `OrderAcceptance:Enabled` | `false` | Runs the acceptance job and assigns cut-offs at receipt. |
| `WarehouseRelease:Enabled` | `false` | Runs the release job. While it is off, releases wait as Pending and nothing is sent. |
| `WarehouseRelease:BaseAddress` | empty | The warehouse API's absolute `https` address. It is required when release is on. |
| `WarehouseRelease:ApiKey` | none | A secret, sent as `X-Api-Key`. Keep it in the secret store (user secrets locally), never in `appsettings`. It is required when release is on. |
| `WarehouseRelease:TimeoutSeconds` | `30` | The timeout for each attempt, from 1 to 300 seconds. A timeout counts as a transient failure. |

The API refuses to start if any of these values is invalid.

## Warehouse contract

The warehouse confirmed this contract on 2026-12-07, unchanged from our proposal.

- `POST {BaseAddress}releases`, one whole order per request, with header `Idempotency-Key: <releaseId>` and the JSON
  body below.

  ```json
  {"releaseId":"…","orderId":"…","deliveryLocationId":"…","orderedById":"…","takenOn":"2026-12-10",
   "lines":[{"lineId":"…","productId":"…","productCode":"P-1","quantity":2.5,"unit":"kg"}]}
  ```
- **Confirmed:** a 2xx answer whose body echoes the same `releaseId` and gives a `warehouseReference` of 1 to 100
  characters.
- **Retried:** a 408 or 429, any 5xx, a lost connection or a timeout.
- **Refused:** any other 4xx, or a 2xx with no valid echo.
- **Re-sends:** the warehouse must recognise a release id it has already seen and answer with the original reference,
  never a second order. A lost acknowledgement recovers only this way (R2).

## Before switching on

1. **Warehouse:** set `WarehouseRelease:BaseAddress` and the API key in the secret store for the environment, then turn
   on `WarehouseRelease:Enabled`. The contract is confirmed, so the warehouse ignores a release id it has already seen,
   and a lost acknowledgement can't create a second order.
2. **Backlog:** Operations reviews the existing Pending orders before turning on `OrderAcceptance:Enabled`. When it is
   turned on, those orders are due at the first cut-off after activation, not straight away (S7).
3. **Linux hosts:** `Europe/Dublin` comes from the host's tzdata. The API unit tests, including the clock-change
   scenarios, passed on Ubuntu 24.04 in the .NET 10 SDK image (359 of 359, 2026-12-07). A host image without tzdata
   (a chiseled or Alpine image without the package) would fail to start, because the time zone setting is checked
   at start-up.

## Data

`OrderingDb` gains the following, from migrations `AddOrderLifecycleEvents`, `AddOrderCutOffTimes`,
`AddOrderReleaseRequests` and `AddOrderReleaseDelivery`:

- `Orders.DueUtc` and `Orders.AcceptedUtc`.
- `OrderLifecycleEvents`, which is append-only. Its trigger raises error 51067.
- `OrderReleaseRequests`: one release per order, with its status, attempts, next attempt, last failure, confirmation
  and refusal.
- `OrderReleaseLog`, which is append-only. Its trigger raises error 51068.

## API

Both endpoints are under the `HeadOfficeOrdering` policy, which allows Head Office Users with the staff API scope.

| Request | Answer |
| --- | --- |
| `GET /ordering/releases` | Unconfirmed releases, refused first and then oldest first, up to 200. |
| `POST /ordering/releases/{id}/replay` | 204 when the release is sent again. 404 when the release is unknown. 409 when it isn't refused, including when someone else has just replayed it. |

## Tests

| Scenarios | Where |
| --- | --- |
| S1–S7 (schedule) | `OrderCutOffScheduleTests` and `OrderCutOffOptionsTests` (unit), and `OrderAcceptanceTests` |
| A1–A3, S6, S7, D4.2 and the worker | `OrderAcceptanceTests` |
| Audit and upgrade | `OrderLifecyclePersistenceTests` and `TabletUploadApiTests` |
| The warehouse client | `WarehouseReleaseClientTests` (unit) |
| R1, R2, R3, overlapping senders and the append-only log | `WarehouseReleaseTests` |
| Endpoints and access | `OrderReleaseApiTests` |
| The Web page | `ReleasePageTests` |

## Not done here

- Annotation flags (WI-073); held and rejected orders (T-7.2.1); partly sent and fully sent (T-7.3.1).
- A screen for changing the cut-off times. The times stay a validated server setting (MI-05).
- Reloading the schedule without a restart.
