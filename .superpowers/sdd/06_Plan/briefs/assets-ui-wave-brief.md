# Brief — ASSETS-deep UI wave (P3–P7 screens, page-by-page)

> Execution model (owner, 2026-11-30, brief ADDENDUM): APIs P3–P7 land first, then UI is built **page by page** —
> per page: build → route check (both locales render, reachable from sidebar) → design/UX confirm
> (design-taste-frontend + web-design-guidelines + browser proof) → next page.
> Sources: `briefs/assets-deep-brief-draft.md` §1/§4 + slice sections; review files `reviews/assets-p{3,4,6}-api-review.md`;
> impl reports `reports/assets-p{5,7}-impl-report.md`; route/permission truth grepped from the slice worktree
> controllers (`_p3/_p4/_p5/_p6/_p7-api-scratch/apps/api/Controllers`) on 2026-12-01. Read-only brief.
>
> **Branch gate for the wave start:** all P3–P7 API branches (including fix rounds) must be merged through the
> dev-sayeem regression before page 1 of this brief starts. Two review Criticals were open at write time —
> P3 C1 (recon variance sign) and P6 C1 (escalation evaluate-once) — see §5; **both must be fixed in the union
> before the pages that display their data are built** (reconciliation, service queue/case).

## 0. Conventions every page inherits (do not reinvent)

- Routes under `apps/web/app/[locale]/assets/**`; services in `apps/web/lib/services/assets.ts` (additive only);
  dict under top-level `assets:` namespace (subnamespaces per §4); sidebar group `nav.groups.assets` in
  `components/app-sidebar.tsx` (currently 4 items — see §5 sidebar note).
- Four states explicit everywhere (uikit Skeleton / EmptyState / ErrorState / Success). Loading = Skeleton on
  first fetch via `services/assets.ts`; empty = page-specific `empty` copy (never the load-failed sentence —
  register-form lesson N1); error = ErrorState + Retry (failed fetch) or inline envelope-error banner (failed
  action); success = data + success banner after mutations.
- Action errors: envelope `error.code` → `errors.<CODE>` dict key (en+bn both landed, guard-checked) → friendly
  message; unmapped codes route through GENERIC_DICT_CODES; raw enum leaks dict-routed with closed-set
  exact-match fallback (union-fix precedent).
- Money `fmtMoney`, numbers `fmtNumber`, dates `fmtDay` (UTC-stable) — landed in the carry-web wave.
- Every binding action (approve, sign-off, release, waiver, run, reconcile, dispose, export) behind a Confirm
  Modal naming the record id + outcome body; approval flows keyboard-completable, errors programmatically
  associated (064 AC1/2).
- Maker-checker render rule: propose → status `Pending` + "pending checker approval" (never auto-approve);
  Approve affordance visible only to the approve-permission holder (`hooks/usePermissions`); 403 FORBIDDEN and
  409 `APPROVAL_MAKER_CHECKER` / `*_STATE_ERROR` render as friendly errors (§5).
- Roles: U-005 (R-ASSETS, full 12-perm superset) and U-016 (R-ASSETS2, maker-only — no approve/release/waiver,
  no `pmb:write`). Every page is exercised for both roles before it is called done.

## 1. Screen inventory (18 pages: 5 landed + 13 new)

Permissions shorthand: `a:r/w/ap` = assets:read/write/approve · `p:r/w/ap` = projects:read/write/approve ·
`c:r/w/ap` = cases:read/write/approve · `s:w/ap` = swo:write/approve · `pmb` = pmb:write.
All paths below are relative to `/api/v1` (envelope `{success, data|error}` everywhere).

### Batch 0 — LANDED (P1+P2 web; owed the per-page route+UX/browser pass per ADDENDUM item 3)

