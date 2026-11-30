# ASSETS-deep P5-API implementation report — project billing & revenue handoff (015/016/017/020)

Branch `feat/assets-deep-p5-api` (worktree `_p5-api-scratch`, base 7758b77 = P4-API tail), API-first
wave per the brief ADDENDUM. Resumed a dead implementer's session: the RED commit `19fe4bb` was
already landed (its commit body witnesses the failing run) and an uncommitted implementation WIP
existed across apps/api. This session surveyed the WIP, verified it against the brief + house rules,
fixed two gaps, ran all gates, and landed the feat commit.

## Q-A3 partition honored

ASSETS prepares **candidates and lineage only** — no invoice document, no journal, no FinanceGuards
period lock (preparation rows, not postings). The invoice DOCUMENT stays FINANCE/SALES-owned. The
billing request and revrec batch rows are interface payloads.

## Per-card implementation

### 015 — milestones + billing requests (`project_milestones` pms, `project_billing_requests` pbr)
- `POST /projects/{id}/milestones` — amount XOR percentage required, percentage 0–100, contract
  percentage total validated per (project, contract version): committed + new > 100 → 400
  `MILESTONE_PERCENTAGE_TOTAL_INVALID`; separate contract versions have independent budgets.
- Evidence (`.../evidence`) + maker-checked approval (`.../approvals`, creator cannot self-approve →
  409 `APPROVAL_MAKER_CHECKER`; milestone Status is an EF concurrency token, stale double-approve →
  409 `MILESTONE_STATE_ERROR`) → `InvoiceEligible`. Eligibility = evidence **and** approval; billing
  request on a non-eligible milestone → 409 `MILESTONE_NOT_INVOICE_ELIGIBLE`.
- `.../billing-requests` — at most once per milestone × contract version, enforced by a unique index
  (tenant, entity, milestone, contractVersion) with a PostgresException narrow-catch → 409
  `BILLING_REQUEST_EXISTS`. Amount = milestone amount, else percentage × project budget.
- Evidence revocation (`.../evidence/revocations`, projects:approve + reason) flips the milestone to
  `EvidenceRevoked` and NEVER deletes a released billing request — the request survives on the
  milestone view for the correction workflow (pinned by test).

### 016 — rate cards + T&M billing runs (`project_rate_cards` prc, `tm_billing_runs` tbr, `tm_charge_lines` tcl)
- `POST .../rate-cards` — effective-dated per (contract, role); must price in the project currency
  (cross-currency card = configuration error, fail-closed).
- Resolution by contract/role/service date; the worker's Employment `CategoryCode` is the billing
  role (Q-A4 seam). **Missing rate blocks the whole run** → 404 `RATE_MISSING` (FX_RATE_MISSING
  precedent, fail-closed — nothing partial is stored). **Ambiguity rejects**: cards matching on the
  top precedence tier with differing rates → 409 `RATE_AMBIGUOUS` (house ruling recorded below).
- Billing run (`POST .../tm-billing-runs`): selects billable time with `ApprovedHours` (never entered
  hours — P4 carry-over) and billable expenses in the window; rates resolved for ALL candidates
  BEFORE any write; then the cap is applied in date order — partial quantity floors to 0.01h for
  time lines, the uncharged remainder is reason-coded `CAP_EXHAUSTED`, balance = cap − applied
  reported on the run. Every charge line links `sourceType/sourceId` + `rateCardId` + rate; the
  unique index (tenant, entity, project, sourceType, sourceId) makes a source row chargeable at most
  once across runs — a re-run excludes the row with `ALREADY_CHARGED` (never 409s the whole run).
  Expense lines recover at their booked functional amount (the expense's own fx lineage rides the
  source row; no rate card applies). Run + lines commit in ONE SaveChanges.

### 017 — revrec exports (`revrec_batches` rrb)
- `POST .../revrec-exports` with client `batchKey` = the idempotent replay handle (unique index
  tenant/entity/project/batchKey); replay returns the SAME batch id and the SAME acknowledged event
  ids (events persisted as JSON with minted-once `{batchId}-E{n}` ids). Controller returns 200 on
  replay, 201 on first issue.
