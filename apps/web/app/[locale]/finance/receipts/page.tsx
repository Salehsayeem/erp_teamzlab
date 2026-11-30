"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  fetchUnappliedCash,
  fetchAllocationLedger,
  createAllocation,
  approveAllocation,
  createApplication,
  approveApplication,
  createRefund,
  approveRefund,
  fetchInvoicesForAr,
  type UnappliedCashRow,
  type ReceiptAllocationRow,
  type InvoiceRow,
} from "@/lib/services/finance";
import { useAuth } from "@/hooks/useAuth";
import { fmtDay, fmtMoney } from "@/lib/format";
import { Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Table } from "@/components/uikit";

type Phase = "loading" | "error" | "success";
type Confirm =
  | { kind: "allocate"; row: UnappliedCashRow }
  | { kind: "apply"; row: UnappliedCashRow }
  | { kind: "refund"; row: UnappliedCashRow }
  | { kind: "approve"; row: UnappliedCashRow; allocation: ReceiptAllocationRow }
  | null;

// Finance unapplied-cash workbench (ERP-FINANCE-029/030): applied + unapplied equals received
// exactly; wrong targets are refused server-side; applications/refunds change state only at
// an independent approval with the original receipt linked. Intake stays SALES-owned.
export default function ReceiptWorkbenchPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const f = t.fin.receipts;
  const { token, ready } = useAuth(locale);
  const [rows, setRows] = useState<UnappliedCashRow[] | null>(null);
  const [invoices, setInvoices] = useState<InvoiceRow[]>([]);
  const [ledger, setLedger] = useState<{ receiptId: string; rows: ReceiptAllocationRow[] } | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [modal, setModal] = useState<Confirm>(null);
  const [invoiceId, setInvoiceId] = useState("");
  const [amount, setAmount] = useState("");
  const [reason, setReason] = useState("");
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirmBusy, setConfirmBusy] = useState(false);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [cash, inv] = await Promise.all([fetchUnappliedCash(token), fetchInvoicesForAr(token)]);
    if (cash.ok && inv.ok) {
      setRows(cash.data);
      setInvoices(inv.data.filter((i) => i.status === "Posted"));
      setPhase("success");
    } else {
      setRows(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  function fill(template: string, values: Record<string, string>): string {
    return Object.entries(values).reduce(
      (acc, [key, value]) => acc.replaceAll(`{${key}}`, value), template);
  }

  async function openLedger(receiptId: string) {
    if (!token) return;
    if (ledger?.receiptId === receiptId) { setLedger(null); return; }
    const res = await fetchAllocationLedger(token, receiptId);
    if (res.ok) setLedger({ receiptId, rows: res.data });
    else setBanner(`${f.actionFailed}: ${res.message}`);
  }

  async function runModal() {
    if (!token || !modal) return;
    setConfirmBusy(true);
    const parsedAmount = amount.trim() === "" ? undefined : Number(amount);
    const okAmount = parsedAmount === undefined || (Number.isFinite(parsedAmount) && parsedAmount > 0);
    if (!okAmount) { setConfirmBusy(false); setFormError(f.allocateInvalid); return; }
    const withAmount = parsedAmount === undefined ? {} : { amount: parsedAmount };
    const res =
      modal.kind === "allocate"
        ? await createAllocation(token, modal.row.id, { invoiceId, ...withAmount })
        : modal.kind === "apply"
          ? await createApplication(token, modal.row.id, { reason: reason.trim(), ...withAmount })
          : modal.kind === "refund"
            ? await createRefund(token, modal.row.id, { reason: reason.trim(), ...withAmount })
            : modal.allocation.kind === "InvoiceAllocation"
              ? await approveAllocation(token, modal.row.id, modal.allocation.id)
              : modal.allocation.kind === "Refund"
                ? await approveRefund(token, modal.row.id, modal.allocation.id)
                : await approveApplication(token, modal.row.id, modal.allocation.id);
    setConfirmBusy(false);
    if (!res.ok) {
      setBanner(`${f.actionFailed}: ${res.message}`);
      return;
    }
    setModal(null);
    setInvoiceId("");
    setAmount("");
    setReason("");
    setFormError(null);
    if (ledger) {
      const refreshed = await fetchAllocationLedger(token, ledger.receiptId);
      if (refreshed.ok) setLedger({ receiptId: ledger.receiptId, rows: refreshed.data });
    }
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={f.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  const money = (v: number, c: string) => <span className="mono">{fmtMoney(v, locale, c)}</span>;
  const targetInvoices = modal?.row.customerId
    ? invoices.filter((i) => i.customerId === modal.row.customerId)
    : invoices;
  const modalTitle = !modal
    ? ""
    : modal.kind === "allocate"
      ? f.allocateTitle
      : modal.kind === "apply"
        ? f.applyTitle
        : modal.kind === "refund"
          ? f.refundTitle
          : f.approveTitle;

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{f.title}</h1>
        <p className="t-caption">{f.subtitle}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      <section className="card">
        {rows !== null && rows.length === 0 ? (
          <EmptyState title={f.empty} />
        ) : (
          <Table
            caption={f.title}
            rows={rows ?? []}
            columns={[
              { key: "id", label: f.columns.id, mono: true, render: (r) => (
                <button type="button" className="link-button mono" aria-expanded={ledger?.receiptId === r.id}
                  onClick={() => void openLedger(r.id)}>
                  {r.id}
                </button>
              ) },
              { key: "customerId", label: f.columns.payer, mono: true, render: (r) => r.customerId ?? "—" },
              { key: "amount", label: f.columns.amount, render: (r) => money(r.amount, r.currency) },
              { key: "applied", label: f.columns.applied, render: (r) => money(r.applied, r.currency) },
              { key: "unapplied", label: f.columns.unapplied, render: (r) => money(r.unapplied, r.currency) },
              { key: "valueDate", label: f.columns.date, mono: true, render: (r) => fmtDay(r.valueDate, locale) },
              { key: "actions", label: f.columns.actions, render: (r) => (
                <div className="row-actions">
                  <Button small variant="secondary" onClick={() => { setModal({ kind: "allocate", row: r }); setFormError(null); }}>{f.allocateAction}</Button>
                  {r.customerId ? (
                    <Button small variant="secondary" onClick={() => { setModal({ kind: "apply", row: r }); setFormError(null); }}>{f.applyAction}</Button>
                  ) : null}
                  <Button small onClick={() => { setModal({ kind: "refund", row: r }); setFormError(null); }}>{f.refundAction}</Button>
                </div>
              ) },
            ]}
          />
        )}
      </section>
      {ledger ? (
        <section className="card">
          <h2 className="t-title">{fill(f.ledgerTitle, { id: ledger.receiptId })}</h2>
          {ledger.rows.length === 0 ? (
            <EmptyState title={f.empty} />
          ) : (
            <Table
              caption={fill(f.ledgerTitle, { id: ledger.receiptId })}
              rows={ledger.rows}
              columns={[
                { key: "id", label: f.ledgerColumns.id, mono: true, render: (a) => a.id },
                { key: "kind", label: f.ledgerColumns.kind, render: (a) => <Badge tone="muted">{a.kind}</Badge> },
                { key: "target", label: f.ledgerColumns.target, mono: true, render: (a) => a.invoiceId ?? a.targetRef ?? "—" },
                { key: "amount", label: f.ledgerColumns.amount, render: (a) => money(a.amount, a.currency) },
                { key: "status", label: f.ledgerColumns.status, render: (a) => (
                  <Badge tone={a.status === "Approved" ? "success" : "muted"}>{a.status}</Badge>
                ) },
                { key: "approvedBy", label: f.ledgerColumns.approved, mono: true, render: (a) => a.approvedBy ?? "—" },
                { key: "actions", label: "", render: (a) => {
                  // M17': the approve modal needs the real worklist row — without it there is
                  // nothing honest to approve against, so the button renders only when the
                  // receipt is on the worklist (no fabricated synthetic row).
                  const candidate = rows?.find((r) => r.id === a.receiptCandidateId);
                  if (!candidate) return <span className="t-caption">{f.approveNotOnWorklist}</span>;
                  return a.status === "Pending" ? (
                    <Button small onClick={() => { setModal({ kind: "approve", row: candidate, allocation: a }); setFormError(null); }}>
                      {f.approveAction}
                    </Button>
                  ) : null;
                } },
              ]}
            />
          )}
        </section>
      ) : null}
      <Modal open={modal !== null} onClose={() => setModal(null)} closeLabel={t.common.cancel} busy={confirmBusy} title={modalTitle}>
        <div className="stack">
          {modal?.kind === "allocate" ? (
            <p>{fill(f.allocateBody, { receipt: modal.row.id, unapplied: modal.row.unapplied.toFixed(2), currency: modal.row.currency, invoice: invoiceId || "—" })}</p>
          ) : null}
          {modal?.kind === "apply" ? (
            <p>{fill(f.applyBody, { receipt: modal.row.id, amount: (amount === "" ? modal.row.unapplied : Number(amount)).toFixed(2), currency: modal.row.currency })}</p>
          ) : null}
          {modal?.kind === "refund" ? (
            <p>{fill(f.refundBody, { receipt: modal.row.id, amount: (amount === "" ? modal.row.unapplied : Number(amount)).toFixed(2), currency: modal.row.currency })}</p>
          ) : null}
          {modal?.kind === "approve" ? (
            <p>{fill(f.approveBody, { id: modal.allocation.id, receipt: modal.row.id })}</p>
          ) : null}
          {modal?.kind === "allocate" ? (
            <label className="field" htmlFor="rcpt-invoice">
              {f.invoiceLabel}
              <select id="rcpt-invoice" value={invoiceId} onChange={(e) => setInvoiceId(e.target.value)}>
                <option value="">—</option>
                {targetInvoices.map((i) => (
                  <option key={i.id} value={i.id}>{i.id} — {i.customerId} — {i.total.toFixed(2)} {i.currency}</option>
                ))}
              </select>
            </label>
          ) : null}
          {modal?.kind !== "approve" ? (
            <Input id="rcpt-amount" label={f.amountLabel} className="input mono" type="number" min="0" step="0.01" value={amount}
              onChange={(e) => setAmount(e.target.value)} />
          ) : null}
          {modal?.kind === "allocate" || modal?.kind === "apply" || modal?.kind === "refund" ? (
            <Input id="rcpt-reason" label={f.reasonLabel} value={reason} onChange={(e) => setReason(e.target.value)} />
          ) : null}
          {formError ? <p className="banner" role="alert">{formError}</p> : null}
        </div>
        <div>
          <Button loading={confirmBusy} disabled={confirmBusy} onClick={() => {
            if (!modal) return;
            if (modal.kind !== "approve") {
              if (!reason.trim()) { setFormError(f.reasonNeeds); return; }
              if (modal.kind === "allocate" && !invoiceId) { setFormError(f.allocateInvalid); return; }
              const parsed = amount === "" ? undefined : Number(amount);
              if (parsed !== undefined && (!Number.isFinite(parsed) || parsed <= 0)) { setFormError(f.allocateInvalid); return; }
            }
            void runModal();
          }}>
            {modal?.kind === "allocate" ? f.allocateAction
              : modal?.kind === "apply" ? f.applyAction
                : modal?.kind === "refund" ? f.refundAction
                  : f.approveAction}
          </Button>
        </div>
      </Modal>
    </div>
  );
}
