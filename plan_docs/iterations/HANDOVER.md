# Handover — implementation plan

**For:** any agent or person picking up this work: planning, settling open questions, or implementing tasks.
**Delivery checkpoint, 8 December 2026.** Main at `4012a98` includes WI-001 through WI-071. Iteration 1 has 71 of 82 work items complete. Iterations 2–10 have no completed items.

## Delivered on main

The [work-item index](../../docs/delivery-index.md) links each completed item to its delivery or decision record.

| Area | Available now | Delivery evidence |
|---|---|---|
| Staff and catalogue | Staff sign-in and role enforcement, catalogue maintenance, dated prices, restrictions and unit changes that preserve captured orders | [Staff access](../../docs/staff-access-contract.md) · [Unit changes](../../docs/catalogue-unit-change-delivery.md) |
| Directory and coverage | Customers, Locations, contacts, coordinates, territory assignment, transfers and rep permissions | [Location coordinates](../../docs/location-coordinate-delivery.md) · [Assignment transfers](../../docs/assignment-transfer-delivery.md) · [Permission removal](../../docs/rep-permission-removal-delivery.md) |
| Rep tablet | Offline sign-in and snapshot, search, calls, stock checks, order capture and editing, upload and sync recovery | [Device results](../../docs/tablet-sync-device-results.md) · [Order capture](../../docs/tablet-order-capture-delivery.md) · [Upload](../../docs/tablet-upload-delivery.md) |
| Pricing | Customer tiers, quantity breaks, offline line pricing, price provenance and break prompts | [Price engine](../../docs/price-engine-delivery.md) · [Tablet prices](../../docs/tablet-customer-prices-delivery.md) |
| Order processing | Configurable weekday acceptance, warehouse release and retry, Worklist, order list and record, Hold, Reject and Release, and a held-orders list linked from the Worklist | [Acceptance and activation](../../docs/order-acceptance-delivery.md) · [Head-office views](../../docs/head-office-order-views-delivery.md) · [Order decisions](../../docs/order-hold-reject-delivery.md) · [Held orders](../../docs/held-orders-delivery.md) |

Automatic acceptance and warehouse dispatch both ship switched off. Operations must configure the warehouse connection and review the Pending backlog before activation.

## Picking up the work

From the repository root, run `node plan_docs/field-sales-delivery/query-plan.js summary` for current totals or replace `summary` with `ready` for all dependency-ready items. The [delivery console](../field-sales-delivery/delivery-console.html) reads the same [status map](../field-sales-delivery/plan-data.js). The [iteration index](00-index.md) and epic files preserve the original task specifications. Use the linked delivery records for decisions made during implementation.

## 3. How to execute a task

Every task section opens with the same header: parent story, slice, spec source, depends on, pattern to follow, ownership, provisional commit message, and capability class. Then:

1. **Check `Depends on`.** Every task listed there must have landed.
2. **Scenarios first.** If the section is preceded by `T-<id>-S`, that scenario list must be agreed before implementation starts.
   - *Human-Led* — a person writes it, guided by the section's questions.
   - *Scenario Review* — run the section's agent prompt to draft it, and a person approves it.

   Scenario names follow the repo convention `Should_Outcome_When_Condition`, with a `→` line giving the intent (`uxdocs/handover.md` §11).
3. **Follow the body for the task's tier:**
   - **Agent-Autonomous** — paste the prompt and run it.
   - **Agent-Assisted** — paste the prompt. The agent stops at the checkpoint, a person reviews it, and work resumes only on the literal reply `Continue T-<id>`.
   - **Human Tight-Loop** — no single prompt. A person works through the increments and settles the listed decision points, and delegates only the named slivers, using their micro-prompts.
4. **Gates in every prompt:** the agent stays read-only until the reply `Approved` to its plan, and modifies no existing file until `Apply`.
5. **Δ tasks** change existing behaviour. Write characterisation tests pinning the current behaviour first, and keep them passing.
6. **↓** marks a task moved one tier more cautious because classification confidence was Low. Do not upgrade it without resolving the MI it cites.
7. **Capability classes, not models.** Sections name a class, such as "Frontier workhorse". The class-to-model table exists only in the index; check it is still current before use (it was verified on 2026-09-14).
8. **Commit** using the task's provisional commit message, reconciled with the actual diff.

