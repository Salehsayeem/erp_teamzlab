# ASSETS-deep P7 — API implementation report (031/032/034/035/036/038/039/040 + 066 minimal)

Branch `feat/assets-deep-p7-api`, worktree `_p7-api-scratch`. Base = the RED commit
`ebc8edb` ("test(api): RED — P7 field ops …"), pushed. This slice resumed an interrupted
implementer's uncommitted WIP (9 untracked files + 6 modified) and drove it to green.

## Result

- `dotnet test apps/api-tests --filter "FullyQualifiedName~AssetsDeepP7"` → **Passed: 9/9**.
- Assets-family regression (landed AssetsTests T4 pin + AssetsDeepP1/P2/P6 + P7) → **52/52**.
- Endpoint-enumeration/persistence neighbors (ApiRead, SwaggerDocs, Persistence) → **15/15**.
- `node scripts/check-error-codes.mjs` → **OK: 434** codes have `errors.*` keys in en + bn.
- `dotnet ef migrations has-pending-model-changes` → **clean**.

## What landed per card

- **031 parts** — `WoPartTransaction` (wpt): reservations bounded by eligible stock =
  on-hand − quality holds − open WO reservations (INVENTORY ledger consumed read-only via
  `IInventoryRepository`; stock moves only through `ApplyStock`); issue/return carry a
  movement reference recorded against the WO; issue replay is absorbed by the Idempotency
  store (never double-decrements); an issue against a lot whose `reservedUntil` passed
  releases it with a `policyNote` (status `Expired`) and rejects the issue.
- **032 labor/expenses** — `WoLaborLine` (wll) / `WoExpenseLine` (wel): overlapping
  intervals for the same technician rejected across work orders; the override flag is
  approve-class (`swo:approve`), maker-claimed → 403; approval requires the cost/charge
  category map (400 `WO_LINE_CATEGORY_REQUIRED`), is maker-checker, and never edits source
  values (status is the EF concurrency token); completion now discharges the labor/parts
  requirement only via APPROVED lines / issued parts / an explicit `zeroWorkReason`.
- **034 notes** — `ServiceCaseNote` (scno): visibility-flagged notes; reads filter
  SERVER-side — callers without `cases:approve` get zero internal rows; visibility flip is
  `cases:approve`-gated + audited (`service_case_note` audit row); the 066-minimal
  attachment path reveals only a checksum and answers 404 (no existence leak) for
  internal-only notes to non-internal callers.
- **035 notifications** — `ServiceNotificationLog` (snl) + `ServiceNotificationPreference`
  (natural key = recipient): every send stores template id/version, recipient, language,
  event, channel, result, correlation id, fallback flag, decision reason; opt-out honored
  BEFORE non-mandatory sends (decision stored, result `Suppressed`); missing translation →
  configured `en` fallback with `fallbackUsed=true`; delivery rides the outbox event
  (`assets.notification.dispatched`) — escalation emission stays P6's.
- **036 field sync** — `FieldSyncBatch` (fsb) + `FieldSyncConflict`: every processed
  mutation writes a receipt row keyed by the client mutation id (unique index = the
  at-most-once ledger); base-status mismatch → conflict row keeping BOTH versions (client
  payload + server snapshot), never last-write-wins; sync re-authorizes server-side —
  missing/expired `swo:write` answers the actionable 403 `SYNC_PERMISSION_EXPIRED`.
- **038 charge candidates** — `WoChargeCandidate` (wcc), Q-A3 prep-only: each line links
  its source entry + the effective `rateRuleId`; covered/warranty/no-charge/billable
  classify per line (amount + `chargeEligible` derive from it); ineligible source lines
  reject WITH a reason (`SOURCE_ENTRY_INELIGIBLE`); unique (wo, type, entry) index +
  service dedupe make duplicate processing return the existing set (201/200-retry).
- **039 acceptance evidence** — `WoAcceptanceEvidence` (wae): closure blocked while the
  evidence requirement is unmet (gap named); capture rows record SERVER time, method,
  signer, and the checksum-linked upload (066 minimal); exception rows need a configured
  reason code (`EXCEPTION_REASON_REQUIRED`) + `cases:approve`, and carry no checksum;
  checksum read is authorization-checked.
