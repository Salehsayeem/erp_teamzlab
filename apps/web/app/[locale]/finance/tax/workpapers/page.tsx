"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  createTaxReturnMapping,
  createTaxWorkpaper,
  fetchFiscalPeriods,
  fetchTaxCodes,
  fetchTaxJurisdictions,
  fetchTaxMappings,
  fetchTaxReconciliation,
  fetchTaxWorkpapers,
  type TaxCodeRow,
  type TaxReconciliation,
  type TaxReturnMapping,
  type TaxWorkpaperRow,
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
  Table,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";
type BoxRow = { box: string; taxCodeCode: string; direction: string };

// unexpected payload shapes degrade to an empty boxes cell; a malformed top-level payload trips the error state
function asBoxes(value: unknown): BoxRow[] {
  const raw = typeof value === "string"
    ? (() => { try { return JSON.parse(value) as unknown; } catch { return null; } })()
    : value;
  return Array.isArray(raw) ? (raw as BoxRow[]) : [];
}

// Finance tax workpapers (ERP-FINANCE-036/041): return-box workpapers snapshot the posted tax
// components of a period under a mapping version; the reconciliation flags missing/duplicate
// sources with id + amount and never adjusts posted data.
export default function TaxWorkpapersPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const f = t.fin.taxWp;
  const { token, ready } = useAuth(locale);
  const [periods, setPeriods] = useState<{ id: string; name: string }[] | null>(null);
  const [periodId, setPeriodId] = useState("");
  const [codes, setCodes] = useState<TaxCodeRow[] | null>(null);
  const [jurisdictions, setJurisdictions] = useState<{ code: string; name: string }[] | null>(null);
  const [mappings, setMappings] = useState<TaxReturnMapping[] | null>(null);
  const [workpapers, setWorkpapers] = useState<TaxWorkpaperRow[] | null>(null);
  const [recon, setRecon] = useState<TaxReconciliation | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [mappingForm, setMappingForm] = useState({ jurisdiction: "", rows: [{ box: "", taxCodeCode: "", direction: "output" }] });
  const [mappingError, setMappingError] = useState<string | null>(null);
  const [mappingCreating, setMappingCreating] = useState(false);
  const [wpMapping, setWpMapping] = useState("");
  const [wpCreating, setWpCreating] = useState(false);

  const loadPeriod = useCallback(async () => {
    if (!token || !periodId) { setWorkpapers(null); setRecon(null); return; }
    const [wps, rc] = await Promise.all([fetchTaxWorkpapers(token, periodId), fetchTaxReconciliation(token, periodId)]);
    if (wps.ok && (rc.ok || rc.code === "TAX_WORKPAPER_NOT_FOUND")) {
      setWorkpapers(wps.data);
      setRecon(rc.ok ? rc.data : null);
    } else {
      setPhase("error");
    }
  }, [token, periodId]);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [p, c, m, j] = await Promise.all([
      fetchFiscalPeriods(token),
      fetchTaxCodes(token),
      fetchTaxMappings(token),
      fetchTaxJurisdictions(token),
    ]);
    if (p.ok && c.ok && m.ok && j.ok && Array.isArray(m.data)) {
      setPeriods(p.data);
      setCodes(c.data);
      setMappings(m.data);
      setJurisdictions(j.data);
      setPhase("success");
    } else {
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);
  useEffect(() => { void loadPeriod(); }, [loadPeriod]);

  async function submitMapping() {
    if (!token) return;
    setMappingError(null);
    if (!mappingForm.jurisdiction || mappingForm.rows.some((r) => !r.box.trim() || !r.taxCodeCode.trim())) {
      setMappingError(f.invalidInput);
      return;
    }
    setMappingCreating(true);
    const res = await createTaxReturnMapping(token, {
      jurisdictionCode: mappingForm.jurisdiction,
      boxes: mappingForm.rows.map((r) => ({ box: r.box.trim(), taxCodeCode: r.taxCodeCode.trim().toUpperCase(), direction: r.direction })),
    });
    setMappingCreating(false);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`); return; }
    setMappingForm({ jurisdiction: "", rows: [{ box: "", taxCodeCode: "", direction: "output" }] });
    const m = await fetchTaxMappings(token);
    if (m.ok) setMappings(m.data);
  }

  async function submitWorkpaper() {
    if (!token || !periodId || !wpMapping) return;
    setWpCreating(true);
    const res = await createTaxWorkpaper(token, periodId, { mappingId: wpMapping });
    setWpCreating(false);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`); return; }
    await loadPeriod();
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
      <label className="field" htmlFor="wp-period">
        {f.periodLabel}
        <select id="wp-period" value={periodId} onChange={(e) => setPeriodId(e.target.value)}>
          <option value="">—</option>
          {periods?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
        </select>
        <span className="t-caption">{f.periodHint}</span>
      </label>

      <section className="card">
        <h2 className="t-title">{f.mappingTitle}</h2>
        {mappings !== null && mappings.length === 0 ? (
          <EmptyState title={f.mappingsEmpty} />
        ) : (
          <Table
            caption={f.mappingTitle}
            rows={mappings ?? []}
            columns={[
              { key: "id", label: f.columns.id, mono: true, render: (m) => m.id },
              { key: "jurisdictionCode", label: f.columns.jurisdiction, mono: true, render: (m) => m.jurisdictionCode },
              { key: "version", label: f.mappingVersion, mono: true, render: (m) => `v${m.version}` },
              { key: "boxes", label: f.columns.box, render: (m) => asBoxes(m.boxes).map((b) => `${b.box}←${b.taxCodeCode}`).join(", ") },
            ]}
          />
        )}
        <div className="form">
          <label className="field" htmlFor="map-jurisdiction">
            {t.fin.taxJur.jurisdictionLabel}
            <select id="map-jurisdiction" value={mappingForm.jurisdiction}
              onChange={(e) => setMappingForm({ ...mappingForm, jurisdiction: e.target.value })}>
              <option value="">—</option>
              {jurisdictions?.map((j) => <option key={j.code} value={j.code}>{j.code} — {j.name}</option>)}
            </select>
          </label>
          {mappingForm.rows.map((row, i) => (
            <div key={i} className="row-actions">
              <Input id={`map-box-${i}`} label={f.boxLabel} className="input mono" value={row.box}
                onChange={(e) => {
                  const rows = [...mappingForm.rows];
                  rows[i] = { ...row, box: e.target.value };
                  setMappingForm({ ...mappingForm, rows });
                }} />
              <Input id={`map-taxcode-${i}`} label={f.taxCodeLabel} className="input mono" value={row.taxCodeCode}
                onChange={(e) => {
                  const rows = [...mappingForm.rows];
                  rows[i] = { ...row, taxCodeCode: e.target.value.toUpperCase() };
                  setMappingForm({ ...mappingForm, rows });
                }} />
              <label className="field" htmlFor={`map-direction-${i}`}>
                {f.directionLabel}
                <select id={`map-direction-${i}`} value={row.direction}
                  onChange={(e) => {
                    const rows = [...mappingForm.rows];
                    rows[i] = { ...row, direction: e.target.value };
                    setMappingForm({ ...mappingForm, rows });
                  }}>
                <option value="output">output</option>
                <option value="input">input</option>
                </select>
              </label>
            </div>
          ))}
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setMappingForm({ ...mappingForm, rows: [...mappingForm.rows, { box: "", taxCodeCode: "", direction: "output" }] })}>
              {f.addBox}
            </Button>
            <Button loading={mappingCreating} disabled={mappingCreating} onClick={() => void submitMapping()}>{f.mappingCreate}</Button>
          </div>
          {mappingError ? <p className="banner" role="alert">{mappingError}</p> : null}
        </div>
      </section>

      <section className="card">
        <h2 className="t-title">{f.workpaperTitle}</h2>
        <div className="form">
          <label className="field" htmlFor="wp-mapping">
            {f.mappingLabel}
            <select id="wp-mapping" value={wpMapping} onChange={(e) => setWpMapping(e.target.value)}>
              <option value="">—</option>
              {mappings?.map((m) => <option key={m.id} value={m.id}>{m.id} (v{m.version})</option>)}
            </select>
          </label>
          <div>
            <Button loading={wpCreating} disabled={wpCreating || !periodId || !wpMapping} onClick={() => void submitWorkpaper()}>
              {f.workpaperCreate}
            </Button>
          </div>
        </div>
        {workpapers !== null && workpapers.length === 0 ? (
          <EmptyState title={f.empty} />
        ) : (
          <Table
            caption={f.workpaperTitle}
            rows={workpapers ?? []}
            columns={[
              { key: "id", label: f.columns.id, mono: true, render: (w) => w.id },
              { key: "mappingVersion", label: f.mappingVersion, mono: true, render: (w) => `v${w.mappingVersion}` },
              { key: "boxes", label: f.columns.box, render: (w) => w.boxes.map((b) => `${b.box}: ${b.amount}`).join(" · ") },
              { key: "sourceCount", label: f.columns.sources, render: (w) => f.sourceCount.replace("{count}", String(w.sourceCount)) },
              { key: "total", label: f.total, mono: true, render: (w) => String(w.total) },
              { key: "createdAt", label: f.columns.createdAt, render: (w) => <span className="t-caption">{fmtDate(w.createdAt, locale)}</span> },
            ]}
          />
        )}
      </section>

      <section className="card">
        <h2 className="t-title">{f.reconTitle}</h2>
        <p className="t-caption">{f.reconHint}</p>
        {recon === null ? (
          <EmptyState title={f.emptyPeriod} />
        ) : (
          <div className="stack">
            <div className="row-actions">
              <span className="t-caption">{f.glTotal}: <strong className="mono">{recon.glTotal}</strong></span>
              <span className="t-caption">{f.returnTotal}: <strong className="mono">{recon.returnTotal}</strong></span>
              <span className="t-caption">{f.unexplained}: <strong className="mono">{recon.unexplainedDifference}</strong></span>
            </div>
            {recon.flags.length === 0 ? (
              <p className="t-caption">{f.noFlags}</p>
            ) : (
              <Table
                caption={f.flagsTitle}
                rows={recon.flags}
                columns={[
                  { key: "kind", label: f.flagsTitle, render: (fl) => (
                    <Badge tone={fl.kind === "duplicate" ? "danger" : "warning"}>
                      {fl.kind === "duplicate" ? f.flagDuplicate : f.flagMissing}
                    </Badge>
                  ) },
                  { key: "sourceId", label: f.columns.id, mono: true, render: (fl) => fl.sourceId },
                  { key: "amount", label: f.columns.amount, mono: true, render: (fl) => String(fl.amount) },
                ]}
              />
            )}
          </div>
        )}
      </section>
    </div>
  );
}