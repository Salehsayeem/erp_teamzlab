// FINANCE service module — the single API boundary for the finance admin screens
// (currency/FX master, dimensions, number-series). Components never call fetch
// directly (CLAUDE.md services rule); this file imports `apiFetch` from ./api
// and never edits it.

import { apiFetch } from "./api";

// --- Domain types (camelCase mirrors of the api projections) -----------------

export type Currency = { id: string; code: string; name: string; decimalScale: number; active: boolean };

export type FxRate = {
  id: string;
  baseCurrency: string;
  quoteCurrency: string;
  rateDate: string;
  rateType: string;
  rate: number;
  precision: number;
  source: string;
  retrievedAt: string;
  status: string;
  createdBy: string;
  approvedBy: string | null;
  approvedAt: string | null;
};

export type DimensionSet = { id: string; code: string; name: string; required: boolean; active: boolean };

export type DimensionValue = {
  id: string;
  setCode: string;
  value: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  active: boolean;
};

export type NumberSeriesRow = { prefix: string; lastValue: number | null; lastNumber: string; voidedCount: number };

// FINANCE-deep P1 (004/062/063): fiscal calendars, period status board, close checklists
export type CalendarPeriod = { name: string; startDate: string; endDate: string; isAdjustment: boolean };

export type FiscalCalendar = {
  id: string;
  name: string;
  year: number;
  pattern: string;
  startDate: string;
  endDate: string;
  activated: boolean;
  activatedBy: string | null;
  activatedAt: string | null;
  periods: CalendarPeriod[];
};

export type FiscalPeriodRow = {
  id: string;
  name: string;
  startDate: string;
  endDate: string;
  status: string;
  closedBy: string | null;
  closedAt: string | null;
  reopenReason: string | null;
  isAdjustment: boolean;
};

export type CloseTaskRow = {
  id: string;
  periodId: string;
  title: string;
  mandatory: boolean;
  status: string;
  dueDate: string | null;
  dependsOnTaskId: string | null;
  evidenceRef: string | null;
  waiverReason: string | null;
  naReason: string | null;
  completedBy: string | null;
  completedAt: string | null;
};

export type CloseTaskInput = { title: string; mandatory: boolean; dueDate?: string; dependsOnTaskId?: string };

// --- Endpoint helpers ---------------------------------------------------------

export function fetchFiscalPeriods(token: string, status?: string) {
  const qs = status ? `?status=${encodeURIComponent(status)}` : "";
  return apiFetch<FiscalPeriodRow[]>(`/api/v1/fiscal-periods${qs}`, { token });
}

export function fetchFiscalCalendars(token: string) {
  return apiFetch<FiscalCalendar[]>("/api/v1/fiscal-calendars", { token });
}

export function createFiscalCalendar(
  token: string,
  body: { name: string; year: number; pattern: string; startDate: string },
) {
  return apiFetch<FiscalCalendar>("/api/v1/fiscal-calendars", { method: "POST", body, token });
}

export function activateFiscalCalendar(token: string, id: string) {
  return apiFetch<FiscalCalendar>(`/api/v1/fiscal-calendars/${encodeURIComponent(id)}/activations`, {
    method: "POST",
    body: {},
    token,
  });
}

export function closeFiscalPeriod(token: string, id: string, body: { reason?: string; waiveBlockers?: boolean }) {
  return apiFetch<FiscalPeriodRow>(`/api/v1/fiscal-periods/${encodeURIComponent(id)}/close`, {
    method: "POST",
    body,
    token,
  });
}

export function reopenFiscalPeriod(token: string, id: string, body: { reason: string }) {
  return apiFetch<FiscalPeriodRow>(`/api/v1/fiscal-periods/${encodeURIComponent(id)}/reopen`, {
    method: "POST",
    body,
    token,
  });
}

export function fetchCloseChecklists(token: string, periodId?: string) {
  const qs = periodId ? `?periodId=${encodeURIComponent(periodId)}` : "";
  return apiFetch<CloseTaskRow[]>(`/api/v1/close-checklists${qs}`, { token });
}

