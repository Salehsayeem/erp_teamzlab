# Fix round 1 report — ASSETS-deep P3 API (C1 + I1)

Branch `feat/assets-deep-p3-api`, base of round: `661e615` (RED). Scope = the P3 review verdict:
C1 (059 variance sign on the 1500 term, mandatory) + I1 (record-only extension of report concern #4).
Minors M1–M4 excluded, untouched, per the verdict.

## C1 — recon variance sign on the ledger 1500 term

**Root cause.** `AssetRegisterReconService.Prepare` summed the ledger side as Dr−Cr for BOTH control
accounts, but depreciation and impairment journals CREDIT 1500 (`AssetService.cs:174/277`,
`AssetEventsDeepService.cs:161`) — accumulated depreciation is a credit-normal contra asset. The ledger
accumulated magnitude therefore came out negative and
`variance = (registerCost − registerAccum) − (ledgerCost − ledgerAccum)` double-counted the NBV gap:
asset cost 10,000 + one 166.67 depreciation run → variance −333.34 on a perfectly reconciled ledger,
permanently blocking `REGISTER_RECON_OUT_OF_BALANCE` sign-off and storing a negative
`ledgerAccumulated` in the immutable snapshot. All original fixtures ran on accum=0, which is why the
slice passed 8/8 with the identity broken.

**Fix** (`apps/api/Services/AssetRegisterReconService.cs`): the per-journal 1500 term flips to
`Sum(l => l.Credit - l.Debit)` — the review's second sanctioned option (1600 stays Dr−Cr; the
subtraction form of the variance is kept). Both accum terms are now positive credit-normal magnitudes,
so the identity reads register NBV vs (1600 debit balance − 1500 contra magnitude). Drill-down
`accum1500Delta` rows carry the same contra sign, documented in comments. No new error code, no model
change.

**Sign-consistency sweep** (every path that touches 1500/1600 — each moves register and ledger in the
SAME direction, so the identity holds beyond the pin test):
- depreciation run: Cr 1500 + register accum += amount (`AssetService.cs:174/182`) ✓
- impairment: Cr 1500 + register accum += amount (`AssetService.cs:277/278`) ✓
- reval down: Cr 1500 + register accum += amount (`AssetEventsDeepService.cs:161/173`) ✓
- reversal of a down reval: Dr 1500 (mirrored pair) + register accum −= amount (`:176`) ✓
- reval up / reversal-of-up: 1600 Dr/Cr vs register Cost ±= amount (`:168/175`) ✓
- disposal: Dr 1500 + Cr 1600 vs register rows exclude `Disposed` (`AssetService.cs:349`) ✓
- capitalization: Dr 1600 vs register Cost += amount ✓

**Pin test** (`Recon_Variance_With_Depreciated_Register_Stays_Zero`): runs a recon, then a REAL
depreciation cycle (`POST /api/v1/assets/depreciation-runs`, asserts `totalAmount > 0`), then a second
recon. DELTA-based and order-independent: registerAccumulated and ledgerAccumulated must each move by
+amount, variance untouched (pre-existing class-DB drift cancels in the deltas). RED witnessed twice:
- committed RED (`661e615`, absolute-assert form): `Expected: 166.67 / Actual: -166.67`
- final delta form without the service fix (verified by stashing the service change):
  `Failed: 1, Passed: 0` — `Actual: -166.67` on the ledgerAccumulated delta assert

## I1 — recorded limitations (no code, per the controller ruling)

`reports/assets-p3-api-report.md` extended:
- **Concern #4** now records the BOOK aspect alongside the period aspect: the recon is ENTITY-level;
  journals carry no book dimension and tax-book 1500 postings enter the same control accounts
  (042 AC2 isolates only register columns), so corporate recon is valid exactly while no tax-book
  depreciation has run. Book-level recon defers to a FINANCE-owned journal book-dimension follow-up
  (§5 partition — not fixable inside ASSETS). 059 AC1 recorded as **PARTIAL**.
- **Recorded spec gaps** added: 057 edge (lease-import conflict quarantine — no quarantine/
  reconciliation surface; omitted from the brief's 057 line) and 053 AC1 (book-level event-type
  disable — unimplementable without new `AssetBook` config outside the slice's file partition).

## Gates (all run in this round, from the worktree root)

| Gate | Command | Result |
|---|---|---|
| Filtered P3 class | `dotnet test apps/api-tests --filter "FullyQualifiedName~AssetsDeepP3"` | **Passed: 9, Failed: 0** (8 prior + 1 pin) |
| Pin RED without fix | stash service change → `--filter ...~Recon_Variance_With_Depreciated_Register_Stays_Zero` | **Failed: 1** (`Actual: -166.67`) → stash popped |
| FULL sequential suite | `dotnet test apps/api-tests -e RunConfiguration.DisableParallelization=true` | **Passed: 459, Failed: 0** (17 m 49 s; 458 prior + 1 pin) |
| Error-code guard | `node scripts/check-error-codes.mjs` | **OK: 407 codes, en+bn** (no new codes) |
| Migration discipline | `cd apps/api && dotnet ef migrations has-pending-model-changes` | **"No changes have been made to the model since the last migration."** |

## Files changed

- `apps/api/Services/AssetRegisterReconService.cs` — the C1 sign fix + comments (Net 3 lines)
- `apps/api-tests/AssetsDeepP3Tests.cs` — pin test reworked to the delta form (RED `661e615` + this round)
- `.superpowers/sdd/06_Plan/reports/assets-p3-api-report.md` — I1 record: concern #4 extension + spec gaps + fix-round addendum
- `.superpowers/sdd/06_Plan/reports/assets-p3-fix1-report.md` — this report

## Self-review

- Fix is the minimal one-line sign flip sanctioned by the review; the alternative (`ledgerCost + ledgerAccum`
  with Dr−Cr) is equivalent — chosen form keeps 1600 untouched and makes the drill-down rows carry the
  account's own normal-balance sign, which is the more truthful snapshot for investigation.
- No callers of the drilldown/assert paths outside the recon service and its tests (grep: `accum1500Delta`
  only in service + tests; `LedgerAccumulated` consumed only by projection/snapshot).
- No new packages, no web files, no migration, no destructive DB commands; worktree-only; branch not merged.
- M1/M2/M3/M4 untouched.
