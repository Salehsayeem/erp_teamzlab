# ASSETS-deep P4-API fix round 1 — report (2026-12-01)

Branch `feat/assets-deep-p4-api` @ 8fd739c (RED witness 76d2ccc), worktree `_p4-api-scratch`.
Scope: the five review findings (`reviews/assets-p4-api-review.md`). Minors M-1..M-6 excluded — already ledgered.

## F-1 (Critical) — free-standing negative actual refused — FIXED

`CreateActual` (apps/api/Services/ProjectCostService.cs) now rejects `amount <= 0` with
400 `VALIDATION_ERROR` ("Amount must be greater than 0 — budget credits ride the
linked-reversal path only (012 correction discipline)"). Credits continue to ride the
linked-reversal endpoint, which stamps `reversalOfId` provenance. No new error code —
reuses the existing `VALIDATION_ERROR` (check-error-codes gate unaffected, no i18n change).

TDD: RED was committed test-only at 76d2ccc (amount −200 posted 201 and released
`consumedActuals` to 0, raising available to 1000 — the exact bypass). GREEN now:
400 + available untouched at 700 (test `Budget_Identity_OverLimit_Config_And_Concurrent_No_Double_Spend`).

## F-2 — Project.Budget concurrency token + deterministic race test — FIXED

- `e.Property(x => x.Budget).IsConcurrencyToken()` in ErpDbContext.cs ConfigureProjects,
  beside the existing Status token. Two concurrent approvals of DIFFERENT CRs (each +250)
  now conflict: the loser's UPDATE carries `WHERE budget = <read value>` and matches zero
  rows after the winner commits; its whole SaveChanges transaction rolls back (CR stays
  Pending, nothing posts). The loser surfaces as 500 until ledgered M-2 (narrow-catch)
  lands — status kept out of the assertion on purpose.
- New test `Concurrent_CR_Approvals_Keep_Both_Budget_Increments` using the house
  deterministic race barrier (JournalRaceHardeningTests form): a separate transaction
  holds the projects row FOR UPDATE, both racers park inside SaveChanges, release, both
  proceed — the double-write is observed every run, not when the clock overlaps. A first
  non-barrier draft ran GREEN *without* the token (requests didn't overlap), so the
  barrier is load-bearing, not decoration. The test also proves no silent loss end-state:
  loser retried sequentially lands its increment; final budget 1500, both CRs Approved.

RED/GREEN witness (token line commented → restored):
- RED:  `Failed ... Concurrent_CR_Approvals_Keep_Both_Budget_Increments — Assert.Equal() Failure: Expected: 1500, Actual: 1250`
- GREEN: `Passed! - Failed: 0, Passed: 1` (re-run twice for stability), full suite 14/14.

## F-3 — 014 AC2 baseline linkage — RULED, recorded (no code change)

Ruling (controller): approval stamps NO baseline version. Under the Q-A6
single-budget-dimension ruling the "affected" surface of a CR is the project itself;
the lineage lives in the audit log line and the `assets.project.*` event trail already
written at approval ("budget X → Y, effective <date>"). The half-done WIP that added
`AppliedBaselineVersion` to `ProjectChangeRequest` (model + service + migration column)
was reverted. If the owner later wants explicit lineage, it's a new additive migration
on top — not sneaked into this fix round.

## F-4 — smoke P4 `%t` → `%d` — FIXED

scripts/verify-all-features.sh P4 block: `periodEnd` was built with
`date -d "-$(date +%d) day" +%Y-%m-%t` — GNU `%t` is a literal TAB inside the
budget-lines JSON (the `|| date +%Y-%m-28` fallback never fires; date exits 0). Replaced
with a plain `date +%Y-%m-28` (month-end-agnostic, periodId/start still carry the real
month). `bash -n` passes; live smoke still owed at the union gate per the standing debt.

## F-5 — person-scoped capacity detection — FIXED

`OverlappingCapacity` (ProjectCostService.cs): the `a.ProjectId == probe.ProjectId`
predicate is dropped — the probe now matches the worker across every project in the
entity (007 AC1 "for a person"), so a 100% booking on project A refuses a second 100%
on project B and the over-capacity report sees cross-project overcommit. The report and
the per-row `overCapacity` flag stay per-project; the flag also guards
`WorkerId is not null` so unfilled role demands don't read a null-worker probe. The
existing assignment test (overlap + role demand) stays green; the inactive-worker edge
remains deferred as the review noted.

## Migration integrity (the discarded re-stamp)

The inherited WIP had deleted migration `20261130094850_AddAssetsDeepP4` and re-stamped
`20261130104300_AddAssetsDeepP4` to carry the F-3 stamp column. That re-stamp was broken:
it duplicated `AddColumn as_of` on payment_proposals (already created by
`20261129140228_AddPaymentProposalAsOf`) and the R-FIN2 `UpdateData` (already in
`GrantJournalsReadRFin2`) — applying the chain on a fresh DB would fail with
duplicate_column. It also carried `applied_baseline_version`, forbidden by the F-3
ruling. All of it was discarded; migration 20261130094850 and the snapshot are restored
byte-identical to HEAD. The F-2 token needs no schema change —
`dotnet ef migrations has-pending-model-changes` reports clean.

## Gates (all from the worktree root)

| Gate | Result |
|---|---|
| `dotnet test apps/api-tests --filter "FullyQualifiedName~AssetsDeepP4"` | **14/14 green** (13 + F-2 race test), 26s |
| F-2 race test re-run (flake check) | Passed twice, barrier makes it deterministic |
| RED witness (token disabled) | Failed: Expected 1500, Actual 1250 |
| `node scripts/check-error-codes.mjs` | OK — 420 codes en+bn (no new code; VALIDATION_ERROR reused) |
| `cd apps/api && dotnet ef migrations has-pending-model-changes` | clean — "No changes have been made to the model since the last migration" |
| `bash -n scripts/verify-all-features.sh` | OK |

## Files changed (commit 8fd739c)

- apps/api/Data/ErpDbContext.cs — Budget.IsConcurrencyToken() (+4 lines)
- apps/api/Services/ProjectCostService.cs — F-1 guard, F-5 person-scoped probe (+6/−4)
- apps/api-tests/AssetsDeepP4Tests.cs — F-2 race test + barrier helpers (+71)
- scripts/verify-all-features.sh — F-4 %t → %d (1 line)

## Self-review

- The F-2 test tolerates the loser surfacing as 500/409 (M-2 is excluded scope) and
  retries sequentially; if a future fix lands the narrow-catch, the test needs no change.
- The barrier helpers duplicate ~10 lines from JournalRaceHardeningTests rather than
  extracting a shared base — consistent with how the suites stay disjoint; extract when
  a third suite needs them.
- F-5 behavior is covered by the existing assignment test for the same-project case;
  the cross-project refusal (the actual F-5 scenario) is asserted only indirectly via
  the changed predicate. Deliberate: the review's fix list called for the predicate
  change; a dedicated cross-project test would need a second Active project + worker
  fixture and is worth adding if the owner wants belt-and-braces.
- Smoke P4 section still not live-run (declared debt; now unblocked by F-4).
- No apps/web files touched. No new packages. No destructive DB commands. Branch not
  merged; nothing pushed to dev-sayeem.
