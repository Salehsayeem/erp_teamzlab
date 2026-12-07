// ASSETS service module — the single API boundary for the assets screens (register,
// depreciation runs, books & policies). Components never call fetch directly (CLAUDE.md
// services rule); this file imports `apiFetch` from ./api and never edits it.

import { apiFetch } from "./api";

// --- Domain types (camelCase mirrors of the api projections) -----------------

export type Asset = {
  id: string;
  tag: string;
  serial: string;
  name: string;
  category: string;
  cost: number;
  accumulatedDepreciation: number;
  bookValue: number;
  locationId: string;
  status: string;
  sourceProjectId: string | null;
  inServiceDate: string | null;
  createdBy: string;
  createdAt: string;
};

export type AssetEvent = {
  id: string;
  assetId: string;
  eventType: string;
  amount: number;
  journalId: string;
  state: string;
  fromLocationId: string | null;
  toLocationId: string | null;
  actorId: string;
  at: string;
};

export type AssetDetail = { asset: Asset; events: AssetEvent[] };

export type ScheduleLine = {
  periodId: string;
  periodStart: string;
  basis: number;
  methodVersion: string;
  amount: number;
  posted: boolean;
  journalId: string | null;
};

export type BookSchedules = {
  assetId: string;
  bookId: string;
  bookCode: string;
  currency: string;
  basis: string;
  lines: ScheduleLine[];
};

export type BookPolicy = {
  bookId: string;
  effectiveFrom: string;
  method: string;
  usefulLifeMonths: number;
  rate: number;
  residualRate: number;
};

export type AssetBook = {
  id: string;
  code: string;
  name: string;
  currency: string;
  basis: string;
  createdBy: string;
  createdAt: string;
  policies: BookPolicy[];
};

export type DepreciationRunRow = {
  id: string;
  periodId: string;
  bookId: string;
  bookCode: string | null;
  totalAmount: number;
  journalId: string;
  createdBy: string;
  createdAt: string;
};

export type RunResult = {
  id: string;
  periodId: string;
  bookId: string;
  bookCode: string;
  periodState: string;
  totalAmount: number;
  journalId: string;
  lines: { assetId: string; amount: number }[];
};

export type LifeReassessment = {
  id: string;
  assetId: string;
  bookCode: string;
  effectiveFrom: string;
  newUsefulLifeMonths: number;
  newResidualRate: number;
  reason: string;
  status: string;
  proposedBy: string;
  proposedAt: string;
  approvedBy: string | null;
  approvedAt: string | null;
  priorUsefulLifeMonths: number;
  priorResidualRate: number;
};

export type TaxProfile = {
  id: string;
  assetId: string;
  bookCode: string;
  jurisdiction: string;
  profileVersion: string;
  convention: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  createdBy: string;
  createdAt: string;
};

// --- Assets (landed register endpoints) --------------------------------------