export function createCloseChecklist(token: string, body: { periodId: string; tasks: CloseTaskInput[] }) {
  return apiFetch<CloseTaskRow[]>("/api/v1/close-checklists", { method: "POST", body, token });
}

export function addCloseTask(token: string, periodId: string, body: CloseTaskInput) {
  return apiFetch<CloseTaskRow>(`/api/v1/close-checklists/${encodeURIComponent(periodId)}/tasks`, {
    method: "POST",
    body,
    token,
  });
}

export function completeCloseTask(
  token: string,
  periodId: string,
  taskId: string,
  body: { evidenceRef?: string; waiverReason?: string },
) {
  return apiFetch<CloseTaskRow>(
    `/api/v1/close-checklists/${encodeURIComponent(periodId)}/tasks/${encodeURIComponent(taskId)}/completions`,
    { method: "POST", body, token },
  );
}

export function naCloseTask(token: string, periodId: string, taskId: string, body: { reason: string }) {
  return apiFetch<CloseTaskRow>(
    `/api/v1/close-checklists/${encodeURIComponent(periodId)}/tasks/${encodeURIComponent(taskId)}/na`,
    { method: "POST", body, token },
  );
}

export function fetchCurrencies(token: string) {
  return apiFetch<Currency[]>("/api/v1/currencies", { token });
}

export function createCurrency(token: string, body: { code: string; name: string; decimalScale: number; active?: boolean }) {
  return apiFetch<Currency>("/api/v1/currencies", { method: "POST", body, token });
}

export function fetchFxRates(token: string) {
  return apiFetch<FxRate[]>("/api/v1/fx-rates", { token });
}

export function approveFxRate(token: string, id: string) {
  return apiFetch<FxRate>(`/api/v1/fx-rates/${id}/approvals`, { method: "POST", body: {}, token });
}

export function fetchDimensionSets(token: string) {
  return apiFetch<DimensionSet[]>("/api/v1/dimension-sets", { token });
}

export function createDimensionSet(token: string, body: { code: string; name: string; required?: boolean }) {
  return apiFetch<DimensionSet>("/api/v1/dimension-sets", { method: "POST", body, token });
}

export function fetchDimensionValues(token: string, setCode?: string) {
  const qs = setCode ? `?setCode=${encodeURIComponent(setCode)}` : "";
  return apiFetch<DimensionValue[]>(`/api/v1/dimension-values${qs}`, { token });
}

export function createDimensionValue(
  token: string,
  body: { setCode: string; value: string; effectiveFrom: string; effectiveTo?: string; active?: boolean },
) {
  return apiFetch<DimensionValue>("/api/v1/dimension-values", { method: "POST", body, token });
}

export function fetchNumberSeries(token: string) {
  return apiFetch<NumberSeriesRow[]>("/api/v1/number-series", { token });
}

export function voidNumber(token: string, prefix: string, body: { number: string; reason: string }) {
  return apiFetch<unknown>(`/api/v1/number-series/${encodeURIComponent(prefix)}/voids`, { method: "POST", body, token });
}

// --- FINANCE-deep P2 tax (033/034/036/039/040/041/042) ------------------------

export type TaxJurisdiction = {
  id: string;
  code: string;
  name: string;
  country: string;
  roundingMethod: string;
  requiredFacts: string[];
  allowProvisionalEvidence: boolean;
};

export type TaxProfile = {
  id: string;
  jurisdictionCode: string;
  name: string;
  treatment: string;
  taxCodeCode: string;
  withholdingRatePct: number | null;
};

export type TaxEvidence = {
  id: string;
  kind: string;
  jurisdictionCode: string;
  counterpartyId: string;
  reason: string;
  evidenceRef: string;
  validFrom: string;
  validTo: string;
};

export type TaxCodeRow = {
  id: string;
  code: string;
  jurisdiction: string;
  ratePct: number;
  basis: string;
  recoverable: boolean;
  effectiveFrom: string;
  effectiveTo: string | null;
  version: number;
};

export type TaxRulePublication = {
  id: string;
  code: string;
  ratePct: number;
  basis: string;
  recoverable: boolean;
  effectiveFrom: string;
  effectiveTo: string | null;
  reason: string | null;
  status: string;
  preparedBy: string;
  approvedBy: string | null;
  approvedAt: string | null;
  publishedRevisionId: string | null;
};