| # | Route | Title en (suggested bn) | Endpoints consumed | Perm | Notes |
|---|---|---|---|---|---|
| 1 | `assets/register` | Fixed-asset register (স্থায়ী সম্পদ রেজিস্টার) | GET `assets` · POST `assets` | a:r / a:w | Reference list page |
| 2 | `assets/register/[id]` | Asset detail (সম্পদের বিবরণ) | GET `assets/{id}` · GET `assets/{id}/schedules?book=` · GET/POST `assets/{id}/life-reassessments` + `/{id}/approvals` · POST `assets/{id}/tax-profiles` · POST `assets/{id}/capitalizations` + `/{capEventId}/approvals` · POST `assets/{id}/transfers|impairments` + impair approvals · POST `assets/{id}/disposals` + disposal approvals · GET/POST `assets/{id}/components` · GET `assets/{id}/timeline` · POST `assets/{id}/timeline-links` + `/{linkId}/unlinks` (P2) | a:r; writes a:w; approvals a:ap | Reference detail page (books tabs, timeline, modals, maker-checker). **P3 adds 4 panels — see row 6b** |
| 3 | `assets/depreciation` | Depreciation runs (অবচয় রান) | GET/POST `assets/depreciation-runs` (`book` param; null = corporate default) | a:r / a:ap | Per-book run board, replay note, book badges |
| 4 | `assets/books` | Books & policies (বই ও নীতিমালা) | GET/POST `asset-books` · POST `asset-books/{id}/policies` | a:r / a:ap | Effective-dated policy editor |
| 5 | `assets/counts` | Count campaigns (সম্পদ গণনা) | GET/POST `asset-count-campaigns` · GET `{id}` · POST `{id}/scans` · POST `{id}/reconciliations` + `/reconciliations/approvals` | a:r / a:w / a:ap (approval) | Campaign → scan sheet → variance → maker-checked approval |

### New pages

