"use client";

import { useCallback, useEffect, useState, type ReactNode } from "react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import { captureSupplierInvoice, fetchSupplierInvoices, type SupplierInvoiceRow } from "@/lib/services/finance";
import { useAuth } from "@/hooks/useAuth";
import { fmtDay, fmtMoney } from "@/lib/format";
import { Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Table } from "@/components/uikit";

type Phase = "loading" | "error" | "success";
type LineDraft = { itemSku: string; description: string; qty: string; unitPrice: string; accountCode: string };

// Finance AP capture board (ERP-FINANCE-019..022): the captured supplier invoices with their
// status, match holds, unresolved tax flags and duplicate warnings, plus the capture form.
export default function ApInvoicesPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const f = t.fin.ap;
  const { token, ready } = useAuth(locale);
  const [invoices, setInvoices] = useState<SupplierInvoiceRow[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<ReactNode | null>(null);
  const [saving, setSaving] = useState(false);
  const [form, setForm] = useState({
    supplierId: "",
    documentNo: "",
    date: new Date().toISOString().slice(0, 10),
    due: "",
    currency: "BDT",
    poId: "",
    taxCountry: "",
  });
  const [lines, setLines] = useState<LineDraft[]>([{ itemSku: "", description: "", qty: "1", unitPrice: "", accountCode: "5100" }]);
  const [formError, setFormError] = useState<string | null>(null);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const res = await fetchSupplierInvoices(token);
    if (res.ok) {
      setInvoices(res.data);
      setPhase("success");
    } else {
      setInvoices(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  async function submitCapture() {
    if (!token) return;
    setFormError(null);
    const cleanLines = lines
      .filter((l) => l.itemSku.trim() !== "" || l.unitPrice.trim() !== "")
      .map((l) => ({
        itemSku: l.itemSku.trim(),
        description: l.description.trim() || l.itemSku.trim(),
        qty: Number(l.qty),
        unitPrice: Number(l.unitPrice),
        accountCode: l.accountCode.trim(),
      }));
    if (!form.supplierId.trim() || !form.documentNo.trim() || !form.date || cleanLines.length === 0 ||
        cleanLines.some((l) => !Number.isFinite(l.qty) || l.qty <= 0 || !Number.isFinite(l.unitPrice) || !l.accountCode)) {
      setFormError(f.invalidInput);
      return;
    }
    setSaving(true);
    const res = await captureSupplierInvoice(token, {
      supplierId: form.supplierId.trim(),
      supplierDocumentNo: form.documentNo.trim(),
      invoiceDate: form.date,
      dueDate: form.due || undefined,
      currency: form.currency.trim().toUpperCase(),
      poId: form.poId.trim() || undefined,
      taxCountry: form.taxCountry.trim() || undefined,
      lines: cleanLines,
    });
    setSaving(false);
    if (!res.ok) {
      // 022 design: a duplicate-key capture DOES persist the invoice (Captured + flagged,
      // approval blocked until the duplicate is resolved). Surface the real state — refresh
      // the list so the warned invoice appears, and link both documents instead of "not saved".
      if (res.code === "DUPLICATE_SUPPLIER_INVOICE") {
        await load();
        setBanner(
          <>
            {f.duplicateSaved}{" "}
            {res.createdId ? <Link href={`/finance/ap/${res.createdId}`}>{res.createdId}</Link> : null}
            {res.createdId && res.priorInvoiceId ? " · " : null}
            {res.priorInvoiceId
              ? <>{f.duplicateOf} <Link href={`/finance/ap/${res.priorInvoiceId}`}>{res.priorInvoiceId}</Link></>
              : null}
          </>,
        );
        return;
      }
      setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`);
      return;
    }
    setLines([{ itemSku: "", description: "", qty: "1", unitPrice: "", accountCode: "5100" }]);
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={f.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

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
            caption={f.title}
            rows={invoices ?? []}
            columns={[
              { key: "id", label: f.columns.id, mono: true, render: (i) => (
                <Link href={`/${locale}/finance/ap/${i.id}`}>{i.id}</Link>
              ) },
              { key: "supplierDocumentNo", label: f.columns.document, mono: true, render: (i) => i.supplierDocumentNo },
              { key: "supplierId", label: f.columns.supplier, mono: true, render: (i) => i.supplierId },
              { key: "invoiceDate", label: f.columns.date, mono: true, render: (i) => fmtDay(i.invoiceDate, locale) },
              { key: "dueDate", label: f.columns.due, mono: true, render: (i) => fmtDay(i.dueDate, locale) },
              { key: "amountTotal", label: f.columns.total, mono: true, render: (i) => fmtMoney(i.amountTotal, locale, i.currency) },
              { key: "status", label: f.columns.status, render: (i) => (
                <Badge tone={statusTone(i.status)}>{f.statuses[i.status as keyof typeof f.statuses] ?? i.status}</Badge>
              ) },
              { key: "warnings", label: f.warningsTitle, render: (i) => (
                <span className="stack" style={{ gap: 2 }}>
                  {i.duplicateOfId ? <Badge tone="warning">{"● " + f.duplicateOf + " " + i.duplicateOfId}</Badge> : null}
                  {i.holdReason ? <Badge tone="warning">{"● " + f.holdReason}</Badge> : null}
                  {i.taxResolution === "Unresolved" ? <Badge tone="danger">{"● " + f.taxUnresolved}</Badge> : null}
                </span>
              ) },
            ]}
          />
        )}
      </section>
      <section className="card">
        <h2 className="t-title">{f.captureTitle}</h2>
        <div className="form">
          <Input id="cap-supplier" label={f.supplierLabel} className="input mono" value={form.supplierId}
            onChange={(e) => setForm({ ...form, supplierId: e.target.value })} />
          <Input id="cap-document" label={f.documentLabel} className="input mono" value={form.documentNo}
            onChange={(e) => setForm({ ...form, documentNo: e.target.value })} />
          <Input id="cap-date" label={f.dateLabel} type="date" className="input mono" value={form.date}
            onChange={(e) => setForm({ ...form, date: e.target.value })} />
          <Input id="cap-due" label={f.dueLabel} type="date" className="input mono" value={form.due}
            onChange={(e) => setForm({ ...form, due: e.target.value })} />
          <Input id="cap-currency" label={f.currencyLabel} className="input mono" value={form.currency}
            onChange={(e) => setForm({ ...form, currency: e.target.value.toUpperCase() })} />
          <Input id="cap-po" label={f.poLabel} className="input mono" value={form.poId}
            onChange={(e) => setForm({ ...form, poId: e.target.value })} />
          <Input id="cap-tax-country" label={f.taxCountryLabel} className="input mono" value={form.taxCountry}
            onChange={(e) => setForm({ ...form, taxCountry: e.target.value.toUpperCase() })} />
          {lines.map((line, idx) => (
            <div key={idx} className="form" style={{ borderBlockStart: "1px solid var(--border)", paddingBlockStart: 8 }}>
              <Input id={`cap-sku-${idx}`} label={f.lineSkuLabel} className="input mono" value={line.itemSku}
                onChange={(e) => setLines(lines.map((l, k) => (k === idx ? { ...l, itemSku: e.target.value } : l)))} />
              <Input id={`cap-qty-${idx}`} label={f.lineQtyLabel} type="number" min="0" step="0.01" className="input mono" value={line.qty}
                onChange={(e) => setLines(lines.map((l, k) => (k === idx ? { ...l, qty: e.target.value } : l)))} />
              <Input id={`cap-price-${idx}`} label={f.linePriceLabel} type="number" min="0" step="0.01" className="input mono" value={line.unitPrice}
                onChange={(e) => setLines(lines.map((l, k) => (k === idx ? { ...l, unitPrice: e.target.value } : l)))} />
              <Input id={`cap-account-${idx}`} label={f.lineAccountLabel} className="input mono" value={line.accountCode}
                onChange={(e) => setLines(lines.map((l, k) => (k === idx ? { ...l, accountCode: e.target.value } : l)))} />
            </div>
          ))}
          <div>
            <Button variant="secondary" small onClick={() => setLines([...lines, { itemSku: "", description: "", qty: "1", unitPrice: "", accountCode: "5100" }])}>
              {f.addLine}
            </Button>
          </div>
          {formError ? <p className="banner" role="alert">{formError}</p> : null}
          <div>
            <Button loading={saving} disabled={saving} onClick={() => void submitCapture()}>{f.capture}</Button>
          </div>
        </div>
      </section>
    </div>
  );
}

function statusTone(status: string): "success" | "warning" | "danger" | "muted" {
  switch (status) {
    case "Approved": return "success";
    case "Settled": return "success";
    case "OnHold": return "danger";
    default: return "muted";
  }
}
