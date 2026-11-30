# ASSETS-deep P3 — API report (feat/assets-deep-p3-api)

Branch: `feat/assets-deep-p3-api` (worktree `_p3-api-scratch`, based on `9028fc9`)
Scope: P3 API ONLY — ERP-ASSETS 051*ext, 053*ext, 055*ext, 056*ext, 057, 058, 059.
Commits: `100a6c0` (RED, witnessed) + feat commit (see log). Pushed to origin after each milestone.

## State — what landed

New routes (all additive; landed routes only got the 055-ext request fields):

| Route | Card | Notes |
|---|---|---|
| `GET /api/v1/assets/{id}/custody-as-of?date=` | 051 AC3 | walks `asset_events` transfers ≤ date; basis `event-history` / `pre-history` / `register`; missing date → 400 |
| `POST /api/v1/assets/{id}/revaluations` | 053 | evidence-gated (AC1), preview carried `prior + adjustment = resulting` + journal candidate; linked corrections (`reversalOfRevaluationId`) must pair the target exactly, one correction per target |
| `GET /api/v1/assets/{id}/revaluations` | 053 | list (drill-down aid) |
| `POST /api/v1/assets/{id}/revaluations/{rid}/approvals` | 053 | maker-checker, `FinanceGuards.EnsurePeriodOpen`, balanced journal in ONE SaveChanges; up: Dr 1600/Cr 1700, down: Dr 6600/Cr 1500; reversal mirrors the target's pair; register effect corporate-basis books only (042 AC2); posted immutable (2nd approval → 409) |
| `POST /api/v1/asset-disposal-handoffs` | 056 AC1 | replay-safe by UNIQUE (tenant, entity, external_transaction_id); payload hash + correlation id retained; replay → 200 same handoff |
| `GET /api/v1/asset-disposal-handoffs` | 056 | list w/ settlement-pending |
| `GET /api/v1/asset-disposal-handoffs/exceptions` | 056 AC2 | visible queue; UNBALANCED/UNMAPPED candidates land here and post NOTHING |
| `POST /api/v1/asset-disposal-handoffs/{hid}/receipts` | 056 edge | later receipt links to the existing disposal, no repost; clears the 055-ext flag |
| `POST /api/v1/asset-leases` | 057 AC2 | validates contract/asset/book/effective date/source version; `leaseLiability`/`leaseTermMonths` in the payload → 400 `LEASE_MEASUREMENT_UNSUPPORTED` (AC3) |
| `GET /api/v1/assets/{id}/lease` | 057 AC1 | `ownershipStatus` Owned/Leased + contract ref |
| `POST /api/v1/asset-insurance-policies` | 058 AC3 | append-only effective-dated rows; prior rows keep values + evidence |
| `GET /api/v1/assets/{id}/insurance` | 058 AC1/AC2 | `measures.insuranceValue` vs `measures.carryingValue` (distinct labels); per-policy `coverageState` Active/Expiring/Expired with configurable notice window (default 30d) |
| `POST /api/v1/asset-register-reconciliations` | 059 AC1/AC2 | register-minus-ledger variance (register Cost/Accum vs posted-journal 1600/1500 balances), per-asset + per-journal drilldown snapshot stored; unposted/rejected/out-of-balance counts separate |
| `GET /api/v1/asset-register-reconciliations/{id}` | 059 AC1 | report + stored drilldown |
| `POST /api/v1/asset-register-reconciliations/{id}/sign-offs` | 059 AC3/edge | preparer ≠ reviewer; variance ≠ 0 → 409 `REGISTER_RECON_OUT_OF_BALANCE`; GL period not Closed → 409 `GL_PERIOD_NOT_FINAL` (provisional label); completion stores reviewer/at/snapshot id |