| # | Route (suggested) | Title en (suggested bn) | §1 title | Slice | Endpoints consumed | Perm (write / approve / read) |
|---|---|---|---|---|---|---|
| 6 | `assets/reconciliation` | Register reconciliation (রেজিস্টার পুনর্মিলন) | 17 (059) | P3 | POST `asset-register-reconciliations` · GET `asset-register-reconciliations/{id}` · POST `…/{id}/sign-offs` | a:w / a:ap (service-level gate, preparer ≠ reviewer) / a:r |
| 6b | `assets/reconciliation` — disposal-handoff panel (same page, second section) | Disposal handoffs & exceptions (নিষ্ক্রিয়করণ হস্তান্তর) | 16/17 (056) | P3 | GET/POST `asset-disposal-handoffs` · GET `asset-disposal-handoffs/exceptions` · POST `…/{handoffId}/receipts` | a:w / — / a:r |
| 6c | `assets/register/[id]` — P3 panels (revaluation modal, custody-as-of query, lease + insurance panels) | — | 16/17 (051/053/057/058) | P3 | GET `assets/{id}/custody-as-of?date=` · GET/POST `assets/{id}/revaluations` + POST `…/{revaluationId}/approvals` · GET `assets/{id}/lease` + POST `asset-leases` · GET `assets/{id}/insurance` + POST `asset-insurance-policies` | a:r / a:ap (reval approval, service-level maker-checker) / a:w for lease+insurance POSTs |
| 7 | `assets/projects` | Projects (প্রকল্প) | 1, 6 | P4 | GET/POST `projects` · POST `projects/{id}/status` · POST `projects/{id}/closure` · GET/POST `projects/{id}/closure-waivers` · POST `projects/{id}/reopen` · POST `projects/{id}/tasks` + `/{taskId}/completion` | p:w / p:ap (closure, waiver, reopen) / p:r |
| 8 | `assets/projects/[id]` | Project detail (প্রকল্পের বিবরণ) | 2, 3, 6 | P4 | GET/POST `{id}/wbs-groups` + POST `…/{groupId}/reclassifications` · GET `{id}/baselines` + GET `…/variance` + POST `baselines` + `/{baselineId}/approvals` · GET/POST `{id}/budget-lines` · GET/POST `{id}/commitments` + `/{cid}/amendments|releases|approvals` · GET/POST `{id}/actuals` + `/{aid}/reversals|approvals` · GET/POST `{id}/change-requests` + `/{crid}/approvals|rejections` | p:r / p:ap (baseline, budget-override, CR decisions) / p:w |
| 9 | `assets/projects/teams` | Project teams & time (প্রকল্প দল ও সময়) | 4 | P4 | GET/POST `{id}/assignments` · GET/POST `{id}/time-entries` + `/{entryId}/adjustments` · GET/POST `{id}/timesheets` + `/{tid}/submissions|approvals|returns` · GET/POST `{id}/expenses` | p:w / p:ap (sheet approval, self-approval blocked) / p:r |
| 10 | `assets/projects/billing` | Project billing & revenue (প্রকল্প বিলিং ও রেভিনিউ) | 5 | P5 | GET/POST `{id}/milestones` + POST `…/{mid}/evidence` + `…/evidence/revocations` + `…/{mid}/approvals` + `…/{mid}/billing-requests` · GET/POST `{id}/rate-cards` · GET/POST `{id}/tm-billing-runs` · POST `{id}/revrec-exports` + GET `…/revrec-exports/{batchId}` · GET/POST `{id}/currency-conversions` + POST `…/{conversionId}/revaluations` · GET `{id}/currency-basis-report?basis=` | pmb / p:ap (milestone approval, evidence revocation) / p:r |
| 11 | `assets/service` | Service case queue (সার্ভিস কেস কিউ) | 9 | P6 (+T4) | GET/POST `service-cases` · GET `service-cases/{id}` (woSummary, SLA) · POST `…/assignment|transitions|resolution` · POST `service-cases/{caseId}/pauses|resumes` · POST `service-cases/{caseId}/escalations` · GET/POST `service-cases/{id}/notes` · GET `service-cases/{id}/notifications` | c:w / c:ap (escalations) / c:r |
| 12 | `assets/service/[id]` — **flagged §4 addition** (case detail; the operations above need a case context) | Case detail (কেসের বিবরণ) | 9 (023/024/026/027/034/037) | P6 | same endpoints as row 11 + POST `~/api/v1/service-case-notes/{noteId}/visibility` · GET `~/api/v1/service-case-notes/{noteId}/attachment` (checksum-only, 066 minimal) | c:w / c:ap (escalate, visibility flip) / c:r |
| 13 | `assets/service/catalog` | Service catalog & installed base (সার্ভিস ক্যাটালগ ও ইনস্টলড বেস) | 7, 8 | P6 | GET/POST `service-offerings` + GET `service-offerings/resolve` + POST `…/{id}/retirements` · POST `installed-base-assets` · GET `installed-base-assets/{id}` + POST `…/{id}/status-changes` · POST `service-taxonomy-codes` + `…/{id}/retirements` · POST `sla-calendars` + POST `sla-calendars/{id}/instances` | a:w / — / c:r |
| 14 | `assets/service/entitlements` | Entitlements (কভারেজ নির্ধারণ) | 7 (025) | P6 | POST `entitlement-rules` · POST `entitlement-determinations` | a:w (rules) / c:w (determinations) · **no GET exists for rules or results — UI renders the POST response; read-gap flagged in §5** |
| 15 | `assets/service/work-orders` | Dispatch board & work orders (ডিসপ্যাচ বোর্ড ও ওয়ার্ক অর্ডার) | 10 | P6 | GET/POST `work-orders` (`?caseId=` filter; `?caseId=PM` for PM WOs) · POST `technician-profiles` · POST `technician-assignments` + POST `…/{id}/reschedules` | s:w / s:ap (completions) / c:r |
| 16 | `assets/service/work-orders/[id]` — **flagged §4 addition** (WO detail; the technician loop rides `{id}` subroutes) | Work order detail (ওয়ার্ক অর্ডারের বিবরণ) | 10, 11 | P6/P7 | POST `work-orders/{id}/completions` · GET/POST `…/{id}/part-reservations` · POST `…/part-issues|part-returns` · POST `…/labor` + `…/labor/{lineId}/approvals` · POST `…/expenses` + `…/expenses/{lineId}/approvals` · POST/GET `…/{id}/charge-candidates` · POST `…/acceptance-evidence` + GET `…/{evidenceId}` (checksum, authz-checked) | s:w / s:ap (issues, returns, line approvals, completions) · pmb (charge candidates) · c:r |
| 17 | `assets/service/field` | Field sync & notifications (ফিল্ড সিঙ্ক ও নোটিফিকেশন) | 11 | P7 | POST `field-sync/batches` · GET `field-sync/batches` (incl. conflicts — both versions) · POST `service-notifications/preferences` · POST `service-notifications` (send) | s:w (sync) / c:w (notifications) |
| 18 | `assets/service/pm` | Preventive maintenance plans (প্রিভেনটিভ মেইনটেনেন্স পরিকল্পনা) | 12 | P7 | GET/POST `pm-plans` · POST `pm-plans/{id}/revisions` · POST `pm-plans/{id}/generations` (emits one WO under synthetic case `PM` + one MF7 event through the frozen MFG contract) | a:w (plans/revisions) / s:w (generations) / a:r |

