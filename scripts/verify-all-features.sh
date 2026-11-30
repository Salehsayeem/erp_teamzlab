#!/usr/bin/env bash
# T3 live verification: insert/get smoke of every endpoint against the real PostgreSQL dev DB.
# Usage:  API_BASE=http://localhost:5000 scripts/verify-all-features.sh
# Needs:  curl + node on PATH; the API running against the migrated PG* database from .env
#         (dotnet ef database update --project apps/api, then dotnet run --project apps/api).
# Flow is self-contained: creates its own supplier/PO/customer/SO/inventory rows (SMOKE-* tags).
set -u
API_BASE="${API_BASE:-http://localhost:5000}"
PASS=0 FAIL=0

ok()  { PASS=$((PASS+1)); printf '  PASS  %s\n' "$*"; }
bad() { FAIL=$((FAIL+1)); printf '  FAIL  %s\n' "$*"; }
say() { printf '\n== %s\n' "$*"; }

# jget '<js expression over j>'  (JSON on stdin; __MISSING__ when path absent)
jget() { node -e "const j=JSON.parse(require('fs').readFileSync(0,'utf8'));const v=($1);console.log(v===undefined?'__MISSING__':typeof v==='object'?JSON.stringify(v):v);"; }

# req METHOD PATH TOKEN [JSONBODY] [EXTRA-HEADER] -> STATUS, BODY
req() {
  local m=$1 p=$2 t=$3 b=${4:-} h=${5:-}
  local args=(-s -w $'\n%{http_code}' -X "$m" "$API_BASE$p" -H "Authorization: Bearer $t")
  [ -n "$b" ] && args+=(-H "Content-Type: application/json" -d "$b")
  [ -n "$h" ] && args+=(-H "$h")
  local out; out=$(curl "${args[@]}" || printf '\n000')
  STATUS=${out##*$'\n'}; BODY=${out%$'\n'*}
}
expect_status() { # CODE LABEL
  if [ "$STATUS" = "$1" ]; then ok "$2 -> $STATUS"; else bad "$2: expected $1 got $STATUS — $BODY"; fi
}
expect_json() { # EXPR WANT LABEL
  local got; got=$(printf '%s' "$BODY" | jget "$1" 2>/dev/null || echo __PARSE_ERROR__)
  if [ "$got" = "$2" ]; then ok "$3"; else bad "$3: expected $2 got $got"; fi
}

# stub auth: the token IS the seeded user id (admin U-001, procurement U-002, finance U-003,
# sales U-004, finance maker U-015)
ADMIN=U-001; PROC=U-002; FIN=U-003; SALES=U-004; FIN2=U-015
RUN="$(date +%s)-$RANDOM"
SKU="SMOKE-SKU-$RUN"

say "auth + platform"
req POST /api/v1/auth/token-exchange "" '{"email":"admin@teamzlab.dev"}'
expect_status 200 "POST /auth/token-exchange"
req GET /api/v1/me "$ADMIN"
expect_status 200 "GET /me"
expect_json 'j.data.user.id' "U-001" "/me resolves the bearer token to the admin user"
req GET /api/v1/entities "$ADMIN"
expect_status 200 "GET /entities"
expect_json 'j.data.length >= 1' "true" "/entities lists the seeded legal entity"
req GET /api/v1/audit-events "$PROC"
expect_status 403 "GET /audit-events is admin-only (finding 6)"

say "suppliers"
req POST /api/v1/suppliers "$PROC" "{\"name\":\"Smoke Co\",\"taxId\":\"SMOKE-$RUN\",\"email\":\"smoke-$RUN@sup.test\"}"
expect_status 201 "POST /suppliers"
SUP=$(printf '%s' "$BODY" | jget 'j.data.id')
req GET /api/v1/suppliers "$PROC"
expect_status 200 "GET /suppliers"
expect_json "Array.isArray(j.data) && j.data.some(s=>s.id==='$SUP')" "true" "supplier persisted and listed"

say "purchase order flow (maker-checker)"
req POST /api/v1/purchase-orders "$PROC" "{\"supplierId\":\"$SUP\",\"lines\":[{\"itemSku\":\"$SKU\",\"description\":\"Smoke item\",\"qty\":20,\"unitPrice\":2.5}]}"
expect_status 201 "POST /purchase-orders"
PO=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/purchase-orders/$PO/submit" "$PROC" '{}'
expect_status 200 "POST /purchase-orders/{id}/submit"
req POST "/api/v1/purchase-orders/$PO/approvals" "$PROC" '{}'
expect_status 409 "creator cannot approve own PO (maker-checker)"
req POST "/api/v1/purchase-orders/$PO/approvals" "$ADMIN" '{}'
expect_status 200 "checker approves PO"
expect_json 'j.data.status' "Approved" "PO status Approved"

say "receipt -> stock + journal + outbox (idempotent)"
req POST /api/v1/receipts "$PROC" "{\"purchaseOrderId\":\"$PO\",\"itemSku\":\"$SKU\",\"qty\":10}" "Idempotency-Key: $RUN-rc"
expect_status 201 "POST /receipts (Idempotency-Key)"
RC1=$(printf '%s' "$BODY" | jget 'j.data.receipt.id')
JRN=$(printf '%s' "$BODY" | jget 'j.data.journal.id')
req POST /api/v1/receipts "$PROC" "{\"purchaseOrderId\":\"$PO\",\"itemSku\":\"$SKU\",\"qty\":10}" "Idempotency-Key: $RUN-rc"
expect_status 201 "replay same Idempotency-Key -> 201"
expect_json 'j.data.receipt.id' "$RC1" "replay returns the same receipt (no second write)"
req GET /api/v1/stock "$ADMIN"
expect_status 200 "GET /stock"
expect_json "(j.data.find(s=>s.itemSku==='$SKU')||{}).qtyOnHand" "10" "stock incremented once (default receiving location)"
req GET /api/v1/journals "$FIN"
expect_status 200 "GET /journals (finance role)"
expect_json "(()=>{const jr=j.data.find(x=>x.id==='$JRN');if(!jr)return false;const d=jr.lines.reduce((a,l)=>a+l.debit,0);const c=jr.lines.reduce((a,l)=>a+l.credit,0);return Math.abs(d-c)<0.001;})()" "true" "receipt journal is balanced (debit == credit)"
req POST /api/v1/receipts "$PROC" "{\"purchaseOrderId\":\"$PO\",\"itemSku\":\"$SKU\",\"qty\":11}"
expect_status 409 "over-receipt rejected (11 requested + 10 received > 20 ordered)"
req GET /api/v1/outbox "$ADMIN"
expect_status 200 "GET /outbox"
expect_json 'j.data.length >= 1' "true" "outbox emitted events"

say "journal reversal unwinds stock"
req POST "/api/v1/journals/$JRN/reversals" "$FIN" '{}'
expect_status 201 "POST /journals/{id}/reversals"
req GET /api/v1/stock "$ADMIN"
expect_json "(j.data.find(s=>s.itemSku==='$SKU')||{}).qtyOnHand" "0" "reversal unwinds the receipt's stock"
req POST /api/v1/receipts "$PROC" "{\"purchaseOrderId\":\"$PO\",\"itemSku\":\"$SKU\",\"qty\":10}" "Idempotency-Key: $RUN-rc2"
expect_status 201 "second receipt (fresh key) restores stock for the sales flow"

say "customers + sales order flow (U-004 sales rep owns so:write; admin checks)"
req POST /api/v1/customers "$SALES" "{\"name\":\"Smoke Buyer\",\"taxId\":\"SMOKE-B-$RUN\",\"email\":\"buyer-$RUN@cust.test\"}"
expect_status 201 "POST /customers"
CUS=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST /api/v1/sales-orders "$SALES" "{\"customerId\":\"$CUS\",\"lines\":[{\"itemSku\":\"$SKU\",\"description\":\"Smoke item\",\"qty\":3,\"unitPrice\":4}]}"
expect_status 201 "POST /sales-orders"
SO=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/sales-orders/$SO/submit" "$SALES" '{}'
expect_status 200 "POST /sales-orders/{id}/submit"
req POST "/api/v1/sales-orders/$SO/approvals" "$SALES" '{}'
expect_status 409 "creator cannot approve own SO (maker-checker)"
req POST "/api/v1/sales-orders/$SO/approvals" "$ADMIN" '{}'
expect_status 200 "checker approves SO"
req POST "/api/v1/sales-orders/$SO/shipments" "$SALES" "{\"itemSku\":\"$SKU\",\"qty\":3}"
expect_status 201 "POST /sales-orders/{id}/shipments (COGS journal posted)"
req GET /api/v1/stock "$ADMIN"
expect_json "(j.data.find(s=>s.itemSku==='$SKU')||{}).qtyOnHand" "7" "shipment drew stock down 10 -> 7"
# R-T7f: the journal-only invoice endpoint is retired — invoices are documents now:
# SALES drafts from the shipment source event, FINANCE (checker) posts the AR journal
req POST "/api/v1/sales-orders/$SO/invoice-drafts" "$SALES" '{}'
expect_status 201 "POST /sales-orders/{id}/invoice-drafts (invoice document draft)"
INV=$(printf '%s' "$BODY" | jget 'j.data.id' 2>/dev/null || echo "")
req POST "/api/v1/invoices/$INV/postings" "$FIN" '{}'
expect_status 200 "POST /invoices/{id}/postings (checker posts the AR journal)"

say "inventory: warehouses, locations, transfers, counts"
req POST /api/v1/warehouses "$PROC" "{\"code\":\"WH-S-$RUN\",\"name\":\"Smoke WH\"}"
expect_status 201 "POST /stock/warehouses"
WH=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST /api/v1/locations "$PROC" "{\"warehouseId\":\"$WH\",\"code\":\"LOC-A-$RUN\",\"name\":\"Smoke A\"}"
expect_status 201 "POST /stock/locations A"
LA=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST /api/v1/locations "$PROC" "{\"warehouseId\":\"$WH\",\"code\":\"LOC-B-$RUN\",\"name\":\"Smoke B\"}"
expect_status 201 "POST /stock/locations B"
LB=$(printf '%s' "$BODY" | jget 'j.data.id')
req GET /api/v1/locations "$PROC"
expect_status 200 "GET /stock/locations"
req GET /api/v1/warehouses "$PROC"
expect_status 200 "GET /stock/warehouses"
req GET /api/v1/stock/valuation "$FIN"
expect_status 200 "GET /stock/valuation"
req POST /api/v1/stock/transfers "$PROC" "{\"fromLocationId\":\"LOC-A1\",\"toLocationId\":\"$LB\",\"itemSku\":\"$SKU\",\"qty\":2}"
expect_status 201 "POST /stock/transfers (LOC-A1 -> new location)"
req POST /api/v1/stock/counts "$PROC" "{\"locationId\":\"$LB\",\"items\":[{\"itemSku\":\"$SKU\",\"countedQty\":2}]}"
expect_status 201 "POST /stock/counts"
CNT=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/stock/counts/$CNT/close" "$PROC" '{}'
expect_status 409 "counter cannot close own count (maker-checker)"
req POST "/api/v1/stock/counts/$CNT/close" "$ADMIN" '{}'
expect_status 201 "checker closes count (Created, with adjustment payload)"

say "procurement deferred wave: requisitions, blanket, ASN, screening, analytics"
req POST /api/v1/procurement-categories "$PROC" "{\"name\":\"Smoke cat $RUN\"}"
expect_status 201 "POST /procurement-categories"
CAT=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST /api/v1/unit-of-measures "$PROC" "{\"code\":\"EA-S-$RUN\",\"name\":\"Each\",\"dimension\":\"Count\",\"precision\":0,\"isBase\":true}"
expect_status 201 "POST /unit-of-measures"
UNIT=$(printf '%s' "$BODY" | jget 'j.data.code')
req POST /api/v1/requisitions "$PROC" "{\"purpose\":\"Smoke req $RUN\",\"currency\":\"BDT\",\"lines\":[{\"categoryId\":\"$CAT\",\"description\":\"smoke line\",\"qty\":2,\"unitPrice\":50,\"unit\":\"$UNIT\",\"needBy\":\"2030-01-01\"}]}"
expect_status 201 "POST /requisitions (draft saves incomplete)"
REQ=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/requisitions/$REQ/decisions" "$PROC" '{"decision":"Approve","version":1}'
expect_status 403 "creator without requisitions:approve is 403 FORBIDDEN (permission-first)"
req POST /api/v1/requisitions "$ADMIN" "{\"purpose\":\"Smoke req admin $RUN\",\"currency\":\"BDT\",\"lines\":[{\"categoryId\":\"$CAT\",\"description\":\"smoke line\",\"qty\":2,\"unitPrice\":50,\"unit\":\"$UNIT\",\"needBy\":\"2030-01-01\"}]}"
expect_status 201 "POST /requisitions as admin (approver-creator)"
REQA=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/requisitions/$REQA/submission" "$ADMIN" '{}'
expect_status 200 "submit admin requisition"
req POST "/api/v1/requisitions/$REQA/decisions" "$ADMIN" '{"decision":"Approve","version":1}'
expect_status 409 "approver-creator cannot decide own requisition (maker-checker, 016)"
expect_json 'j.error.code' "REQUISITION_APPROVAL_ERROR" "creator-block emits REQUISITION_APPROVAL_ERROR"
req POST "/api/v1/requisitions/$REQ/submission" "$PROC" '{}'
expect_status 200 "submit (budget Pass + route resolves)"
req GET "/api/v1/requisitions/$REQ" "$FIN"
expect_status 200 "GET requisition detail"
VER=$(printf '%s' "$BODY" | jget 'j.data.step.version')
req POST "/api/v1/requisitions/$REQ/decisions" "$FIN" "{\"decision\":\"Approve\",\"version\":$VER}"
expect_status 200 "finance decides (018 versioned token)"
req POST /api/v1/blanket-orders "$PROC" "{\"supplierId\":\"$SUP\",\"currency\":\"BDT\",\"ceilingAmount\":1000,\"validFrom\":\"2026-01-01\",\"validTo\":\"2030-01-01\"}"
expect_status 201 "POST /blanket-orders"
BKO=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/blanket-orders/$BKO/releases" "$PROC" '{"amount":400}'
expect_status 201 "POST blanket release (ceiling debit)"
req POST "/api/v1/blanket-orders/$BKO/releases" "$PROC" '{"amount":900}'
expect_status 409 "over-ceiling release conflicts (BLANKET_CEILING_CONFLICT)"
req GET "/api/v1/procurement-analytics/spend?groupBy=supplier" "$PROC"
expect_status 200 "GET analytics spend"
req GET /api/v1/procurement-analytics/demand "$FIN"
expect_status 200 "GET analytics demand (per-currency rows)"

say "FINANCE-deep: close-gate block/waive/close (063, P1)"
req POST /api/v1/fiscal-periods "$FIN" '{"name":"SMOKE-P4-PR-'"$RUN"'","startDate":"2033-03-01","endDate":"2033-03-31"}'
expect_status 201 "POST /fiscal-periods (smoke close period)"
P4PER=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST /api/v1/close-checklists "$FIN" '{"periodId":"'"$P4PER"'","tasks":[{"title":"SMOKE-P4 mandatory recon task","mandatory":true},{"title":"SMOKE-P4 summary task","mandatory":false},{"title":"SMOKE-P4 bank-rec task","mandatory":false}]}'
expect_status 201 "POST /close-checklists (mandatory + optional tasks)"
P4T2=$(printf '%s' "$BODY" | jget 'j.data[1].id')
P4T3=$(printf '%s' "$BODY" | jget 'j.data[2].id')
req POST "/api/v1/close-checklists/$P4PER/tasks/$P4T2/completions" "$FIN" '{"evidenceRef":"SMOKE-P4 workpaper ref"}'
expect_status 200 "task complete with evidence via the checklist API (062)"
expect_json 'j.data.status' "Completed" "completion records the evidence"
req POST "/api/v1/close-checklists/$P4PER/tasks/$P4T3/na" "$FIN" '{"reason":"SMOKE-P4 bank recon deferred (Q-F5)"}'
expect_status 200 "task N/A with reason via the checklist API (062 AC3)"
expect_json 'j.data.status' "NotApplicable" "N/A row retained with its reason"
req POST "/api/v1/fiscal-periods/$P4PER/close" "$FIN" '{"reason":"SMOKE-P4 close"}'
expect_status 409 "close with unresolved mandatory task blocked (063 CLOSE_GATE_BLOCKED)"
expect_json 'j.error.code' "CLOSE_GATE_BLOCKED" "close gate names its blocker code"
req POST "/api/v1/fiscal-periods/$P4PER/close" "$FIN" '{"reason":"SMOKE-P4 waiver close","waiveBlockers":true}'
expect_status 200 "waiver close records evidence and closes (063 AC2)"

say "FINANCE-deep: tax resolve + evidence (P2)"
req POST /api/v1/tax-jurisdictions "$FIN" '{"code":"SMOKE-P4-TJ","name":"Smoke jurisdiction","country":"QT","roundingMethod":"HalfUp","requiredFacts":[]}'
expect_status 201 "POST /tax-jurisdictions"
req POST /api/v1/tax-profiles "$FIN" '{"jurisdictionCode":"SMOKE-P4-TJ","name":"Smoke standard","treatment":"Standard","taxCodeCode":"VAT-STD-BD"}'
expect_status 201 "POST /tax-profiles"
req POST /api/v1/tax-profiles/resolve "$FIN" '{"country":"QT","facts":{}}'
expect_status 200 "resolve returns the single applicable profile"
expect_json 'j.data.jurisdiction.code' "SMOKE-P4-TJ" "resolve pins the configured jurisdiction"
# the mandated chain continues: evidence -> publication draft -> approve/publish -> workpaper + reconciliation
TODAY_F="$(date -u +%F)" # UTC: the API's journal tax point resolves in UTC — a local/UTC mismatch here fails TAX_CODE_NOT_EFFECTIVE after local midnight
req POST /api/v1/tax-evidences "$FIN" '{"kind":"Exemption","jurisdictionCode":"SMOKE-P4-TJ","counterpartyId":"SMOKE-P4-CP","reason":"SMOKE-P4 statutory relief","evidenceRef":"SMOKE-P4-cert","validFrom":"2025-01-01","validTo":"2030-01-01"}'
expect_status 201 "POST /tax-evidences (exemption certificate)"
# 032/035: the revision must be effective ON the posting date (today) and the rate must make
# the fixture journal balance AFTER the VAT control line (Cr 100 revenue + Cr 15 VAT = Dr 115)
req POST /api/v1/tax-codes "$FIN" '{"code":"VAT-SMOKE-P4","ratePct":15,"basis":"Standard","recoverable":true,"effectiveFrom":"'"$TODAY_F"'"}'
expect_status 201 "POST /tax-codes (revision effective today, for the publication chain)"
P4TC=$(printf '%s' "$BODY" | jget 'j.data.id')
# 042: the publication family anchor is the TAX CODE ID (TC-...-V1), not the bare code —
# the publications controller resolves {id} through TaxCodeRepository.Find (an id match)
req POST "/api/v1/tax-codes/$P4TC/publications" "$FIN" '{"ratePct":12.5,"basis":"Standard","recoverable":true,"effectiveFrom":"2033-01-01","reason":"SMOKE-P4 rate revision"}'
expect_status 201 "POST publications drafts the rule change (042)"
P4PUB=$(printf '%s' "$BODY" | jget 'j.data.id')
expect_json 'j.data.status' "Draft" "the draft applies to nothing until approved"
req POST "/api/v1/tax-codes/$P4TC/publications/$P4PUB/approvals" "$FIN" '{}'
expect_status 409 "preparer cannot publish own draft (maker-checker)"
req POST "/api/v1/tax-codes/$P4TC/publications/$P4PUB/approvals" "$ADMIN" '{}'
expect_status 200 "checker approves and publishes (revision materialized)"
expect_json 'j.data.status' "Published" "publication is terminal at Published"
req POST /api/v1/journals "$FIN" '{"memo":"SMOKE-P4 tax fixture","lines":[{"accountCode":"4000","accountName":"Sales Revenue","debit":0,"credit":100,"taxCodeId":"VAT-SMOKE-P4"},{"accountCode":"1200","accountName":"Accounts Receivable","debit":115,"credit":0}]}'
expect_status 201 "POST /journals (taxed line for the workpaper)"
P4JRN=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/journals/$P4JRN/approvals" "$ADMIN" '{}'
expect_status 200 "checker posts the tax fixture journal"
req GET /api/v1/fiscal-periods "$FIN"
P4CUR=$(printf '%s' "$BODY" | jget "j.data.find(p=>p.status==='Open'&&p.startDate<='$TODAY_F'&&p.endDate>='$TODAY_F').id")
req POST /api/v1/tax-return-mappings "$FIN" '{"jurisdictionCode":"BD","boxes":[{"box":"6.1","taxCodeCode":"VAT-SMOKE-P4","direction":"output"}]}'
expect_status 201 "POST /tax-return-mappings"
P4MAP=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/tax-returns/$P4CUR/workpapers" "$FIN" '{"mappingId":"'"$P4MAP"'"}'
expect_status 201 "POST workpapers (box totals snapshot, 036)"
req GET "/api/v1/tax-returns/$P4CUR/workpapers" "$FIN"
expect_status 200 "GET workpapers"
req GET "/api/v1/tax-returns/$P4CUR/reconciliation" "$FIN"
expect_status 200 "GET reconciliation (041 flag-only)"
expect_json 'j.data.unexplainedDifference' "0" "workpaper reconciles to the GL components"

say "FINANCE-deep: AR close — credit note, allocation, GL recon (P4)"
# $INV is the invoice the sales flow posted above (FIN posted the AR journal)
req POST "/api/v1/invoices/$INV/credit-notes" "$FIN" '{"reason":"SMOKE-P4 pricing correction","amount":5}'
expect_status 201 "POST /invoices/{id}/credit-notes (Draft, CRN numbering)"
CRN=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/invoices/$INV/credit-notes/$CRN/approvals" "$FIN" '{}'
expect_status 409 "preparer cannot issue own credit note (maker-checker)"
req POST "/api/v1/invoices/$INV/credit-notes/$CRN/approvals" "$ADMIN" '{}'
expect_status 200 "checker issues the credit note (balanced correction journal)"
req GET "/api/v1/credit-notes?invoiceId=$INV" "$FIN"
expect_status 200 "GET /credit-notes (invoice history)"
expect_json "(j.data.find(n=>n.id==='$CRN')||{}).signedImpact" "-5" "signed impact visible in both histories"
req POST /api/v1/receipt-candidates "$SALES" '{"customerId":"'"$CUS"'","bankRef":"SMOKE-P4-BANK-'"$RUN"'","amount":10,"currency":"BDT","valueDate":"'"$(date -u +%F)"'","channel":"bank-transfer"}'
expect_status 201 "POST /receipt-candidates (SALES intake, Q-F8)"
RCP=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/receipt-candidates/$RCP/allocations" "$FIN" '{"invoiceId":"'"$INV"'","amount":5,"reason":"SMOKE-P4 part payment"}'
expect_status 201 "POST allocation (Pending, identity preserved)"
RAL=$(printf '%s' "$BODY" | jget 'j.data.id')
req GET /api/v1/receipt-candidates/unapplied "$FIN"
expect_status 200 "GET unapplied-cash worklist"
expect_json "(j.data.find(r=>r.id==='$RCP')||{}).unapplied" "10" "allocation still Pending -> unapplied stays 10 (worklist counts APPROVED applications only)"
req POST "/api/v1/receipt-candidates/$RCP/allocations/$RAL/approvals" "$ADMIN" '{}'
expect_status 200 "checker approves the allocation (settlement journal)"
req GET /api/v1/receipt-candidates/unapplied "$FIN"
expect_status 200 "GET unapplied-cash worklist after approval"
expect_json "(j.data.find(r=>r.id==='$RCP')||{}).unapplied" "5" "approved 5 + unapplied 5 = received 10"
# GL recon over the OPEN period covering today (resolved as P4CUR in the tax block above);
# the dev DB generally carries unmatched subledger/GL lines, so the batch blocks — assert the
# envelope error shape, never a 500
req POST /api/v1/gl-reconciliations "$FIN" '{"subledger":"AR","controlAccount":"1200","periodId":"'"$P4CUR"'"}'
expect_status 201 "POST /gl-reconciliations (batch snapshot)"
GLR=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/gl-reconciliations/$GLR/mark-reconciled" "$FIN" '{}'
expect_status 409 "preparer cannot mark own batch (maker-checker) or mismatch blocks"
req POST "/api/v1/gl-reconciliations/$GLR/mark-reconciled" "$ADMIN" '{}'
STATUS_IS=$(printf '%s' "$STATUS")
case "$STATUS_IS" in
  200) ok "mark-reconciled clean ($GLR had zero exceptions)";;
  409) ok "mark-reconciled blocked with line-level exception report (GL_RECON_MISMATCH)";;
  *) bad "mark-reconciled: unexpected $STATUS_IS — $BODY";;