- Every event carries projectId, contractVersion, eventDate, amount, currency, measureInputs
  (amount/percentage/dueRule for milestones; quantity/rate/hours for charges), sourceType/sourceId
  and lineage (milestoneId+evidenceRef; chargeLineId+sourceId+rateCardId+sourceFxRateRef).
- Exclusions are machine-readable: `EVIDENCE_MISSING`, `APPROVAL_MISSING`, `EVIDENCE_REVOKED`,
  `TIME_NOT_APPROVED` (unapproved billable time in the window), and `MEASURE_INPUT_MISSING` — a
  percentage-only milestone against zero contract value has no measurable amount and is returned
  unprocessable, never derived into an accounting conclusion.

### 020 — currency conversions + basis report (`project_currency_conversions` pcc)
- `POST .../currency-conversions` — cross-currency pairs must exist active in the currency master and
  resolve through the landed FINANCE `IFxRateResolver` (Spot, exactly-one-or-block — same consumption
  pattern as P4 expenses; no fallback). Rows carry sourceAmount/sourceCurrency/targetAmount/
  targetCurrency + `rateRef` (fx rate id) + `rateDate` (020 AC1). Same-currency conversions book
  1:1 with null rate ref.
- `POST .../currency-conversions/{id}/revaluations` — resolves the CURRENT rate and writes a NEW
  linked record (`revaluationOfId`, reason Revaluation, or Restatement when the payload says so);
  the originally booked conversion is never overwritten (pinned by test: list shows both rows,
  original untouched).
- `GET .../currency-basis-report?basis=` — reconciles conversions + functional-currency expenses per
  selected basis: each row re-multiplies source × stored rate and flags `reconciled=false` on drift;
  `targetTotal` = Σ rows (test pins 11000 + 250 = 11250 with every row reconciled).

## Permissions (brief §3)
Preparation writes gate on `pmb:write` (milestones, rate cards, T&M runs, revrec exports, currency
conversions); approval-class endpoints (milestone approvals, evidence revocations) gate on
`projects:approve` with maker-checker inside the service; all reads gate on `projects:read`.
The R-ASSETS/R-ASSETS2 seed columns from P1 already cover this — NO seed union. Tenant + legal-entity
scoping on every query (claims-derived EntityContext), routes all under `/api/v1/projects/{id}/…`.
Create routes honor Idempotency-Key via `Idem.Wrap`.

## Migration `20261130104122_AddAssetsDeepP5`
Chains after the P4 tail `20261130094850_AddAssetsDeepP4`. 6 tables + additive `billable` column on
`project_time_entries` + doc_ sequences pms/pbr/prc/tbr/tcl/rrb/pcc. Prefix grep-verified: only
ErpDbContext + ProjectBillingService reference them; `tcl` used (NOT `tmc` — MFG counters untouched);
`tbr` added for `tm_billing_runs` (the brief's 6-prefix list didn't cover the run header table).
Indexes: FK + frequent-query columns; unique on billing-request (milestone, contractVersion),
charge-line source identity, batch key. Milestone Status is the concurrency token.

## The `billable` column move (P4 echo → persisted)
P4 echoed `billable` response-only; 016's run selects billable lines, so the flag now persists on
`project_time_entries` (default false on existing rows = exclude-nonbillable, the safe default).
`CreateTimeEntryRequest.Billable` already existed. P4 sibling suite re-run after the change: 13/13.

## TDD evidence
- RED: commit `19fe4bb` "test(api): ASSETS-deep P5 RED — project billing & revenue handoff suite"
  (commit body witnesses the failing run — every gate 404 pre-landing).
- GREEN (this session):
  - `dotnet test --filter "FullyQualifiedName~AssetsDeepP5"` → **11/11 passed** (0 failed, 15s).
  - Sibling regression `~AssetsDeepP4` → **13/13 passed** (guards the billable-column move).
  - FULL sequential suite → **474/474 passed** exit 0 (17m48s; baseline 463 + 11 new; covers every
    other suite the shared DbContext touches).
  - `node scripts/check-error-codes.mjs` → OK: 429 emitted codes all have errors.* keys in en + bn.
  - `dotnet ef migrations has-pending-model-changes` → clean.