Coverage check vs §1: titles 1–6 → rows 7–10; 7–8 → 13–14; 9–10 → 11–16; 11–12 → 16–17; 13–15 → batch 0;
16–17 → rows 6/6b/6c + batch 0. Title 14's capitalization-line depth (043 line-level POST `asset-capitalizations`)
and components GET (045) have **no dedicated §4 screen** — render as register-detail extensions (row 2) or defer
explicitly (owner call at batch-0 pass; the P2 review recorded the components webless deferral already).
§4 dissonances resolved above: 2 detail routes (rows 12, 16) are additions the API surface forces; the
disposal-handoff queue (row 6b) and lease/insurance/custody/revaluation (row 6c) fold into §4's reconciliation
route + register detail respectively.

## 2. Page-by-page build order

Shared pattern rule: the FIRST page of each family establishes the family's list+detail+approve skeleton; later
pages of the family reuse it (dict shape, modal, badge, states, service functions).

- **Batch 0 (first, owed anyway)** — rows 1–5 in order: register → register/[id] → depreciation → books → counts.
  Per ADDENDUM item 3 each gets the full route(en+bn)+UX/browser pass; row 2's detail page is the canonical
  reference for every later detail page. Also decide here: capitalization-lines + components surface (extend
  register/[id] vs defer) and the sidebar IA (4 → 13 items, see §5).
- **P3 family** (rows 6 → 6b → 6c): `assets/reconciliation` first — establishes the assets evidence page pattern
  (create → variance review → maker-checked sign-off; handoff exception queue beside it). Then fold the P3
  panels into `register/[id]` (revaluation modal reuses the dispose/impair modal skeleton; custody-as-of is a
  query panel; lease/insurance are effective-dated panels).
- **P4 family** (rows 7 → 8 → 9): `assets/projects` list first (closure gate + waiver modal + reopen establish
  the project maker-checker pattern) → `assets/projects/[id]` (tabbed detail: WBS, baselines+variance, budget
  lines with Block/Warn/Approve, commitments, actuals+reversals, change requests — the biggest page of the wave)
  → `assets/projects/teams` (assignments over-capacity badges, time entries, timesheet submit→approve→return,
  expenses with evidence threshold).
- **P5** (row 10, after P4 pages): `assets/projects/billing` — milestones (evidence → approval →
  invoice-eligible → billing request), rate cards, T&M runs (cap balance + exclusion reasons), revrec batches
  (replay + filter conflict), currency conversions + revaluations + basis report. Reuses P4's money/date patterns
  and links to time entries (`billable` flag) and expenses.