esac

say "FINANCE-deep: AP ledger + payment run (P3, post-union)"
# maker-checker pairing: capture/match/propose as the finance maker (U-015, ap:write), approve
# and release as R-FIN proper (U-003, ap:approve). The invoice draws the FULL earlier PO ($PO:
# ordered 20, accepted 20 across the two receipts) at the PO price — a clean two-way match, due
# today so the payment batch itemizes it.
req POST /api/v1/supplier-invoices "$FIN2" "{\"supplierId\":\"$SUP\",\"supplierDocumentNo\":\"SMOKE-APV-$RUN\",\"invoiceDate\":\"$TODAY_F\",\"dueDate\":\"$TODAY_F\",\"currency\":\"BDT\",\"lines\":[{\"itemSku\":\"$SKU\",\"description\":\"Smoke AP item\",\"qty\":20,\"unitPrice\":2.5,\"accountCode\":\"5100\"}],\"poId\":\"$PO\"}"
expect_status 201 "POST /supplier-invoices (captured as finance maker U-015)"
APV=$(printf '%s' "$BODY" | jget 'j.data.id')
# keyed capture path: the SAME request + key twice must both 201 and return the SAME invoice
# (regression pin — a nested-transaction bug 500'd exactly this keyed path while the unkeyed
# capture above stayed green)
req POST /api/v1/supplier-invoices "$FIN2" "{\"supplierId\":\"$SUP\",\"supplierDocumentNo\":\"SMOKE-APV-KEY-$RUN\",\"invoiceDate\":\"$TODAY_F\",\"dueDate\":\"$TODAY_F\",\"currency\":\"BDT\",\"lines\":[{\"itemSku\":\"$SKU\",\"description\":\"Smoke AP keyed item\",\"qty\":20,\"unitPrice\":2.5,\"accountCode\":\"5100\"}],\"poId\":\"$PO\"}" "Idempotency-Key: $RUN-apv"
expect_status 201 "POST /supplier-invoices (Idempotency-Key)"
KEYAPV=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST /api/v1/supplier-invoices "$FIN2" "{\"supplierId\":\"$SUP\",\"supplierDocumentNo\":\"SMOKE-APV-KEY-$RUN\",\"invoiceDate\":\"$TODAY_F\",\"dueDate\":\"$TODAY_F\",\"currency\":\"BDT\",\"lines\":[{\"itemSku\":\"$SKU\",\"description\":\"Smoke AP keyed item\",\"qty\":20,\"unitPrice\":2.5,\"accountCode\":\"5100\"}],\"poId\":\"$PO\"}" "Idempotency-Key: $RUN-apv"
expect_status 201 "replay same Idempotency-Key -> 201 (keyed capture)"
expect_json 'j.data.id' "$KEYAPV" "replay returns the SAME invoice id (no second write)"
req POST "/api/v1/supplier-invoices/$APV/matches" "$FIN2" '{"qtyTolerancePct":5,"priceTolerancePct":2}'
expect_status 201 "POST /supplier-invoices/{id}/matches (two-way vs procurement balances)"
expect_json 'j.data.result' "Matched" "clean match inside tolerances (20 invoiced vs 20 accepted)"
req POST "/api/v1/supplier-invoices/$APV/approvals" "$FIN2" '{}'
expect_status 403 "maker without ap:approve cannot approve (403, maker-checker)"
req POST "/api/v1/supplier-invoices/$APV/approvals" "$FIN" '{}'
expect_status 200 "checker approves the payable (posts the balanced AP journal)"
expect_json 'j.data.status' "Approved" "payable Approved with its journal"

