# ASSETS-deep P6 — fix round 1 (review adjudication)

Branch `feat/assets-deep-p6-api`, worktree `_p6-api-scratch`. Base for the round: `e910bd1`.
Scope: the four findings (C1, I1, I2, I3) from `reviews/assets-p6-api-review.md`. Minors M1–M10
untouched (ledgered as instructed, including M1's comment).

Commits:
- `8c3dcd6` test(api) — RED-first: the four missing pins, witnessed 4 failed / 10 passed.
- `af12131` fix(api) — the four fixes, gated 14/14 + guard + pending-model clean.

## C1 — 037 escalations were evaluate-once-ever (Critical, RED-first)

**What changed** (`apps/api/Services/SlaService.cs`, `Escalate`):
- Only a row with `Fired == true` is terminal — re-evaluations of a fired step return the same
  event unchanged (exactly-once preserved, same `firedAt`, `notificationAttempts` stays 1).
- `NotCrossed` and `RetainedClosedCase` rows now RE-EVALUATE. On a fresh crossing the SAME
  (case,step) row flips in place via the new `IServiceBackboneRepository.SetEscalationFired`
  (sets `Fired=true`, `Outcome="Fired"`, `FiredAt=now` (µs-truncated, byte-stable), `FiredBy`,
  `NotificationAttempts=1`) and emits the same `assets.case.escalation` outbox event. No new row
  is ever created for an existing step — the row update serializes concurrent evaluations and the
  unique (tenant,entity,case,step) index still caps one event per step.
- Closed-case semantics unchanged for rows: a closed case retains (existing non-fired rows stay,
  new rows get `RetainedClosedCase`). Because retained rows re-evaluate, a reopened case whose
  step then crosses its threshold fires — AC2's reset/re-evaluation now exists.
- Repo/interface gained `SetEscalationFired` (`ServiceBackboneRepository.cs`,
  `IServiceBackbone.cs`); the `ServiceEscalation` model comment was truthed-up to the new
  semantics. The per-call audit log line dropped its now-false "events retained, nothing reopened"
  suffix (mechanism comment only — not M1's comment, which stays untouched).

**RED-first evidence** (commit `8c3dcd6` before any fix):

    dotnet test apps/api-tests --filter "FullyQualifiedName~AssetsDeepP6"
      Failed Erp.Api.Tests.AssetsDeepP6Tests.Escalation_LateCrossing_FiresExactlyOnce_OnReevaluation [3 s]
       Assert.True() Failure
      Expected: True
      Actual:   False
    Failed!  - Failed: 4, Passed: 10, Total: 14

The pin `Escalation_LateCrossing_FiresExactlyOnce_OnReevaluation`: seeds a case, evaluates
`S-LATE` @ `thresholdHours = 0.0005` (1.8 s) ~0.8 s after creation → asserts `NotCrossed`;
waits ~2.5 s (case age ~3.3 s, threshold now crossed); re-evaluates → asserts `Fired` with
`notificationAttempts=1`; a third call must retain the same `firedAt` and attempts. (The endpoint
computes age from `case.CreatedAt` internally — no injectable clock — so the pin uses a sub-minute
threshold with ~1 s margins on both sides; costs ~3 s of test time.)

**GREEN:** same command → `Passed! - Failed: 0, Passed: 14, Skipped: 0, Total: 14`.

## I1 — 027 resume double-counted prior pauses (Important)

**What changed** (`apps/api/Services/SlaService.cs`, `Resume`): the reconciliation now subtracts
the SUM of ALL recorded intervals for (case,clock) — `repo.PausesFor` (previously dead code) —
with the still-open interval counted up to `resumedAt` (`p.ResumedAt ?? resumedAt`), instead of
only the current interval. Elapsed is still anchored at `instance.StartedAt`, so every earlier
resume's interval is excluded exactly once.

Pin `PauseResume_TwoIntervals_Reconciles_AllPausedMinutes`: 240 m target, 09:00–17:00 UTC calendar,
start 10:00Z; pause1 11:00–12:00 → resume1 due 15:00Z (sanity, valid pre- and post-fix); pause2
13:00–14:00 → resume2 must report `pausedBusinessMinutes=120`, `startToResumeBusinessMinutes=240`,
due **16:00Z**. RED witness: `Expected: 120 / Actual: 60` (review's exact scenario). GREEN post-fix.

## I2 — Reschedule bypassed Assign's capacity checks (Important)

**What changed** (`apps/api/Services/WorkOrderService.cs`, `Reschedule`): before
`SetAppointmentWindow`, the proposed window now runs the same checks as `Assign` —
TECHNICIAN_PROFILE_NOT_FOUND (profile gone), TECHNICIAN_UNAVAILABLE (configured unavailability
overlap), APPOINTMENT_OVERLAP (overlapping appointments within `MaxConcurrent`, excluding the
moved appointment itself from its own overlap count). The reschedule outbox event now fires only
for accepted moves (a rejected reschedule no longer queues "Queued").

Pin `Dispatch_Reschedule_OntoOccupiedOrUnavailableSlot_Rejected`: cap-1 technician holds
appointment A 12:00–14:00 and appointment B 15:00–16:00 (non-overlapping, so both assignable).
RED witness: reschedule B onto 13:00–14:30 → `Expected: Conflict / Actual: OK` (double-booked
through an intended path). Also pins the unavailability variant (B → 08:30–09:30 inside the
configured 08:00–10:00 block → 409 TECHNICIAN_UNAVAILABLE). GREEN: both 409s.

## I3 — account-scope serial duplicates crashed with an unhandled 23505 (Important)

**Ruling (a) implemented** (`apps/api/Services/ServiceOfferingService.cs`, `CreateInstalledBase`):
- `account`/`tenant` serial scopes stay app-side-checked; the unconditional entity-scope unique
  index (tenant,entity,serial) is the race backstop. No index/model change — ruling respected.
- `repo.Save()` on the create path is narrow-wrapped in `catch (DbUpdateException)` → 409
  `SERIAL_DUPLICATE` (the same envelope as the pre-check). The audit log stages inside the same
  SaveChanges, so a rejected insert leaves no audit row.
- Limitation recorded in a code comment (and here): two concurrent account-scope creates of the
  SAME serial under DIFFERENT accounts both pass the app-side check and one loses to the
  entity-scope index with a 409 — false rejection at account-scope semantics, accepted at pilot
  scale until a per-scope index design lands.
- `SERIAL_DUPLICATE` already exists in both `apps/web/lib/i18n/en.ts` (L3642) and `bn.ts`
  (L3645) — verified, nothing to add.

Pin `InstalledBase_AccountScope_CrossAccountDuplicate_Returns409`: two real customers, serial
`SN-ACC-<run>` under ACC1 with `serialScope=account` → 201; same serial under ACC2, account
scope → RED witness: `Expected: Conflict / Actual: InternalServerError` with
`SqlState: 23505` in the exception data (the review's crash, reproduced). GREEN: 409
SERIAL_DUPLICATE.

## Files changed

- `apps/api/Services/SlaService.cs` — C1 (Escalate re-evaluation) + I1 (interval sum)
- `apps/api/Services/WorkOrderService.cs` — I2 (capacity checks on reschedule)
- `apps/api/Services/ServiceOfferingService.cs` — I3 (23505 → 409 + recorded limitation)
- `apps/api/Interfaces/IServiceBackbone.cs` — `SetEscalationFired` signature
- `apps/api/Data/Repositories/ServiceBackboneRepository.cs` — `SetEscalationFired` impl
- `apps/api/Models/ServiceBackbone.cs` — ServiceEscalation comment truth-up (C1 mechanism only)
- `apps/api-tests/AssetsDeepP6Tests.cs` — 4 pins (8c3dcd6)

## Gates (all green at `af12131`)

| Gate | Result |
|---|---|
| `dotnet test apps/api-tests --filter "FullyQualifiedName~AssetsDeepP6"` | **14/14** (10 landed + 4 pins); baseline before pins was 10/10 |
| `node scripts/check-error-codes.mjs` | **OK: 422 emitted API error codes all have errors.* keys in en + bn** (no new codes) |
| `dotnet ef migrations has-pending-model-changes` (apps/api) | **"No changes have been made to the model since the last migration."** — I3 option (a) added no model change |

## Self-review

- P7 compatibility: no API shape changed — projections keep field names/shapes; Escalate/Resume/
  Reschedule responses identical in shape (Reschedule 200s now additionally prove the checks
  passed); CreateInstalledBase response unchanged. P7's base 367dcee is untouched by this round's
  commits (both are descendants of e910bd1).
- Exactly-once audit: a step can emit `assets.case.escalation` at most once per row because the
  flip only happens from a non-Fired state, transitions are serialized on the row update, and the
  unique index caps one row per (case,step). Retry semantics (`notificationAttempts`) stay on the
  row for 035.
- The C1 pin's sleep-based threshold (0.0005 h) carries ~1 s margins on both sides; a >1.8 s
  stall between case creation and the first evaluation would flip the pin's first assert (it
  would fire immediately). Acceptable for the suite; a server-side evaluated-at param would make
  it deterministic if it ever flakes.
- Minors M1–M10 untouched. `SlaPause`'s over-claiming model comment (M8) and `SlaMath.ToUtc`'s
  inverted comment (M1) both left as-is per instructions.
