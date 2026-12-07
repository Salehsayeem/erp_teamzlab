"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  fetchHandoffs, fetchHandoffExceptions, prepareRegisterReconciliation,
  fetchRegisterReconciliation, signOffRegisterReconciliation,
  createDisposalHandoff, linkHandoffReceipt,
  type DisposalHandoff, type HandoffException, type ReconReport,
} from "@/lib/services/assets";
import { fmtDate, fmtMoney } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import { hasPermission, usePermissions } from "@/hooks/usePermissions";
import {
  Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Table,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// ASSETS-deep P3 (brief rows 6+6b): register-vs-GL reconciliation — prepare → variance review →
// maker-checked sign-off — beside the disposal-handoff queue (ERP-ASSETS-059/056). The API has
// no recon list GET, so the session list renders POST outcomes (POST-outcome idiom, brief §6
// ruling 3). Every binding action confirms through a Modal naming exact ids (ERP-NEXTJS-020).
export default function AssetReconciliationPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const a = t.assets.recon;
  const { token, ready } = useAuth(locale);
  const permissions = usePermissions(token);
  const canApprove = hasPermission(permissions, "assets:approve");

  const [handoffs, setHandoffs] = useState<DisposalHandoff[] | null>(null);
  const [exceptions, setExceptions] = useState<HandoffException[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [session, setSession] = useState<ReconReport[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [periodId, setPeriodId] = useState("");
  const [bookCode, setBookCode] = useState("");
  const [pendingSignOff, setPendingSignOff] = useState(false);

  const [handoffForm, setHandoffForm] = useState({ assetId: "", disposalEventId: "", externalTransactionId: "", correlationId: "" });
  const [receiptHandoff, setReceiptHandoff] = useState<DisposalHandoff | null>(null);
  const [receiptRef, setReceiptRef] = useState("");
  const [replayFlag, setReplayFlag] = useState(false);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [h, e] = await Promise.all([fetchHandoffs(token), fetchHandoffExceptions(token)]);
    if (h.ok && e.ok) {
      setHandoffs(h.data);
      setExceptions(e.data);
      setPhase("success");
    } else {
      setHandoffs(null);
      setExceptions(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  // in-place report refresh — a reload would drop the session list the API has no GET for
  const mergeReport = useCallback((r: ReconReport) => {
    setSession((prev) => {
      const i = prev.findIndex((x) => x.reconciliation.id === r.reconciliation.id);
      if (i === -1) return [r, ...prev];
      const next = [...prev];
      next[i] = r;
      return next;
    });
  }, []);

  function fail(res: { code: string; message: string }) {
    setBanner(res.code === "NETWORK" ? t.common.networkError : `${a.actionFailed}: ${res.message}`);
  }

  async function openReport(reconId: string) {
    if (!token) return;
    setBusy(true);
    const res = await fetchRegisterReconciliation(token, reconId);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    mergeReport(res.data);
  }

  async function submitPrepare() {
    if (!token) return;
    setBanner(null);
    if (!periodId.trim()) { setBanner(`${a.actionFailed}: ${a.fields.periodId}`); return; }
    setBusy(true);
    const res = await prepareRegisterReconciliation(token, {
      periodId: periodId.trim(),
      ...(bookCode.trim() ? { bookCode: bookCode.trim() } : {}),
    }, `ARR-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    mergeReport(res.data);
    setSelectedId(res.data.reconciliation.id);
  }

  async function confirmSignOff() {
    if (!token || !selectedId) return;
    setBusy(true);
    const res = await signOffRegisterReconciliation(token, selectedId);
    setBusy(false);
    setPendingSignOff(false);
    if (!res.ok) { fail(res); return; }
    mergeReport({ ...report!, reconciliation: res.data });
    setBanner(a.signOffDone.replace("{by}", res.data.reviewedBy ?? "—").replace("{snapshot}", res.data.snapshotId));
  }

  async function submitHandoff() {
    if (!token) return;
    setBanner(null);
    setReplayFlag(false);
    const f = handoffForm;
    if (!f.assetId.trim() || !f.disposalEventId.trim() || !f.externalTransactionId.trim()) {
      setBanner(`${a.actionFailed}: ${a.handoffFields.assetId} · ${a.handoffFields.disposalEventId} · ${a.handoffFields.externalTransactionId}`);
      return;
    }
    setBusy(true);
    const res = await createDisposalHandoff(token, {
      assetId: f.assetId.trim(),
      disposalEventId: f.disposalEventId.trim(),
      externalTransactionId: f.externalTransactionId.trim(),
      ...(f.correlationId.trim() ? { correlationId: f.correlationId.trim() } : {}),
    }, `ADH-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    if (res.data.handoff.replayed) setReplayFlag(true);
    setBanner(a.handoffCreated.replace("{id}", res.data.handoff.id).replace("{status}", (a.handoffStatus as Record<string, string>)[res.data.handoff.status] ?? res.data.handoff.status));
    setHandoffForm({ assetId: "", disposalEventId: "", externalTransactionId: "", correlationId: "" });
    await load();
  }

  async function confirmReceipt() {
    if (!token || !receiptHandoff) return;
    setBusy(true);
    const res = await linkHandoffReceipt(token, receiptHandoff.id, receiptRef.trim());
    setBusy(false);
    setReceiptHandoff(null);
    setReceiptRef("");
    if (!res.ok) { fail(res); return; }
    await load();
  }

  const report = session.find((r) => r.reconciliation.id === selectedId) ?? null;

  const reconStatusLabel = (s: string) => (a.reconStatus as Record<string, string>)[s] ?? s;
  const handoffStatusLabel = (s: string) => (a.handoffStatus as Record<string, string>)[s] ?? s;

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={a.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{a.title}</h1>
        <p className="t-caption">{a.subtitle}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      {replayFlag && banner === null ? <p className="banner" role="status">{a.replayFlag}</p> : null}

      <section className="card">
        <h2 className="t-title">{a.prepareTitle}</h2>
        <div className="form">
          <Input id="rec-period" label={a.fields.periodId} className="input mono" value={periodId}
            onChange={(e) => setPeriodId(e.target.value)} />
          <Input id="rec-book" label={a.fields.bookCode} className="input mono" value={bookCode}
            onChange={(e) => setBookCode(e.target.value)} />
          <div>
            <Button loading={busy} disabled={busy} onClick={() => void submitPrepare()}>{a.submit}</Button>
          </div>
        </div>
      </section>

      {session.length === 0 ? (
        <section className="card"><EmptyState title={a.noneYet} /></section>
      ) : (
        <section className="card">
          <h2 className="t-title">{a.sessionTitle}</h2>
          <Table
            caption={a.sessionTitle}
            rows={session.map((r) => r.reconciliation)}
            columns={[
              { key: "id", label: a.columns.id, mono: true, render: (r) => r.id },
              { key: "periodId", label: a.fields.periodId, mono: true, render: (r) => r.periodId },
              { key: "bookCode", label: a.fields.bookCode, mono: true, render: (r) => r.bookCode ?? "—" },
              { key: "variance", label: a.variance, mono: true, render: (r) => (
                <Badge tone={r.variance === 0 ? "success" : "danger"}>{fmtMoney(r.variance, locale, "BDT")}</Badge>
              ) },
              { key: "status", label: a.columns.status, render: (r) => (
                <Badge tone={r.status === "Completed" ? "success" : "warning"}>{reconStatusLabel(r.status)}</Badge>
              ) },
              { key: "open", label: a.columns.id, render: (r) => (
                <Button small variant="secondary" onClick={() => setSelectedId(r.id)}>{t.assets.register.columns.open}</Button>
              ) },
            ]}
          />
        </section>
      )}

      {report ? (
        <section className="card">
          <h2 className="t-title">{report.reconciliation.id}</h2>
          <p className="t-caption">
            {reconStatusLabel(report.reconciliation.status)}
            {report.reconciliation.provisional ? ` · ${a.provisionalNote}` : ""}
            {" · "}{a.snapshot}: <span className="mono">{report.reconciliation.snapshotId}</span>
          </p>
          <h3 className="t-title">{a.identityTitle}</h3>
          <div className="form">
            <span>{a.registerCost}: <strong className="mono">{fmtMoney(report.reconciliation.registerCost, locale, "BDT")}</strong></span>
            <span>{a.registerAccum}: <strong className="mono">{fmtMoney(report.reconciliation.registerAccumulated, locale, "BDT")}</strong></span>
            <span>{a.ledgerCost}: <strong className="mono">{fmtMoney(report.reconciliation.ledgerCost, locale, "BDT")}</strong></span>
            <span>{a.ledgerAccum}: <strong className="mono">{fmtMoney(report.reconciliation.ledgerAccumulated, locale, "BDT")}</strong></span>
            <span>{a.variance}: <Badge tone={report.reconciliation.variance === 0 ? "success" : "danger"}>{fmtMoney(report.reconciliation.variance, locale, "BDT")}</Badge></span>
            <span>{a.unposted}: <strong className="mono">{report.reconciliation.unpostedCount}</strong></span>
            <span>{a.rejected}: <strong className="mono">{report.reconciliation.rejectedCount}</strong></span>
            <span>{a.outOfBalance}: <strong className="mono">{report.reconciliation.outOfBalanceCount}</strong></span>
            <span>{a.prepared}: <span className="mono">{report.reconciliation.preparedBy} · {fmtDate(report.reconciliation.preparedAt, locale)}</span></span>
            {report.reconciliation.reviewedBy ? (
              <span>{a.reviewed}: <span className="mono">{report.reconciliation.reviewedBy} · {fmtDate(report.reconciliation.reviewedAt ?? "", locale)}</span></span>
            ) : null}
          </div>
          <div className="row-actions">
            <Button small variant="secondary" loading={busy} disabled={busy} onClick={() => void openReport(report.reconciliation.id)}>{a.loadReport}</Button>
            {canApprove === true && report.reconciliation.status !== "Completed" ? (
              <Button onClick={() => setPendingSignOff(true)}>{a.signOff}</Button>
            ) : null}
          </div>
          <h3 className="t-title">{a.drilldownAssets}</h3>
          {report.drilldown === null || report.drilldown.assets.length === 0 ? (
            <p className="t-caption">{a.drilldownEmpty}</p>
          ) : (
            <Table
              caption={a.drilldownAssets}
              rows={report.drilldown.assets}
              columns={[
                { key: "assetId", label: a.columns.asset, mono: true, render: (row) => row.assetId },
                { key: "cost", label: a.columns.cost, mono: true, render: (row) => fmtMoney(row.cost, locale, "BDT") },
                { key: "accumulatedDepreciation", label: a.columns.accum, mono: true, render: (row) => fmtMoney(row.accumulatedDepreciation, locale, "BDT") },
              ]}
            />
          )}
          <h3 className="t-title">{a.drilldownJournals}</h3>
          {report.drilldown === null || report.drilldown.journals.length === 0 ? (
            <p className="t-caption">{a.drilldownEmpty}</p>
          ) : (
            <Table
              caption={a.drilldownJournals}
              rows={report.drilldown.journals}
              columns={[
                { key: "journalId", label: a.columns.journal, mono: true, render: (row) => row.journalId },
                { key: "memo", label: a.columns.memo, render: (row) => row.memo },
                { key: "cost1600Delta", label: a.columns.delta1600, mono: true, render: (row) => fmtMoney(row.cost1600Delta, locale, "BDT") },
                { key: "accum1500Delta", label: a.columns.delta1500, mono: true, render: (row) => fmtMoney(row.accum1500Delta, locale, "BDT") },
              ]}
            />
          )}
        </section>
      ) : null}

      <section className="card">
        <h2 className="t-title">{a.handoffsTitle}</h2>
        <p className="t-caption">{a.handoffNote}</p>
        {handoffs !== null && handoffs.length === 0 ? <EmptyState title={a.handoffsEmpty} /> : (
          <Table
            caption={a.handoffsTitle}
            rows={handoffs ?? []}
            columns={[
              { key: "id", label: a.columns.id, mono: true, render: (h) => h.id },
              { key: "externalTransactionId", label: a.columns.externalTx, mono: true, render: (h) => h.externalTransactionId },
              { key: "assetId", label: a.columns.asset, mono: true, render: (h) => h.assetId },
              { key: "disposalEventId", label: a.columns.disposalEvent, mono: true, render: (h) => h.disposalEventId },
              { key: "proceeds", label: a.columns.proceeds, mono: true, render: (h) => fmtMoney(h.proceeds, locale, "BDT") },
              { key: "carryingValue", label: a.columns.carrying, mono: true, render: (h) => fmtMoney(h.carryingValue, locale, "BDT") },
              { key: "status", label: a.columns.status, render: (h) => (
                <Badge tone={h.status === "Acknowledged" ? "success" : "danger"}>{handoffStatusLabel(h.status)}</Badge>
              ) },
              { key: "receiptRef", label: a.receipt, render: (h) => h.receiptRef
                ? <span className="mono">{h.receiptRef}</span>
                : (h.settlementPending ? <Badge tone="warning">{a.settlementPending}</Badge> : <span className="t-caption">—</span>) },
              { key: "action", label: a.linkReceipt, render: (h) => h.receiptRef === null ? (
                <Button small variant="secondary" onClick={() => { setReceiptHandoff(h); setReceiptRef(""); }}>{a.linkReceipt}</Button>
              ) : null },
            ]}
          />
        )}
        <h3 className="t-title">{a.createTitle}</h3>
        <div className="form">
          <Input id="ho-asset" label={a.handoffFields.assetId} className="input mono" value={handoffForm.assetId}
            onChange={(e) => setHandoffForm({ ...handoffForm, assetId: e.target.value })} />
          <Input id="ho-event" label={a.handoffFields.disposalEventId} className="input mono" value={handoffForm.disposalEventId}
            onChange={(e) => setHandoffForm({ ...handoffForm, disposalEventId: e.target.value })} />
          <Input id="ho-ext" label={a.handoffFields.externalTransactionId} className="input mono" value={handoffForm.externalTransactionId}
            onChange={(e) => setHandoffForm({ ...handoffForm, externalTransactionId: e.target.value })} />
          <Input id="ho-cor" label={a.handoffFields.correlationId} className="input mono" value={handoffForm.correlationId}
            onChange={(e) => setHandoffForm({ ...handoffForm, correlationId: e.target.value })} />
          <div>
            <Button loading={busy} disabled={busy} onClick={() => void submitHandoff()}>{a.createTitle}</Button>
          </div>
        </div>
        <h3 className="t-title">{a.exceptionsTitle}</h3>
        {exceptions !== null && exceptions.length === 0 ? (
          <p className="t-caption">{a.exceptionsEmpty}</p>
        ) : (
          <Table
            caption={a.exceptionsTitle}
            rows={exceptions ?? []}
            columns={[
              { key: "id", label: a.columns.id, mono: true, render: (e) => e.id },
              { key: "externalTransactionId", label: a.columns.externalTx, mono: true, render: (e) => e.externalTransactionId ?? "—" },
              { key: "reasonCode", label: a.columns.reasonCode, render: (e) => (
                <Badge tone={e.reasonCode === "UNBALANCED" ? "danger" : "warning"}>
                  {(a.reasonCodes as Record<string, string>)[e.reasonCode] ?? e.reasonCode}
                </Badge>
              ) },
              { key: "detail", label: a.columns.detail, render: (e) => e.detail },
            ]}
          />
        )}
      </section>

      <Modal open={pendingSignOff} onClose={() => setPendingSignOff(false)} title={a.signOff} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{a.confirmSignOff}</p>
          {report ? <p className="mono">{report.reconciliation.id} · {a.variance}: {fmtMoney(report.reconciliation.variance, locale, "BDT")} · {a.snapshot}: {report.reconciliation.snapshotId}</p> : null}
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setPendingSignOff(false)}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy} onClick={() => void confirmSignOff()}>{a.signOff}</Button>
          </div>
        </div>
      </Modal>
      <Modal open={receiptHandoff !== null} onClose={() => setReceiptHandoff(null)} title={a.linkReceipt} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{a.confirmReceipt.replace("{ref}", receiptRef || "—").replace("{id}", receiptHandoff?.id ?? "—")}</p>
          <Input id="ho-receipt" label={a.receiptRef} className="input mono" value={receiptRef}
            onChange={(e) => setReceiptRef(e.target.value)} />
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setReceiptHandoff(null)}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy || !receiptRef.trim()} onClick={() => void confirmReceipt()}>{a.linkReceipt}</Button>
          </div>
        </div>
      </Modal>
    </div>
  );
}
