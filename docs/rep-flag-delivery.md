# WI-074: let a rep flag an order for head office's attention

This covers T-7.4.2, BR-NEW-001 ("Annotate"), HO-US-002 (scenario 1's "Rep-flagged", as a note on H-02) and MI-09, which
no story defined. "Rep-flagging is real but informal": a rep can mark an order "please look at this", and its use is
governed by agreement, not by the system.

## Acceptance criteria for the tablet control (MI-09, agreed 2026-12-08)

These replace `{{NEEDS_ACCEPTANCE_CRITERIA}}` on the card.

| # | Decision |
| --- | --- |
| D1 | On the order screen, below the order's lines: a checkbox "Ask head office to look at this order". When it is ticked, an optional field "Note for head office (optional)" appears. It moves to Review when Review (T-07) is built; T7.2 puts overrides there too. |
| D2 | The flag changes only while the order is In Progress, like its lines. A Ready to Send order shows it read-only ("Head office is asked to look at this order — {note}"); Reopen allows changes again. A Sent or refused order can't change. |
| D3 | The rep can take it back before Sync by unticking it, which clears the note too. |
| D4 | The note is optional free text: trimmed, a blank note is no note, at most 200 characters, no tabs or line breaks. A refused note keeps what the rep typed and says why. |
| D5 | Head office reads "Rep-flagged", or "Rep-flagged — {note}", under "Notes on this order" on H-02 (rank 60, after Large and Watched Product, before New location). |
| D6 | The flag isn't shown on the sent order on the tablet; that view is WI-075's. |
| D7 | The note is for head office only; it never reaches the customer or the warehouse release. |
| D8 | A malformed note reaching the server is refused as Incomplete, so the tablet shows the order as Needs Attention. The tablet's own rules stop that happening. |

The flag only informs. It never stops, holds or changes an order.

## How it works

- **Contract:** `TabletOrder` gains an optional `flag` (`OrderRepFlag`, with a nullable `note`). It is left out when the order
  isn't flagged, so an unflagged order's body is exactly as before and an order from before the flag reads as unflagged.
  The contract version stays 1.
- **Tablet:** `OrderStore.SetFlag` is a new order change (`OrderAction.Flag`) that the state machine allows only from In Progress.
  The flag is saved in the Unsent body, so it uploads with the order.
- **Server:** the receiver checks the note against the same rules (`OrderRepFlag.IsWellFormed`). `RepFlaggedAnnotator`
  turns the captured flag into a note when the order is accepted at the cut-off or released from a hold. It is
  registered next to `NewLocationAnnotator`; the annotator interface, acceptance job and H-02 are unchanged.

## Not in this item

Showing the flag back on the sent order (WI-075), the Review screen itself, any effect of the flag beyond the note, and
customer-facing orders.

## Tests

- **Contract and receiver:** `OrderRepFlagContractTests` (unit): the flag and note round-trip, an older order reads as
  unflagged, the note rules, and a malformed note refused as Incomplete.
- **Tablet store:** `OrderRepFlagTests` (Tablet.Core): saved with its trimmed note, cleared on untick, refused when Ready to
  Send or Sent (Reopen allows it), the note limits.
- **Order screen:** `NewOrderComponentTests.RepFlag`: the checkbox and note while In Progress, a refused note kept with its
  reason, read-only when Ready to Send, and nothing shown for an unflagged order.
- **Annotation:** `OrderAnnotationRulesTests` (unit) and `OrderAnnotationTests` (SQL Server): "Rep-flagged — {note}" before
  New location, "Rep-flagged" without a note, nothing when unflagged, and the flag recorded at release.