- **P6 family** (rows 11 → 12 → 13 → 14 → 15 → 16): `assets/service` queue first (breach dot badges — never
  color-only) → `assets/service/[id]` case detail (pause/resume, escalation run, notes + visibility, notification
  log) → catalog (offerings + installed base + taxonomy + SLA calendars) → entitlements → `service/work-orders`
  board → `service/work-orders/[id]` (reuses the detail-tab pattern from row 8/12).
- **P7** (rows 17 → 18): `assets/service/field` (sync batches + conflict pairs + notification preferences/log)
  → `assets/service/pm` (plans, revisions, generations with flagged-for-review outcomes).

Per-page exit checklist (the loop, executable from this file):
1. Page + `services/assets.ts` functions + dict keys (en+bn) + sidebar item.
2. `npx tsc --noEmit` clean in `apps/web`; `node scripts/check-error-codes.mjs` OK (no new codes expected — all
   landed with the API slices; if a code turns up unmapped, add it to BOTH dicts before proceeding).
3. Route check: both locales render, page reachable from sidebar, login as U-005 **and** U-016 (403 paths render
   friendly errors, approve affordances hidden for U-016).
4. Design/UX confirm via design-taste-frontend + web-design-guidelines + browser proof (screenshots en+bn, light+dark).
5. Update `docs/06_Plan.md` row status; one commit per page (feat(web): …).

## 3. Shared components inventory (reuse, don't rebuild)

Landed and reusable from batch-0 pages / union fixes:
- **Confirm Modal** with id-naming + outcome body (dispose gain/loss preview precedent) → every binding action
  in this wave: sign-off, budget-override approval, CR decision, waiver, milestone approval, evidence
  revocation, TM run, revrec export, WO completion, part issue/return, escalation run, PM generation.
- **Maker-checker pair**: `Pending` badge + Approve affordance gated by `hooks/usePermissions`; propose ends
  "pending checker approval"; `APPROVAL_MAKER_CHECKER` (409) and 403 FORBIDDEN render friendly (§5).
- **Status badges** from closed enum maps (`assets.status/basis/method` pattern): project lifecycle
  (Planned/Active/OnHold/Completed/Closed), milestone status, timesheet state, WO status, case status, campaign
  outcome, recon status (Provisional/Completed), sync conflict state. bn leaks dict-routed w/ exact-match raw
  fallback.
- **Events timeline** (register/[id]) → reuse for case notification log, sync batch receipts, escalation steps,
  PM generations, handoff exceptions.
- **Tabs panels** (books tabs + maintenance timeline on register/[id]) → project detail tabs, WO detail tabs,
  case detail sections.
- **fmtMoney/fmtNumber/fmtDay** (UTC-stable) — all currency/date cells; money inputs mono.
- **4-state uikit** (Skeleton/EmptyState/ErrorState/Success) with the N1 lesson (empty copy gated on truly-empty).
- **Error rendering**: envelope `error.code` → `errors.*` dict → banner/inline; GENERIC_DICT_CODES +
  `ASSET_STATE_ERROR` mapping landed in the union-fix wave.
- **services/assets.ts** single API boundary (import `apiFetch` from `./api`; never edit `api.ts`).

## 4. i18n workload estimate

All `errors.*` keys for P3–P7 codes already landed en+bn with their slices (guard-checked at 434 codes in the
P7 worktree) — the UI wave adds **display keys only**, under `assets.*` (never under fin/mfg/people/sales/
procurement/journals). Per page: title/subtitle/loadFailed/actionFailed/empty + column headers + form labels +
status maps + modal copy + success banners ≈ 35–60 keys ×2 locales.

New subnamespaces + families:
- `assets.recon` (row 6/6b): recon form, variance table, provisional/final labels, handoff queue, exception
  reasons (UNBALANCED/UNMAPPED), receipt-link modal, custody query, ~60 keys.
- `assets.projects` (rows 7–8): list columns, lifecycle status map (6 states), closure-gate copy, waiver modal
  (reason/expiry), reopen confirm, WBS/baselines/budget/commitments/actuals/CR tab families incl. budget
  identity display (available = budget − actuals − commitments) + Block/Warn/Approve + `warning` badge, ~120 keys
  (largest of the wave).