export type ImpactPreview = {
  code: string;
  effectiveFrom: string;
  count: number;
  openDocuments: { journalId: string; memo: string; accountingDate: string; lines: { lineIndex: number; amount: number }[] }[];
};

export type TaxReturnMapping = {
  id: string;
  jurisdictionCode: string;
  version: number;
  boxes: { box: string; taxCodeCode: string; direction: string }[];
};

export type WorkpaperBox = {
  box: string;
  amount: number;
  sources: { sourceId: string | null; journalId: string | null; amount: number }[];
};

export type TaxWorkpaperRow = {
  id: string;
  periodId: string;
  mappingId: string;
  mappingVersion: number;
  jurisdictionCode: string;
  boxes: WorkpaperBox[];
  sourceCount: number;
  total: number;
  createdAt: string;
};

export type ReconFlag = { kind: string; sourceId: string; amount: number };

export type TaxReconciliation = {
  periodId: string;
  workpaperId: string;
  mappingId: string;
  mappingVersion: number;
  jurisdictionCode: string;
  glTotal: number;
  returnTotal: number;
  unexplainedDifference: number;
  flags: ReconFlag[];
  checkedAt: string;
};

export type WithholdingLiability = {
  id: string;
  paymentRef: string;
  jurisdictionCode: string;
  counterpartyId: string;
  basis: number;
  ratePct: number;
  withheld: number;
  method: string;
  certificateRef: string;
  computedAt: string;
};

export type EinvoiceSubmissionRow = {
  id: string;
  invoiceId: string;
  jurisdiction: string;
  schemaVersion: string;
  correlationId: string;
  status: string;
  errorsJson: string | null;
  submittedAt: string;
};

export type EinvoiceBoard = {
  counts: Record<string, number>;
  submissions: EinvoiceSubmissionRow[];
};

export type TaxAuditExport = {
  schema: string;
  schemaVersion: string;
  period: { id: string; name: string; startDate: string; endDate: string };
  validation: string;
  recordCounts: { taxCodeRevisions: number; postedJournals: number; taxComponents: number; einvoiceSubmissions: number };
  totals: { outputVat: number; inputVat: number; taxComponents: number };
  lineage: string[];
};

export function fetchTaxCodes(token: string) {
  return apiFetch<TaxCodeRow[]>("/api/v1/tax-codes", { token });
}

export function createTaxCode(
  token: string,
  body: { code: string; ratePct: number; basis: string; recoverable: boolean; effectiveFrom: string; effectiveTo?: string; reason?: string },
) {
  return apiFetch<TaxCodeRow>("/api/v1/tax-codes", { method: "POST", body, token });
}

export function fetchTaxJurisdictions(token: string) {
  return apiFetch<TaxJurisdiction[]>("/api/v1/tax-jurisdictions", { token });
}

export function createTaxJurisdiction(
  token: string,
  body: { code: string; name: string; country: string; roundingMethod?: string; requiredFacts?: string[]; allowProvisionalEvidence?: boolean },
) {
  return apiFetch<TaxJurisdiction>("/api/v1/tax-jurisdictions", { method: "POST", body, token });
}

export function fetchTaxProfiles(token: string) {
  return apiFetch<TaxProfile[]>("/api/v1/tax-profiles", { token });
}

export function createTaxProfile(
  token: string,
  body: { jurisdictionCode: string; name: string; treatment: string; taxCodeCode: string; withholdingRatePct?: number },
) {
  return apiFetch<TaxProfile>("/api/v1/tax-profiles", { method: "POST", body, token });
}

export function fetchTaxPublications(token: string, taxCodeId: string) {
  return apiFetch<TaxRulePublication[]>(`/api/v1/tax-codes/${encodeURIComponent(taxCodeId)}/publications`, { token });
}

export function draftTaxPublication(
  token: string,
  taxCodeId: string,
  body: { ratePct: number; basis: string; recoverable: boolean; effectiveFrom: string; effectiveTo?: string; reason?: string },
) {
  return apiFetch<TaxRulePublication>(`/api/v1/tax-codes/${encodeURIComponent(taxCodeId)}/publications`, {
    method: "POST",
    body,
    token,
  });
}