# WARNING: the release below settles EVERY due payable itemized in the batch on this shared DB
# payments: batch from the due payable -> checker approval -> idempotent release + replay
req POST /api/v1/payment-proposals "$FIN2" "{\"bankAccount\":\"SMOKE-BANK-$RUN\",\"asOf\":\"$TODAY_F\"}"
expect_status 201 "POST /payment-proposals (batch built from due undisputed payables)"
PPP=$(printf '%s' "$BODY" | jget 'j.data.id')
expect_json "(j.data.items.some(i=>i.invoiceId==='$APV')||false)" "true" "the approved payable is itemized (023 AC1)"
req POST "/api/v1/payment-proposals/$PPP/approvals" "$FIN2" '{}'
expect_status 403 "maker without ap:approve cannot approve the batch (403)"
req POST "/api/v1/payment-proposals/$PPP/approvals" "$FIN" '{}'
expect_status 200 "checker approves the payment batch (024 maker-checker)"
req POST "/api/v1/payment-proposals/$PPP/releases" "$FIN" '{}' "Idempotency-Key: $RUN-pay"
expect_status 200 "POST releases (idempotent release over the provider stub)"
PAYREF=$(printf '%s' "$BODY" | jget 'j.data.instructions[0].externalRef')
expect_json 'j.data.status' "Released" "batch Released with provider instructions"
req POST "/api/v1/payment-proposals/$PPP/releases" "$FIN" '{}' "Idempotency-Key: $RUN-pay"
expect_status 200 "replay the SAME Idempotency-Key -> 200"
expect_json 'j.data.instructions[0].externalRef' "$PAYREF" "replay returns the SAME external reference (025 AC1)"
req GET /api/v1/payment-instructions "$FIN"
expect_status 200 "GET /payment-instructions (execution status board)"
expect_json "(j.data.some(i=>i.proposalId==='$PPP'&&i.externalRef==='$PAYREF')||false)" "true" "instruction on the board carries the idempotent reference"