Landed-surface extension (055 ext, additive fields only — landed responses unchanged except the
disposal preview gaining two keys): `DisposeAssetRequest` gains optional `retiredOn` + `proceedsEstimated`;
`retiredOn` before the available-for-use date → 400, inside a SoftClosed/Closed period → 409 `PERIOD_LOCKED`;
estimate path sets `fixed_assets.settlement_pending` (cleared by the receipt link).

Tables: `asset_revaluations` (arv), `asset_disposal_handoffs` (adh), `asset_disposal_handoff_exceptions` (adhe),
`asset_leases` (ale), `asset_insurance_policies` (aip), `asset_register_reconciliations` (arr) — prefixes
grep-verified free; one additive column `fixed_assets.settlement_pending` (bool NOT NULL default false).
Migration `20261130094259_AddAssetsDeepP3` chained after `20261129194254_AddAssetsDeepP2`; Designer +
snapshot agree (`has-pending-model-changes` clean).

## Gates

| Gate | Result |
|---|---|
| RED witnessed | 8/8 failed (404s on the new routes) before the feat commit — output in the RED commit body |
| Filtered P3 class | 8/8 green (final build) |
| FULL sequential suite | `dotnet test -e RunConfiguration.DisableParallelization=true` → **passed: 458, failed: 0** (baseline 450 + 8 new) |
| Error-code guard | `node scripts/check-error-codes.mjs` → OK, 407 codes |
| Dict keys | 6 new codes keyed en+bn (REVALUATION_NOT_FOUND, DISPOSAL_HANDOFF_NOT_FOUND, REGISTER_RECON_NOT_FOUND, GL_PERIOD_NOT_FINAL, REGISTER_RECON_OUT_OF_BALANCE, LEASE_MEASUREMENT_UNSUPPORTED); both dict files type-check (standalone `tsc --noEmit`) |
| tsc (apps/web) | full `tsc --noEmit` NOT run in this worktree (no node_modules); the only web change is the two dict files above |
| Fresh chain | `dotnet ef database update` on throwaway `erp_p3api_<epoch>` → exit 0 |
| Smoke | ASSETS-P3 block appended to `scripts/verify-all-features.sh` (section-scoped, happy path + one negative per gate); `bash -n` clean |

## Rulings & house rules honored

- API-FIRST: zero functional web changes; the only `apps/web` edits are the two guard-required dict files.
- FinanceGuards on the revaluation approval (journal-writing path); journal + register effect + approval
  stamp in ONE SaveChanges; Z_-suffixed closed-period test proves `PERIOD_LOCKED`.
- Maker-checker everywhere via status/EF-concurrency tokens (revaluation Status, recon Status);
  approver ≠ preparer; U-016 sweep test pins 403 on all approve/sign-off gates.
- Tenant + entity scope on every new query (repo-scoped queries off EntityContext); global filters intact.
- Idempotency-Key honored on all new POSTs; handoff replay additionally keyed by the external transaction id.
- §5 partition respected: new files only (`AssetEventsDeep*`, `AssetRegisterRecon*`,
  `AssetRegisterReconciliationsController` per the named-file list); landed `AssetsController`/`AssetService`
  touched additively only (disposal request fields + two preview keys).

## Permissions

No new permissions needed — P3 rides the landed `assets:read`/`assets:write`/`assets:approve` superset
(R-ASSETS / R-ASSETS2 already shipped by P2's U-016/R-ASSETS2 seed). Nothing owed to the P6 seed union.

## Concerns / deferred (for the controller)

1. **055-ext retirement date is validation + audit only** — the disposal event/journal still post at approval
   time (the landed `AssetEvent` model has no effective-date column; reshaping `asset_events` is forbidden by §5).
   The bounds live in validation + the audit trail + preview.
2. **Revaluation register effect is corporate-book-only** — tax-book revaluations post the journal but do not
   touch register columns (042 AC2 book isolation). A tax-basis "book value" projection is a later concern.
3. **Reversal convention** — a linked correction mirrors the target's ORIGINAL account pair (surplus
   reversal credits back through 1700/1600), not the impairment-style 6600/1500 pair; carrying value is
   restored exactly (test-pinned).
