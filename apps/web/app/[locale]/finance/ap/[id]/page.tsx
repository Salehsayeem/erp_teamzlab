"use client";

import { useCallback, useEffect, useState } from "react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import { fetchMe } from "@/lib/services/api";
import {
  approveSupplierInvoice,
  fetchSupplierInvoice,
  fetchSupplierInvoiceMatch,
  matchSupplierInvoice,
  overrideDuplicateInvoice,
  rematchSupplierInvoice,
  type InvoiceMatchRow,
  type SupplierInvoiceRow,
} from "@/lib/services/finance";
import { useAuth } from "@/hooks/useAuth";
import { fmtDay, fmtMoney, fmtNumber } from "@/lib/format";
import { Badge, Button, ErrorState, Input, LoadingSkeleton, Modal, Table } from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// resolve /me once so gated controls follow the mfg _lib idiom: null permissions
// (unresolved) → disabled, never enabled by default; false → hidden.
function usePermissions(token: string | null): string[] | null {
  const [permissions, setPermissions] = useState<string[] | null>(null);
  useEffect(() => {
    if (!token) return;
    let cancelled = false;
    void fetchMe(token).then((res) => {
      if (!cancelled && res.ok) setPermissions(res.data.permissions);
    });
    return () => { cancelled = true; };
  }, [token]);
  return permissions;
}

function hasPermission(permissions: string[] | null, perm: string): boolean | null {
  if (permissions === null) return null;
  return permissions.includes(perm) || permissions.includes("*");
}

function fill(template: string, values: Record<string, string>): string {
  return Object.entries(values).reduce(
    (acc, [key, value]) => acc.replaceAll(`{${key}}`, value), template);
}