export function approveTaxPublication(token: string, taxCodeId: string, publicationId: string) {
  return apiFetch<unknown>(
    `/api/v1/tax-codes/${encodeURIComponent(taxCodeId)}/publications/${encodeURIComponent(publicationId)}/approvals`,
    { method: "POST", body: {}, token },
  );
}

export function fetchTaxImpactPreview(token: string, taxCodeId: string, effectiveFrom: string) {
  return apiFetch<ImpactPreview>(
    `/api/v1/tax-codes/${encodeURIComponent(taxCodeId)}/impact-preview?effectiveFrom=${encodeURIComponent(effectiveFrom)}`,
    { token },
  );
}

export function fetchTaxMappings(token: string, jurisdictionCode?: string) {
  const qs = jurisdictionCode ? `?jurisdictionCode=${encodeURIComponent(jurisdictionCode)}` : "";
  return apiFetch<TaxReturnMapping[]>(`/api/v1/tax-return-mappings${qs}`, { token });
}

export function createTaxReturnMapping(
  token: string,
  body: { jurisdictionCode: string; boxes: { box: string; taxCodeCode: string; direction: string }[] },
) {
  return apiFetch<TaxReturnMapping>("/api/v1/tax-return-mappings", { method: "POST", body, token });
}

export function fetchTaxWorkpapers(token: string, periodId: string) {
  return apiFetch<TaxWorkpaperRow[]>(`/api/v1/tax-returns/${encodeURIComponent(periodId)}/workpapers`, { token });
}

export function createTaxWorkpaper(token: string, periodId: string, body: { mappingId: string }) {
  return apiFetch<TaxWorkpaperRow>(`/api/v1/tax-returns/${encodeURIComponent(periodId)}/workpapers`, {
    method: "POST",
    body,
    token,
  });
}

export function fetchTaxReconciliation(token: string, periodId: string) {
  return apiFetch<TaxReconciliation>(`/api/v1/tax-returns/${encodeURIComponent(periodId)}/reconciliation`, { token });
}

export function fetchWithholdingComputations(token: string) {
  return apiFetch<WithholdingLiability[]>("/api/v1/withholding-computations", { token });
}

export function fetchEinvoiceBoard(token: string) {
  return apiFetch<EinvoiceBoard>("/api/v1/tax-monitors/einvoices", { token });
}

export function fetchTaxAuditExport(token: string, schema: string, periodId: string) {
  return apiFetch<TaxAuditExport>(
    `/api/v1/tax-audit-exports?schema=${encodeURIComponent(schema)}&period=${encodeURIComponent(periodId)}`,
    { token },
  );
}

// --- FINANCE-deep P3 AP (019-026): supplier invoices, matching, payments, adjustments -------

export type SupplierInvoiceLineRow = {
  itemSku: string;
  description: string;
  qty: number;
  unitPrice: number;
  amount: number;
  accountCode: string;
};

export type SupplierInvoiceRow = {
  id: string;
  supplierId: string;
  supplierDocumentNo: string;
  invoiceDate: string;
  dueDate: string;
  currency: string;
  amountNet: number;
  taxAmount: number;
  amountTotal: number;
  poId: string | null;
  status: string;
  taxResolution: string;
  taxJurisdictionCode: string | null;
  taxCodeCode: string | null;
  taxFlagReason: string | null;
  holdReason: string | null;
  duplicateOfId: string | null;
  duplicateOverrideReason: string | null;
  duplicateOverrideBy: string | null;
  journalId: string | null;
  approvedBy: string | null;
  settledAt: string | null;
  lines: SupplierInvoiceLineRow[];
};

export type InvoiceMatchRow = {
  id: string;
  invoiceId: string;
  poId: string;
  qtyOrdered: number;
  qtyAccepted: number;
  qtyInvoiced: number;
  qtyTolerancePct: number;
  priceVariancePct: number;
  priceTolerancePct: number;
  result: string;
  holdReason: string | null;
};

export type ProposalItemRow = {
  invoiceId: string;
  amount: number;
  discountAmount: number;
  dueDate: string;
  currency: string;
};

