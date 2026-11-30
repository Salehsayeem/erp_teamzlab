# Union dry-run — ASSETS-deep P4/P5 + P6/P7 into dev-sayeem

READ-ONLY simulation. No working tree, index, HEAD, branch, or ref was touched. `git merge-tree --write-tree` (modern mode, git 2.55.0.windows.3) writes only unreachable tree objects; legacy `git merge-tree <base> <A> <B>` writes nothing at all. No DB or ef command was run.

## Heads simulated against (after `git fetch origin`, 2026-12-01)

| Ref | Head | Note |
|---|---|---|
| feat/assets-deep-p4-api | `44837aa` | fix r1 landed |
| feat/assets-deep-p5-api | `b663023` | fix r1 landed; forked from P4 feat `7758b77` |
| feat/assets-deep-p6-api | `7309f0c` | fix r1 landed |
| feat/assets-deep-p7-api | `4d67c9c` | fix r1 LANDED (`babe206` RED → `89d7b42` fix → `4d67c9c` docs); forked from P6 feat `367dcee` |
| dev-sayeem | `4ca45cf` | union target |

Merge bases: pair 1 = `7758b77` (P4 feat), pair 2 = `367dcee` (P6 feat), dev-sayeem vs any slice = `9028fc9`. Key structural fact: **P7 forked from P6's feat commit, before P6's fix-round commits (`8c3dcd6`→`af12131`→`7309f0c`) — those arrive only via the pair-2 merge.** Same shape for P5 vs P4's fix commits.

## Sim 1 — merge P4 INTO P5 (`merge-tree --write-tree P5 P4` → tree `3b5c291`, EXIT 1)

**1 conflicted file:**
- `docs/06_Plan.md` — 1 hunk: both sides appended their ledger row after the same anchor (P5's 2026-12-01 row vs P4's 2026-11-30 row). Resolution: keep both rows, newest-first (P5's row above P4's).

Auto-merge sane (verified in result tree): `apps/api/Data/ErpDbContext.cs` merged clean — P4 fix's `Budget.IsConcurrencyToken` + P5's DbSets/configs all present; dicts auto-merged (P4's `BUDGET_EXCEEDED` + P5's `BILLING_REQUEST_EXISTS` both present). `progress.md` untouched by both sides.

## Sim 2 — merge P6 INTO P7 (`tree 96479bc`, EXIT 1)

**2 conflicted files:**
- `apps/web/lib/i18n/en.ts` — 1 hunk (~line 3662): P7's code block (`RESERVATION_NOT_FOUND`, `LABOR_INTERVAL_OVERLAP`, …) vs P6's block (`SERIAL_DUPLICATE`, …), both appended at the same anchor. Keep both blocks.
- `apps/web/lib/i18n/bn.ts` — same shape, keep both.