4. **059 ledger side scans ALL posted journals of the entity** (control-account balances), not a
   period-filtered slice — the pilot has no per-period journal partition; the period drives the
   provisional/final gate and the label only. Drill-down rows carry journal refs for investigation.
   The scan is also ENTITY-level, not book-level (fix-round I1, controller ruling): journals carry no
   book dimension, and tax-book depreciation/impairment journals post to the same 1500 for BOTH bases
   (042 AC2 isolates only the register columns), so a tax run would blur a corporate recon. Valid
   exactly while no tax-book depreciation has run; book-level recon defers to a follow-up increment
   that adds a journal book dimension — a FINANCE-owned schema change out of ASSETS' hands (§5).
5. **Insurance notice window** is a per-call `noticeWindowDays` query param (default 30), not a stored
   tenant setting ("configured notice windows" as data is a future phase if wanted).
6. **Custodian** = the accountable actor (`ActorId`) of the last transfer ≤ date — the landed model has no
   dedicated custodian field on transfers.
7. **Handoff replay race**: a concurrent duplicate external id answers 409 with a retry hint (the
   idempotency transaction is aborted after 23505 — the follow-up query pattern would 500).
8. Smoke block not executed against a live server this slice (no API host run here) — the block is
   `bash -n` clean and mirrors the green test paths; it runs in the dev-sayeem regression gate.

## Addendum — fix round 1 (coordinator review)

**C1 (land-blocking, fixed).** The 059 variance identity had the 1500 term sign-wrong: depreciation and
impairment journals CREDIT the contra account (AssetService), so summing the ledger side Dr−Cr produced a
negative accumulated magnitude and `(regCost − regAccum) − (ledgerCost − ledgerAccum)` double-counted the
NBV gap (asset 10000 + one 166.67 run → variance −333.34 on a reconciled ledger; sign-off permanently
blocked and the immutable snapshot carried wrong ledgerAccumulated). All original fixtures ran on accum=0,
which is why 8/8 passed with the identity broken. Fix: the ledger 1500 sum flips to Cr−Dr (credit-normal
contra magnitude — the smaller clear change; 1600 stays Dr−Cr). New order-independent pin
`Recon_Variance_With_Depreciated_Register_Stays_Zero` runs a real depreciation cycle between two recons
and asserts registerAccumulated and ledgerAccumulated move by the SAME POSITIVE amount with the variance
untouched (deltas, so pre-existing drift from other tests cancels — class test order is not guaranteed).
Witnessed RED first: `Expected: 166.67 / Actual: -166.67` (commit `661e615`), then the fix commit.

**I1 (book dimension — RULING, no code).** 059 AC1 is recorded as **PARTIAL**: the reconciliation is
ENTITY-level (register rows vs all posted journals of the legal entity), which is valid exactly while no
tax-book depreciation has run — a tax run's journal would enter the same control accounts and blur the
book separation (042 AC2 holds the register columns apart, but the journals carry no book dimension).
Book-level recon defers to a follow-up increment that adds a journal book dimension — a FINANCE-owned
schema change, out of ASSETS' hands per the §5 partition; this slice attempts no schema work. See the
extended concern #4 above.

**Recorded spec gaps (out of brief scope — controller's ledger, no in-slice attempt):**
- **057 edge — lease-import conflict quarantine**: no quarantine/reconciliation surface exists for a
  conflicting lease source payload; the brief's 057 line omits the flow. Recorded for a later increment.
- **053 AC1 — book-level event-type disable**: "event types disabled for the selected book" is
  unimplementable as specified — the landed `AssetBook` model carries no book-level event-type config,
  and creating one is new config outside this slice's file partition. Recorded, not attempted.

**Fix-round gates:** filtered P3 class 9/9 → FULL sequential 459/459 → guard OK (407 codes) →
`has-pending-model-changes` clean (pure arithmetic + test, no model change).