export type ExclusionRow = { invoiceId: string; reason: string };

export type PaymentProposalRow = {
  id: string;
  bankAccount: string;
  status: string;
  preparedBy: string;
  createdAt: string;
  approvedBy: string | null;
  approvedAt: string | null;
  emergencyReason: string | null;
  items: ProposalItemRow[];
  exclusions: ExclusionRow[];
};

export type PaymentInstructionRow = {
  id: string;
  proposalId: string;
  invoiceId: string;
  amount: number;
  currency: string;
  externalRef: string;
  status: string;
  providerReason: string | null;
  emergency: boolean;
  releasedBy: string;
  releasedAt: string;
};

export type PaymentExceptionRow = {
  id: string;
  instructionId: string;
  proposalId: string;
  invoiceId: string;
  amount: number;
  providerReason: string;
};

export type SupplierAdjustmentRow = {
  id: string;
  invoiceId: string;
  kind: string;
  amount: number;
  taxAmount: number;
  appliedAmount: number;
  unappliedAmount: number;
  reason: string;
  taxTreatmentOverride: string | null;
  status: string;
  journalId: string | null;
  approvedBy: string | null;
};

export function fetchSupplierInvoices(token: string) {
  return apiFetch<SupplierInvoiceRow[]>("/api/v1/supplier-invoices", { token });
}

export function fetchSupplierInvoice(token: string, id: string) {
  return apiFetch<SupplierInvoiceRow>(`/api/v1/supplier-invoices/${encodeURIComponent(id)}`, { token });
}

export function captureSupplierInvoice(
  token: string,
  body: {
    supplierId: string;
    supplierDocumentNo: string;
    invoiceDate: string;
    dueDate?: string;
    currency: string;
    lines: { itemSku: string; description: string; qty: number; unitPrice: number; accountCode: string }[];
    poId?: string;
    taxCountry?: string;
    taxFacts?: Record<string, string>;
  },
) {
  // Idem-Key on capture creates (brief §2): a retried click replays, never double-captures
  return apiFetch<SupplierInvoiceRow>("/api/v1/supplier-invoices", {
    method: "POST",
    body,
    token,
    headers: { "Idempotency-Key": crypto.randomUUID() },
  });
}

// review fix I-3: read the stored two-way match (404 when not matched yet)
export function fetchSupplierInvoiceMatch(token: string, id: string) {
  return apiFetch<InvoiceMatchRow>(`/api/v1/supplier-invoices/${encodeURIComponent(id)}/matches`, { token });
}

export function matchSupplierInvoice(token: string, id: string, body: { qtyTolerancePct?: number; priceTolerancePct?: number }) {
  return apiFetch<InvoiceMatchRow>(`/api/v1/supplier-invoices/${encodeURIComponent(id)}/matches`, {
    method: "POST",
    body,
    token,
  });
}

// O-1: re-run the two-way match — re-issues the same deterministic match row and
// refreshes/clears the hold. 409s AP_INVOICE_STATE_ERROR (open-proposal itemization
// or past-capture states) and AP_MATCH_SOURCE_MISSING (no PO linkage).
export function rematchSupplierInvoice(token: string, id: string, body: { qtyTolerancePct?: number; priceTolerancePct?: number }) {
  return apiFetch<InvoiceMatchRow>(`/api/v1/supplier-invoices/${encodeURIComponent(id)}/rematches`, {
    method: "POST",
    body,
    token,
  });
}

export function approveSupplierInvoice(token: string, id: string) {
  return apiFetch<SupplierInvoiceRow>(`/api/v1/supplier-invoices/${encodeURIComponent(id)}/approvals`, {
    method: "POST",
    body: {},
    token,
  });
}

export function overrideDuplicateInvoice(token: string, id: string, body: { reason: string }) {
  return apiFetch<SupplierInvoiceRow>(`/api/v1/supplier-invoices/${encodeURIComponent(id)}/duplicate-overrides`, {
    method: "POST",
    body,
    token,
  });
}

export function fetchPaymentProposals(token: string) {
  return apiFetch<PaymentProposalRow[]>("/api/v1/payment-proposals", { token });
}

