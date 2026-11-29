"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  fetchEinvoiceBoard,
  fetchFiscalPeriods,
  fetchTaxAuditExport,
  type EinvoiceBoard,
  type TaxAuditExport,
} from "@/lib/services/finance";
import { fmtDate } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import {
  Badge,
  Button,
  EmptyState,
  ErrorState,
  Input,
  LoadingSkeleton,
  statusTone,
  Table,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// Finance tax monitors (ERP-FINANCE-037/038): the einvoice submission-state board over the
// adapter stub's stored rows, and the schema-gated structured audit export with counts, totals
// and source lineage.
export default function TaxMonitorsPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const f = t.fin.taxMon;
  const { token, ready } = useAuth(locale);
  const [periods, setPeriods] = useState<{ id: string; name: string }[] | null>(null);
  const [periodId, setPeriodId] = useState("");
  const [schema, setSchema] = useState("SAF-T-BD-2026");
  const [board, setBoard] = useState<EinvoiceBoard | null>(null);
  const [exportResult, setExportResult] = useState<TaxAuditExport | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [exporting, setExporting] = useState(false);
  const [formError, setFormError] = useState<string | null>(null);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [b, p] = await Promise.all([fetchEinvoiceBoard(token), fetchFiscalPeriods(token)]);
    if (b.ok && p.ok) {
      setBoard(b.data);
      setPeriods(p.data);
      setPhase("success");
    } else {
      setPeriods(null);
      setBoard(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  async function runExport() {
    if (!token || !schema.trim() || !periodId) { setFormError(f.invalidInput); return; }
    setExporting(true);
    const res = await fetchTaxAuditExport(token, schema.trim(), periodId);
    setExporting(false);
    if (!res.ok) { setBanner(res.code === 'NETWORK' ? t.common.networkError : (f.actionFailed + ': ' + res.message)); return; }
    setExportResult(res.data);
  }

  if (!ready || phase === 'loading') return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === 'error') return <ErrorState message={f.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  return (
    <div className='stack'>
      <div className='page-header'>
        <h1 className='t-display'>{f.title}</h1>
        <p className='t-caption'>{f.subtitle}</p>
      </div>
      {banner ? <p className='banner' role='alert'>{banner}</p> : null}
      <section className='card'>
        <h2 className='t-title'>{f.boardTitle}</h2>
        <p className='t-caption'>{f.countsTitle}</p>
        <div className='row-actions'>
          <Badge tone='success'>{f.counts.Transmitted + ': ' + (board?.counts['Transmitted'] ?? 0)}</Badge>
          <Badge tone='warning'>{f.counts.ValidationFailed + ': ' + (board?.counts['ValidationFailed'] ?? 0)}</Badge>
          <Badge tone='muted'>{f.counts.NotEnabled + ': ' + (board?.counts['NotEnabled'] ?? 0)}</Badge>
        </div>
        {board !== null && board.submissions.length === 0 ? (
          <EmptyState title={f.empty} />
        ) : (
          <Table
            caption={f.boardTitle}
            rows={board?.submissions ?? []}
            columns={[
              { key: 'id', label: f.columns.id, mono: true, render: (s) => s.id },
              { key: 'invoiceId', label: f.columns.invoice, mono: true, render: (s) => s.invoiceId },
              { key: 'jurisdiction', label: f.columns.jurisdiction, render: (s) => s.jurisdiction },
              { key: 'schemaVersion', label: f.columns.schema, mono: true, render: (s) => s.schemaVersion },
              { key: 'correlationId', label: f.columns.correlation, mono: true, render: (s) => s.correlationId },
              { key: 'status', label: f.columns.status, render: (s) => (
                <Badge tone={statusTone(s.status)}>{f.statuses[s.status as keyof typeof f.statuses] ?? s.status}</Badge>
              ) },
              { key: 'submittedAt', label: f.columns.submitted, render: (s) => <span className='t-caption'>{fmtDate(s.submittedAt, locale)}</span> },
              { key: 'errorsJson', label: f.columns.errors, render: (s) => <span className='t-caption'>{s.errorsJson ?? String.fromCharCode(8212)}</span> },
            ]}
          />
        )}
      </section>
      <section className='card'>
        <h2 className='t-title'>{f.exportTitle}</h2>
        <p className='t-caption'>{f.exportHint}</p>
        <div className='form'>
          <Input id='mon-schema' label={f.schemaLabel} className='input mono' value={schema} onChange={(e) => setSchema(e.target.value)} />
          <label className='field' htmlFor='mon-period'>
            {f.periodLabel}
            <select id='mon-period' value={periodId} onChange={(e) => setPeriodId(e.target.value)}>
              <option value=''>&mdash;</option>
              {periods?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
            </select>
          </label>
          {formError ? <p className='banner' role='alert'>{formError}</p> : null}
          <div>
            <Button loading={exporting} disabled={exporting || !periodId} onClick={() => void runExport()}>{f.exportAction}</Button>
          </div>
        </div>
        {exportResult ? (
          <div className='stack'>
            <p className='t-caption'>{f.validationPassed} &middot; {exportResult.schema} v{exportResult.schemaVersion}</p>
            <div className='row-actions'>
              <span className='t-caption'>{f.outputVat}: <strong className='mono'>{exportResult.totals.outputVat}</strong></span>
              <span className='t-caption'>{f.inputVat}: <strong className='mono'>{exportResult.totals.inputVat}</strong></span>
              <span className='t-caption'>{f.journals}: <strong className='mono'>{exportResult.recordCounts.postedJournals}</strong></span>
              <span className='t-caption'>{f.components}: <strong className='mono'>{exportResult.recordCounts.taxComponents}</strong></span>
              <span className='t-caption'>{f.lineage.replace('{count}', String(exportResult.lineage.length))}</span>
            </div>
          </div>
        ) : null}
      </section>
    </div>
  );
}
