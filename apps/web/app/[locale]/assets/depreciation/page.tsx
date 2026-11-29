"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import { fetchBooks, listRuns, runDepreciation, type AssetBook, type DepreciationRunRow } from "@/lib/services/assets";
import { fmtDay, fmtMoney } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import {
  Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Select, Table,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// book basis enums route through the dict (bn leak fix); unknown values render raw
function basisLabel(basis: string, t: ReturnType<typeof getDictionary>): string {
  const labels = t.assets.basis as Record<string, string>;
  return labels[basis] ?? basis;
}

// ASSETS-deep P1 (brief §1 screen 15): the per-book run board — post a run for a book+period
// (Idempotency-Key replay warning), watch the journal reference, and browse run history.
export default function AssetDepreciationPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const d = t.assets.depreciation;
  const { token, ready } = useAuth(locale);
  const [books, setBooks] = useState<AssetBook[] | null>(null);
  const [runs, setRuns] = useState<DepreciationRunRow[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [periodId, setPeriodId] = useState("");
  const [bookCode, setBookCode] = useState("");
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [b, r] = await Promise.all([fetchBooks(token), listRuns(token)]);
    if (!b.ok || !r.ok) { setPhase("error"); return; }
    setBooks(b.data);
    setRuns(r.data);
    setBookCode((prev) => prev || b.data[0]?.code || "");
    setPhase("success");
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  async function submit() {
    if (!token || !bookCode) return;
    if (!periodId.trim()) { setBanner(`${d.submit}: ${d.periodId}`); return; }
    setBusy(true);
    const res = await runDepreciation(token, { periodId: periodId.trim(), book: bookCode }, `DEPRUN-${crypto.randomUUID()}`);
    setBusy(false);
    setConfirming(false);
    if (!res.ok) {
      setBanner(res.code === "NETWORK" ? t.common.networkError : `${d.submit}: ${res.message}`);
      return;
    }
    const r = res.data;
    setBanner(d.result.replace("{total}", fmtMoney(r.totalAmount, locale, "BDT")).replace("{id}", r.id).replace("{book}", r.bookCode).replace("{journal}", r.journalId));
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={d.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{d.title}</h1>
        <p className="t-caption">{d.subtitle}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      <section className="card">
        <div className="form">
          <Input id="dep-period" label={d.periodId} className="input mono" value={periodId}
            onChange={(e) => setPeriodId(e.target.value)} />
          <Select id="dep-book" label={d.book} value={bookCode} onChange={(e) => setBookCode(e.target.value)}
            options={(books ?? []).map((b) => ({ value: b.code, label: `${b.code} (${basisLabel(b.basis, t)})` }))} />
          <div>
            <Button onClick={() => setConfirming(true)}>{d.submit}</Button>
          </div>
        </div>
        <p className="t-caption">{d.replayNote}</p>
      </section>
      <section className="card">
        {runs !== null && runs.length === 0 ? (
          <EmptyState title={d.empty} />
        ) : (
          <Table
            caption={d.title}
            rows={runs ?? []}
            columns={[
              { key: "id", label: d.columns.id, mono: true, render: (r) => r.id },
              { key: "period", label: d.columns.period, mono: true, render: (r) => r.periodId },
              { key: "book", label: d.columns.book, render: (r) => <Badge tone={r.bookCode === "CORPORATE" ? "success" : "warning"}>{r.bookCode ?? r.bookId}</Badge> },
              { key: "total", label: d.columns.total, mono: true, render: (r) => fmtMoney(r.totalAmount, locale, "BDT") },
              { key: "journal", label: d.columns.journal, mono: true, render: (r) => r.journalId },
              { key: "at", label: d.columns.at, render: (r) => <span className="t-caption">{fmtDay(r.createdAt, locale)}</span> },
              { key: "by", label: d.columns.by, render: (r) => r.createdBy },
            ]}
          />
        )}
      </section>
      <Modal open={confirming} onClose={() => setConfirming(false)} title={d.confirmTitle} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{d.confirmBody.replace("{book}", bookCode).replace("{period}", periodId)}</p>
          <p className="t-caption">{d.replayNote}</p>
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setConfirming(false)}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy} onClick={() => void submit()}>{d.submit}</Button>
          </div>
        </div>
      </Modal>
    </div>
  );
}