export function fetchPaymentProposal(token: string, id: string) {
  return apiFetch<PaymentProposalRow>(`/api/v1/payment-proposals/${encodeURIComponent(id)}`, { token });
}

export function createPaymentProposal(token: string, body: { bankAccount: string; asOf?: string }) {
  return apiFetch<PaymentProposalRow>("/api/v1/payment-proposals", {
    method: "POST",
    body,
    token,
    headers: { "Idempotency-Key": crypto.randomUUID() },
  });
}

export function amendPaymentProposal(
  token: string,
  id: string,
  body: { bankAccount?: string; addItemInvoiceId?: string; removeInvoiceId?: string },
) {
  return apiFetch<PaymentProposalRow>(`/api/v1/payment-proposals/${encodeURIComponent(id)}/amendments`, {
    method: "POST",
    body,
    token,
  });
}

export function revalidatePaymentProposal(token: string, id: string) {
  return apiFetch<PaymentProposalRow>(`/api/v1/payment-proposals/${encodeURIComponent(id)}/revalidations`, {
    method: "POST",
    body: {},
    token,
  });
}

export function approvePaymentProposal(token: string, id: string) {
  return apiFetch<PaymentProposalRow>(`/api/v1/payment-proposals/${encodeURIComponent(id)}/approvals`, {
    method: "POST",
    body: {},
    token,
  });
}

// O-2: the release view flattens the proposal but carries instructions + exceptions —
// not the exclusions list a plain proposal view has (API ReleaseView, PaymentProposalService).
export type PaymentReleaseView = Omit<PaymentProposalRow, "exclusions"> & {
  instructions: PaymentInstructionRow[];
  exceptions: PaymentExceptionRow[];
};

export function releasePaymentProposal(
  token: string,
  id: string,
  body: { providerOutcome?: string; emergency?: boolean; reason?: string },
) {
  return apiFetch<PaymentReleaseView>(
    `/api/v1/payment-proposals/${encodeURIComponent(id)}/releases`,
    // 025 AC1: the idempotency key makes a retried release return the SAME instructions/reference
    { method: "POST", body, token, headers: { "Idempotency-Key": crypto.randomUUID() } },
  );
}

export function fetchPaymentInstructions(token: string) {
  return apiFetch<PaymentInstructionRow[]>("/api/v1/payment-instructions", { token });
}

export function fetchPaymentReconciliationExceptions(token: string) {
  return apiFetch<PaymentExceptionRow[]>("/api/v1/payment-reconciliation-exceptions", { token });
}

export function fetchSupplierAdjustments(token: string) {
  return apiFetch<SupplierAdjustmentRow[]>("/api/v1/supplier-adjustments", { token });
}

export function createSupplierAdjustment(
  token: string,
  body: { invoiceId: string; kind: string; amount: number; reason: string; taxTreatmentOverride?: string },
) {
  return apiFetch<SupplierAdjustmentRow>("/api/v1/supplier-adjustments", {
    method: "POST",
    body,
    token,
    headers: { "Idempotency-Key": crypto.randomUUID() },
  });
}

export function approveSupplierAdjustment(token: string, id: string) {
  return apiFetch<SupplierAdjustmentRow>(`/api/v1/supplier-adjustments/${encodeURIComponent(id)}/approvals`, {
    method: "POST",
    body: {},
    token,
  });
}

// --- FINANCE-deep P4 — AR close (028/029/030/018/012) -------------------------

export type CreditNoteRow = {
  id: string;
  invoiceId: string;
  reason: string;
  subTotal: number;
  taxTotal: number;
  total: number;
  currency: string;
  status: string;
  journalId: string | null;
  signedImpact: number;
  createdBy: string;
  createdAt: string;
};

export type CancellationRow = {
  id: string;
  invoiceId: string;
  reason: string;
  total: number;
  currency: string;
  journalId: string;
  signedImpact: number;
  cancelledBy: string;
  createdAt: string;
};

export type CorrectionHistory = {
  invoiceId: string;
  creditNotes: CreditNoteRow[];
  cancellations: CancellationRow[];
};

export type UnappliedCashRow = {
  id: string;
  customerId: string | null;
  bankRef: string;
  amount: number;
  currency: string;
  valueDate: string;
  channel: string;
  applied: number;
  unapplied: number;
};

