// Single API boundary — components never call fetch directly (CLAUDE.md services rule).

import { getDictionary, type Locale } from "@/lib/i18n";

export type ApiResult<T> = { ok: true; data: T }
  | {
      ok: false; code: string; message: string;
      // extra envelope fields some errors carry (e.g. duplicate capture surfaces the
      // created invoice + the prior one it repeats — 022)
      priorInvoiceId?: string; createdId?: string;
    };

type ApiOptions = { method?: string; body?: unknown; token?: string | null; headers?: Record<string, string> };

export const API_BASE = process.env.NEXT_PUBLIC_API_BASE ?? "http://localhost:5000";

// Locale for API error text. The app shell sets it during render (children render
// after the shell body, so every fetch already sees the current locale); "en"
// covers SSR/prerender where no fetch ever runs.
let activeLocale: Locale = "en";
export function setApiLocale(locale: Locale): void {
  activeLocale = locale;
}

/** errors.<CODE> from the active dictionary; undefined → caller falls back to the API's English message. */
function localizedError(code: string): string | undefined {
  const table: Record<string, string> = getDictionary(activeLocale).errors;
  return table[code];
}

function isRecord(v: unknown): v is Record<string, unknown> {
  return typeof v === "object" && v !== null;
}

function asString(v: unknown, fallback: string): string {
  return typeof v === "string" && v.length > 0 ? v : fallback;
}

/** Narrow the API envelope `{ success, data | error{code,message} }` from unknown JSON. */
function parseEnvelope<T>(json: unknown, fallbackCode: string): ApiResult<T> {
  const generic = localizedError("REQUEST_FAILED") ?? "Unexpected response from the server.";
  if (!isRecord(json) || typeof json.success !== "boolean") {
    return { ok: false, code: fallbackCode, message: localizedError(fallbackCode) ?? generic };
  }
  if (json.success) return { ok: true, data: json.data as T };
  const err = isRecord(json.error) ? json.error : {};
  const code = asString(err.code, "ERROR");
  const apiMessage = asString(err.message, localizedError(code) ?? generic);
  // click-through F3: the VALIDATION_ERROR dict line is generic guidance ("correct the
  // highlighted fields"), not a translation — the API's specific message must win when it
  // carries one. Intentionally translated codes keep dict routing.
  const dictText = localizedError(code);
  const message = GENERIC_DICT_CODES.has(code)
    ? (typeof err.message === "string" && err.message.length > 0 ? err.message : dictText ?? generic)
    : dictText ?? apiMessage;
  const priorInvoiceId = typeof err.priorInvoiceId === "string" ? err.priorInvoiceId : undefined;
  const createdId = isRecord(err.invoice) && typeof err.invoice.id === "string" ? err.invoice.id : undefined;
  return { ok: false, code, message, priorInvoiceId, createdId };
}

// dict entries that describe a generic recovery, never a specific explanation — the API
// message is more useful than these whenever the body carries one. The maker-checker codes
// below carry a *specific* reason server-side ("the preparer cannot approve their own…")
// while their dict lines name the wrong cause (click-through F8) — API text wins. The AP
// rematch codes name the exact blocker (open proposal itemization / missing PO link).
const GENERIC_DICT_CODES = new Set([
  "VALIDATION_ERROR",
  "ALLOCATION_STATE_ERROR",
  "JOURNAL_APPROVAL_ERROR",
  "AP_INVOICE_STATE_ERROR",
  "AP_MATCH_SOURCE_MISSING",
  // the asset state line is generic too — the API carries the specific reason (e.g. the
  // past-effective reassessment's prior-period-adjustment ruling) and it must win
  "ASSET_STATE_ERROR",
]);

export async function apiFetch<T>(path: string, opts: ApiOptions = {}): Promise<ApiResult<T>> {
  try {
    const headers: Record<string, string> = { "X-Correlation-Id": crypto.randomUUID(), ...opts.headers };
    if (opts.token) headers.Authorization = `Bearer ${opts.token}`;
    if (opts.body !== undefined) headers["Content-Type"] = "application/json";
    const res = await fetch(API_BASE + path, {
      method: opts.method ?? "GET",
      headers,
      body: opts.body === undefined ? undefined : JSON.stringify(opts.body),
      cache: "no-store",
    });
    const json: unknown = await res.json();
    return parseEnvelope<T>(json, `HTTP_${res.status}`);
  } catch {
    return { ok: false, code: "NETWORK", message: localizedError("NETWORK") ?? "Network request failed." };
  }
}

// --- Domain types (mirror apps/api Models.cs, camelCase over the wire) ---

