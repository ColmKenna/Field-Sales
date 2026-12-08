# WI-073: record order annotations as plain sentences, starting with New location

This covers T-7.4.1, H2.7, BR-NEW-001 ("Annotate") and story HO-US-002 (scenario 2, and scenario 1 as notes rather than a
Flagged section, which was superseded on 23 Sep 2026).

When an order is accepted, the system records each annotation that applies as a plain sentence. Head office reads them on
the order record (H-02) under "Notes on this order", most consequential first. The first annotation is New location: a
Location's first three accepted orders read "New location — 1st order", "— 2nd order" and "— 3rd order".

An annotation only informs. It never stops, holds or changes an order: the order, its acceptance step and its warehouse
release are the same with or without notes.

## Decisions (agreed 2026-12-08)

| # | Decision |
| --- | --- |
| Q1 | A Location's 1st, 2nd and 3rd accepted orders are annotated, then none ("until 3 Orders have been Accepted"). |
| Q2 | The count is by the Location the order is for (`LocationId`). Only Accepted orders count; Pending, Held and Rejected don't. |
| Q3 | Most consequential first, by rank: Oversold 10, Unavailable line 20, Prospect 30, Large 40, Watched 50, Rep-flagged 60, New location 70. Later items keep or adjust their own rank. |
| Q4 | H-02 lists one sentence per row; the " · " line in S1 belonged to the superseded Flagged section. |
| Q5 | A release from a hold is an acceptance, so it records the order's notes too. |
| Q6 | No backfill: orders accepted before this item read "No notes on this order." |
| Q7 | `OrderAnnotations:NewLocationOrders` is 3 as shipped, 0 to 100, and 0 turns the note off. The API refuses to start outside that range. |

## How it works

- `IOrderAnnotator` works out one kind of annotation for an order being accepted, from the order and its captured lines, and
  returns its notes (kind, rank and sentence). It reads; it never saves.
- `OrderAnnotations` runs every registered annotator and numbers their notes by rank. An annotator that fails, or returns a
  blank or oversized note, is logged and left out; the order is accepted without that note.
- The acceptance job (`OrderAcceptance`) and Release (`OrderDecisions`) add the notes to the same save as the acceptance, so
  an order is accepted with its notes or not at all. Notes are never worked out again (an order is judged as captured).
- **Adding a later flag** (Large, Watched Product, Oversold, Prospect, Rep-flagged) is a new `IOrderAnnotator` and one line in
  `Program.cs`: `builder.Services.AddScoped<IOrderAnnotator, LargeOrderAnnotator>();`. The acceptance job, storage and H-02
  don't change.
- Within one acceptance run, orders are accepted one at a time, so two orders for one Location read 1st and 2nd. Two
  overlapping runs accepting a Location's first orders at the same moment could both read 1st; a note is informational, so
  this isn't locked against.

## Data

`OrderingDb` gains `OrderAnnotations` (migration `AddOrderAnnotations`): the order, its position (1 is most consequential),
kind, rank, sentence and when it was recorded. It is append-only: a trigger refuses any change or removal with error 51073.

## API

`GET /ordering/orders/{id}` returns `notes`, the recorded sentences most consequential first. The contract is unchanged.

## Not in this item

Rep-flagged (WI-074), Oversold and Watched Product (WI-096, WI-097), Prospect (WI-177), Large (WI-218), and notes on the
tablet or customer views.

## Tests

- **Rules:** `OrderAnnotationRulesTests` (unit): New location's wording and limit, S1's notes in rank order, an annotator that
  fails or returns an unusable note, and the setting's range.
- **Acceptance and release:** `OrderAnnotationTests` (SQL Server): S2, a 1st order, no note on a 4th, Held, Rejected and Pending
  orders not counted, two orders in one run, a release, an annotated order otherwise unchanged, and append-only notes.
- **API:** `OrderViewApiTests.Notes`: the record returns notes most consequential first.
- **Page:** `OrderViewPageTests.Notes`: H-02 lists each note as a sentence.
