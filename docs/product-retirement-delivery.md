# WI-077 — Retire a product after seeing its impact

T-8.2.1 covers direct retirement and reinstatement in RNG-US-009 scenarios 1 and 3. Head Office opens the
product's Availability page, chooses **Unavailable**, then **Review impact**. The review is read-only.
**Cancel** returns to the panel. **Make unavailable** records the change, clears Expected Back and leaves
captured orders untouched. Choosing **Active** on the panel reinstates the product under the existing
`ProductOrderability.Of` rule.

## What the counts mean

| Count | Rule |
| --- | --- |
| Stocked locations | Use the morning snapshot's latest in-person stock check per shop, including linked follow-ups at that shop. Count the shop once if the latest recorded quantity for this product in that check is positive. Zero overrides an earlier count. Not checked supplies no reading. |
| Recent orders | Count each Accepted order containing the product once, from the start of the rolling window through the review time, inclusive, using the acceptance timestamp. |
| Open orders | Count Pending and Held orders containing the product once each, regardless of age. The page explains that tablet-only orders are missing from the server count. |

The API setting `ProductRetirement:WindowDays` defaults to 30. The API validates it at startup and returns
the window with the counts so the panel can display the actual period. No migration is required.

## Confirmation

Both routes use the Head Office catalogue policy through the website's server-side client.

- `GET /catalogue/products/{id}/retirement-impact` returns the counts and a protected review proof.
- `POST /catalogue/products/{id}/retirement` requires the proof and explicit confirmation. As in assignment
  review, the proof lasts 30 minutes and is local to the API process. A restart or another instance requires
  a fresh review. The API checks the reviewer, product, availability and counts before the guarded update.
  The ordering and catalogue databases are separate. Counts describe the review and recheck instants.
- `PUT /catalogue/products/{id}/availability` continues to handle Active and Temporarily unavailable.
  Direct retirement through that route remains disallowed.

Range changes, replacement links, tablet labels and cut-off handling are separate work items.