// Supplier invoice detail (ERP-FINANCE-020/021/022): lines, the two-way match result and named
// holds, tax provenance, and approval + duplicate-override behind a confirm modal — binding
// actions never fire silently (ERP-NEXTJS-020).
export default function ApInvoiceDetailPage() {
  const params = useParams<{ locale: string; id: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const d = t.fin.apDetail;
  const { token, ready } = useAuth(locale);
  const [invoice, setInvoice] = useState<SupplierInvoiceRow | null>(null);
  const [match, setMatch] = useState<InvoiceMatchRow | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<string | null>(null);
  const [modal, setModal] = useState<"approve" | "override" | "rematch" | null>(null);
  const [overrideReason, setOverrideReason] = useState("");
  const permissions = usePermissions(token);
  const canRematch = hasPermission(permissions, "ap:write");

  const load = useCallback(async () => {
    if (!token || !params.id) return;
    setPhase("loading");
    const res = await fetchSupplierInvoice(token, params.id as string);
    if (res.ok) {
      setInvoice(res.data);
      setPhase("success");
    } else {
      setInvoice(null);
      setPhase("error");
    }
  }, [token, params.id]);
  useEffect(() => { void load(); }, [load]);

  // review fix I-3: reload the stored two-way match so the board survives navigation
  const invoiceId = invoice?.id ?? null;
  const invoicePoId = invoice?.poId ?? null;
  useEffect(() => {
    if (!token || !invoiceId || !invoicePoId) return;
    void (async () => {
      const res = await fetchSupplierInvoiceMatch(token, invoiceId);
      setMatch(res.ok ? res.data : null);
    })();
  }, [token, invoiceId, invoicePoId]);

  async function runMatch() {
    if (!token || !params.id) return;
    setBusy(true);
    setBanner(null);
    const res = await matchSupplierInvoice(token, params.id as string, {});
    setBusy(false);
    if (!res.ok) { setBanner(`${d.actionFailed}: ${res.message}`); return; }
    setMatch(res.data);
    await load();
  }
  async function doRematch() {
    if (!token || !params.id) return;
    setBusy(true);
    setBanner(null);
    const res = await rematchSupplierInvoice(token, params.id as string, {});
    setBusy(false);
    setModal(null);
    if (!res.ok) { setBanner(`${d.actionFailed}: ${res.message}`); return; }
    setMatch(res.data);
    setBanner(d.rematchDone);
    await load();
  }

  async function doApprove() {
    if (!token || !params.id) return;
    setBusy(true);
    setBanner(null);
    const res = await approveSupplierInvoice(token, params.id as string);
    setBusy(false);
    setModal(null);
    if (!res.ok) { setBanner(`${d.actionFailed}: ${res.message}`); return; }
    await load();
  }

  async function doOverride() {
    if (!token || !params.id) return;
    setBusy(true);
    setBanner(null);
    const res = await overrideDuplicateInvoice(token, params.id as string, { reason: overrideReason.trim() });
    setBusy(false);
    setModal(null);
    if (!res.ok) { setBanner(`${d.actionFailed}: ${res.message}`); return; }
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={5} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={d.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  return (
    <div className="stack">
      <p><Link href={`/${locale}/finance/ap`}>{d.back}</Link></p>
      <div className="page-header">
        <h1 className="t-display">{invoice?.id ?? ""}</h1>
        <p className="t-caption">{d.title}{invoice ? ` — ${invoice.supplierDocumentNo}` : ""}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      {invoice ? (
        <>
          <section className="card">
            <Table caption={d.title} rows={[invoice]} columns={[
              { key: "supplierId", label: t.fin.ap.columns.supplier, mono: true, render: (i) => i.supplierId },
              { key: "document", label: t.fin.ap.columns.document, mono: true, render: (i) => i.supplierDocumentNo },
              { key: "date", label: t.fin.ap.columns.date, mono: true, render: (i) => fmtDay(i.invoiceDate, locale) },
              { key: "due", label: t.fin.ap.columns.due, mono: true, render: (i) => fmtDay(i.dueDate, locale) },
              { key: "currency", label: t.fin.ap.columns.currency, mono: true, render: (i) => i.currency },
              { key: "net", label: t.fin.ap.columns.net, mono: true, render: (i) => fmtMoney(i.amountNet, locale, i.currency) },
              { key: "tax", label: t.fin.ap.columns.tax, mono: true, render: (i) => fmtMoney(i.taxAmount, locale, i.currency) },
              { key: "total", label: t.fin.ap.columns.total, mono: true, render: (i) => fmtMoney(i.amountTotal, locale, i.currency) },
              { key: "status", label: t.fin.ap.columns.status, render: (i) => (
                <Badge tone={i.status === "Approved" || i.status === "Settled" ? "success" : "muted"}>
                  {t.fin.ap.statuses[i.status as keyof typeof t.fin.ap.statuses] ?? i.status}
                </Badge>
              ) },
              { key: "journalId", label: d.journalLabel, mono: true, render: (i) => i.journalId ?? "—" },
            ]} />
          </section>
          {invoice.duplicateOfId ? (
            <section className="card">
              <h2 className="t-title">{d.warningsTitle}</h2>
              <p className="banner" role="status">
                {"● "}{t.fin.ap.duplicateOf} {invoice.duplicateOfId}
                {invoice.duplicateOverrideReason
                  ? ` — ${invoice.duplicateOverrideReason} (${invoice.duplicateOverrideBy ?? ""})`
                  : ` — ${d.overrideBody}`}
              </p>
              {invoice.duplicateOfId && !invoice.duplicateOverrideReason ? (
                <div>
                  <Button variant="secondary" onClick={() => setModal("override")}>{d.override}</Button>
                </div>
              ) : null}
            </section>
          ) : null}
          <section className="card">
            <h2 className="t-title">{d.taxTitle}</h2>
            <p>
              {d.taxResolutions[invoice.taxResolution as keyof typeof d.taxResolutions] ?? invoice.taxResolution}
              {" — "}{invoice.taxJurisdictionCode ?? "—"} / {invoice.taxCodeCode ?? "—"}
              {invoice.taxFlagReason ? ` — ${invoice.taxFlagReason}` : ""}
            </p>
          </section>
          <section className="card">
            <h2 className="t-title">{d.matchTitle}</h2>
            {match ? (
              <Table caption={d.matchTitle} rows={[match]} columns={[
                { key: "poId", label: d.matchColumns.po, mono: true, render: (m) => m.poId },
                { key: "qtyInvoiced", label: d.matchColumns.invoiced, mono: true, render: (m) => m.qtyInvoiced },
                { key: "qtyAccepted", label: d.matchColumns.accepted, mono: true, render: (m) => m.qtyAccepted },
                { key: "qtyOrdered", label: d.matchColumns.ordered, mono: true, render: (m) => m.qtyOrdered },
                { key: "qtyTolerancePct", label: d.matchColumns.qtyTolerance, mono: true, render: (m) => `${m.qtyTolerancePct}%` },
                { key: "priceVariancePct", label: d.matchColumns.priceVariance, mono: true, render: (m) => `${m.priceVariancePct}%` },
                { key: "priceTolerancePct", label: d.matchColumns.priceTolerance, mono: true, render: (m) => `${m.priceTolerancePct}%` },
                { key: "result", label: d.matchColumns.result, render: (m) => (
                  <Badge tone={m.result === "Matched" ? "success" : "danger"}>
                    {d.matchResult[m.result as keyof typeof d.matchResult] ?? m.result}
                  </Badge>
                ) },
              ]} />
            ) : (
              <p className="t-caption">{d.matchEmpty}{invoice.holdReason ? ` — ${invoice.holdReason}` : ""}</p>
            )}
            {invoice.status === "Captured" && invoice.poId && !match ? (
              <div style={{ marginBlockStart: 8 }}>
                <Button loading={busy} disabled={busy} onClick={() => void runMatch()}>{d.matchButton}</Button>
              </div>
            ) : null}
            {invoice.poId && (invoice.status === "Matched" || invoice.status === "OnHold") && canRematch !== false ? (
              <div style={{ marginBlockStart: 8 }}>
                <Button variant="secondary" loading={busy} disabled={busy || canRematch === null}
                  onClick={() => { setBanner(null); setModal("rematch"); }}>{d.rematchButton}</Button>
              </div>
            ) : null}
            {invoice.status === "Captured" || invoice.status === "Matched" ? (
              <div style={{ marginBlockStart: 8 }}>
                <Button onClick={() => setModal("approve")}>{d.approve}</Button>
              </div>
            ) : null}
          </section>
          <section className="card">
            <h2 className="t-title">{d.linesTitle}</h2>
            <Table caption={d.linesTitle} rows={invoice.lines} columns={[
              { key: "itemSku", label: d.lineColumns.sku, mono: true, render: (l) => l.itemSku },
              { key: "description", label: d.lineColumns.description, render: (l) => l.description },
              { key: "qty", label: d.lineColumns.qty, mono: true, render: (l) => fmtNumber(l.qty, locale) },
              { key: "unitPrice", label: d.lineColumns.price, mono: true, render: (l) => fmtMoney(l.unitPrice, locale, invoice.currency) },
              { key: "amount", label: d.lineColumns.amount, mono: true, render: (l) => fmtMoney(l.amount, locale, invoice.currency) },
              { key: "accountCode", label: d.lineColumns.account, mono: true, render: (l) => l.accountCode },
            ]} />
          </section>
        </>
      ) : null}
      <Modal open={modal !== null} onClose={() => setModal(null)}
        title={modal === "approve" ? d.approveTitle : modal === "rematch" ? d.matchTitle : d.overrideTitle}
        closeLabel={d.cancel}>
        <p>{modal === "approve" ? d.approveBody : modal === "rematch" ? fill(d.rematchBody, { id: invoice?.id ?? "" }) : d.overrideBody}</p>
        {modal === "override" ? (
          <Input id="override-reason" label={d.overrideReasonLabel} value={overrideReason}
            onChange={(e) => setOverrideReason(e.target.value)} />
        ) : null}
        <div>
          <Button loading={busy} disabled={busy}
            onClick={() => void (modal === "approve" ? doApprove() : modal === "rematch" ? doRematch() : doOverride())}>{d.confirm}</Button>
        </div>
      </Modal>
    </div>
  );
}