## 4. Rules for changing the plan itself

- **Keep headers uniform.** Tools and agents read the header block mechanically, so don't reword the field labels.
- **Model names** appear only in the index's model table.
- **New gaps** get the next free MI number (**MI-63**). Add each one to the index's Missing Information Report under the iteration it blocks, and cite it where it is used. Mark each assumption `(inferred)` at the point of use.
- **Splitting a story across epics:** keep one home epic and add a "(part)" row to the delivering epic's story table. Update the index's "Stories delivered across epics" table.
- **Changing a tier or adding a task:** update that epic's self-verification table and the index's counts (executive summary, epic table, where-the-split-matters lists).
- **Dependencies must point backwards** in file order within an epic. Across epics they may point forward only within Iterations 1 and 2, where the index names each case.
- **Shared surfaces** (the index's parallel-lanes table): only one task at a time may change staff identity and roles, tablet sessions and Unsent storage, the snapshot contract, the price engine, acceptance at the cut-off, the order line and provenance sheet, the Order Pad, tablet Home, the M-07 Location page, or the H-01 Worklist — even across lanes.

## 5. Things that aren't obvious

- **Superseded material is deliberate.** Head Office US-001 and US-003 and Pricing US-008 are listed with no tasks, and superseded scenarios are named in each epic's story table. Don't rebuild them.
- Pending orders are accepted automatically at their assigned cut-off when acceptance is enabled. Head office may hold or reject a still-Pending order. Releasing a Held order accepts it immediately.
- **Drafted screens.** Many screens are drafts "awaiting confirmation" (MI-08 for the MVP set, including the new access layouts; MI-32 and MI-61 for the rest). A task built on one says what to do until it is confirmed.
- **Staff and tablet login.** Staff use one sign-in for their held roles and open their last-used permitted area; a removed website role stops on the next request. Tablet work remains available offline for 24 hours after the last connected sign-in. Earlier valid work uploads at the next Sync even if a role was then restricted, with the change flagged. The new login tasks are in E1 and E4; customer login remains in E25.
- **T-23.1.1 now points at H-26.** It was corrected after the commit: H26.3 drafts an "Agreed ranges" section on a master's Location record. MI-17 still stands, because no story defines the assignment.
- **T-1.5.3's mention of T-3.4.1 is a note, not a dependency.** Permissions register as a usage source when T-3.4.1 lands.
- **Epic files were written in batches.** If one reads thinner than the others, compare it against E1 or E18.

## 6. Repository conventions

- Work items use feature branches from `main`. See the [handover conventions](../.agent-notes/README.md) and the work item’s Git instructions.
- **Line endings:** Git warns that LF will be replaced by CRLF on these files. That is the repo's Windows line-ending setting and needs no action.
- Application projects live in `src/`, test projects in `tests/`, and implementation decisions and verification records in `docs/`.

## 7. Checking the plan after an edit

These shell checks, run from `plan_docs/iterations/`, were used to verify the plan. They should keep passing:

```sh
# every Human-Led or Scenario Review task has a -S section (both should print the same number)
grep -c '^### T-[0-9.]*-S — ' */*.md | awk -F: '{s+=$2} END {print s}'
grep -h '^\*\*Ownership\*\* — Impl:' */*.md | grep -c 'Test: Scenario Review\|Test: Human-Led'

# every Agent-Assisted task has a resume trigger (both the same)
grep -c '^Resume trigger — `Continue T-' */*.md | awk -F: '{s+=$2} END {print s}'
grep -h '^\*\*Ownership\*\* — Impl: Agent-Assisted' */*.md | wc -l

# every tight-loop task has a work package (both the same)
grep -c '^\*\*Work package\*\*' */*.md | awk -F: '{s+=$2} END {print s}'
grep -h '^\*\*Ownership\*\* — Impl: Human Tight-Loop' */*.md | wc -l

# no model names outside the index (should print nothing)
grep -l -i 'opus\|sonnet\|haiku\|gpt-\|gemini' */*.md
```

For the revised plan, these should give 202/202, 151/151, 52/52, and no model-name matches.