- `assets.teams` (row 9): assignments (over-capacity badge), time entries (entered vs approved, `appliedRule`),
  timesheets (submit/approve/return/frozen), expenses (threshold, attachment/waiver, fx ref), ~70 keys.
- `assets.billing` (row 10): milestones (evidence/approval/eligibility), rate cards, T&M run
  (capBalance, exclusion reasons CAP_EXHAUSTED/ALREADY_CHARGED/RATE_MISSING), revrec (exclusion reasons
  EVIDENCE_MISSING/APPROVAL_MISSING/EVIDENCE_REVOKED/TIME_NOT_APPROVED/MEASURE_INPUT_MISSING, replay-vs-first
  status), conversions + basis report (reconciled flag), ~100 keys.
- `assets.service` + `assets.queue` (rows 11–12): case queue columns, breach dot label (aria), SLA
  pause/resume, escalation steps + outcomes (Fired/NotCrossed/RetainedClosedCase), notes + visibility, ~80 keys.
- `assets.catalog` + `assets.entitlements` (rows 13–14): offerings, installed base, taxonomy, calendars;
  determination results incl. the two non-error reason codes `NO_MATCHING_CONTRACT` / `PRECEDENCE_SELECTED`,
  ~70 keys.
- `assets.dispatch` (rows 15–16): board columns, appointments (old/new window), completions gap list, parts/
  labor/expenses, charge candidates (covered/warranty/no-charge/billable), acceptance evidence, ~90 keys.
- `assets.field` + `assets.pm` (rows 17–18): sync batches/conflicts, notification prefs/log, PM plans
  (meter flags METER_STALE/METER_REGRESSIVE/METER_READING_MISSING, generation outcomes), ~70 keys.
- `nav.*`: ~7 new labels (reconciliation, projects, billing, teams, service queue, dispatch/work orders,
  field+pm) + possible sub-group heading; `nav.groups.assets` exists.
Estimated total ≈ 660 display keys ×2 locales + ~7 nav pairs; zero new error codes expected.

## 5. Risks / notes the UI must surface (from the slice reviews)

Blockers / fix-before-build:
- **P3 C1 (Critical)**: recon variance sign was wrong on the Cr-1500 term (fixed as `ledgerCost + ledgerAccum` in
  the fix round). Verify the fix is in the merged union before building row 6 — a stale build shows permanent
  `REGISTER_RECON_OUT_OF_BALANCE` on reconciled ledgers.
- **P6 C1 (Critical)**: escalation exactly-once was evaluate-once-ever (late-crossing steps fired never). The fix
  makes re-evaluation flip `NotCrossed`/`RetainedClosedCase` rows on crossing. UI consequence: the escalation
  POST is an *evaluation* action ("Run escalation check"), not a fire-and-forget — label it that way, and render
  prior steps' outcomes as history (rows survive reopen).
- **P4 F-1**: free-standing negative actual (budget-release hole) — fix = reject `amount <= 0`. UI must block
  negative actual input client-side too; reversals only via the linked `…/{aid}/reversals` path.
- Union prerequisites: P4 F-2 (Budget token), P6 I1 (multi-pause SLA due drift), I2 (reschedule capacity bypass),
  I3 (account-scope serial 500) — fix rounds were in flight at write time; re-check reviews at wave start.

Behavior the UI must render honestly:
- **Recon book-mixing (P3 I1, recorded limit)**: the ledger side is ALL entity journals on 1600/1500 — tax-book
  postings pollute a corporate recon. Label the recon entity-level, never "per book", with the recorded-limit note.
- **P5 cap semantics**: cap applies over the CONTRACT period (per contractVersion), `capBalance` = contract-level
  remaining after prior runs; partial time floors to 0.01h; expense lines are excluded whole when the cap is
  exhausted; `ALREADY_CHARGED` excludes a source across runs (a re-run is not an error). Race paths answer 409
  `TM_RUN_SOURCE_CONFLICT` / `REVREC_BATCH_CONFLICT`; replay of a batch with different filters → 409
  `BATCH_FILTER_CONFLICT`; replay with same filters → 200 + same ids (201 first issue).