- **040 PM plans** — `PmPlan` (pmp) + `PmGeneration` (pmg): calendar due chain runs off the
  last GENERATED row (`effectiveFrom + interval`, then `prior due + interval` — a revision
  applies forward only); each cycle emits exactly one work order (synthetic case "PM",
  sourceLink `pm:{plan}:{cycle}`) + one MF7 event through the FROZEN
  `IMaintenanceService.Ingest` contract (`MAINTENANCE_REPLAY` accepted as same-outcome);
  keyed retries replay the stored response (same generation, same work order); plan
  revision bumps the version, never rewrites created work orders; meter plans flag
  `METER_READING_MISSING` / `METER_STALE` / `METER_REGRESSIVE` for review instead of
  extrapolating, and a regressive reading generates ONLY under the explicit `AtRollover`
  policy.
- **066** landed as the checksum-minimal for 034/039 only (ruling already in the brief).

## TDD evidence

- **RED witness** = the pre-existing commit `ebc8edb` (commit body carries the failing
  run of the committed suite; 9 tests across parts/labor/notes/notifications/sync/
  charges/acceptance/PM/authz).
- **GREEN run** (this branch, after implementation):
  `Passed!  - Failed: 0, Passed: 9, Skipped: 0, Total: 9 — Erp.Api.Tests.dll (net11.0)`
  plus the 52/52 Assets-family and 15/15 neighbor runs above.

## Files changed

New: `Controllers/FieldSyncController.cs`, `Controllers/PmPlansController.cs`,
`Data/Repositories/FieldOpsRepository.cs`, `Dtos/ServiceFieldOpsRequests.cs`,
`Interfaces/IFieldOps.cs`, `Models/ServiceFieldOps.cs`, `Services/FieldOpsService.cs`,
`Services/FieldSyncService.cs`, `Services/PmPlanService.cs`,
`Migrations/20261130185112_AddAssetsDeepP7.cs` (+Designer).
Modified additively: `Controllers/WorkOrdersController.cs` (technician-loop subroutes +
`ServiceNotificationsController`), `Controllers/ServiceCasesController.cs` (notes/
notifications subroutes), `Services/WorkOrderService.cs` (completion discharge rules),
`Services/ServiceCollectionExtensions.cs` (4 registrations),
`Data/ErpDbContext.cs` (12 DbSets + `ConfigureServiceFieldOps` + 10 sequence prefixes),
`Common/ErrorStatus.cs`, `Dtos/ServiceBackboneRequests.cs` (`ZeroWorkReason`),
`Migrations/ErpDbContextModelSnapshot.cs`, tests, and the en/bn dicts (12 new error-code
keys each). Prefixes `wpt wll wel fsb scno snl wcc wae pmp pmg` grep-verified unique in
the `ConfigureSequences` registry; `scno` avoids the taken `scn`/`scr`. The migration
ships NO seed operations (P1 superset carries `cases:approve`, `swo:*`, `pmb:write`,
U-016/R-ASSETS2 already).

## Rulings recorded (owner defaults applied; all behavior-preserving to the RED contract)

1. **Stock-posting authority (031).** The committed test has the assets OFFICER issuing
   parts and the MAKER forbidden, but no seeded role carries `inventory:write` and this
   slice ships no seed operations → issues/returns gate on `swo:approve` (the
   approve-class field right); reservations stay `swo:write`.
2. **Labor exception reason optional (032).** The committed test posts `exception=true`
   with no reason and expects 201 → the RIGHT is the gate, the reason is optional
   provenance.
3. **Charge replay is service-level (038).** The committed keyed retry expects
   `200` + `existing=true`, which Idem.Wrap's verbatim stored replay (201, original body)
   cannot produce → the endpoint intentionally skips Idem.Wrap; the unique
   (wo, type, entry) index IS the duplicate guard, 201/200-retry mirrors the work-order
   convention. PM generations KEEP Idem.Wrap (retry must return the SAME generation —
   only the key distinguishes retry from next-cycle), matching the prior implementer's
   test amendment (`201` replay).
4. **PM work orders live under the synthetic case `PM`** so the work-order list filter
   `?caseId=PM` finds them; no real intake case is claimed.
