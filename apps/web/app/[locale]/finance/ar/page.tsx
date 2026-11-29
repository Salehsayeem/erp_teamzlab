"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  fetchCreditNotes,
  fetchInvoicesForAr,
  createCreditNote,
  approveCreditNote,
  cancelInvoice,
  type CreditNoteRow,
  type InvoiceRow,
} from "@/lib/services/finance";
import { useAuth } from "@/hooks/useAuth";
import { fmtDate, fmtMoney } from "@/lib/format";
import { Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Table } from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// Finance AR corrections (ERP-FINANCE-028): credit notes + cancellations against ISSUED
// invoices — correction documents carry their own numbering; the issued invoice is never
// edited or deleted (Q-F8: FINANCE owns the document + its journal). Issuance is maker-checked.
export default function ArCorrectionsPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const f = t.fin.ar;
  const { token, ready } = useAuth(locale);
  const [invoices, setInvoices] = useState<InvoiceRow[] | null>(null);
  const [notes, setNotes] = useState<CreditNoteRow[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [form, setForm] = useState({ invoiceId: "", amount: "" });
  const [reason, setReason] = useState("");
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirm, setConfirm] = useState<
    | { kind: "note"; invoice: InvoiceRow }
    | { kind: "cancel"; invoice: InvoiceRow }
    | { kind: "issue"; note: CreditNoteRow }
    | null
  >(null);
  const [confirmBusy, setConfirmBusy] = useState(false);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [inv, crn] = await Promise.all([fetchInvoicesForAr(token), fetchCreditNotes(token)]);
    if (inv.ok && crn.ok) {
      setInvoices(inv.data.filter((i) => i.status === "Posted"));
      setNotes(crn.data);
      setPhase("success");
    } else {
      setInvoices(null);
      setNotes(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  function fill(template: string, values: Record<string, string>): string {
    return Object.entries(values).reduce(
      (acc, [key, value]) => acc.replaceAll(`{${key}}`, value), template);
  }

  async function submitNote() {
    if (!token) return;
    setFormError(null);
    const amount = form.amount.trim() === "" ? undefined : Number(form.amount);
    if (!form.invoiceId || !reason.trim() || (amount !== undefined && (!Number.isFinite(amount) || amount <= 0))) {
      setFormError(f.invalidInput);
      return;
    }
    setBusy(true);
    const res = await createCreditNote(token, form.invoiceId, {
      reason: reason.trim(),
      ...(amount !== undefined ? { amount } : {}),
    });
    setBusy(false);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`); return; }
    setForm({ invoiceId: "", amount: "" });
    setReason("");
    await load();
  }

  async function runConfirm() {
    if (!token || !confirm) return;
    setConfirmBusy(true);
    if (confirm.kind === "note") {
      const amount = form.amount.trim() === "" ? undefined : Number(form.amount);
      const res = await createCreditNote(token, confirm.invoice.id, {
        reason: reason.trim(),
        ...(amount !== undefined && Number.isFinite(amount) && amount > 0 ? { amount } : {}),
      });
      if (!res.ok) setBanner(`${f.actionFailed}: ${res.message}`);
    } else if (confirm.kind === "cancel") {
      const res = await cancelInvoice(token, confirm.invoice.id, { reason: reason.trim() });
      if (!res.ok) setBanner(`${f.actionFailed}: ${res.message}`);
      setForm({ invoiceId: "", amount: "" });
      setReason("");
    } else {
      const res = await approveCreditNote(token, confirm.note.invoiceId, confirm.note.id);
      if (!res.ok) setBanner(`${f.actionFailed}: ${res.message}`);
    }
    setConfirmBusy(false);
    setConfirm(null);
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={f.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  const selected = invoices?.find((i) => i.id === form.invoiceId);
  const money = (v: number, c: string) => <span className="mono">{fmtMoney(v, locale, c)}</span>;

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{f.title}</h1>
        <p className="t-caption">{f.subtitle}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      <section className="card">
        {invoices !== null && invoices.length === 0 ? (
          <EmptyState title={f.empty} />
        ) : (
          <Table
            caption={f.invoicesTitle}
            rows={invoices ?? []}
            columns={[
              { key: "id", label: f.invoiceColumns.id, mono: true, render: (i) => i.id },
              { key: "customerId", label: f.invoiceColumns.customer, mono: true, render: (i) => i.customerId },
              { key: "total", label: f.invoiceColumns.total, render: (i) => money(i.total, i.currency) },
              { key: "invoiceDate", label: f.invoiceColumns.date, mono: true, render: (i) => fmtDate(i.invoiceDate, locale) },
              { key: "actions", label: f.invoiceColumns.actions, render: (i) => (
                <div className="row-actions">
                  <Button small variant="secondary" onClick={() => setConfirm({ kind: "note", invoice: i })}>{f.noteAction}</Button>
                  <Button small variant="secondary" onClick={() => setConfirm({ kind: "cancel", invoice: i })}>{f.cancelAction}</Button>
                </div>
              ) },
            ]}
          />
        )}
      </section>
      <section className="card">
        {notes !== null && notes.length === 0 ? (
          <EmptyState title={f.empty} />
        ) : (
          <Table
            caption={f.notesTitle}
            rows={notes ?? []}
            columns={[
              { key: "id", label: f.noteColumns.id, mono: true, render: (n) => n.id },
              { key: "invoiceId", label: f.noteColumns.invoice, mono: true, render: (n) => n.invoiceId },
              { key: "reason", label: f.noteColumns.reason, render: (n) => n.reason },
              { key: "impact", label: f.noteColumns.impact, render: (n) => money(n.signedImpact, n.currency) },
              { key: "status", label: f.noteColumns.status, render: (n) => (
                <Badge tone={n.status === "Issued" ? "success" : "muted"}>{n.status}</Badge>
              ) },
              { key: "journalId", label: f.noteColumns.journal, mono: true, render: (n) => n.journalId ?? "—" },
              { key: "actions", label: f.noteColumns.actions, render: (n) => n.status === "Draft" ? (
                <Button small loading={busy} onClick={() => setConfirm({ kind: "issue", note: n })}>{f.issueAction}</Button>
              ) : null },
            ]}
          />
        )}
      </section>
      <Modal
        open={confirm !== null}
        onClose={() => setConfirm(null)}
        closeLabel={t.common.cancel}
        busy={confirmBusy}
        title={confirm === null ? "" : confirm.kind === "note" ? f.noteTitle : confirm.kind === "cancel" ? f.cancelTitle : f.issueTitle}
      >
        {confirm?.kind === "issue" ? (
          <p>{fill(f.issueBody, { id: confirm.note.id, invoice: confirm.note.invoiceId, amount: confirm.note.total.toFixed(2), currency: confirm.note.currency })}</p>
        ) : (
          <div className="stack">
            <p>{confirm?.kind === "note" ? fill(f.noteBody, {
              id: confirm.invoice.id, amount: form.amount.trim() || confirm.invoice.total.toFixed(2), currency: confirm.invoice.currency,
            }) : null}</p>
            {confirm?.kind === "cancel" ? (
              <p>{fill(f.cancelBody, { id: confirm.invoice.id, amount: confirm.invoice.total.toFixed(2), currency: confirm.invoice.currency })}</p>
            ) : null}
            {confirm?.kind === "note" ? (
              <Input id="crn-amount" label={f.amountLabel} className="input mono" type="number" min="0" step="0.01" value={form.amount}
                onChange={(e) => setForm({ ...form, amount: e.target.value })} />
            ) : null}
            <Input id="crn-reason" label={f.reasonLabel} value={reason} onChange={(e) => setReason(e.target.value)} />
            {formError ? <p className="banner" role="alert">{formError}</p> : null}
          </div>
        )}
        <div>
          <Button
            loading={confirmBusy}
            disabled={confirmBusy}
            onClick={() => {
              if (!confirm) return;
              if (confirm.kind === "cancel" && !reason.trim()) { setFormError(f.cancelNeedsReason); return; }
              if (confirm.kind === "note") {
                const amount = form.amount.trim() === "" ? undefined : Number(form.amount);
                if (!reason.trim() || (amount !== undefined && (!Number.isFinite(amount) || amount <= 0))) {
                  setFormError(f.invalidInput);
                  return;
                }
              }
              void runConfirm();
            }}
          >
            {confirm?.kind === "issue" ? f.issueAction : confirm?.kind === "cancel" ? f.cancelAction : f.noteAction}
          </Button>
        </div>
      </Modal>
    </div>
  );
}