export type ReceiptAllocationRow = {
  id: string;
  kind: string;
  receiptCandidateId: string;
  invoiceId: string | null;
  targetRef: string | null;
  amount: number;
  currency: string;
  amountSettled: number | null;
  settledCurrency: string | null;
  rateUsed: number | null;
  exchangeDifference: number | null;
  reason: string;
  status: string;
  preparedBy: string;
  approvedBy: string | null;
  journalId: string | null;
  createdAt: string;
};

export type ReconCurrencyTotal = { currency: string; debit: number; credit: number };

export type GlReconBatch = {
  id: string;
  subledger: string;
  controlAccount: string;
  periodId: string;
  status: string;
  exceptionCount: number;
  subledgerTotals: ReconCurrencyTotal[];
  glTotals: ReconCurrencyTotal[];
  preparedBy: string;
  createdAt: string;
  reconciledBy: string | null;
  reconciledAt: string | null;
};

export type GlReconExceptionRow = {
  id: string;
  kind: string;
  sourceId: string;
  amount: number;
  currency: string;
  note: string;
};

export type GlReconDetail = { batch: GlReconBatch; exceptions: GlReconExceptionRow[] };

export type RecurringTemplateRow = {
  id: string;
  name: string;
  memo: string;
  startPeriod: string;
  version: number;
  status: string;
  createdBy: string;
  approvedBy: string | null;
};

export type GenerationRow = {
  id: string;
  templateId: string;
  templateVersion: number;
  periodKey: string;
  scheduledDate: string;
  status: string;
  journalId: string | null;
  note: string | null;
};

export type GenerationResult = {
  templateId: string;
  templateVersion: number;
  createdDrafts: number;
  held: number;
  skipped: number;
  generations: GenerationRow[];
};

export type JournalLineInputRow = { accountCode: string; accountName: string; debit: number; credit: number };

export type InvoiceRow = {
  id: string;
  customerId: string;
  status: string;
  currency: string;
  invoiceDate: string;
  total: number;
};

export function fetchInvoicesForAr(token: string, customerId?: string) {
  const qs = customerId ? `?customerId=${encodeURIComponent(customerId)}` : "";
  return apiFetch<InvoiceRow[]>(`/api/v1/invoices${qs}`, { token });
}

export function fetchCreditNotes(token: string, invoiceId?: string) {
  const qs = invoiceId ? `?invoiceId=${encodeURIComponent(invoiceId)}` : "";
  return apiFetch<CreditNoteRow[]>(`/api/v1/credit-notes${qs}`, { token });
}

export function createCreditNote(token: string, invoiceId: string, body: { reason: string; amount?: number }) {
  return apiFetch<CreditNoteRow>(`/api/v1/invoices/${encodeURIComponent(invoiceId)}/credit-notes`, {
    method: "POST",
    body,
    token,
  });
}

export function approveCreditNote(token: string, invoiceId: string, noteId: string) {
  return apiFetch<CreditNoteRow>(
    `/api/v1/invoices/${encodeURIComponent(invoiceId)}/credit-notes/${encodeURIComponent(noteId)}/approvals`,
    { method: "POST", body: {}, token },
  );
}

export function cancelInvoice(token: string, invoiceId: string, body: { reason: string }) {
  return apiFetch<CancellationRow>(`/api/v1/invoices/${encodeURIComponent(invoiceId)}/cancellations`, {
    method: "POST",
    body,
    token,
  });
}

export function fetchUnappliedCash(token: string) {
  return apiFetch<UnappliedCashRow[]>("/api/v1/receipt-candidates/unapplied", { token });
}

export function fetchAllocationLedger(token: string, receiptId: string) {
  return apiFetch<ReceiptAllocationRow[]>(
    `/api/v1/receipt-candidates/${encodeURIComponent(receiptId)}/allocations`,
    { token },
  );
}

export function createAllocation(
  token: string,
  receiptId: string,
  body: { invoiceId: string; amount?: number; reason?: string },
) {
  return apiFetch<ReceiptAllocationRow>(
    `/api/v1/receipt-candidates/${encodeURIComponent(receiptId)}/allocations`,
    { method: "POST", body, token },
  );
}