say "ASSETS-deep: books, schedules, depreciation run, disposal (P1)"
# maker-checker pairing mirrors the tests: U-005 (R-ASSETS) proposes and runs, U-001 (admin)
# approves; U-016 (R-ASSETS2, maker-only) reads but is 403 on approve/run/config gates.
ASSETS=U-005; ACHECK=U-001; AMAKER=U-016
req GET /api/v1/projects "$ASSETS"
expect_status 200 "seed fix: GET /projects as assets officer (projects:read was in no role)"
req GET /api/v1/projects "$AMAKER"
expect_status 200 "seed fix: GET /projects as assets maker (R-ASSETS2)"
req GET /api/v1/asset-books "$AMAKER"
expect_status 200 "GET /asset-books (corporate book seeded, assets:read)"
expect_json "(j.data.some(b=>b.code==='CORPORATE')||false)" "true" "seeded CORPORATE book listed"
req POST /api/v1/asset-books "$AMAKER" "{\"code\":\"SMOKE-ABK-$RUN\",\"name\":\"Smoke Tax Book\",\"currency\":\"BDT\",\"basis\":\"tax\"}"
expect_status 403 "maker-only role cannot create books (assets:approve gate)"
req POST /api/v1/asset-books "$ACHECK" "{\"code\":\"SMOKE-ABK-$RUN\",\"name\":\"Smoke Tax Book\",\"currency\":\"BDT\",\"basis\":\"tax\"}"
expect_status 201 "POST /asset-books (tax book, assets:approve)"
TBOOK=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/asset-books/$TBOOK/policies" "$ACHECK" '{"method":"StraightLine","usefulLifeMonths":60,"rate":null,"residualRate":0,"effectiveFrom":"2026-01-01"}'
expect_status 201 "POST /asset-books/{id}/policies (effective-dated method version)"
req POST /api/v1/assets "$ASSETS" "{\"tag\":\"SMOKE-FA-$RUN\",\"serial\":\"SMOKE-SN-$RUN\",\"name\":\"Smoke Asset\",\"category\":\"Equipment\",\"cost\":600,\"locationId\":\"LOC-A1\"}"
expect_status 201 "POST /assets (draft)"
FA=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/assets/$FA/capitalizations" "$ASSETS" "{\"sourceProjectId\":null,\"amount\":600}" "Idempotency-Key: $RUN-cap"
expect_status 201 "POST capitalizations (CIP proposal)"
CAPEVT=$(printf '%s' "$BODY" | jget 'j.data.event.id')
req POST "/api/v1/assets/$FA/capitalizations/$CAPEVT/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves capitalization (Dr 1600 / Cr 1610, in service)"
req GET "/api/v1/assets/$FA/schedules" "$ASSETS"
expect_status 200 "GET /assets/{id}/schedules (corporate book default)"
expect_json "(j.data.lines.length>0&&j.data.lines[0].amount===10)&&j.data.bookCode==='CORPORATE'" "true" "corporate schedule: 60 months at 10.00 (047 golden)"
req POST "/api/v1/assets/$FA/tax-profiles" "$ASSETS" "{\"bookCode\":\"SMOKE-ABK-$RUN\",\"jurisdiction\":\"BD\",\"profileVersion\":\"SMOKE-TP-$RUN\",\"effectiveFrom\":\"2026-01-01\"}"
expect_status 201 "POST /assets/{id}/tax-profiles (enrolls the asset on the tax book)"
req POST /api/v1/assets/depreciation-runs "$ASSETS" "{\"periodId\":\"SMOKE-C-$RUN\",\"book\":\"CORPORATE\"}" "Idempotency-Key: $RUN-dep-c"
expect_status 200 "POST depreciation-runs (corporate book)"
req POST /api/v1/assets/depreciation-runs "$ASSETS" "{\"periodId\":\"SMOKE-C-$RUN\",\"book\":\"CORPORATE\"}" "Idempotency-Key: $RUN-dep-c"
expect_status 200 "replay the SAME run key -> 200 replayed (048 AC1)"
req POST /api/v1/assets/depreciation-runs "$ASSETS" "{\"periodId\":\"SMOKE-C-$RUN\",\"book\":\"CORPORATE\"}" "Idempotency-Key: $RUN-dep-c2"
expect_status 409 "same period, different key -> 409 (per-book period invariant)"
req POST /api/v1/assets/depreciation-runs "$ASSETS" "{\"periodId\":\"SMOKE-T-$RUN\",\"book\":\"SMOKE-ABK-$RUN\"}" "Idempotency-Key: $RUN-dep-t"
expect_status 200 "POST depreciation-runs (tax book, same period ok — 042 AC2 isolation)"
req POST /api/v1/assets/depreciation-runs "$AMAKER" "{\"periodId\":\"SMOKE-D-$RUN\",\"book\":\"CORPORATE\"}"
expect_status 403 "maker-only role cannot post runs (assets:approve gate)"
req POST "/api/v1/assets/$FA/disposals" "$ASSETS" "{\"proceeds\":590,\"reason\":\"Smoke scrappage\"}" "Idempotency-Key: $RUN-dis"
expect_status 201 "POST disposals (gain/loss preview)"
DISEVT=$(printf '%s' "$BODY" | jget 'j.data.event.id')
req POST "/api/v1/assets/$FA/disposals/$DISEVT/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves disposal (terminal, schedules stop)"
req GET "/api/v1/assets/$FA/schedules?book=CORPORATE" "$ASSETS"
expect_status 200 "GET schedules after disposal"
expect_json "(j.data.lines.every(l=>l.posted)||false)" "true" "only posted lines survive the disposal cutoff (047 AC3)"

say "ASSETS-deep P2: capitalization lines, count campaigns, timeline (043/044ext/045/052/054)"
# section-scoped P2 block — textual union with the P1 block above (fresh asset + campaign only).
req POST /api/v1/assets "$ASSETS" "{\"tag\":\"SMOKE-FAP2-$RUN\",\"serial\":\"SMOKE-SN2-$RUN\",\"name\":\"Smoke Asset P2\",\"category\":\"Equipment\",\"cost\":100,\"locationId\":\"LOC-A1\"}"
expect_status 201 "POST /assets (P2 draft)"
FAP2=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/assets/$FAP2/capitalizations" "$ASSETS" "{\"sourceProjectId\":null,\"amount\":100}" "Idempotency-Key: $RUN-cap2"
expect_status 201 "POST /assets/{id}/capitalizations (P2 asset to active)"
CAPEVT2=$(printf '%s' "$BODY" | jget 'j.data.event.id')
req POST "/api/v1/assets/$FAP2/capitalizations/$CAPEVT2/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves P2 capitalization"
req POST /api/v1/asset-count-campaigns "$ASSETS" "{\"name\":\"Smoke Count $RUN\",\"snapshotDate\":\"$(date -u +%F)\"}" "Idempotency-Key: $RUN-ccm"
expect_status 201 "POST /asset-count-campaigns (snapshot population)"
CCM=$(printf '%s' "$BODY" | jget 'j.data.id')
expect_json 'j.data.populationSize >= 1' "true" "campaign snapshots its population (052 AC1)"
req POST "/api/v1/asset-count-campaigns/$CCM/scans" "$ASSETS" "{\"assetId\":\"$FAP2\",\"countedLocationId\":\"LOC-A1\"}"
expect_status 201 "POST /asset-count-campaigns/{id}/scans"
req POST "/api/v1/asset-count-campaigns/$CCM/scans" "$ASSETS" "{\"assetId\":\"$FAP2\",\"countedLocationId\":\"LOC-A1\"}"
expect_status 200 "re-scan of the same tag is a flagged duplicate, not an error (052 AC2)"
expect_json 'j.data.duplicate' "true" "duplicate scan flagged without double counting"
req POST "/api/v1/asset-count-campaigns/$CCM/reconciliations" "$ASSETS" '{}'
expect_status 201 "POST /asset-count-campaigns/{id}/reconciliations (proposes, never overwrites)"
req POST "/api/v1/asset-count-campaigns/$CCM/reconciliations/approvals" "$AMAKER" '{}'
expect_status 403 "maker-only role cannot approve reconciliation (assets:approve gate)"
req POST "/api/v1/asset-count-campaigns/$CCM/reconciliations/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves reconciliation (ratifies proposals, register untouched)"
req POST "/api/v1/asset-count-campaigns/$CCM/reconciliations/approvals" "$ACHECK" '{}'
expect_status 409 "second reconciliation approval is a state conflict"
req GET "/api/v1/assets/$FAP2/timeline" "$ASSETS"
expect_status 200 "GET /assets/{id}/timeline (054 read-projection)"
expect_json "Array.isArray(j.data.maintenance) && Array.isArray(j.data.links)" "true" "timeline carries maintenance + links arrays"
req GET /api/v1/asset-count-campaigns "$AMAKER"
expect_status 200 "GET /asset-count-campaigns (maker role reads campaigns)"

say "ASSETS-deep P4: project cost control — wbs/baselines/budgets/commitments/actuals/expenses/change-requests/waiver (002ext/003ext/005-014/019ext)"
# section-scoped P4 block — textual union with the P1/P2 blocks above (fresh project only).
req POST /api/v1/projects "$ASSETS" "{\"name\":\"Smoke P4 Project $RUN\",\"budget\":10000,\"managerId\":\"U-001\"}"
expect_status 201 "POST /projects (P4 fixture)"
PRJ=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/projects/$PRJ/status" "$ASSETS" '{"to":"Active"}'
expect_status 200 "lifecycle Planned -> Active (002ext machine)"
req POST "/api/v1/projects/$PRJ/status" "$ASSETS" '{"to":"Closed"}'
expect_status 409 "Planned -> Closed refused by the transition guard (002 AC2)"
req POST "/api/v1/projects/$PRJ/wbs-groups" "$ASSETS" "{\"code\":\"SITE\",\"name\":\"Site works\",\"budgetAmount\":5000}" "Idempotency-Key: $RUN-wbs"
expect_status 201 "POST wbs-groups (single-level WBS, Q-A6)"
WG=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/projects/$PRJ/tasks" "$ASSETS" '{"name":"Smoke WBS task","hoursEstimate":8}'
expect_status 201 "POST /projects/{id}/tasks (P4 child task)"
TSK=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/projects/$PRJ/wbs-groups/$WG/reclassifications" "$AMAKER" "{\"taskId\":\"$TSK\",\"reason\":\"smoke\"}"
expect_status 403 "maker-only role cannot reclassify posted work (projects:approve gate)"
req POST "/api/v1/projects/$PRJ/wbs-groups/$WG/reclassifications" "$ACHECK" "{\"taskId\":\"$TSK\",\"reason\":\"smoke\"}"
expect_status 200 "checker reclassifies the task into the group (authorized event)"
req GET "/api/v1/projects/$PRJ/wbs-groups" "$AMAKER"
expect_status 200 "GET wbs-groups (maker reads the rollup)"
expect_json '(j.data.find(g=>g.code==="SITE")||{rollupHoursEstimate:0}).rollupHoursEstimate===8' "true" "rollup identity: group total = sum of children (003 AC3)"
req POST "/api/v1/projects/$PRJ/baselines" "$ASSETS" "{\"effectiveDate\":\"$(date -u +%F)\",\"budgetAmount\":10000}"
expect_status 201 "POST baselines (pending v1 snapshot)"
BL=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/projects/$PRJ/baselines/$BL/approvals" "$ASSETS" '{}'
expect_status 409 "proposer cannot approve their own baseline (maker-checker)"
req POST "/api/v1/projects/$PRJ/baselines/$BL/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves baseline v1 (immutable snapshot)"
req POST "/api/v1/projects/$PRJ/budget-lines" "$ASSETS" "{\"category\":\"Materials\",\"periodId\":\"$(date -u +%Y-%m)\",\"periodStart\":\"$(date +%Y-%m-01)\",\"periodEnd\":\"$(date +%Y-%m-28)\",\"amount\":1000,\"overLimitPolicy\":\"Block\"}"
expect_status 201 "POST budget-lines (project+category+period, Q-A6)"
req POST "/api/v1/projects/$PRJ/commitments" "$ASSETS" "{\"sourceSystemId\":\"PO-SMK-$RUN\",\"sourceVersion\":1,\"sourceType\":\"PurchaseOrder\",\"category\":\"Materials\",\"periodId\":\"$(date -u +%Y-%m)\",\"amount\":100}" "Idempotency-Key: $RUN-cmt"
expect_status 201 "POST commitments (consumes the commitments column)"
CMT=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/projects/$PRJ/commitments" "$ASSETS" "{\"sourceSystemId\":\"PO-SMK-$RUN\",\"sourceVersion\":1,\"sourceType\":\"PurchaseOrder\",\"category\":\"Materials\",\"periodId\":\"$(date -u +%Y-%m)\",\"amount\":100}"
expect_status 200 "same source id+version replays the SAME commitment (011 AC1)"
req POST "/api/v1/projects/$PRJ/actuals" "$ASSETS" "{\"sourceKey\":\"ACT-SMK-$RUN\",\"category\":\"Materials\",\"periodId\":\"$(date -u +%Y-%m)\",\"accountingDate\":\"$(date -u +%F)\",\"amount\":200}" "Idempotency-Key: $RUN-act"
expect_status 201 "POST actuals (idempotent source key)"
ACT=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/projects/$PRJ/actuals" "$ASSETS" "{\"sourceKey\":\"ACT-SMK-$RUN\",\"category\":\"Materials\",\"periodId\":\"$(date -u +%Y-%m)\",\"accountingDate\":\"$(date -u +%F)\",\"amount\":200}"
expect_status 200 "replay of the same source key returns the SAME actual (012 AC1)"
req GET "/api/v1/projects/$PRJ/budget-lines" "$ASSETS"
expect_status 200 "GET budget-lines (consumption board)"
expect_json '(j.data.find(l=>l.category==="Materials")||{}).available===700' "true" "budget identity: 1000 - 200 actuals - 100 commitments = 700 (013 AC1)"
req POST "/api/v1/projects/$PRJ/actuals" "$ASSETS" "{\"sourceKey\":\"ACT-SMK-OV-$RUN\",\"category\":\"Materials\",\"periodId\":\"$(date -u +%Y-%m)\",\"accountingDate\":\"$(date -u +%F)\",\"amount\":800}"
expect_status 409 "over-limit under the block policy refused (013 AC2)"
req POST "/api/v1/projects/$PRJ/actuals/$ACT/reversals" "$ACHECK" '{"reason":"smoke correction"}'
expect_status 201 "reversal is a NEW linked row — posted actual immutable (012 AC2)"
req POST "/api/v1/projects/$PRJ/expenses" "$ASSETS" "{\"category\":\"Travel\",\"expenseDate\":\"$(date -u +%F)\",\"amount\":5000,\"currency\":\"BDT\"}"
expect_status 400 "over-threshold expense without evidence refused (010 AC2)"
req POST "/api/v1/projects/$PRJ/expenses" "$ASSETS" "{\"category\":\"Travel\",\"expenseDate\":\"$(date -u +%F)\",\"amount\":250,\"currency\":\"BDT\"}"
expect_status 201 "below-threshold expense posts"
req POST "/api/v1/projects/$PRJ/time-entries" "$ASSETS" "{\"workerId\":\"WKR-NONE\",\"workDate\":\"$(date -u +%F)\",\"hours\":0}"
expect_status 400 "zero-duration time entry rejected (008 AC1)"
req POST "/api/v1/projects/$PRJ/change-requests" "$ASSETS" "{\"title\":\"Smoke CR $RUN\",\"budgetImpact\":250}"
expect_status 201 "POST change-requests (pending, non-effective)"
CR=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/projects/$PRJ/change-requests/$CR/approvals" "$AMAKER" '{}'
expect_status 403 "maker-only role cannot approve change requests"
req POST "/api/v1/projects/$PRJ/change-requests/$CR/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves CR (effective revision lands)"
req GET "/api/v1/projects/$PRJ/baselines/variance" "$ASSETS"
expect_status 200 "GET baselines/variance (unbaselined label never zero-variance)"
expect_json 'j.data.basis==="baselined"&&j.data.variance.budget===250' "true" "variance vs the untouched v1 snapshot after the CR (005 AC2)"
req POST "/api/v1/projects/$PRJ/closure-waivers" "$AMAKER" "{\"reason\":\"smoke\",\"expiresAt\":\"2030-01-01T00:00:00Z\"}"
expect_status 403 "maker-only role cannot grant closure waivers (019 AC2 authorized role)"
req POST "/api/v1/projects/$PRJ/closure-waivers" "$ACHECK" "{\"reason\":\"smoke deadline\",\"expiresAt\":\"2030-01-01T00:00:00Z\"}" "Idempotency-Key: $RUN-wvr"
expect_status 201 "closure waiver granted (authorized role + reason + expiry)"
req GET "/api/v1/projects/$PRJ/closure-waivers" "$ASSETS"
expect_status 200 "GET closure-waivers (current grant readable)"
say "ASSETS-deep P6: service backbone — offerings, entitlements, SLA calendar, routing, work orders, dispatch, taxonomy, escalations (021-033)"
# section-scoped P6 block — textual union with the P1/P2 blocks above (fresh offerings/calendar/
# cases/WOs only). Maker/checker pairing: U-005 (R-ASSETS) writes and approves; U-016 (R-ASSETS2,
# maker-only) reads/writes but is 403 on the cases:approve (escalations) and swo:approve
# (completions) gates.
req POST /api/v1/service-offerings "$ASSETS" "{\"code\":\"SMOKE-SOF-$RUN\",\"name\":\"Smoke Field Repair\",\"version\":1,\"category\":\"Repair\",\"channels\":[\"Web\"],\"defaultPriority\":\"High\",\"effectiveFrom\":\"2026-01-01T00:00:00Z\"}"
expect_status 201 "POST /service-offerings (catalog maintenance, 021)"
SOF=$(printf '%s' "$BODY" | jget 'j.data.id')
req GET "/api/v1/service-offerings/resolve?channel=Web&category=Repair&code=SMOKE-SOF-$RUN" "$ASSETS"
expect_status 200 "GET /service-offerings/resolve returns the active version (021 AC1)"
req POST "/api/v1/service-offerings/$SOF/retirements" "$ASSETS" '{}'
expect_status 200 "POST /service-offerings/{id}/retirements (021 AC2)"
req GET "/api/v1/service-offerings/resolve?channel=Web&category=Repair&code=SMOKE-SOF-$RUN" "$ASSETS"
expect_status 409 "resolve of a retired offering hits the inactive-offering exception (021 AC2)"
req GET /api/v1/service-offerings "$AMAKER"
expect_status 200 "GET /service-offerings keeps the retired row visible (history)"

req POST /api/v1/entitlement-rules "$ASSETS" "{\"contractId\":\"SMOKE-CTR-$RUN\",\"contractVersion\":1,\"accountId\":\"SMOKE-ACC-$RUN\",\"precedence\":2,\"effectiveFrom\":\"2026-01-01T00:00:00Z\"}"
expect_status 201 "POST /entitlement-rules"
req POST /api/v1/entitlement-determinations "$ASSETS" "{\"accountId\":\"SMOKE-ACC-$RUN\",\"at\":\"2026-06-01T00:00:00Z\"}"
expect_status 200 "POST /entitlement-determinations selects by precedence (025 AC1)"
expect_json 'j.data.coverage' "Covered" "determination reports Covered with the selection"
expect_json 'j.data.selectedContractId' "SMOKE-CTR-$RUN" "determination names the selected contract (025 AC3)"
req POST /api/v1/entitlement-determinations "$ASSETS" "{\"accountId\":\"SMOKE-ACC-OTHER-$RUN\",\"at\":\"2026-06-01T00:00:00Z\"}"
expect_status 200 "out-of-coverage stays serviceable"
expect_json 'j.data.excludedFromCoveredBilling' "true" "out-of-coverage flagged, excluded from covered billing (025 AC2)"

req POST /api/v1/sla-calendars "$ASSETS" "{\"code\":\"SMOKE-SLC-$RUN\",\"name\":\"Smoke Calendar\",\"timeZone\":\"UTC\",\"intervals\":[{\"days\":[0,1,2,3,4,5,6],\"start\":\"09:00\",\"end\":\"17:00\"}],\"holidays\":[],\"targets\":{\"high\":8,\"medium\":16,\"low\":24}}"
expect_status 201 "POST /sla-calendars (target-rule config, 026)"
SLC=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST /api/v1/service-cases "$ASSETS" "{\"title\":\"Smoke P6 case\",\"channel\":\"Web\",\"requesterId\":\"$ACHECK\",\"priority\":\"High\"}"
expect_status 201 "POST /service-cases (P6 fixture)"
P6CASE=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/sla-calendars/$SLC/instances" "$ASSETS" "{\"caseId\":\"$P6CASE\",\"clock\":\"Resolution\",\"priority\":\"High\",\"startAt\":\"2027-03-12T16:00:00Z\"}"
expect_status 201 "POST /sla-calendars/{id}/instances computes the business-time due instant"
expect_json 'j.data.targetRuleVersion' "1" "SLA instance carries the target rule version (026 AC2)"
req POST "/api/v1/service-cases/$P6CASE/pauses" "$ASSETS" "{\"reason\":\"customer-data\",\"startedAt\":\"2027-03-12T16:05:00Z\"}"
expect_status 409 "pause in a non-waiting state is a state conflict (027 AC2)"
req POST "/api/v1/service-cases/$P6CASE/transitions" "$ASSETS" '{"status":"InProgress","reason":"smoke"}'
expect_status 200 "transition InProgress"
req POST "/api/v1/service-cases/$P6CASE/transitions" "$ASSETS" '{"status":"Waiting","reason":"smoke"}'
expect_status 200 "transition Waiting"
req POST "/api/v1/service-cases/$P6CASE/pauses" "$ASSETS" "{\"reason\":\"customer-data\",\"startedAt\":\"2027-03-12T16:05:00Z\"}"
expect_status 201 "POST /service-cases/{id}/pauses opens one bounded interval (027 AC1)"
req POST "/api/v1/service-cases/$P6CASE/pauses" "$AMAKER" "{\"reason\":\"customer-data\",\"startedAt\":\"2027-03-12T16:06:00Z\"}"
expect_status 409 "second pause while open is a conflict — intervals never overlap"
req POST "/api/v1/service-cases/$P6CASE/resumes" "$AMAKER" "{\"reason\":\"customer-replied\",\"resumedAt\":\"2027-03-12T16:35:00Z\"}"
expect_status 200 "POST /service-cases/{id}/resumes reconciles elapsed business time (027 AC3)"

req POST /api/v1/work-orders "$ASSETS" "{\"caseId\":\"$P6CASE\",\"sourceLink\":\"SMOKE-WO1-$RUN\",\"title\":\"Smoke belt swap\",\"requiresLabor\":true,\"requiresParts\":false,\"requiresInspection\":false,\"requiresEvidence\":true}"
expect_status 201 "POST /work-orders (swo:write, 029)"
WO=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST /api/v1/work-orders "$ASSETS" "{\"caseId\":\"$P6CASE\",\"sourceLink\":\"SMOKE-WO1-$RUN\",\"title\":\"Smoke belt swap\",\"requiresLabor\":true,\"requiresParts\":false,\"requiresInspection\":false,\"requiresEvidence\":true}"
expect_status 200 "conversion retry returns the EXISTING work order (029 edge)"
req POST "/api/v1/work-orders/$WO/completions" "$AMAKER" '{"laborHours":2,"evidenceRef":"SMOKE-EV-1"}'
expect_status 403 "maker-only role cannot complete a work order (swo:approve gate)"
req POST "/api/v1/work-orders/$WO/completions" "$ASSETS" '{"laborHours":0,"evidenceRef":null}'
expect_status 409 "completion blocked naming the mandatory gaps (029 AC2)"
expect_json 'j.error.code' "WO_COMPLETION_BLOCKED" "block carries the machine-readable code"
# P7 acceptance gate (F-2): the evidenceRef must be a REAL acceptance-evidence row —
# capture one first (mirrors the amended P6 pinned fixture), then complete with its id
EVCHECKSUM="$(printf '%s' "smoke-p6-acceptance-$RUN" | sha256sum | cut -d' ' -f1)"
req POST "/api/v1/work-orders/$WO/acceptance-evidence" "$ASSETS" "{\"method\":\"Signature\",\"signerName\":\"Line Technician\",\"checksum\":\"$EVCHECKSUM\"}"
expect_status 201 "acceptance evidence captured before closure (029 AC2)"
EV=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/work-orders/$WO/completions" "$ASSETS" "{\"laborHours\":2,\"evidenceRef\":\"$EV\"}"
expect_status 200 "checker completes the work order"
req GET "/api/v1/service-cases/$P6CASE" "$ASSETS"
expect_status 200 "GET /service-cases/{id} derives the WO summary (029 AC3)"
expect_json 'j.data.woSummary.completed' "1" "case summary counts the completed WO without overwriting history"

req POST /api/v1/technician-profiles "$ASSETS" "{\"technicianId\":\"SMOKE-TECH-$RUN\",\"skills\":[\"Electrical\"],\"maxConcurrent\":1,\"unavailable\":[]}"
expect_status 201 "POST /technician-profiles (030 capacity config)"
req POST /api/v1/technician-assignments "$AMAKER" "{\"workOrderId\":\"$WO\",\"technicianId\":\"SMOKE-TECH-$RUN\",\"requiredSkills\":[\"Plumbing\"],\"windowStart\":\"2027-03-15T12:00:00Z\",\"windowEnd\":\"2027-03-15T14:00:00Z\"}"
expect_status 409 "assignment without the mandatory skill is rejected (030 AC1)"
req POST /api/v1/technician-assignments "$AMAKER" "{\"workOrderId\":\"$WO\",\"technicianId\":\"SMOKE-TECH-$RUN\",\"requiredSkills\":[\"Electrical\"],\"windowStart\":\"2027-03-15T12:00:00Z\",\"windowEnd\":\"2027-03-15T14:00:00Z\"}"
expect_status 201 "swo:write dispatch books the appointment (030)"
TAP=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/technician-assignments/$TAP/reschedules" "$ASSETS" '{"windowStart":"2027-03-15T14:00:00Z","windowEnd":"2027-03-15T16:00:00Z"}'
expect_status 200 "reschedule records the old and new window (030 AC3)"
expect_json 'j.data.previousWindow.start' "2027-03-15T12:00:00+00:00" "previous window preserved"

req POST /api/v1/service-taxonomy-codes "$ASSETS" "{\"code\":\"SMOKE-RES-$RUN\",\"kind\":\"Resolution\",\"description\":\"Smoke resolution\"}"
expect_status 201 "POST /service-taxonomy-codes (033)"
STC=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/service-taxonomy-codes/$STC/retirements" "$ASSETS" '{}'
expect_status 200 "POST /service-taxonomy-codes/{id}/retirements"
req POST "/api/v1/service-cases/$P6CASE/resolution" "$ASSETS" "{\"resolutionCode\":\"SMOKE-RES-$RUN\"}"
expect_status 400 "new resolution with a retired KNOWN code is rejected (033 AC2)"
expect_json 'j.error.code' "TAXONOMY_CODE_INVALID" "inactive codes are historical-only"

req POST "/api/v1/service-cases/$P6CASE/escalations" "$AMAKER" '{"ruleVersion":1,"steps":[{"stepId":"SMOKE-S1","thresholdHours":0}]}'
expect_status 403 "maker-only role cannot fire escalations (cases:approve gate)"
req POST "/api/v1/service-cases/$P6CASE/escalations" "$ASSETS" '{"ruleVersion":1,"steps":[{"stepId":"SMOKE-S1","thresholdHours":0},{"stepId":"SMOKE-S2","thresholdHours":10000}]}'
expect_status 200 "POST /service-cases/{id}/escalations evaluates the steps (037)"
expect_json 'j.data.steps.find(s=>s.stepId==="SMOKE-S1").fired' "true" "crossed threshold fires"
expect_json 'j.data.steps.find(s=>s.stepId==="SMOKE-S2").fired' "false" "uncrossed threshold does not fire"
req POST "/api/v1/service-cases/$P6CASE/escalations" "$ASSETS" '{"ruleVersion":1,"steps":[{"stepId":"SMOKE-S1","thresholdHours":0}]}'
expect_status 200 "re-evaluation is retained, not re-fired (037 AC1)"
expect_json "j.data.steps.find(s=>s.stepId==='SMOKE-S1').notificationAttempts" "1" "exactly-once: one queued notification attempt"
say "ASSETS-deep P3: custody-as-of, revaluations, disposal handoffs, leases, insurance, register recon (051/053/055/056/057/058/059)"
# section-scoped P3 block — textual union with the P1/P2 blocks above (fresh assets only).
req POST /api/v1/assets "$ASSETS" "{\"tag\":\"SMOKE-FAP3-$RUN\",\"serial\":\"SMOKE-SN3-$RUN\",\"name\":\"Smoke Asset P3\",\"category\":\"Equipment\",\"cost\":600,\"locationId\":\"LOC-A1\"}"
expect_status 201 "POST /assets (P3 draft)"
FAP3=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/assets/$FAP3/capitalizations" "$ASSETS" "{\"sourceProjectId\":null,\"amount\":600}" "Idempotency-Key: $RUN-cap3"
expect_status 201 "POST /assets/{id}/capitalizations (P3 asset to active)"
CAP3=$(printf '%s' "$BODY" | jget 'j.data.event.id')
req POST "/api/v1/assets/$FAP3/capitalizations/$CAP3/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves P3 capitalization"

# 051: transfer + as-of custody history (one negative per gate: missing date is a 400)
req POST "/api/v1/assets/$FAP3/transfers" "$ASSETS" "{\"toLocationId\":\"LOC-B1\",\"effectiveAt\":\"$(date -u +%FT%TZ)\"}"
expect_status 201 "POST /assets/{id}/transfers (effective-dated custody event)"
req GET "/api/v1/assets/$FAP3/custody-as-of?date=$(date -u +%F)" "$ASSETS"
expect_status 200 "GET /assets/{id}/custody-as-of (051 AC3 as-of report)"
expect_json 'j.data.locationId' "LOC-B1" "as-of today returns the transferred-to location"
req GET "/api/v1/assets/$FAP3/custody-as-of" "$ASSETS"
expect_status 400 "custody-as-of without a date is a validation error"

# 053: evidence-gated revaluation with preview + maker-checker approval; posted immutable
req POST "/api/v1/assets/$FAP3/revaluations" "$ASSETS" "{\"bookCode\":\"CORPORATE\",\"adjustmentAmount\":100,\"evidenceRef\":\"SMOKE-VAL-$RUN\",\"reason\":\"Smoke appraisal uplift\"}" "Idempotency-Key: $RUN-arv"
expect_status 201 "POST /assets/{id}/revaluations (evidence-gated proposal)"
expect_json 'j.data.preview.resultingAmount' "700" "preview identity: prior + adjustment = resulting (053 AC2)"
ARV=$(printf '%s' "$BODY" | jget 'j.data.revaluation.id')
req POST "/api/v1/assets/$FAP3/revaluations/$ARV/approvals" "$AMAKER" '{}'
expect_status 403 "maker-only role cannot approve revaluation (assets:approve gate)"
req POST "/api/v1/assets/$FAP3/revaluations/$ARV/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves revaluation (journal posts)"
req POST "/api/v1/assets/$FAP3/revaluations/$ARV/approvals" "$ACHECK" '{}'
expect_status 409 "posted revaluation is immutable (053 AC3)"

# 055 ext + 056: disposal with estimated proceeds -> handoff (replay-safe) + exception queue
req POST "/api/v1/assets/$FAP3/disposals" "$ASSETS" "{\"proceeds\":0,\"reason\":\"Smoke P3 scrappage\",\"proceedsEstimated\":true}" "Idempotency-Key: $RUN-dis3"
expect_status 201 "POST /assets/{id}/disposals (estimate path)"
DISEVT3=$(printf '%s' "$BODY" | jget 'j.data.event.id')
req POST "/api/v1/assets/$FAP3/disposals/$DISEVT3/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves P3 disposal"
req POST /api/v1/asset-disposal-handoffs "$ASSETS" "{\"assetId\":\"$FAP3\",\"disposalEventId\":\"$DISEVT3\",\"externalTransactionId\":\"SMOKE-EXT-$RUN\",\"correlationId\":\"SMOKE-COR-$RUN\"}" "Idempotency-Key: $RUN-adh1"
expect_status 201 "POST /asset-disposal-handoffs (acknowledged handoff)"
ADH=$(printf '%s' "$BODY" | jget 'j.data.handoff.id')
expect_json 'j.data.handoff.settlementPending' "true" "estimate path flags final settlement pending (055 ext)"
req POST /api/v1/asset-disposal-handoffs "$ASSETS" "{\"assetId\":\"$FAP3\",\"disposalEventId\":\"$DISEVT3\",\"externalTransactionId\":\"SMOKE-EXT-$RUN\"}" "Idempotency-Key: $RUN-adh2"
expect_status 200 "replay with the same external id returns the SAME handoff (056 AC1)"
req POST /api/v1/asset-disposal-handoffs "$ASSETS" "{\"assetId\":\"$FAP3\",\"disposalEventId\":\"$DISEVT3\",\"externalTransactionId\":\"SMOKE-EXT-BAD-$RUN\",\"lines\":[{\"accountCode\":\"1600\",\"accountName\":\"Fixed Asset - Cost\",\"debit\":100,\"credit\":0}]}" "Idempotency-Key: $RUN-adh3"
expect_status 201 "unbalanced candidate lands as an Exception handoff (056 AC2)"
expect_json 'j.data.handoff.status' "Exception" "unbalanced candidate does not post"
req GET /api/v1/asset-disposal-handoffs/exceptions "$ASSETS"
expect_status 200 "GET /asset-disposal-handoffs/exceptions (visible queue)"
req POST "/api/v1/asset-disposal-handoffs/$ADH/receipts" "$ASSETS" "{\"receiptRef\":\"SMOKE-RCP-$RUN\"}"
expect_status 200 "later receipt links to the existing disposal without reposting (056 edge)"
expect_json 'j.data.settlementPending' "false" "receipt link clears the settlement-pending flag"

# 057: lease facts — the module refuses derived liability measurement
req POST /api/v1/asset-leases "$AMAKER" "{\"assetId\":\"$FAP3\",\"contractRef\":\"\",\"startDate\":\"2026-01-01\",\"effectiveDate\":\"2026-01-01\",\"bookCode\":\"CORPORATE\",\"sourceVersion\":\"\"}"
expect_status 400 "lease import without contract/source version is a validation error"
req POST /api/v1/asset-leases "$ASSETS" "{\"assetId\":\"$FAP3\",\"contractRef\":\"SMOKE-LSE-$RUN\",\"startDate\":\"2026-01-01\",\"effectiveDate\":\"2026-01-01\",\"bookCode\":\"CORPORATE\",\"sourceVersion\":\"v1\",\"leaseLiability\":500}"
expect_status 400 "the module REFUSES derived lease liability (057 AC3)"
req POST /api/v1/asset-leases "$ASSETS" "{\"assetId\":\"$FAP3\",\"contractRef\":\"SMOKE-LSE-$RUN\",\"startDate\":\"2026-01-01\",\"effectiveDate\":\"2026-01-01\",\"bookCode\":\"CORPORATE\",\"sourceVersion\":\"v1\"}" "Idempotency-Key: $RUN-ale"
expect_status 201 "POST /asset-leases (reference facts only)"
req GET "/api/v1/assets/$FAP3/lease" "$ASSETS"
expect_status 200 "GET /assets/{id}/lease (057 AC1 ownership/lease status + contract ref)"
expect_json 'j.data.ownershipStatus' "Leased" "asset reads as Leased with the contract reference"

# 058: insurance policies as labeled measures (needs an ACTIVE asset — fresh one)
req POST /api/v1/assets "$ASSETS" "{\"tag\":\"SMOKE-FAI3-$RUN\",\"serial\":\"SMOKE-SNI3-$RUN\",\"name\":\"Smoke Insured P3\",\"category\":\"Equipment\",\"cost\":600,\"locationId\":\"LOC-A1\"}"
expect_status 201 "POST /assets (P3 insured draft)"
FAI3=$(printf '%s' "$BODY" | jget 'j.data.id')
req POST "/api/v1/assets/$FAI3/capitalizations" "$ASSETS" "{\"sourceProjectId\":null,\"amount\":600}" "Idempotency-Key: $RUN-cap4"
CAPI3=$(printf '%s' "$BODY" | jget 'j.data.event.id')
req POST "/api/v1/assets/$FAI3/capitalizations/$CAPI3/approvals" "$ACHECK" '{}'
expect_status 200 "checker approves insured-asset capitalization"
req POST /api/v1/asset-insurance-policies "$ASSETS" "{\"assetId\":\"$FAI3\",\"policyNumber\":\"SMOKE-POL-$RUN\",\"provider\":\"Delta Insurance\",\"insuredValue\":500,\"valuationDate\":\"$(date -u +%F)\",\"effectiveFrom\":\"$(date -u +%F)\",\"effectiveTo\":null,\"coverageScope\":\"Full asset\"}" "Idempotency-Key: $RUN-aip"
expect_status 201 "POST /asset-insurance-policies (058 policy version)"
req GET "/api/v1/assets/$FAI3/insurance" "$ASSETS"
expect_status 200 "GET /assets/{id}/insurance (distinct labeled measures)"
expect_json 'j.data.measures.insuranceValue' "500" "insurance value is its own labeled measure"
expect_json 'j.data.measures.carryingValue' "600" "carrying value stays the register measure (058 AC1)"

# 059: register reconciliation — provisional while the GL period is open, sign-off gates
req POST /api/v1/asset-register-reconciliations "$ASSETS" "{\"periodId\":\"SMOKE-RP-$RUN\",\"bookCode\":\"CORPORATE\"}" "Idempotency-Key: $RUN-arr"
expect_status 201 "POST /asset-register-reconciliations (variance + drilldown)"
ARR=$(printf '%s' "$BODY" | jget 'j.data.reconciliation.id')
expect_json 'j.data.reconciliation.provisional' "true" "unidentifiable period keeps the recon provisional (059 edge)"
req POST "/api/v1/asset-register-reconciliations/$ARR/sign-offs" "$AMAKER" '{}'
expect_status 403 "maker-only role cannot sign off a reconciliation"
req POST "/api/v1/asset-register-reconciliations/$ARR/sign-offs" "$ASSETS" '{}'
expect_status 409 "the preparer cannot review their own reconciliation"
req POST "/api/v1/asset-register-reconciliations/$ARR/sign-offs" "$ACHECK" '{}'
expect_status 409 "final sign-off blocked while the GL period is not final (GL_PERIOD_NOT_FINAL)"
req GET "/api/v1/asset-register-reconciliations/$ARR" "$ASSETS"
expect_status 200 "GET /asset-register-reconciliations/{id} (stored snapshot + drilldown)"