5. **MF7 impact read is Admin's** in the test (amended from Officer): `mfg:read` is
   MFG-owned, R-ASSETS deliberately carries no mfg perms. ASSETS only produces events.
6. **Flagged-for-review generations answer 200** (existing=true) — not a new cycle;
   generated cycles answer 201.
7. **Exception evidence carries no checksum** (nothing was uploaded) — checksum required
   only for capture methods (066 minimal).

## Test-file changes vs the RED commit

Semantics-preserving infra/fixture fixes only, each documented above: (a) the `Json`
helper now buffers via `ReadAsStringAsync` — several committed assertions re-parse one
response and the old stream-based helper disposed the content on first parse;
(b) PM replay status `Created` + forward-from-last-due fixture (`2026-03-17`) — carried
over from the prior implementer's amendments; (c) schedule-impacts read as Admin
(ruling 5). No assertion was weakened or removed.

## Self-review notes / residual risks

- `IssuePart`/`ReturnPart` dereference `FindLocation(...)!` — a location hard-deleted
  after reservation would 500; locations are reference data, not deleted in flows.
- Concurrent identical charge-candidate posts race past the dedupe SELECT; the unique
  index makes duplicate ROWS impossible (the loser surfaces a 500-class error rather
  than duplicating data) — matches the sequential RED contract. (Superseded partially by
  fix-round M-3: drifted replays now 409 before touching the index.)
- The sync ledger id `fsr-{clientMutationId}` is client-derived but length-capped by the
  200-char field guard. (Superseded by fix-round M-5: the PK now carries the
  tenant/entity scope.)
- Full-suite regression + dev-sayeem union remain the coordinator's merge-time gates,
  per the API-first execution model.

---

# Fix round 1 (controller review: APPROVE WITH FIXES, no Critical)

Same worktree/branch. Commits: `test(api): RED — F-1 …` (witness), the `fix(api)` commit,
and this appended report.

## F-1 — WoPartTransaction concurrency tokens (mandatory) — FIXED

- **RED first**: new `Concurrent_Issues_On_One_Reservation_Decrement_Stock_Exactly_Once`
  uses the deterministic JournalRaceHardening barrier — a held `FOR UPDATE` on the
  reservation row parks both unkeyed racers inside SaveChanges after they passed the
  open-state gate; the release lets both through.
  RED witness: `Failed! - Failed: 1 … Assert.Single() Failure: The collection contained 2
  matching items` — two Issued rows for one reservation (double consumption, every run).
- **Fix**: `IsConcurrencyToken()` on `WoPartTransaction.Status` AND `.Qty` (Qty covers the
  partial-issue path where Status stays Reserved); narrow `DbUpdateConcurrencyException`
  catches in `IssuePart` and `ReturnPart` → 409 `ASSET_STATE_ERROR`.
  GREEN: AssetsDeepP7 10/10 — the race test asserts exactly one 201, one 409
  `ASSET_STATE_ERROR`, one issue row, stock 10−4=6.
- **Migration note**: concurrency tokens are model-only (no DDL — an EF regeneration after
  the token change produced an empty migration), so the committed
  `20261130185112_AddAssetsDeepP7` is restored byte-identical (never edited in place) and
  only `ErpDbContextModelSnapshot.cs` gained the two token lines (+3/−1).
  `has-pending-model-changes` → clean.
- **Residual (accepted-advisory, per controller)**: the concurrent RESERVE race
  (read-then-insert over `OpenReservedQty`) is unfixed — two parallel reservations of the
  same eligibility window can over-reserve by one read window; the ledger stays consistent
  (each issue still bounded by its reservation row), so exposure is bounded.

## F-2 — closure gate bypass via free-text evidenceRef — FIXED per (a)

`WorkOrderService.Complete`: when `RequiresEvidence`, the gate passes only if an
acceptance-evidence row exists for the work order AND a supplied `evidenceRef` matches a
row by id or checksum — free-text-without-row (or a ref matching nothing) is refused via
the existing 409 `WO_COMPLETION_BLOCKED` envelope with "evidence" named in the message
(reused code; no new dict entry needed).