export function approveAllocation(token: string, receiptId: string, allocationId: string) {
  return apiFetch<ReceiptAllocationRow>(
    `/api/v1/receipt-candidates/${encodeURIComponent(receiptId)}/allocations/${encodeURIComponent(allocationId)}/approvals`,
    { method: "POST", body: {}, token },
  );
}

export function createApplication(token: string, receiptId: string, body: { reason: string; amount?: number }) {
  return apiFetch<ReceiptAllocationRow>(
    `/api/v1/receipt-candidates/${encodeURIComponent(receiptId)}/applications`,
    { method: "POST", body, token },
  );
}

export function approveApplication(token: string, receiptId: string, applicationId: string) {
  return apiFetch<ReceiptAllocationRow>(
    `/api/v1/receipt-candidates/${encodeURIComponent(receiptId)}/applications/${encodeURIComponent(applicationId)}/approvals`,
    { method: "POST", body: {}, token },
  );
}

export function createRefund(token: string, receiptId: string, body: { reason: string; amount?: number }) {
  return apiFetch<ReceiptAllocationRow>(
    `/api/v1/receipt-candidates/${encodeURIComponent(receiptId)}/refunds`,
    { method: "POST", body, token },
  );
}

export function approveRefund(token: string, receiptId: string, refundId: string) {
  return apiFetch<ReceiptAllocationRow>(
    `/api/v1/receipt-candidates/${encodeURIComponent(receiptId)}/refunds/${encodeURIComponent(refundId)}/approvals`,
    { method: "POST", body: {}, token },
  );
}

export function fetchGlReconciliations(token: string) {
  return apiFetch<GlReconBatch[]>("/api/v1/gl-reconciliations", { token });
}

export function fetchGlReconciliation(token: string, batchId: string) {
  return apiFetch<GlReconDetail>(`/api/v1/gl-reconciliations/${encodeURIComponent(batchId)}`, { token });
}

export function createGlReconciliation(
  token: string,
  body: { subledger: string; controlAccount: string; periodId: string },
) {
  return apiFetch<GlReconBatch>("/api/v1/gl-reconciliations", { method: "POST", body, token });
}

export function markGlReconciled(token: string, batchId: string) {
  return apiFetch<GlReconBatch>(`/api/v1/gl-reconciliations/${encodeURIComponent(batchId)}/mark-reconciled`, {
    method: "POST",
    body: {},
    token,
  });
}

export function fetchRecurringTemplates(token: string) {
  return apiFetch<RecurringTemplateRow[]>("/api/v1/recurring-journal-templates", { token });
}

export function fetchRecurringGenerations(token: string, templateId: string) {
  return apiFetch<GenerationRow[]>(
    `/api/v1/recurring-journal-templates/${encodeURIComponent(templateId)}/generations`,
    { token },
  );
}

export function createRecurringTemplate(
  token: string,
  body: { name: string; memo: string; lines: JournalLineInputRow[]; startPeriod: string },
) {
  return apiFetch<RecurringTemplateRow>("/api/v1/recurring-journal-templates", { method: "POST", body, token });
}

export function approveRecurringTemplate(token: string, templateId: string) {
  return apiFetch<RecurringTemplateRow>(
    `/api/v1/recurring-journal-templates/${encodeURIComponent(templateId)}/approvals`,
    { method: "POST", body: {}, token },
  );
}

export function generateRecurring(token: string, templateId: string, periods: string[]) {
  return apiFetch<GenerationResult>(
    `/api/v1/recurring-journal-templates/${encodeURIComponent(templateId)}/generations`,
    { method: "POST", body: { periods }, token },
  );
}

export function createJournal(token: string, body: { memo: string; lines: JournalLineInputRow[]; date?: string }) {
  return apiFetch<{ id: string }>("/api/v1/journals", { method: "POST", body, token });
}

export function approveJournal(token: string, journalId: string) {
  return apiFetch<unknown>(`/api/v1/journals/${encodeURIComponent(journalId)}/approvals`, {
    method: "POST",
    body: {},
    token,
  });
}