export type SessionUser = { token: string; id: string; email: string; displayName: string };
export type LegalEntity = { id: string; name: string; jurisdiction: string; currency: string; defaultLocale: string };
export type Me = {
  user: { id: string; email: string; name: string };
  role: string;
  permissions: string[];
  tenant: { id: string; name: string };
  legalEntity: LegalEntity;
};
export type Supplier = { id: string; name: string; taxId: string; email: string; createdAt: string; createdBy: string };
export type PoLine = { id: string; itemSku: string; description: string; qty: number; unitPrice: number };
export type PurchaseOrder = {
  id: string;
  supplierId: string;
  status: string;
  lines: PoLine[];
  createdBy: string;
  createdAt: string;
  approvedBy: string | null;
  approvedAt: string | null;
  rejectionReason: string | null;
  total: number;
};
export type JournalLine = { accountCode: string; accountName: string; debit: number; credit: number };
export type Journal = {
  id: string;
  status: string;
  memo: string;
  lines: JournalLine[];
  createdAt: string;
  createdBy: string;
  reversalOfId: string | null;
};
export type Warehouse = { id: string; code: string; name: string };
export type StockLocation = { id: string; warehouseId: string; code: string; name: string };
export type StockRow = {
  warehouseId: string;
  warehouseCode: string;
  locationId: string;
  locationCode: string;
  itemSku: string;
  qtyOnHand: number;
};
export type StockTransfer = {
  id: string;
  fromLocationId: string;
  toLocationId: string;
  itemSku: string;
  qty: number;
  status: string;
  createdAt: string;
  createdBy: string;
};
export type CountLine = { itemSku: string; countedQty: number; systemQty: number };
export type StockCount = {
  id: string;
  locationId: string;
  status: string;
  items: CountLine[];
  createdBy: string;
  createdAt: string;
  closedBy: string | null;
  closedAt: string | null;
};
export type StockAdjustment = {
  id: string;
  countId: string;
  itemSku: string;
  locationId: string;
  qtyVariance: number;
  unitCost: number;
  amount: number;
  journalId: string;
  createdAt: string;
  createdBy: string;
};
export type CountCloseResult = { count: StockCount; adjustments: StockAdjustment[] };
export type ValuationRow = { itemSku: string; qtyOnHand: number; unitCost: number; value: number };
export type AgingBucket = { label: string; fromDays: number; toDays: number | null; count: number; amount: number };
export type AgingResponse = {
  asOf: string;
  basis: string;
  termsDays: number;
  buckets: AgingBucket[];
  totalOpen: number;
  worklist: unknown[];
};

// --- Endpoint helpers ---

export function exchangeToken(email: string) {
  return apiFetch<SessionUser>("/api/v1/auth/token-exchange", { method: "POST", body: { email } });
}
export function fetchMe(token: string) {
  return apiFetch<Me>("/api/v1/me", { token });
}
export function fetchSuppliers(token: string) {
  return apiFetch<Supplier[]>("/api/v1/suppliers", { token });
}
export function createSupplier(token: string, body: { name: string; taxId: string; email: string }) {
  return apiFetch<Supplier>("/api/v1/suppliers", { method: "POST", body, token });
}
export function fetchPurchaseOrders(token: string) {
  return apiFetch<PurchaseOrder[]>("/api/v1/purchase-orders", { token });
}
export function submitPo(token: string, id: string) {
  return apiFetch<PurchaseOrder>(`/api/v1/purchase-orders/${id}/submit`, { method: "POST", token });
}
export function approvePo(token: string, id: string, reason: string | null) {
  return apiFetch<PurchaseOrder>(`/api/v1/purchase-orders/${id}/approvals`, {
    method: "POST",
    body: { reason },
    token,
  });
}
// Rejection is its own endpoint and requires a reason (the approvals endpoint only ever approves).
export function rejectPo(token: string, id: string, reason: string) {
  return apiFetch<PurchaseOrder>(`/api/v1/purchase-orders/${id}/rejections`, {
    method: "POST",
    body: { reason },
    token,
  });
}
export function postReceipt(token: string, body: { purchaseOrderId: string; itemSku: string; qty: number }) {
  return apiFetch<unknown>("/api/v1/receipts", { method: "POST", body, token });
}
export function fetchJournals(token: string) {
  return apiFetch<Journal[]>("/api/v1/journals", { token });
}
export function reverseJournal(token: string, id: string) {
  return apiFetch<Journal>(`/api/v1/journals/${id}/reversals`, { method: "POST", token });
}
export function fetchCount(token: string, path: string) {
  return apiFetch<unknown[]>(path, { token });
}

// --- Finance ---

export function fetchReceivablesAging(token: string) {
  return apiFetch<AgingResponse>("/api/v1/finance/receivables/aging?basis=due", { token });
}

// --- Inventory ---

export function fetchWarehouses(token: string) {
  return apiFetch<Warehouse[]>("/api/v1/warehouses", { token });
}
export function createWarehouse(token: string, body: { code: string; name: string }) {
  return apiFetch<Warehouse>("/api/v1/warehouses", { method: "POST", body, token });
}
export function fetchLocations(token: string) {
  return apiFetch<StockLocation[]>("/api/v1/locations", { token });
}
export function createLocation(token: string, body: { warehouseId: string; code: string; name: string }) {
  return apiFetch<StockLocation>("/api/v1/locations", { method: "POST", body, token });
}
export function fetchStock(token: string) {
  return apiFetch<StockRow[]>("/api/v1/stock", { token });
}
export function createTransfer(token: string, body: { fromLocationId: string; toLocationId: string; itemSku: string; qty: number }) {
  return apiFetch<StockTransfer>("/api/v1/stock/transfers", { method: "POST", body, token });
}
export function openCount(token: string, body: { locationId: string; items: { itemSku: string; countedQty: number }[] }) {
  return apiFetch<StockCount>("/api/v1/stock/counts", { method: "POST", body, token });
}
export function closeCount(token: string, id: string) {
  return apiFetch<CountCloseResult>(`/api/v1/stock/counts/${id}/close`, { method: "POST", token });
}
export function fetchValuation(token: string) {
  return apiFetch<ValuationRow[]>("/api/v1/stock/valuation", { token });
}
