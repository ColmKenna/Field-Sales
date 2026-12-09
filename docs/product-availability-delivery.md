# WI-076: mark a product temporarily unavailable with an expected-back date

This covers T-8.1.1 and Range Lifecycle US-008b S1–S4 and S6. Head office can mark a product Temporarily Unavailable with or
without an Expected Back date, move the date when it slips, and return the product to Active. "Back around 25 October" tells
a customer to wait; "no longer available" (WI-077) tells them to buy elsewhere, so the two states are kept apart.

## Decisions (agreed 2026-12-09)

| # | Decision |
| --- | --- |
| D1 | The availability panel (H-14) is its own page, `/HeadOffice/Products/{id}/Availability`, opened from the state at the top right of the product record (H13.3). It offers Active and Temporarily unavailable; the other states arrive with their own items. |
| D2 | Wording: "Active", "Back in stock around 25 October" (the year only when it isn't this year), "Temporarily out of stock" with no date. |
| D3 | Expected Back is optional, and today or later when saved ("Choose today or a later date"). A date that later passes changes nothing and prompts no one (MI-14). |
| D4 | Returning to Active clears the date. Price, unit and quantity breaks are untouched. |
| D5 | One function answers "is this product orderable, and why not?" for every surface: `ProductOrderability.Of` in `FieldSales.Catalogue.Contracts`, designed for all five states and the range rule. |
| D6 | Nothing refuses an order in this item. The tablet (WI-078) and the cut-off (WI-080) act on the answer later; lines already captured still process (S6). |
| D7 | Who changed it and when are stored and shown on the panel ("Last changed 9 Dec 2026 by Niamh Byrne"). |
| D8 | The panel saves only if the availability is still what it showed when opened; otherwise "Availability changed since you opened this. Check it and save again." |

## How it works

- **The model:** `ProductAvailabilityState` (Active, Discontinuing, RunOut, TemporarilyUnavailable, Unavailable) and
  `ProductAvailabilityFacts`, which also carry the product's range standing (E9) and run-out Remaining (E10) with defaults
  that change nothing. `ProductOrderability.Of` applies the Availability Rule in order: directly Unavailable; every range
  archived; run-out at zero or below; Temporarily Unavailable; then orderable, with a caveat for Discontinuing and Run-out.
  `ProductAvailabilityText.Label` words the answer.
- **Storage:** `Products` gains `AvailabilityState` (existing products Active), `ExpectedBack`, `AvailabilityChangedUtc` and
  `AvailabilityChangedBy`. `CK_Products_Availability` allows a date only while Temporarily Unavailable.
- **API:** `PUT /catalogue/products/{id}/availability` (head office catalogue policy) sets it in one guarded update. Product
  details return `Availability` (state, date, orderable, label, last change with the changer's name from the staff
  directory). Product search returns the label as `State`.
- **Website:** the record shows the label top right, marked "(x)" when it can't be ordered, linking to the panel. Search
  results show the label.

## Not in this item

Retiring a product (WI-077), tablet labels and the snapshot carrying availability (WI-078, WI-079), removing lines at the
cut-off (WI-080 to WI-082), Ranges (E9), Discontinuing and Run-out (E10), and customer wording (E26). Until WI-078 the
tablet can still order a temporarily unavailable product.

## Tests

- **Orderability:** `ProductOrderabilityTests` (unit): every state, the range rule, run-out at zero and oversold, the year
  rule and a passed date.
- **API:** `ProductAvailabilityApiTests` (SQL Server): set with and without a date, the date moved with nothing else changed,
  back to Active, search, a date before today, a passed date, a date with Active and states not offered yet, a change made
  meanwhile, a captured line still received, and a rep refused.
- **Website:** `ProductAvailabilityPageTests`: the state top right linking to the panel, the panel sending its choice with
  what it showed, no date with Active, and refusals shown.
