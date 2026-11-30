# Guard regex widening — evidence report

Branch `chore/guard-regex-widening` @ `bb7a4c7` (worktree `_guard-scratch`, base dev-sayeem `4ca45cf`). Pushed to origin. NOT merged into dev-sayeem.

## Patterns added (scripts/check-error-codes.mjs)

Two lines in the `PATTERNS` array, one comment line each:

1. `/\(\s*[A-Za-z_][\w.]*\s*,\s*(?:null|false|true|[A-Za-z_][\w.]*)\s*,\s*"([A-Z][A-Z0-9_]{2,})"/g`
   — position-3 tuple/argument lists: code after two non-string elements. Covers
   `(null, false, "CODE", …)` (P7 FieldOpsService.cs:414), `(null, null, "CODE", …)` (P6 ApInvoiceService et al.),
   `(ConsumeOutcome.NoBudgetLine, null|line, "CODE", …)` (P4 ProjectCostService.cs:72/83).
2. `/\breturn\s+"([A-Z][A-Z0-9_]{2,})"\s*;/g`
   — bare code return handed to a tuple as a variable: `return "BUDGET_CONCURRENCY";` (P4 ProjectCostService.cs:112).

## Shapes covered / not covered

Covered: code at tuple position 3 (any identifier/enum/null/bool preceders), bare string returns, plus all previously covered shapes.
Not covered (not observed, left out deliberately): code at position 4+, interpolated strings carrying a code *variable*, switch-expression arms (`=> "CODE"` — grepped P7 tree, zero hits).

## Validation

### (a) dev-sayeem run — OK after one true-positive fix
- Baseline (old guard): `OK: 401`.
- Widened guard initially FAILED on a **true pre-existing miss on dev-sayeem itself**:
  `COUNT_ALREADY_CLOSED` emitted at `apps/api/Services/InventoryService.cs:141` as
  `(null, null, "COUNT_ALREADY_CLOSED", …)` (introduced by `9cf1304`, journal-race hardening wave), absent from
  BOTH dicts. Flows to the controller as a top-level error code (InventoryService.cs:103 `guardCode` tuple pass-through).
  This is the exact class of gap the widening targets — evidence it works, not a false positive.
- Fix: added `COUNT_ALREADY_CLOSED` dict keys (en: "The stock count was already closed." / bn: "স্টক গণনা ইতিমধ্যে বন্ধ হয়ে গেছে।").
- Final: `OK: 413` (401 → 413, +12 genuinely-emitted codes newly matched).

### (b) Known misses now caught (scratch script in temp dir, not in repo)
- P4 `_p4-api-scratch`: `BUDGET_EXCEEDED`, `NO_BUDGET_LINE`, `BUDGET_CONCURRENCY` all newly matched. ✓
- P7 `_p7-api-scratch`: `SOURCE_ENTRY_INELIGIBLE` newly matched (FieldOpsService.cs:414). ✓
- P6 `_p6-api-scratch`: fix-round codes (`SERIAL_DUPLICATE` et al.) verified emitted in shapes old+new both catch; widening adds no new P6-specific flags.

### (c) Newly-matched codes per slice tree (list, not pass/fail) + dict presence
Newly matched = caught by widened patterns, invisible to old ones.

- dev-sayeem (`_guard-scratch`): ASSET_EVENT_NOT_FOUND, COUNT_ALREADY_CLOSED, COUNT_CLOSE_ERROR, COUNT_NOT_FOUND, CREDENTIAL_REQUIRED, HEADCOUNT_EXCEEDED, ITEM_NOT_FOUND, OVER_RECEIVE, QUOTE_EXPIRED, RECEIPT_ERROR, SHIPMENT_ERROR, SO_HELD — all had dict keys except COUNT_ALREADY_CLOSED (fixed in this commit).
- P4 tree: same 12 + BUDGET_CONCURRENCY, BUDGET_EXCEEDED, NO_BUDGET_LINE — all in P4's dicts; COUNT_ALREADY_CLOSED absent (inherited dev-sayeem baseline gap, fixed when this merges).
- P6 tree: same 12 — all in P6's dicts except COUNT_ALREADY_CLOSED (same inherited gap).
- P7 tree: same 12 + SOURCE_ENTRY_INELIGIBLE — expected absent from P7's dicts (that is P7's own pending fix round); everything else present.

No false positives on any tree: every newly-matched literal is a genuinely emitted error code; all dict absences are either the inherited baseline gap or the owning slice's pending fix.

## Files touched
- `scripts/check-error-codes.mjs` (+5 lines: 2 patterns, 2 comment lines, comment-block extension)
- `apps/web/lib/i18n/en.ts`, `apps/web/lib/i18n/bn.ts` (+1 key each)

## Note for the union stage
The COUNT_ALREADY_CLOSED dict fix must reach dev-sayeem with (or before) this branch, or every tree based on current dev-sayeem will fail the widened guard on that one code.