Auto-merge sane: `apps/api/Services/WorkOrderService.cs` clean. `scripts/verify-all-features.sh` touched by P6 only (`367dcee..7309f0c` yes, `367dcee..4d67c9c` no) → merges clean, as predicted. `docs/06_Plan.md` clean in this pair (P7 never touched it; P6's row rides in with its fix commits).

## Sim 3 — final merges into dev-sayeem @ `4ca45cf`

| Simulation | Method | Result |
|---|---|---|
| dev × P5 tip | modern merge-tree → tree `e9ab6bc` | 1 conflict: `docs/06_Plan.md` (1 hunk, dev's rows vs P4+P5 rows) |
| dev × P7 tip | modern merge-tree → tree `57f1eaf` | CLEAN (exit 0) — **misleading**: P7 tip predates P6's ledger row, so the "clean" result silently drops P6's docs row. Valid for code, invalid for docs |
| dev-tree × pair1-tree `3b5c291` (base `9028fc9`, legacy) | accurate final merge #1 | 1 real conflict: `docs/06_Plan.md` (1 hunk) |
| (dev×P5)-tree `e9ab6bc` × pair2-tree `96479bc` (base `9028fc9`, legacy) | accurate final merge #2 | 1 real conflict: `docs/06_Plan.md` (1 hunk — dev's rows vs P6's two rows, P5's row interleaving); `ErpDbContextModelSnapshot.cs` "changed in both" but auto-merged textually — see snapshot plan |
| dev-tree × pair2-tree (base `9028fc9`, legacy) | first sim run | `docs/06_Plan.md` conflict; en/bn marker lines in that output are artifacts of the unresolved pair-2 tree, not real conflicts |

**Net union conflict count: 5 (pair1: 1, pair2: 2, final1: 1, final2: 1). Zero code conflicts. All are append-class → "keep both sides" resolution everywhere.**

Riskiest: `docs/06_Plan.md` conflicts in every one of the four merges — mechanical, but the append ordering must stay newest-first and the P7-tip approximation trap (silent P6-row drop) must not tempt a shortcut.

## Migration ordering audit

| Branch | Added by branch | Fix-round churn |
|---|---|---|
| dev-sayeem tail | `20261129194254_AddAssetsDeepP2` | — |
| P4 | `20261130094850_AddAssetsDeepP4` | model-only: +`Budget.IsConcurrencyToken`, **snapshot NOT updated** (ctx 53 / snap 52 token lines) → has-pending PENDING at P4 tip |
| P5 | `20261130104122_AddAssetsDeepP5` (chained after P4 ✓) | none (fix round touched no migration/model file); parity 53/53 |
| P6 | `20261130094618_AddAssetsDeepP6` | none — fix r1 is service-level only, "has-pending clean" per its report |
| P7 | `20261130185112_AddAssetsDeepP7` (chained after P6 ✓) | fix r1 added `Status`+`Qty` tokens to DbContext **and hand-updated the snapshot in place** (+4 −1); migration .cs + Designer untouched, NO new migration id. Parity 48/48 |

Fresh-chain id order (EF sorts by id string): `…094618` (P6) → `…094850` (P4) → `…104122` (P5) → `…185112` (P7). All > dev tail; no collisions. Cross-pair independence verified by reading Up() table names: P5's Up touches only P4-chain objects (`project_time_entries.billable` etc.); P7's Up touches only P6-chain/service tables. No reorder hazard — **verdict: clean, forward-only, no union migration needed.**

**P7 fix round did NOT change the migration picture** (no new id, no migration edit; token-only store delta produces an empty Up — exactly the empty-op-pin precedent from the 2026-11-30 union, pin `20261129151142`).

## Snapshot plan

- Pair 1 (P4→P5): snapshot merges clean textually, but P4's fix token is missing from P5's snapshot → after resolving docs, `has-pending` WILL flag the Budget token → regenerate (empty-op pin: `dotnet ef migrations add __PinBudgetToken` → verify empty Up/Down → keep regenerated snapshot → `dotnet ef migrations remove`).
- Pair 2 (P6→P7): P7 snapshot already includes its fix tokens (48/48); P6 fix is model-free → expect has-pending clean; verify only.
- Final into dev: snapshot is "changed in both" (P4+P5 model vs P6+P7 model from one base). The textual auto-merge is NOT trustworthy even without markers — gate it: `dotnet ef migrations has-pending-model-changes`; if pending (expected), regenerate with the empty-op pin recipe. Greatest id wins LastMigrationId = `20261130185112`. Then fresh-chain on a throwaway DB.

## Union checklist (controller — commands only, do not blind-run)

```bash
git fetch origin
# 0. re-verify heads still match the table above (esp. P7)

# 1. Pair 1: P4 into P5 (worktree _p5-api-scratch is on feat/assets-deep-p5-api)
git merge --no-ff feat/assets-deep-p4-api
#   conflict: docs/06_Plan.md — keep BOTH ledger rows, newest-first (P5 above P4)
cd apps/api && dotnet ef migrations has-pending-model-changes   # expect PENDING (Budget token)
dotnet ef migrations add __PinBudgetToken && git diff --cached  # verify empty Up/Down
dotnet ef migrations remove                                     # keeps regenerated snapshot
cd ../..
# gate: filtered P4+P5 suites + FULL sequential + fresh-chain on throwaway DB
git merge-tree --write-tree dev-sayeem HEAD   # expect only docs/06_Plan.md

# 2. Pair 2: P6 into P7 (worktree _p6-api-scratch; `git -C` its path or cd there)
git checkout feat/assets-deep-p7-api && git merge --no-ff feat/assets-deep-p6-api
#   conflicts: apps/web/lib/i18n/en.ts + bn.ts — keep BOTH code blocks (P6 + P7)
cd apps/api && dotnet ef migrations has-pending-model-changes   # expect clean
cd ../..
# gate: filtered P6+P7 suites + FULL sequential + fresh-chain; then re-sim step 3

# 3. Final A: pair-1 result into dev-sayeem
git checkout dev-sayeem && git merge --no-ff feat/assets-deep-p5-api
#   conflict: docs/06_Plan.md — keep all rows (dev's + P4's + P5's), newest-first

# 4. Final B: pair-2 result into dev-sayeem (after Final A gates green)
git merge --no-ff feat/assets-deep-p7-api
#   conflict: docs/06_Plan.md — keep all rows (dev's + P6's two + P7's if any)
cd apps/api && dotnet ef migrations has-pending-model-changes   # if PENDING: empty-op pin as in step 1
cd ../..
# gates: dotnet build 0, dict guard en+bn, tsc --noEmit, FULL sequential, fresh-chain exit 0
#   on throwaway DB, bash -n scripts/verify-all-features.sh, LIVE smoke all sections
#   (expected tail id 20261130185112; migration list = dev tail + 094618/094850/104122/185112)

# 5. Full-site regression per house flow, then dev-sayeem -> main
```

Sanity greps after each resolve: `grep -rn '<<<<<<<' apps/web/lib/i18n docs/06_Plan.md` must be empty.
