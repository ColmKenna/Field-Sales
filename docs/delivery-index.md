# Delivered work through WI-071

Main commit `4012a98` includes the following 71 completed work items. Each row points to the record for that slice. Test totals and device results apply to the revision tested. For the live plan, run `node plan_docs/field-sales-delivery/query-plan.js summary` from the repository root. [Implementation handover](../plan_docs/iterations/HANDOVER.md)

| Work item | Delivered | Record |
|---|---|---|
| WI-001 | Adopt and verify the selected identity template | [template adoption](template-adoption.md) |
| WI-002 | Sign staff into their permitted website areas | [staff access contract](staff-access-contract.md) |
| WI-003 | Enforce a removed website role on the next request | [staff access contract](staff-access-contract.md) |
| WI-004 | Create and rename categories to any depth on the staff website | [catalogue category decisions](catalogue-category-decisions.md) |
| WI-005 | Create a product from the minimum record | [catalogue product decisions](catalogue-product-decisions.md) |
| WI-006 | Show category counts, branch products and breadcrumb search | [catalogue category browse decisions](catalogue-category-browse-decisions.md) |
| WI-007 | Set a unit of measure with step and minimum | [catalogue quantity decisions](catalogue-quantity-decisions.md) |
| WI-008 | Add dated base prices and keep their history | [catalogue base price decisions](catalogue-base-price-decisions.md) |
| WI-009 | Maintain Brands with archive-not-delete | [catalogue brand reference checkpoint](catalogue-brand-reference-checkpoint.md) |
| WI-010 | Apply archive-not-delete to Product Profiles, Attribute names and suppliers | [catalogue reference lists decisions](catalogue-reference-lists-decisions.md) |
| WI-011 | Maintain Restriction Groups, archiving without effect | [catalogue restriction groups decisions](catalogue-restriction-groups-decisions.md) |
| WI-012 | Classify a product with profile, brands, supplier and restriction group | [catalogue classification checkpoint](catalogue-classification-checkpoint.md) |
| WI-013 | Find products by code, name, brand or supplier | [catalogue product search checkpoint](catalogue-product-search-checkpoint.md) |
| WI-014 | Maintain Regions, Counties and Towns | [directory geography](directory-geography.md) |
| WI-015 | Archive a Town that is in use | [directory geography retirement](directory-geography-retirement.md) |
| WI-016 | Create a customer with its locations | [customer location delivery](customer-location-delivery.md) |
| WI-017 | Maintain Location Type and Contact Type lists | [directory types delivery](directory-types-delivery.md) |
| WI-018 | Link contacts to locations with one main contact each | [contact location delivery](contact-location-delivery.md) |
| WI-019 | Default location coordinates from Eircode or Town | [location coordinate delivery](location-coordinate-delivery.md) |
| WI-020 | Replace or retire a main contact without leaving a gap | [main contact replacement delivery](main-contact-replacement-delivery.md) |
| WI-021 | Assign territories and resolve each shop's owner with its source | [territory assignment delivery](territory-assignment-delivery.md) |
| WI-022 | Preview every assignment change before saving | [assignment impact delivery](assignment-impact-delivery.md) |
| WI-023 | Show a rep's territory page with counties expanding to towns | [rep territory delivery](rep-territory-delivery.md) |
| WI-024 | Transfer assignments between reps with county and region roll-ups | [assignment transfer delivery](assignment-transfer-delivery.md) |
| WI-025 | Pull a transfer from the receiving rep's page | [assignment pull delivery](assignment-pull-delivery.md) |
| WI-026 | Show who covers a shop and why on its Location page | [location coverage delivery](location-coverage-delivery.md) |
| WI-027 | Change a shop's coverage from its Location page | [location coverage change delivery](location-coverage-change-delivery.md) |
| WI-028 | List unassigned shops and fix them in place | [unassigned coverage delivery](unassigned-coverage-delivery.md) |
| WI-029 | Grant or remove a rep's restriction permission with a record | [rep permissions delivery](rep-permissions-delivery.md) |
| WI-030 | Grant a permission to a cohort from the group's page | [rep permission cohorts delivery](rep-permission-cohorts-delivery.md) |
| WI-031 | Say what removing a permission will do before saving | [rep permission removal delivery](rep-permission-removal-delivery.md) |
| WI-032 | Sign in on the tablet and download the day's data offline | [tablet sync device results](tablet-sync-device-results.md) |
| WI-033 | Record product attributes and carry them to the tablet | [catalogue attributes delivery](catalogue-attributes-delivery.md) |
| WI-034 | Search assigned shops offline | [tablet location search delivery](tablet-location-search-delivery.md) |
| WI-035 | Open a shop's Location screen on the tablet | [tablet location detail delivery](tablet-location-detail-delivery.md) |
| WI-036 | Show an inactive main contact on the tablet | [tablet main contact status delivery](tablet-main-contact-status-delivery.md) |
| WI-037 | Warn before tablet sign-out and retain Unsent work | [tablet sign out delivery](tablet-sign-out-delivery.md) |
| WI-038 | Take a standalone order offline and mark it ready to send | [tablet order capture delivery](tablet-order-capture-delivery.md) |
| WI-039 | Upload finished work first, each item exactly once | [tablet upload delivery](tablet-upload-delivery.md) |
| WI-040 | Say why a sync didn't complete | [tablet sync failure delivery](tablet-sync-failure-delivery.md) |
| WI-041 | Resume an expired tablet Sync after sign-in | [tablet sync resume delivery](tablet-sync-resume-delivery.md) |
| WI-042 | Show unsent items with Needs Attention first | [tablet needs attention delivery](tablet-needs-attention-delivery.md) |
| WI-043 | Keep restricted products off tablets without permission | [tablet restricted products delivery](tablet-restricted-products-delivery.md) |
| WI-044 | Browse the Order Pad by category with breadcrumbs | [tablet order pad delivery](tablet-order-pad-delivery.md) |
| WI-045 | Order measure-based products in steps with the unit shown | [tablet order pad delivery](tablet-order-pad-delivery.md) |
| WI-046 | Edit, reopen or delete an unsent order | [tablet order edit delivery](tablet-order-edit-delivery.md) |
| WI-047 | Record a call with channel, pitch notes and a save review | [tablet call recording delivery](tablet-call-recording-delivery.md) |
| WI-048 | Show Home as the record of the day | [tablet home record delivery](tablet-home-record-delivery.md) |
| WI-049 | Run a stock check from the suggested list | [tablet stock check delivery](tablet-stock-check-delivery.md) |
| WI-050 | Record "Stock mentioned" on a phone call | [tablet stock mentioned delivery](tablet-stock-mentioned-delivery.md) |
| WI-051 | Mark a product Low and add it to the order through a quantity popover | [tablet low to order delivery](tablet-low-to-order-delivery.md) |
| WI-052 | Catch up on Low items in the Low tab | [tablet low tab delivery](tablet-low-tab-delivery.md) |
| WI-053 | Carry the last call's gaps to an order with no call | [tablet last call gaps delivery](tablet-last-call-gaps-delivery.md) |
| WI-054 | Mark unusually high quantities on Review | [tablet quantity marker delivery](tablet-quantity-marker-delivery.md) |
| WI-055 | Correct a saved call before it syncs | [tablet call correction delivery](tablet-call-correction-delivery.md) |
| WI-056 | Record a follow-up call linked to the original | [tablet follow up call delivery](tablet-follow-up-call-delivery.md) |
| WI-057 | Add competitor notes to a call | [tablet competitor notes delivery](tablet-competitor-notes-delivery.md) |
| WI-058 | Resolve the best price for a line at its quantity | [price engine delivery](price-engine-delivery.md) |
| WI-059 | Apply a future-dated price on the tablet on its day | [tablet future price delivery](tablet-future-price-delivery.md) |
| WI-060 | Create a percentage tier with per-product overrides | [price tier percentage delivery](price-tier-percentage-delivery.md) |
| WI-061 | Create price-list tiers and warn when a price can never apply | [price tier price list delivery](price-tier-price-list-delivery.md) |
| WI-062 | Set quantity breaks on a product | [quantity breaks delivery](quantity-breaks-delivery.md) |
| WI-063 | Assign tiers to a customer with a sample of resulting prices | [customer tiers delivery](customer-tiers-delivery.md) |
| WI-064 | Show the customer's resolved price on the Order Pad offline | [tablet customer prices delivery](tablet-customer-prices-delivery.md) |
| WI-065 | Show where a line's price came from, with every candidate on demand | [line price source delivery](line-price-source-delivery.md) |
| WI-066 | Prompt when a quantity break is within reach | [tablet customer prices delivery](tablet-customer-prices-delivery.md) |
| WI-067 | Accept orders automatically at the cut-off and release them to the warehouse | [order acceptance delivery](order-acceptance-delivery.md) |
| WI-068 | Warn when changing the unit of a product that has orders | [catalogue unit change delivery](catalogue-unit-change-delivery.md) |
| WI-069 | View orders on H-01, H-31 and the H-02 record | [head office order views delivery](head-office-order-views-delivery.md) |
| WI-070 | Hold or reject a pending order before the cut-off | [order hold reject delivery](order-hold-reject-delivery.md) |
| WI-071 | List held orders for release or rejection | [Held orders delivery](held-orders-delivery.md) |