- **Revrec exclusions are response-only** (deferred ruling M-8) — display them from the batch payload; don't
  expect a normalized exclusion endpoint.
- **Percentage-only milestones**: billing request allowed (amount = % × budget), but revrec excludes with
  `MEASURE_INPUT_MISSING` — surface the reason, don't offer the event.
- **P7 evidence/sync**: missing/expired permission on sync → actionable 403 `SYNC_PERMISSION_EXPIRED` (render its
  message verbatim from dict); conflict records keep BOTH versions — show them side-by-side, never silently pick;
  completion blocks name every gap (`requires*` flags / `WO_COMPLETION_BLOCKED`); acceptance exceptions need
  reason + `cases:approve` and carry no checksum; checksum reads are authz-checked (404, no existence leak).
- **Maker-checker 403/409 as friendly errors**: U-016 (R-ASSETS2) holds NO approve-class right (assets/projects/
  cases approve, swo:approve, pmb:write) — every approve/waiver/release/run/export button is hidden for U-016 AND
  its denial path tested with a friendly dict message. `APPROVAL_MAKER_CHECKER` (409, self-approval) likewise.
  Expense waiver nuance (P4 ruling 3): separation is by ROLE not identity — an approve-holder can waive their own
  over-threshold expense; keep the audit note visible.
- **P6 read gaps (UI-limiting)**: no GET endpoints exist for entitlement rules/results, SLA instances (only the
  POST-create), or SLA calendars — catalog/entitlements pages render creation forms + POST-response outcomes and
  the offerings list (`GET /service-offerings`, `GET …/resolve`); flagged for a possible API follow-up.
- **Known landed debts affecting UI**: `html.dark` hydration warning + favicon 404 (union observations — fix
  opportunistically, don't block); N2-style bn enum leaks (route every new status map through dict); ledgered
  minors M1 (settlement_pending set at propose — label "awaiting settlement link"), P3 M3 (ended lease still shows
  "Leased"; insurance report falls back to future-dated policy) — surface the raw dates beside the label.
- **Sidebar IA**: the Assets group grows 4 → ~13 items in one wave; decide sub-grouping (fixed assets / projects /
  service) at the batch-0 pass and mirror it in `nav.groups` keys (en+bn) — dict-driven, same as fin/mfg.
- **Smoke**: extend the ASSETS section of `scripts/verify-all-features.sh` alongside the wave (fix P4's F-4
  `%Y-%m-%t` tab bug if still present) — the regression gate per page merge is backend suite + web build +
  endpoint smoke per CLAUDE.md flow.
- API-without-screen debt: capitalization lines (043) + components (045) + entitlement reads — record the owner
  decision in `docs/06_Plan.md` when the batch-0 pass lands.

## 6. Owner decisions — 2026-12-01 (ratified, binding for this wave)

1. **Sidebar:** sub-grouped — Register & Books (batch-0 five) / Projects (P4–P5 pages) / Service (P6–P7 pages).
2. **043 capitalization-lines + 045 components:** fold into `assets/register/[id]` — no dedicated screens.
3. **P6 GET-gap pages** (row 14 entitlements, SLA calendars/instances in row 13): POST-outcome-only render; no GET fabrication, no API changes.
4. **O-9 (bn VALIDATION_ERROR server text):** dict-side mapping only, deferred — server messages stay English.
5. **R14 id-scheme:** sign-off granted for AFTER this wave (impl last per plan) — not in scope here.
6. **Ops:** merged worktree/branch cleanup approved (`temp/read-gaps-union` unmerged — kept; `docs/r14-id-scheme-draft` kept for owner review); `docs/design/ui-direction.md` contrast sync approved; dev DB :5433 probe+apply approved; throwaway DB drops NOT approved — all erp_* DBs stay.
