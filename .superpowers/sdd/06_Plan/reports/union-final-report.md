# ASSETS-deep backend union — final report (2026-12-01)

**Status: BLOCKED at landing (⑥) — one structural scope decision needed (P3). Everything else green.**

dev-sayeem local head: `9b7aa7c` — **NOT pushed** (push was gated on all-green; two of the task's own gate expectations reference ASSETS-deep P3, which the locked sequence never merges).

## Heads used (re-verified via fetch + rev-parse at start)

| Ref | Head |
|---|---|
| chore/guard-regex-widening | `bb7a4c7` |
| feat/assets-deep-p4-api | `44837aa` |
| feat/assets-deep-p5-api | `b663023` |
| feat/assets-deep-p6-api | `7309f0c` |
| feat/assets-deep-p7-api | `5d02240` (amendments e462abe/5d02240 post-dry-run, as the task warned) |
| dev-sayeem (start) | `4ca45cf` |

## Per-step results

**Prep:** ledger/reports/brief were untracked AND covered by `.superpowers/sdd/.gitignore` (`*`) — force-added per the tracked-report precedent (journal-race reports). Commit `50f0765` (progress.md + union-dryrun + guard-regex-widening report + assets-ui-wave-brief; 682 lines). `next-env.d.ts`, `fv-register-form.yml`, `start-dev.cmd` left alone. `docs/06_Plan.md` was unmodified at prep time.

**① Guard first:** `chore/guard-regex-widening` merged clean (ort, no conflicts) → `2fb03fb`.

**② Pair 1 (P4→P5, _p5-api-scratch):** exactly the dry-run conflict: `docs/06_Plan.md` 1 hunk — keep-both, newest-first (P5 2026-12-01 row above P4 row). ErpDbContext auto-merged; verified Budget.IsConcurrencyToken + all 7 P5 DbSets/7 ToTables present post-merge.
- **Snapshot:** dry-run predicted has-pending PENDING (missing Budget token). **Actual: CLEAN.** Verified why: neither P4's nor P5's branch snapshot carries the Budget token, and the EF differ ignores token-only deltas (matches the progress-ledger parenthetical, contradicts the dry-run table). **No pin migration added** — smallest change reaching the clean gate (task's own preference rule). Documented here rather than adding a redundant empty-op migration.
- Gate: AssetsDeepP4+P5 filtered **29/29**. Merge commit `2dfaf47`, pushed.

**③ Pair 2 (P6→P7, _p7-api-scratch):** re-sim first (`merge-tree --write-tree`) → exit 1, exactly en.ts + bn.ts (docs auto-merged, as predicted). Real merge: same 2 conflicts — keep-both appended blocks (P7 block then P6 block, HEAD order) in both dicts; SlaService.cs verified to carry the fired-once fix (`existing.Fired` guard, line 254). has-pending clean. Gate: AssetsDeepP6+P7 filtered **24/24**. Commit `4e2ae83`, pushed.

**④ Final A (pair-1 → dev):** 1 conflict `docs/06_Plan.md` — keep-both (UNION row kept from dev's copy — the pair side's copy differed only invisibly (diff 1c1, likely EOL) — then P2, P5, P4). Commit `287d0f9`; intermediate filtered gate 29/29 green.

**④ Final B (pair-2 → dev):** **8 conflicts — more than the dry-run predicted** (the dry-run simmed the final merges against dev `4ca45cf` with an UNRESOLVED pair-2 tree; the real sequential merge exposed cross-pair same-anchor appends the sim missed). All append-class, zero semantic conflicts:
- `apps/api/Common/ErrorStatus.cs` — keep-both P4/P5 400/404 block + P6/P7 400/403 block.
- `apps/api/Services/ServiceCollectionExtensions.cs` — keep-both P4/P5 + P6/P7 registrations.
- `apps/api/Data/ErpDbContext.cs` — 1 hunk: doc-prefix sequence list; merged P4/P5 tokens + P6/P7 tokens under one closing `})` (`"pcc",` … `"pmg" })`).
- `apps/api/Migrations/ErpDbContextModelSnapshot.cs` — 3 hunks: LastMigrationId + 2 sequence runs. **Resolution: keep-both sequences; LastMigrationId hand-fixed dangling `20261130194046_AddAssetsDeepP7` → real `20261130185112_AddAssetsDeepP7`.**
- `apps/web/lib/i18n/en.ts` + `bn.ts` — keep-both P5 block + P6/P7 blocks (chore's COUNT_ALREADY_CLOSED line auto-merged).
- `scripts/verify-all-features.sh` — keep-both P4/P5 section + P6 section; `bash -n` clean.
- `docs/06_Plan.md` — keep-both (UNION, P2, P5, P4 + P6 two rows; dup UNION dropped).
Commit `e7a86b6`. **has-pending CLEAN immediately after** — so the snapshot resolution chosen is the **hand-fix** (smallest change), NOT the empty-op pin; no new migration anywhere in the union.

## ④b Table-landing probe

All 42 tables created by the four merged slice migrations (P4×10, P5×7, P6×13, P7×12) cross-checked against the merged context AND snapshot: **every name has exactly one `ToTable` in both — zero missing, zero extra.**
Chain order in merged Migrations dir (by id): `20261129194254_AddAssetsDeepP2` → `20261130094618_AddAssetsDeepP6` → `20261130094850_AddAssetsDeepP4` → `20261130104122_AddAssetsDeepP5` → `20261130185112_AddAssetsDeepP7`. Matches the dry-run's four-slice order.

**⚠ The task's ④b chain line includes `20261130094259_AddAssetsDeepP3` — that migration is NOT in the merged tree and CANNOT be, because the locked sequence never merges `feat/assets-deep-p3-api`.** See BLOCKED below.

## ⑤ Regression gates

| Gate | Result |
|---|---|
| 1. Full backend suite, sequential | **503/503 passed, 0 failed** (6m53s) — = dev 450 + pair1 29 + pair2 24; inside the 490-510 band WITHOUT P3's 8 (with P3 it would be ~511) |
| 2. `node scripts/check-error-codes.mjs` | **OK: 481 codes en+bn** — after one mechanical union fix (below) |
| 3. `npx tsc --noEmit` | **0 errors** — after one mechanical union fix (below) |
| 3. `npm run build` (apps/web) | **green, exit 0** |
| 4. Live smoke | **NOT RUN** — see BLOCKED: the smoke script on the merged tree has no P3 section, so the task's "ALL sections incl. the P3/P4/P6 slice sections" is unsatisfiable as specified; running it now would burn a boot on a tree that changes with the P3 decision |
| fresh-chain (two filtered classes back-to-back, self-migrating the full chain through all four new migrations) | AssetsDeepP4 14/14 then AssetsDeepP7 10/10, both green |

Pair-1 re-verified on dev after Final A: 29/29.

### Mechanical union fixes (commit `9b7aa7c`)

These are cross-branch interactions invisible to every slice-local gate; both are the smallest change that reaches the clean gate:

1. **Guard false positives (gate 2 FAIL → OK):** the chore branch's widened position-3 tuple pattern `(\s*ident, ident, "CODE"` catches `ProjectBillingService.Event(batchId, events.Count, "MILESTONE_BILLING"|"TM_CHARGE", …)` — P5 **revrec export event types**, never error-envelope codes (verified: the strings appear nowhere else in apps/api, not in ErrorStatus.cs). Fixed by extending the guard's existing `NESTED_ONLY` set (exact precedent: OUTPUT_SHORTFALL et al.) + comment. Slice code untouched. This also corrects the chore report's "zero false positives on any tree" claim — the sweep never met P5's service with the widened patterns.
2. **Dict duplicate key (gate 3 FAIL → clean):** P6 introduced a second `CALENDAR_NOT_FOUND` (SLA calendar) colliding with dev's landed fiscal-calendar entry — TS1117 on en.ts AND bn.ts, present branch-locally on P6 too (latent, surfaced only at union). Fixed by keeping ONE entry with domain-neutral text ("That calendar was not found." / bn equivalent) — the API message wins at runtime via GENERIC_DICT_CODES routing, so no screen copy is lost.

## BLOCKED — the P3 decision (only open item)

`feat/assets-deep-p3-api` @ `85efd67` (ASSETS-deep P3 events depth — custody-as-of, revaluations, disposal handoffs, leases, insurance, register recon; ERP-ASSETS-051/053/055/056/057/058/059; migration `20261130094259_AddAssetsDeepP3` with 6 tables; +8 tests; own smoke section) is:

- **NOT an ancestor of dev-sayeem** (verified `merge-base --is-ancestor`), its entities/tables/tests absent from the merged tree;
- absent from the locked sequence AND from the dry-run (titled "p45-p67"; its migration audit + fresh-chain order cover only P4/P5/P6/P7);
- yet expected by three of the task's own checks: ④b chain `…194254 → **20261130094259** → 094618…`, ⑤.1 "+ P3 8", ⑤.4 "P3/P4/P6 slice sections".

The task's hard rule says structural ambiguity → report BLOCKED, and merging an entire slice branch not in the locked sequence — with a migration that would interleave mid-chain (id `094259` sorts between the P2 tail and P6), four-plus new conflict fronts (ctx/ErrorStatus/dicts/smoke/docs), and a fix-round tip (`85efd67`, "059 recon variance C1 fix round 1") whose re-review status my instructions don't cover — is exactly that. Two ways forward, controller's call:

- **A. P3 joins this union:** dispatch a P3 merge (recommend: merge P3 into dev next, re-run snapshot gate — its migration chains between `194254` and `094618` so no reorder — plus FULL suite (+8 → ~511), guard, tsc/build, and the live smoke with its P3 section). Everything from this union stays; only dev-sayeem (local, unpushed) gains commits.
- **B. P3 lands separately later:** accept this union as-is, amend the gate expectations (chain without `094259`, suite 503, smoke sections P4/P6 only), and push dev-sayeem `9b7aa7c`.

## Shas

| Artifact | Sha |
|---|---|
| dev-sayeem local final | `9b7aa7c` (docs prep `50f0765` → guard merge `2fb03fb` → pair-1 merge `287d0f9` → pair-2 merge `e7a86b6` → union fixes `9b7aa7c`) |
| feat/assets-deep-p5-api (pair-1 result) | `2dfaf47` — **pushed** |
| feat/assets-deep-p7-api (pair-2 result) | `4e2ae83` — **pushed** |
| dev-sayeem on origin | still `4ca45cf` (untouched — push withheld) |

## ADDENDUM — controller ruled option (A); P3 merged; LANDED + PUSHED (2026-12-01)

P3 merge `8cae2e5` (on top of the ruling-note commit `b19a9ff`): 9 conflicts, all keep-both — ErrorStatus (P3's `LEASE_MEASUREMENT_UNSUPPORTED` 400), ServiceCollectionExtensions (3 registrations), ErpDbContext doc-prefix list (P3's `arv/adh/adhe/ale/aip/arr` joined the merged run), snapshot (only LastMigrationId conflicted — P3's table hunks auto-merged; kept `20261130185112_AddAssetsDeepP7`), AssetsRequests + Models (P3 DTO/model blocks), smoke (P3 section), progress.md (add/add: HEAD's repo ledger + P3's branch-local stub, preserved under a `---` separator). All 6 P3 tables ctx=1/snap=1/migration=1; chain now exactly `20261129194254 → 20261130094259 → 20261130094618 → 20261130094850 → 20261130104122 → 20261130185112`; has-pending CLEAN (no pins anywhere in the whole union).

Re-gates: FULL sequential **512/512** (503 + P3's 9); guard **487 en+bn**; tsc **0**; web build green; fresh-chain P3 9/9 → P4 14/14. (Two suite runs were reaped by the harness under system memory pressure mid-union — not command failures; the green run completed.)

LIVE smoke (port 5101, throwaway DBs only, never 5000/5433, nothing dropped):
- DB `erp_union_final_1796072123`: **2 FAILs** — P6 smoke's WO completion 409 `WO_COMPLETION_BLOCKED` + summary cascade. Root cause: P7's F-2 acceptance gate (evidenceRef must reference a real row) never reached the smoke script — only the pinned fixture was amended (`e462abe`).
- DB `erp_union_final_1796072927`: **23 FAILs**, one root cause — fixtures stamped local date (2026-12-01, UTC+8) while the API resolves tax points/period coverage in UTC (2026-11-30): `TAX_CODE_NOT_EFFECTIVE` + empty period picks cascading through workpapers/GL-recon/AP/actuals. The script last ran green when local==UTC date.
- Fixes `6e62dc8`: smoke now captures a REAL acceptance-evidence row before closure (mirrors the amended fixture) and all fixture dates run `date -u`.
- DB `erp_union_final_1796073178`: **276 PASS / 0 FAIL**, all 17 sections incl. P3/P4/P6.

Landing row appended to docs/06_Plan.md; ledger updated; **dev-sayeem pushed at `d2f1cc3`** (head chain: 50f0765 → 2fb03fb → 287d0f9 → e7a86b6 → 9b7aa7c → 431f013 → b19a9ff → 8cae2e5 → 6e62dc8 → d2f1cc3). main untouched.
