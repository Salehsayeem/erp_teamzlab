"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  fetchGlReconciliations,
  fetchGlReconciliation,
  createGlReconciliation,
  markGlReconciled,
  fetchFiscalPeriods,
  type GlReconBatch,
  type GlReconDetail,
  type FiscalPeriodRow,
} from "@/lib/services/finance";
import { useAuth } from "@/hooks/useAuth";
import { fmtDate, fmtMoney } from "@/lib/format";
import { Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Table } from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// Finance GL reconciliation (ERP-FINANCE-018): control-account totals vs GL journal totals by
// currency; mismatches block mark-reconciled with the line-level exception report; timing
// differences stay pending. Everything gates on gl:write (R-FIN only).
export default function GlReconciliationPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const f = t.fin.recon;
  const { token, ready } = useAuth(locale);
  const [batches, setBatches] = useState<GlReconBatch[] | null>(null);
  const [periods, setPeriods] = useState<FiscalPeriodRow[]>([]);
  const [detail, setDetail] = useState<GlReconDetail | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [form, setForm] = useState({ subledger: "AR", account: "1200", periodId: "" });
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirm, setConfirm] = useState<GlReconBatch | null>(null);
  const [confirmBusy, setConfirmBusy] = useState(false);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [list, per] = await Promise.all([fetchGlReconciliations(token), fetchFiscalPeriods(token)]);
    if (list.ok && per.ok) {
      setBatches(list.data);
      setPeriods(per.data);
      setPhase("success");
    } else {
      setBatches(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  function fill(template: string, values: Record<string, string>): string {
    return Object.entries(values).reduce(
      (acc, [key, value]) => acc.replaceAll(`{${key}}`, value), template);
  }

  async function openDetail(batchId: string) {
    if (!token) return;
    if (detail?.batch.id === batchId) { setDetail(null); return; }
    const res = await fetchGlReconciliation(token, batchId);
    if (res.ok) setDetail(res.data);
    else setBanner(`${f.detailFailed}: ${res.message}`);
  }

  async function createBatch() {
    if (!token) return;
    setFormError(null);
    if (!form.account.trim() || !form.periodId) { setFormError(f.invalidInput); return; }
    setBusy(true);
    const res = await createGlReconciliation(token, {
      subledger: form.subledger,
      controlAccount: form.account.trim(),
      periodId: form.periodId,
    });
    setBusy(false);
    if (!res.ok) { setBanner(`${f.actionFailed}: ${res.message}`); return; }
    await load();
  }

  async function mark() {
    if (!token || !confirm) return;
    setConfirmBusy(true);
    const res = await markGlReconciled(token, confirm.id);
    setConfirmBusy(false);
    if (!res.ok) {
      setBanner(`${f.actionFailed}: ${res.message}`);
      setConfirm(null);
      await openDetail(confirm.id);
      return;
    }
    setConfirm(null);
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={f.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  const money = (v: number, c: string) => <span className="mono">{fmtMoney(v, locale, c)}</span>;

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{f.title}</h1>
        <p className="t-caption">{f.subtitle}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      <section className="card">
        <h2 className="t-title">{f.createTitle}</h2>
        <div className="form">
          <label className="field" htmlFor="recon-subledger">
            {f.subledgerLabel}
            <select id="recon-subledger" value={form.subledger} onChange={(e) => setForm({ ...form, subledger: e.target.value })}>
              <option value="AR">{f.subledgerAr}</option>
              <option value="AP">{f.subledgerAp}</option>
            </select>
          </label>
          <Input id="recon-account" label={f.accountLabel} className="input mono" value={form.account}
            onChange={(e) => setForm({ ...form, account: e.target.value.toUpperCase() })} />
          <label className="field" htmlFor="recon-period">
            {f.periodLabel}
            <select id="recon-period" value={form.periodId} onChange={(e) => setForm({ ...form, periodId: e.target.value })}>
              <option value="">—</option>
              {periods.map((p) => (
                <option key={p.id} value={p.id}>{p.id} — {p.name} ({p.status})</option>
              ))}
            </select>
          </label>
          {formError ? <p className="banner" role="alert">{formError}</p> : null}
          <div>
            <Button loading={busy} disabled={busy} onClick={() => void createBatch()}>{f.createTitle}</Button>
          </div>
        </div>
      </section>
      <section className="card">
        {batches !== null && batches.length === 0 ? (
          <EmptyState title={f.empty} />
        ) : (
          <Table
            caption={f.title}
            rows={batches ?? []}
            columns={[
              { key: "id", label: f.columns.id, mono: true, render: (b) => (
                <button type="button" className="link-button mono" aria-expanded={detail?.batch.id === b.id}
                  onClick={() => void openDetail(b.id)}>
                  {b.id}
                </button>
              ) },
              { key: "subledger", label: f.columns.subledger, render: (b) => (
                <Badge tone="muted">{f.subledgers[b.subledger as keyof typeof f.subledgers] ?? b.subledger}</Badge>
              ) },
              { key: "controlAccount", label: f.columns.account, mono: true, render: (b) => b.controlAccount },
              { key: "periodId", label: f.columns.period, mono: true, render: (b) => b.periodId },
              { key: "status", label: f.columns.status, render: (b) => (
                <Badge tone={b.status === "Reconciled" ? "success" : b.exceptionCount > 0 ? "danger" : "muted"}>
                  {f.statuses[b.status as keyof typeof f.statuses] ?? b.status}
                </Badge>
              ) },
              { key: "exceptionCount", label: f.columns.exceptions, mono: true, render: (b) => String(b.exceptionCount) },
              { key: "preparedBy", label: f.columns.prepared, mono: true, render: (b) => b.preparedBy },
              { key: "actions", label: f.columns.actions, render: (b) => b.status === "Pending" ? (
                <Button small onClick={() => setConfirm(b)}>{f.markAction}</Button>
              ) : null },
            ]}
          />
        )}
      </section>
      {detail ? (
        <section className="card">
          <h2 className="t-title">{fill(f.detailTitle, { id: detail.batch.id })}</h2>
          <h3 className="t-caption">{f.totalsTitle}</h3>
          <div className="stack">
            <Table
              caption={f.subledgerTotals}
              rows={detail.batch.subledgerTotals}
              columns={[
                { key: "currency", label: f.currency, mono: true, render: (r) => r.currency },
                { key: "debit", label: f.debit, render: (r) => money(r.debit, r.currency) },
                { key: "credit", label: f.credit, render: (r) => money(r.credit, r.currency) },
              ]}
            />
            <Table
              caption={f.glTotals}
              rows={detail.batch.glTotals}
              columns={[
                { key: "currency", label: f.currency, mono: true, render: (r) => r.currency },
                { key: "debit", label: f.debit, render: (r) => money(r.debit, r.currency) },
                { key: "credit", label: f.credit, render: (r) => money(r.credit, r.currency) },
              ]}
            />
          </div>
          <h3 className="t-caption">{f.exceptionsTitle}</h3>
          {detail.exceptions.length === 0 ? (
            <EmptyState title={f.emptyExceptions} />
          ) : (
            <Table
              caption={f.exceptionsTitle}
              rows={detail.exceptions}
              columns={[
                { key: "kind", label: f.exceptionColumns.kind, render: (e) => (
                  <Badge tone={e.kind === "difference" ? "danger" : "muted"}>{e.kind}</Badge>
                ) },
                { key: "sourceId", label: f.exceptionColumns.source, mono: true, render: (e) => e.sourceId },
                { key: "amount", label: f.exceptionColumns.amount, render: (e) => money(e.amount, e.currency) },
                { key: "currency", label: f.exceptionColumns.currency, mono: true, render: (e) => e.currency },
                { key: "note", label: f.exceptionColumns.note, render: (e) => e.note },
              ]}
            />
          )}
        </section>
      ) : null}
      <Modal open={confirm !== null} onClose={() => setConfirm(null)} closeLabel={t.common.cancel} busy={confirmBusy}
        title={f.markTitle}>
        <p>{confirm ? fill(f.markBody, { id: confirm.id }) : ""}</p>
        <div>
          <Button loading={confirmBusy} disabled={confirmBusy} onClick={() => void mark()}>{f.markAction}</Button>
        </div>
      </Modal>
    </div>
  );
}