## Files changed (feat commit)
- `apps/api/Models/Assets.cs` — 7 new records/enums + Billable on ProjectTimeEntry.
- `apps/api/Data/ErpDbContext.cs` — 7 DbSets, table/index/FK/concurrency config, doc_ sequences.
- `apps/api/Dtos/AssetsRequests.cs` — 8 request records.
- `apps/api/Interfaces/IProjectBilling.cs`, `apps/api/Services/ProjectBillingService.cs` (new) —
  the service; `apps/api/Controllers/ProjectBillingController.cs` (new) — thin gate + envelope.
- `apps/api/Services/ProjectTimesheetService.cs` — persists Billable on create (1-line).
- `apps/api/Services/ServiceCollectionExtensions.cs` — DI registration.
- `apps/api/Common/ErrorStatus.cs` — `MILESTONE_PERCENTAGE_TOTAL_INVALID` → 400,
  `RATE_MISSING` → 404 (explicit, missing-ref-data; rest land on house defaults).
- `apps/api/Migrations/*AddAssetsDeepP5*` + snapshot.
- `apps/api-tests/AssetsDeepP5Tests.cs` — GREEN-phase fixture fixes only (double `Json(res)` read
  collapsed; conversions test moved to unique fx dates so the exactly-one-or-block resolver never
  collides across tests sharing the class throwaway DB). RED commit history intact.
- `apps/web/lib/i18n/en.ts` + `bn.ts` — 9 new codes each: BILLING_REQUEST_EXISTS,
  CONVERSION_NOT_FOUND, MILESTONE_NOT_FOUND, MILESTONE_NOT_INVOICE_ELIGIBLE,
  MILESTONE_PERCENTAGE_TOTAL_INVALID, MILESTONE_STATE_ERROR, RATE_AMBIGUOUS, RATE_MISSING,
  BATCH_NOT_FOUND. (The session fix: MILESTONE_NOT_FOUND + BATCH_NOT_FOUND were emitted as literal
  tuples but missing from the dicts — the guard would have failed; added before commit.)

## Rulings recorded
1. **Ambiguous rate cards** (016 edge, house reading per task): ambiguity is evaluated on the TOP
   precedence tier only — same-tier cards with differing rates on one service date → 409
   `RATE_AMBIGUOUS`; lower-precedence cards never block; equal-rate duplicates are harmless.
2. **Expense charge lines** bill at booked functional amount — rate cards are labor-only (016 says
   "source time/expense + rate version"; expenses carry their own fx lineage, and a rate card maps
   roles, not expense categories).
3. **Percentage-only milestones** may still issue a billing request (amount = % × budget, 0 when the
   budget is 0), but the revrec export excludes them with `MEASURE_INPUT_MISSING` rather than
   deriving an accounting conclusion (017 edge, test-pinned).
4. **`tbr`** prefix for `tm_billing_runs` (brief listed 6 prefixes; the run header needed its own).
5. **Billable default**: existing time rows read billable=false after the column add — the safe
   default is exclusion from billing, not accidental charging.

## Self-review residuals (accepted, low risk)
- `RecordEvidence`/`RevokeEvidence` don't catch `DbUpdateConcurrencyException` the way
  `ApproveMilestone` does — a concurrent approval+revoke race surfaces via the centralized exception
  middleware instead of a typed 409. Admin-only paths, not test-pinned; noted for the fix-round
  sweep if review flags it.
- List endpoints (milestones/rate cards/conversions/runs) return [] for an unknown project id rather
  than 404 — matches the P4 list-endpoint pattern; no cross-tenant exposure (tenant filter always
  applied).
- Cap partial-fill floors to 0.01h quantities for time lines only; expense lines under an exhausted
  cap are excluded whole (no fractional-money partial).

## Commits
1. `test(api): ASSETS-deep P5 RED — …` (existing `19fe4bb`, untouched).
2. `feat(api): ASSETS-deep P5 — project billing & revenue handoff (milestones/rate-cards/tm-runs/revrec/currency-basis)`.
3. `docs: ASSETS-deep P5-API ledger line + impl report`.