export function fetchAssets(token: string, status?: string) {
  return apiFetch<Asset[]>(`/api/v1/assets${status ? `?status=${encodeURIComponent(status)}` : ""}`, { token });
}
export function fetchAsset(token: string, id: string) {
  return apiFetch<AssetDetail>(`/api/v1/assets/${encodeURIComponent(id)}`, { token });
}
export function createAsset(
  token: string,
  body: { tag: string; serial: string; name: string; category: string; cost: number; locationId: string },
  idempotencyKey?: string,
) {
  return apiFetch<Asset>("/api/v1/assets", {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}
export function capitalizeAsset(token: string, id: string, body: { sourceProjectId: string | null; amount: number }, idempotencyKey?: string) {
  return apiFetch<{ event: AssetEvent; asset: Asset }>(`/api/v1/assets/${encodeURIComponent(id)}/capitalizations`, {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}
export function approveCapitalization(token: string, id: string, eventId: string) {
  return apiFetch<{ event: AssetEvent; asset: Asset }>(
    `/api/v1/assets/${encodeURIComponent(id)}/capitalizations/${encodeURIComponent(eventId)}/approvals`,
    { method: "POST", body: {}, token });
}
export function transferAsset(token: string, id: string, body: { toLocationId: string; effectiveAt: string }, idempotencyKey?: string) {
  return apiFetch<{ event: AssetEvent; asset: Asset }>(`/api/v1/assets/${encodeURIComponent(id)}/transfers`, {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}
export function impairAsset(token: string, id: string, body: { amount: number; reason: string }, idempotencyKey?: string) {
  return apiFetch<{ event: AssetEvent; preview: { priorCarryingAmount: number; adjustment: number; resultingAmount: number } }>(
    `/api/v1/assets/${encodeURIComponent(id)}/impairments`,
    { method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined });
}
export function approveImpairment(token: string, id: string, eventId: string) {
  return apiFetch<{ event: AssetEvent; asset: Asset }>(
    `/api/v1/assets/${encodeURIComponent(id)}/impairments/${encodeURIComponent(eventId)}/approvals`,
    { method: "POST", body: {}, token });
}
export function disposeAsset(token: string, id: string, body: { proceeds: number; reason: string }, idempotencyKey?: string) {
  return apiFetch<{ event: AssetEvent; preview: { carryingValue: number; proceeds: number; gainLoss: number; outcome: string } }>(
    `/api/v1/assets/${encodeURIComponent(id)}/disposals`,
    { method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined });
}
export function approveDisposal(token: string, id: string, eventId: string) {
  return apiFetch<{ event: AssetEvent; asset: Asset }>(
    `/api/v1/assets/${encodeURIComponent(id)}/disposals/${encodeURIComponent(eventId)}/approvals`,
    { method: "POST", body: {}, token });
}

// --- P1: depreciation runs, books, schedules, reassessments, tax profiles ----

export function listRuns(token: string) {
  return apiFetch<DepreciationRunRow[]>("/api/v1/assets/depreciation-runs", { token });
}
export function runDepreciation(token: string, body: { periodId: string; book?: string }, idempotencyKey: string) {
  return apiFetch<RunResult>("/api/v1/assets/depreciation-runs", {
    method: "POST", body, token, headers: { "Idempotency-Key": idempotencyKey },
  });
}
export function fetchBooks(token: string) {
  return apiFetch<AssetBook[]>("/api/v1/asset-books", { token });
}
export function createBook(token: string, body: { code: string; name: string; currency: string; basis: string }, idempotencyKey?: string) {
  return apiFetch<AssetBook>("/api/v1/asset-books", {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}
export function addBookPolicy(
  token: string,
  bookId: string,
  body: { method: string; usefulLifeMonths: number; rate: number | null; residualRate: number; effectiveFrom: string },
  idempotencyKey?: string,
) {
  return apiFetch<{ policy: BookPolicy; regeneratedAssets: number }>(`/api/v1/asset-books/${encodeURIComponent(bookId)}/policies`, {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}
export function fetchSchedules(token: string, assetId: string, bookCode?: string) {
  return apiFetch<BookSchedules>(
    `/api/v1/assets/${encodeURIComponent(assetId)}/schedules${bookCode ? `?book=${encodeURIComponent(bookCode)}` : ""}`,
    { token });
}
export function fetchLifeReassessments(token: string, assetId: string) {
  return apiFetch<LifeReassessment[]>(`/api/v1/assets/${encodeURIComponent(assetId)}/life-reassessments`, { token });
}
export function proposeLifeReassessment(
  token: string,
  assetId: string,
  body: { effectiveFrom: string; usefulLifeMonths: number; residualRate: number; reason: string; bookCode?: string },
  idempotencyKey?: string,
) {
  return apiFetch<LifeReassessment>(`/api/v1/assets/${encodeURIComponent(assetId)}/life-reassessments`, {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}
export function approveLifeReassessment(token: string, assetId: string, reassessmentId: string) {
  return apiFetch<{
    reassessment: LifeReassessment;
    prior: { usefulLifeMonths: number; residualRate: number };
    revised: { usefulLifeMonths: number; residualRate: number };
    variance: { periodId: string; priorAmount: number; revisedAmount: number; variance: number }[];
  }>(`/api/v1/assets/${encodeURIComponent(assetId)}/life-reassessments/${encodeURIComponent(reassessmentId)}/approvals`,
    { method: "POST", body: {}, token });
}
export function createTaxProfile(
  token: string,
  assetId: string,
  body: { bookCode: string; jurisdiction: string; profileVersion: string; effectiveFrom: string; effectiveTo?: string | null; convention?: string },
  idempotencyKey?: string,
) {
  return apiFetch<{ profile: TaxProfile; preview: { prior: ScheduleLine[]; revised: ScheduleLine[] } }>(
    `/api/v1/assets/${encodeURIComponent(assetId)}/tax-profiles`,
    { method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined });
}

// --- P2: count campaigns (052) + maintenance timeline (054) ------------------

export type CountCampaign = {
  id: string;
  name: string;
  locationId: string | null;
  snapshotDate: string;
  populationSize: number;
  scanCount: number;
  duplicateScans: number;
  status: string;
  proposedBy: string | null;
  proposedAt: string | null;
  approvedBy: string | null;
  approvedAt: string | null;
  createdBy: string;
  createdAt: string;
};

export type CountScan = {
  id: string;
  assetId: string;
  countedLocationId: string | null;
  note: string | null;
  scannedBy: string;
  at: string;
};

export type ReconOutcome = {
  assetId: string;
  outcome: string;
  expectedLocation: string | null;
  scannedLocation: string | null;
  proposedLocationId: string | null;
};

// relocate carries from/to locations, investigate carries a reason (api unions the two shapes)
export type ReconProposal = {
  type: string;
  assetId: string;
  fromLocationId?: string | null;
  toLocationId?: string | null;
  reason?: string | null;
};

export type CountRecon = {
  outcomes: ReconOutcome[];
  proposals: ReconProposal[];
  duplicateScans: number;
  snapshotDate: string;
  proposedBy: string;
  proposedAt: string;
};

export type CampaignDetail = { campaign: CountCampaign; scans: CountScan[]; recon: CountRecon | null };

export type MaintenanceRow = {
  id: string;
  sourceEventId: string;
  revision: number;
  resourceCode: string;
  windowStart: string;
  windowEnd: string;
  status: string;
  reason: string | null;
};

export type TimelineLink = {
  id: string;
  maintenanceEventId: string;
  treatment: string;
  capitalizationEventId: string | null;
  reason: string | null;
  unlinkedAt: string | null;
  unlinkReason: string | null;
  classification: string;
  createdBy: string;
  createdAt: string;
};

export type AssetTimeline = {
  assetId: string;
  events: AssetEvent[];
  maintenance: MaintenanceRow[];
  links: TimelineLink[];
};

export function fetchCountCampaigns(token: string) {
  return apiFetch<CountCampaign[]>("/api/v1/asset-count-campaigns", { token });
}
export function fetchCountCampaign(token: string, id: string) {
  return apiFetch<CampaignDetail>(`/api/v1/asset-count-campaigns/${encodeURIComponent(id)}`, { token });
}
export function createCountCampaign(
  token: string,
  body: { name: string; snapshotDate: string; locationId?: string },
  idempotencyKey?: string,
) {
  return apiFetch<CountCampaign>("/api/v1/asset-count-campaigns", {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}
export function scanCountCampaign(token: string, id: string, body: { assetId: string; countedLocationId?: string; note?: string }) {
  return apiFetch<{ scan: CountScan; duplicate: boolean }>(
    `/api/v1/asset-count-campaigns/${encodeURIComponent(id)}/scans`,
    { method: "POST", body, token });
}
export function reconcileCountCampaign(token: string, id: string) {
  return apiFetch<CountRecon>(`/api/v1/asset-count-campaigns/${encodeURIComponent(id)}/reconciliations`, {
    method: "POST", body: {}, token,
  });
}
export function approveCountReconciliation(token: string, id: string) {
  return apiFetch<{ campaignId: string; status: string; recon: CountRecon | null }>(
    `/api/v1/asset-count-campaigns/${encodeURIComponent(id)}/reconciliations/approvals`,
    { method: "POST", body: {}, token });
}
export function fetchTimeline(token: string, assetId: string) {
  return apiFetch<AssetTimeline>(`/api/v1/assets/${encodeURIComponent(assetId)}/timeline`, { token });
}

// --- P3: register reconciliation (059), disposal handoffs (056), revaluations (053),
// custody-as-of (051), lease (057), insurance (058) --------------------------

export type RegisterReconciliation = {
  id: string;
  bookId: string;
  bookCode: string | null;
  periodId: string;
  status: string;
  provisional: boolean;
  periodState: string | null;
  registerCost: number;
  registerAccumulated: number;
  ledgerCost: number;
  ledgerAccumulated: number;
  variance: number;
  unpostedCount: number;
  rejectedCount: number;
  outOfBalanceCount: number;
  snapshotId: string;
  preparedBy: string;
  preparedAt: string;
  reviewedBy: string | null;
  reviewedAt: string | null;
};

export type ReconDrilldown = {
  assets: { assetId: string; cost: number; accumulatedDepreciation: number }[];
  journals: { journalId: string; memo: string; cost1600Delta: number; accum1500Delta: number }[];
};

export type ReconReport = { reconciliation: RegisterReconciliation; drilldown: ReconDrilldown | null };

export function prepareRegisterReconciliation(
  token: string,
  body: { periodId: string; bookCode?: string },
  idempotencyKey?: string,
) {
  return apiFetch<ReconReport>("/api/v1/asset-register-reconciliations", {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}
export function fetchRegisterReconciliation(token: string, id: string) {
  return apiFetch<ReconReport>(`/api/v1/asset-register-reconciliations/${encodeURIComponent(id)}`, { token });
}
export function signOffRegisterReconciliation(token: string, id: string) {
  return apiFetch<RegisterReconciliation>(
    `/api/v1/asset-register-reconciliations/${encodeURIComponent(id)}/sign-offs`,
    { method: "POST", body: {}, token });
}

export type CustodyAsOf = {
  assetId: string;
  date: string;
  custodianId: string | null;
  locationId: string | null;
  effectiveAt: string | null;
  basis: string;
  sourceEventId: string | null;
};
export function fetchCustodyAsOf(token: string, assetId: string, date: string) {
  return apiFetch<CustodyAsOf>(
    `/api/v1/assets/${encodeURIComponent(assetId)}/custody-as-of?date=${encodeURIComponent(date)}`, { token });
}

export type AssetRevaluation = {
  id: string;
  assetId: string;
  bookCode: string | null;
  adjustmentAmount: number;
  evidenceRef: string;
  reason: string;
  status: string;
  journalId: string | null;
  proposedBy: string;
  proposedAt: string;
  approvedBy: string | null;
  approvedAt: string | null;
  reversalOfId: string | null;
};

export type RevaluationPreview = {
  priorCarryingAmount: number;
  adjustment: number;
  resultingAmount: number;
  bookCode: string;
  journalCandidate: { accountCode: string; debit: number; credit: number }[];
};

export function fetchRevaluations(token: string, assetId: string) {
  return apiFetch<AssetRevaluation[]>(`/api/v1/assets/${encodeURIComponent(assetId)}/revaluations`, { token });
}
export function proposeRevaluation(
  token: string,
  assetId: string,
  body: { bookCode: string; adjustmentAmount: number; evidenceRef: string; reason: string; reversalOfRevaluationId?: string },
  idempotencyKey?: string,
) {
  return apiFetch<{ revaluation: AssetRevaluation; preview: RevaluationPreview }>(
    `/api/v1/assets/${encodeURIComponent(assetId)}/revaluations`, {
      method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
    });
}
export function approveRevaluation(token: string, assetId: string, revaluationId: string) {
  return apiFetch<{ revaluation: AssetRevaluation; journalId: string }>(
    `/api/v1/assets/${encodeURIComponent(assetId)}/revaluations/${encodeURIComponent(revaluationId)}/approvals`,
    { method: "POST", body: {}, token });
}

export type AssetLease = {
  id: string;
  assetId: string;
  contractRef: string;
  lessor: string | null;
  startDate: string;
  endDate: string | null;
  effectiveDate: string;
  sourceVersion: string;
  bookCode: string | null;
  createdBy: string;
  createdAt: string;
};
export type LeaseFacts = { assetId: string; ownershipStatus: string; leaseContractRef: string | null; leases: AssetLease[] };

export function fetchLeaseFacts(token: string, assetId: string) {
  return apiFetch<LeaseFacts>(`/api/v1/assets/${encodeURIComponent(assetId)}/lease`, { token });
}
export function importLease(
  token: string,
  body: { assetId: string; contractRef: string; lessor?: string; startDate: string; endDate?: string; effectiveDate: string; bookCode: string; sourceVersion: string },
  idempotencyKey?: string,
) {
  return apiFetch<AssetLease>("/api/v1/asset-leases", {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}

export type InsurancePolicy = {
  id: string;
  assetId: string;
  policyNumber: string;
  provider: string;
  insuredValue: number;
  valuationDate: string;
  coverageScope: string | null;
  evidenceRef: string | null;
  effectiveFrom: string;
  effectiveTo: string | null;
  coverageState: string;
  createdBy: string;
  createdAt: string;
};
export type InsuranceReport = {
  assetId: string;
  noticeWindowDays: number;
  measures: { insuranceValue: number; carryingValue: number };
  policies: InsurancePolicy[];
};

export function fetchInsuranceReport(token: string, assetId: string) {
  return apiFetch<InsuranceReport>(`/api/v1/assets/${encodeURIComponent(assetId)}/insurance`, { token });
}
export function addInsurancePolicy(
  token: string,
  body: { assetId: string; policyNumber: string; provider: string; insuredValue: number; valuationDate: string; coverageScope?: string; evidenceRef?: string; effectiveFrom: string; effectiveTo?: string },
  idempotencyKey?: string,
) {
  return apiFetch<InsurancePolicy>("/api/v1/asset-insurance-policies", {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}

export type DisposalHandoff = {
  id: string;
  externalTransactionId: string;
  assetId: string;
  disposalEventId: string;
  proceeds: number;
  carryingValue: number;
  journalId: string;
  status: string;
  payloadHash?: string;
  correlationId?: string | null;
  receiptRef: string | null;
  settlementPending: boolean;
  createdBy: string;
  createdAt: string;
  replayed?: boolean;
};
export type HandoffException = {
  id: string;
  handoffId: string;
  externalTransactionId: string | null;
  reasonCode: string;
  detail: string;
  createdBy: string;
  createdAt: string;
};
export type HandoffLine = { accountCode: string; accountName: string; debit: number; credit: number };

export function fetchHandoffs(token: string) {
  return apiFetch<DisposalHandoff[]>("/api/v1/asset-disposal-handoffs", { token });
}
export function fetchHandoffExceptions(token: string) {
  return apiFetch<HandoffException[]>("/api/v1/asset-disposal-handoffs/exceptions", { token });
}
export function createDisposalHandoff(
  token: string,
  body: { assetId: string; disposalEventId: string; externalTransactionId: string; correlationId?: string; lines?: HandoffLine[] },
  idempotencyKey?: string,
) {
  return apiFetch<{ handoff: DisposalHandoff }>("/api/v1/asset-disposal-handoffs", {
    method: "POST", body, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
  });
}
export function linkHandoffReceipt(token: string, handoffId: string, receiptRef: string, idempotencyKey?: string) {
  return apiFetch<DisposalHandoff>(
    `/api/v1/asset-disposal-handoffs/${encodeURIComponent(handoffId)}/receipts`, {
      method: "POST", body: { receiptRef }, token, headers: idempotencyKey ? { "Idempotency-Key": idempotencyKey } : undefined,
    });
}