**P6 pre-check answer (requested)**: the landed pinned test
`AssetsDeepP6Tests.WorkOrder_ConversionRetry_CompletionGated_SummaryPropagates` DOES
exercise a `requiresEvidence = true` work order and completes it with free-text
`evidenceRef = "EV-P6-1"` — so the F-2 gate breaks exactly that one test
(`AssetsDeepP6Tests.cs` line 489: Expected OK, Actual Conflict; P6 = 9/10 on this branch).
Per instruction I did NOT edit the P6 test — coordinator to land the one-test amendment
(give the WO an acceptance-evidence row, e.g. POST `/acceptance-evidence` with a
checksum and complete with `evidenceRef` = that checksum or row id).

## Ride-along minors — all fixed

- **M-1**: `ApproveLabor`'s dead catch moved around `repo.Save()` (the Status token fires
  at the database, not at the property sets); `ApproveExpense` given the same catch →
  409 `ASSET_STATE_ERROR`.
- **M-2**: `SOURCE_ENTRY_INELIGIBLE` added to en+bn — DECISION: accept the near-duplicate
  (the committed RED test locks the emitted code name; renaming to P2's
  `SOURCE_LINE_INELIGIBLE` would require a contract amendment). Message aligned with the
  P2 precedent.
- **M-2b**: the same source entry twice in ONE charge payload → 400 `VALIDATION_ERROR`
  pre-check (request-shape, before the service loop).
- **M-3**: charge-candidate replay with drifted classification/quantity/price → 409
  `IDEMPOTENCY_CONFLICT` (code already in dicts via Idem); the 200 replay stays for
  byte-identical values.
- **M-4**: `ChangeNoteVisibility` captures `priorVisibility` before the flip — the audit
  row now logs prior → new.
- **M-5**: field-sync receipt PKs carry the scope — `fsr:{tenant}:{entity}:{clientMutationId}`
  (string format only; lookup stays the tenant-scoped `ClientMutationId` query).
- **M-8**: ProjLabor + `ServiceFieldOps` comments corrected — labor instants are stored
  UTC (submitted offsets normalize on entry), serialized with an explicit `+00:00`.
- **Ruling-2 comment**: controller comment corrected — work orders ARE Idem.Wrap-wrapped;
  charge-candidates are the deliberate exception with the service-level 201/200 replay.

## Ledger-only (recorded, no code)

- **M-6**: `rateRuleId` is stored but not validated against a rate-card table — validation
  rides the billing-consumption wave (controller ruling).
- **M-7**: the `mandatory` flag on notification sends moves to template config at next
  touch.
- **M-8b**: fixture declaration — this slice's test file seeds technician capacity profiles
  via `POST /api/v1/technician-profiles` (`SeedTechnician` helper, P6 support table used
  read-only per carry-over rules) and adds three `SeedTechnician` calls
  (labor test, charge-candidates test); stock seeding, PO approval chain and the
  `LOC-A1` location are landed fixtures.
- **M-9**: noted — witnessed RED bodies go forward in `test(api):` commits.

## Gates after the fix round

- `dotnet test --filter "FullyQualifiedName~AssetsDeepP7"` → **10/10** (race test green).
- `dotnet test --filter "FullyQualifiedName~AssetsDeepP6"` → **9/10** — the single F-2
  break documented above (coordinated amendment pending; untouched by instruction).
- ApiRead/SwaggerDocs/Persistence → **15/15**; `check-error-codes.mjs` → **OK 434**;
  `has-pending-model-changes` → **clean**.

## F-2 follow-through — P6 pinned-test amendment landed HERE (controller option c)

`AssetsDeepP6Tests.WorkOrder_ConversionRetry_CompletionGated_SummaryPropagates` now
captures the signature via `POST /api/v1/work-orders/{id}/acceptance-evidence`
(method Signature, signer, SHA-256 checksum) BEFORE completing, and completes with
`evidenceRef` = the created evidence row's id. Every other pinned assertion is untouched
(conversion retry → existing=true, gate naming both gaps, maker 403, case summary
propagation, second work order). The P6 branch itself stays untouched — the
acceptance-evidence endpoint only exists on this branch, so the amendment rides it and
the union merge carries both halves together.
Evidence: AssetsDeepP6 **10/10**, AssetsDeepP7 + ApiRead/SwaggerDocs/Persistence
**25/25** on the amended branch.
