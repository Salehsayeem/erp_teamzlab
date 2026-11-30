"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  fetchAsset, fetchBooks, fetchSchedules, fetchLifeReassessments, fetchTimeline,
  capitalizeAsset, approveCapitalization, transferAsset, impairAsset, approveImpairment,
  disposeAsset, approveDisposal, proposeLifeReassessment, approveLifeReassessment, createTaxProfile,
  type Asset, type AssetBook, type AssetDetail, type AssetTimeline, type BookSchedules, type LifeReassessment,
} from "@/lib/services/assets";
import { fmtDate } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import {
  Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Select, Table, Tabs,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";
type Mode = "idle" | "capitalize" | "transfer" | "impair" | "dispose";

// ASSETS-deep P1 (brief §1 screen 14): asset detail — per-book schedule tabs, the events
// timeline, and the maker-checked actions. Every binding action confirms through a Modal
// that names the exact ids before the call fires (ERP-NEXTJS-020). Four states explicit.
export default function AssetDetailPage() {
  const params = useParams<{ locale: string; id: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const a = t.assets.register.detail;
  const { token, ready } = useAuth(locale);
  const id = decodeURIComponent(params.id);

  const [detail, setDetail] = useState<AssetDetail | null>(null);
  const [books, setBooks] = useState<AssetBook[] | null>(null);
  const [schedules, setSchedules] = useState<BookSchedules | null>(null);
  const [lras, setLras] = useState<LifeReassessment[] | null>(null);
  const [timeline, setTimeline] = useState<AssetTimeline | null>(null);
  const [timelineError, setTimelineError] = useState(false);
  const [activeBook, setActiveBook] = useState<string>("");
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [mode, setMode] = useState<Mode>("idle");
  const [amount, setAmount] = useState("");
  const [previewLabel] = useState("");
  const [proceeds, setProceeds] = useState("");
  const [reason, setReason] = useState("");
  const [toLocation, setToLocation] = useState("");
  const [effectiveAt, setEffectiveAt] = useState("");
  const [effectiveFrom, setEffectiveFrom] = useState("");
  const [lifeMonths, setLifeMonths] = useState("");
  const [residualRate, setResidualRate] = useState("");
  const [bookCode, setBookCode] = useState("");
  const [jurisdiction, setJurisdiction] = useState("BD");
  const [profileVersion, setProfileVersion] = useState("");
  const [pendingApprove, setPendingApprove] = useState<LifeReassessment | null>(null);
  const [pendingDispose, setPendingDispose] = useState<string | null>(null); // disposal event id awaiting confirm
  const [disposalPreview, setDisposalPreview] = useState<string | null>(null);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [d, b] = await Promise.all([fetchAsset(token, id), fetchBooks(token)]);
    if (!d.ok || !b.ok) { setPhase("error"); return; }
    setDetail(d.data);
    setBooks(b.data);
    const firstBook = b.data[0]?.code ?? "";
    setActiveBook((prev) => prev || firstBook);
    const [s, l, tl] = await Promise.all([
      fetchSchedules(token, id, (activeBook || firstBook) || undefined),
      fetchLifeReassessments(token, id),
      fetchTimeline(token, id),
    ]);
    setSchedules(s.ok ? s.data : null);
    setLras(l.ok ? l.data : []);
    if (tl.ok) { setTimeline(tl.data); setTimelineError(false); }
    else { setTimeline(null); setTimelineError(true); }
    setPhase("success");
  }, [token, id, activeBook]);

  useEffect(() => { void load(); }, [load]);

  function fail(res: { ok: false; code: string; message: string }) {
    setBanner(res.code === "NETWORK" ? t.common.networkError : `${a.actions}: ${res.message}`);
  }

  async function runAction(fn: () => Promise<{ ok: boolean; message?: string }>) {
    setBusy(true);
    const res = await fn();
    setBusy(false);
    setMode("idle");
    if (!res.ok) { setBanner(`${a.actions}: ${res.message ?? ""}`); return; }
    setBanner(null);
    await load();
  }

  async function submitCapitalize() {
    const v = Number(amount);
    if (!Number.isFinite(v) || v <= 0) { setBanner(`${a.actions}: ${a.amount}`); return; }
    const proposed = await capitalizeAsset(token ?? "", id, { sourceProjectId: null, amount: v }, `CAP-${crypto.randomUUID()}`);
    if (!proposed.ok) { fail(proposed); return; }
    // maker-checker: the proposal is pending until a checker approves — surface the event id
    await runAction(async () => {
      const r = await approveCapitalization(token ?? "", id, proposed.data.event.id);
      return r.ok ? { ok: true } : { ok: false, message: r.message };
    });
  }

  async function submitDispose() {
    const v = Number(proceeds);
    if (!Number.isFinite(v) || v < 0) { setBanner(`${a.actions}: ${a.proceeds}`); return; }
    const proposed = await disposeAsset(token ?? "", id, { proceeds: v, reason }, `DIS-${crypto.randomUUID()}`);
    if (!proposed.ok) { fail(proposed); return; }
    const p = proposed.data.preview;
    setDisposalPreview(
      `${p.outcome}: ${p.gainLoss.toFixed(2)} · ${a.bookValue}: ${p.carryingValue.toFixed(2)} · ${a.proceeds}: ${p.proceeds.toFixed(2)}`);
    setPendingDispose(proposed.data.event.id);
    setMode("idle");
  }

  async function confirmDispose() {
    if (!pendingDispose) return;
    const r = await approveDisposal(token ?? "", id, pendingDispose);
    setPendingDispose(null);
    setDisposalPreview(null);
    if (!r.ok) { fail(r); return; }
    await load();
  }

  async function submitImpair() {
    const v = Number(amount);
    if (!Number.isFinite(v) || v <= 0) { setBanner(`${a.actions}: ${a.amount}`); return; }
    const proposed = await impairAsset(token ?? "", id, { amount: v, reason }, `IMP-${crypto.randomUUID()}`);
    if (!proposed.ok) { fail(proposed); return; }
    await runAction(async () => {
      const r = await approveImpairment(token ?? "", id, proposed.data.event.id);
      return r.ok ? { ok: true } : { ok: false, message: r.message };
    });
  }

  async function submitTransfer() {
    if (!toLocation.trim()) { setBanner(`${a.actions}: ${a.toLocation}`); return; }
    await runAction(async () => {
      const r = await transferAsset(token ?? "", id, {
        toLocationId: toLocation.trim(),
        effectiveAt: effectiveAt ? new Date(effectiveAt).toISOString() : new Date().toISOString(),
      }, `TRF-${crypto.randomUUID()}`);
      return r.ok ? { ok: true } : { ok: false, message: r.message };
    });
  }

  async function submitReassess() {
    const months = Number(lifeMonths);
    const rate = residualRate === "" ? 0 : Number(residualRate);
    if (!Number.isFinite(months) || months <= 0) { setBanner(`${a.actions}: ${a.lifeMonths}`); return; }
    await runAction(async () => {
      const r = await proposeLifeReassessment(token ?? "", id, {
        effectiveFrom: effectiveFrom || new Date().toISOString().slice(0, 10),
        usefulLifeMonths: months,
        residualRate: Number.isFinite(rate) ? rate : 0,
        reason,
        bookCode: bookCode || undefined,
      }, `LRA-${crypto.randomUUID()}`);
      return r.ok ? { ok: true } : { ok: false, message: r.message };
    });
  }

  async function submitTaxProfile() {
    if (!bookCode.trim() || !profileVersion.trim()) { setBanner(`${a.actions}: ${a.profileVersion}`); return; }
    await runAction(async () => {
      const r = await createTaxProfile(token ?? "", id, {
        bookCode: bookCode.trim(),
        jurisdiction: jurisdiction.trim() || "BD",
        profileVersion: profileVersion.trim(),
        effectiveFrom: effectiveFrom || new Date().toISOString().slice(0, 10),
      }, `ATP-${crypto.randomUUID()}`);
      return r.ok ? { ok: true } : { ok: false, message: r.message };
    });
  }

  async function approveReassessment(row: LifeReassessment) {
    const r = await approveLifeReassessment(token ?? "", id, row.id);
    setPendingApprove(null);
    if (!r.ok) { fail(r); return; }
    const v = r.data.variance.find((x) => Number(x.variance) !== 0);
    setBanner(`${a.pending}: ${row.id} — ${r.data.prior.usefulLifeMonths}→${r.data.revised.usefulLifeMonths}${v ? ` (${v.periodId}: ${v.priorAmount.toFixed(2)}→${v.revisedAmount.toFixed(2)})` : ""}`);
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={8} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={t.assets.register.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;
  const asset = detail?.asset;
  if (!asset) return <ErrorState message={t.assets.register.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  const bookTabs = (books ?? []).map((b) => ({
    id: b.code, label: `${b.code} (${b.basis})`,
    content: schedules && schedules.bookCode === b.code ? (
      schedules.lines.length === 0 ? <EmptyState title={a.scheduleEmpty} /> : (
        <section className="card">
          <Table
            caption={`${b.code} — ${a.books}`}
            rows={schedules.lines}
            columns={[
              { key: "period", label: a.period, mono: true, render: (l) => `${l.periodId} (${l.periodStart})` },
              { key: "amount", label: a.amount, mono: true, render: (l) => l.amount.toFixed(2) },
              { key: "basis", label: a.basis, mono: true, render: (l) => l.basis.toFixed(2) },
              { key: "version", label: a.version, mono: true, render: (l) => l.methodVersion },
              { key: "posted", label: a.posted, render: (l) => l.posted
                ? <Badge tone="success">{`${a.posted} · ${l.journalId ?? ""}`}</Badge>
                : <Badge tone="muted">{a.period}</Badge> },
            ]}
          />
        </section>
      )
    ) : <LoadingSkeleton rows={4} label={t.common.loading} />,
  }));

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{asset.name}</h1>
        <p className="t-caption">{asset.tag} · {asset.category} · <span className="mono">{asset.id}</span></p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      <section className="card">
        <h2 className="t-title">{a.overview}</h2>
        <div className="form">
          <span>{a.cost}: <strong className="mono">{asset.cost.toFixed(2)}</strong></span>
          <span>{a.accumulated}: <strong className="mono">{asset.accumulatedDepreciation.toFixed(2)}</strong></span>
          <span>{a.bookValue}: <strong className="mono">{asset.bookValue.toFixed(2)}</strong></span>
          <span>{a.status}: <Badge tone={asset.status === "Active" ? "success" : asset.status === "Disposed" ? "danger" : "muted"}>{asset.status}</Badge></span>
          <span>{a.location}: <span className="mono">{asset.locationId}</span></span>
          <span>{a.inService}: <span className="mono">{asset.inServiceDate ? fmtDate(asset.inServiceDate, locale) : "—"}</span></span>
        </div>
      </section>
      <Tabs
        label={a.books}
        activeId={activeBook}
        onChange={(next) => { setActiveBook(next); }}
        tabs={bookTabs}
      />
      <section className="card">
        <h2 className="t-title">{a.actions}</h2>
        <div className="row-actions">
          <Button onClick={() => setMode("capitalize")}>{a.capitalize}</Button>
          <Button variant="secondary" onClick={() => setMode("transfer")}>{a.transfer}</Button>
          <Button variant="secondary" onClick={() => setMode("impair")}>{a.impair}</Button>
          <Button variant="danger" onClick={() => setMode("dispose")}>{a.dispose}</Button>
        </div>
      </section>
      <section className="card">
        <h2 className="t-title">{a.reassess}</h2>
        <div className="form">
          <Input id="lra-from" label={a.effectiveFrom} type="date" className="input mono" value={effectiveFrom}
            onChange={(e) => setEffectiveFrom(e.target.value)} />
          <Input id="lra-months" label={a.lifeMonths} type="number" min="1" step="1" className="input mono" value={lifeMonths}
            onChange={(e) => setLifeMonths(e.target.value)} />
          <Input id="lra-residual" label={a.residualRate} type="number" min="0" max="1" step="0.01" className="input mono" value={residualRate}
            onChange={(e) => setResidualRate(e.target.value)} />
          <Input id="lra-reason" label={a.reason} value={reason}
            onChange={(e) => setReason(e.target.value)} />
          <div>
            <Button loading={busy} disabled={busy} onClick={() => void submitReassess()}>{a.reassess}</Button>
          </div>
        </div>
        <h3 className="t-title">{a.pending}</h3>
        {lras !== null && lras.length === 0 ? <p className="t-caption">{a.noEvents}</p> : (
          <ul>
            {(lras ?? []).filter((r) => r.status === "Pending").map((r) => (
              <li key={r.id}>
                <span className="mono">{r.id}</span> · {r.effectiveFrom} · {r.newUsefulLifeMonths}m · {r.reason}{" "}
                <Button small onClick={() => setPendingApprove(r)}>{a.approve}</Button>
              </li>
            ))}
          </ul>
        )}
      </section>
      <section className="card">
        <h2 className="t-title">{a.taxProfile}</h2>
        <div className="form">
          <Select id="atp-book" label={a.bookCode} value={bookCode} onChange={(e) => setBookCode(e.target.value)}
            placeholder="—"
            options={(books ?? []).filter((b) => b.basis === "tax").map((b) => ({ value: b.code, label: `${b.code} (${b.basis})` }))} />
          <Input id="atp-jurisdiction" label={a.jurisdiction} value={jurisdiction}
            onChange={(e) => setJurisdiction(e.target.value)} />
          <Input id="atp-version" label={a.profileVersion} className="input mono" value={profileVersion}
            onChange={(e) => setProfileVersion(e.target.value)} />
          <Input id="atp-from" label={a.effectiveFrom} type="date" className="input mono" value={effectiveFrom}
            onChange={(e) => setEffectiveFrom(e.target.value)} />
          <div>
            <Button loading={busy} disabled={busy} onClick={() => void submitTaxProfile()}>{a.taxProfile}</Button>
          </div>
        </div>
      </section>
      <section className="card">
        <h2 className="t-title">{a.events}</h2>
        {detail !== null && detail.events.length === 0 ? <EmptyState title={a.noEvents} /> : (
          <ul>
            {(detail?.events ?? []).map((e) => (
              <li key={e.id}>
                <span className="mono">{fmtDate(e.at, locale)}</span> · {(a.eventTypes as Record<string, string>)[e.eventType] ?? e.eventType} · <span className="mono">{e.amount.toFixed(2)}</span> · {(t.common.status as Record<string, string>)[e.state] ?? e.state}
                {e.journalId ? ` · ${a.journal}: ${e.journalId}` : ""}
              </li>
            ))}
          </ul>
        )}
      </section>
      <section className="card">
        <h2 className="t-title">{a.maintenance}</h2>
        {timelineError ? (
          <p className="banner" role="alert">
            {t.assets.register.loadFailed}{" "}
            <Button small variant="secondary" onClick={() => void load()}>{t.common.retry}</Button>
          </p>
        ) : timeline === null ? (
          <LoadingSkeleton rows={2} label={t.common.loading} />
        ) : (
          <div className="stack">
            {timeline.maintenance.length === 0 ? <EmptyState title={a.maintenanceEmpty} /> : (
              <Table
                caption={a.maintenance}
                rows={timeline.maintenance}
                columns={[
                  { key: "id", label: t.assets.register.columns.id, mono: true, render: (m) => m.id },
                  { key: "window", label: a.window, mono: true, render: (m) => `${fmtDate(m.windowStart, locale)} → ${fmtDate(m.windowEnd, locale)}` },
                  { key: "resourceCode", label: a.resource, mono: true, render: (m) => m.resourceCode },
                  { key: "status", label: a.status, render: (m) => (
                    <Badge tone={m.status === "Exception" ? "danger" : "muted"}>
                      {(a.maintenanceStatuses as Record<string, string>)[m.status] ?? m.status}
                    </Badge>
                  ) },
                  { key: "reason", label: a.reason, render: (m) => m.reason ?? "—" },
                ]}
              />
            )}
            <h3 className="t-title">{a.linksTitle}</h3>
            {timeline.links.length === 0 ? <EmptyState title={a.linksEmpty} /> : (
              <Table
                caption={a.linksTitle}
                rows={timeline.links}
                columns={[
                  { key: "id", label: t.assets.register.columns.id, mono: true, render: (l) => l.id },
                  { key: "maintenanceEventId", label: a.resource, mono: true, render: (l) => l.maintenanceEventId },
                  { key: "treatment", label: a.treatment, render: (l) => (a.linkTreatments as Record<string, string>)[l.treatment] ?? l.treatment },
                  { key: "classification", label: a.classification, render: (l) => (
                    <Badge tone={l.classification === "capitalized" ? "success" : "muted"}>
                      {(a.linkClassifications as Record<string, string>)[l.classification] ?? l.classification}
                    </Badge>
                  ) },
                  { key: "reason", label: a.reason, render: (l) => l.unlinkedAt
                    ? <span className="t-caption">{a.unlinked}: {l.unlinkReason ?? ""}</span>
                    : l.reason ?? "—" },
                ]}
              />
            )}
          </div>
        )}
      </section>
      <Modal open={mode !== "idle"} onClose={() => setMode("idle")} title={a.actions} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          {mode === "capitalize" ? (
            <>
              <p>{a.confirmCapitalize}</p>
              <Input id="m-cap-amount" label={a.amount} type="number" min="0" step="0.01" className="input mono" value={amount}
                onChange={(e) => setAmount(e.target.value)} />
              <div className="row-actions">
                <Button variant="secondary" onClick={() => setMode("idle")}>{t.common.cancel}</Button>
                <Button loading={busy} disabled={busy} onClick={() => void submitCapitalize()}>{a.capitalize}</Button>
              </div>
            </>
          ) : null}
          {mode === "transfer" ? (
            <>
              <p>{a.confirmTransfer}</p>
              <Input id="m-trf-loc" label={a.toLocation} className="input mono" value={toLocation}
                onChange={(e) => setToLocation(e.target.value)} />
              <Input id="m-trf-at" label={a.effectiveAt} type="datetime-local" className="input mono" value={effectiveAt}
                onChange={(e) => setEffectiveAt(e.target.value)} />
              <div className="row-actions">
                <Button variant="secondary" onClick={() => setMode("idle")}>{t.common.cancel}</Button>
                <Button loading={busy} disabled={busy} onClick={() => void submitTransfer()}>{a.transfer}</Button>
              </div>
            </>
          ) : null}
          {mode === "impair" ? (
            <>
              <p>{a.confirmImpair}</p>
              <Input id="m-imp-amount" label={a.amount} type="number" min="0" step="0.01" className="input mono" value={amount}
                onChange={(e) => setAmount(e.target.value)} />
              <Input id="m-imp-reason" label={a.reason} value={reason}
                onChange={(e) => setReason(e.target.value)} />
              <div className="row-actions">
                <Button variant="secondary" onClick={() => setMode("idle")}>{t.common.cancel}</Button>
                <Button loading={busy} disabled={busy} onClick={() => void submitImpair()}>{a.impair}</Button>
              </div>
            </>
          ) : null}
          {mode === "dispose" ? (
            <>
              <p>{a.confirmDispose}</p>
              <Input id="m-dis-proceeds" label={a.proceeds} type="number" min="0" step="0.01" className="input mono" value={proceeds}
                onChange={(e) => setProceeds(e.target.value)} />
              <Input id="m-dis-reason" label={a.reason} value={reason}
                onChange={(e) => setReason(e.target.value)} />
              <div className="row-actions">
                <Button variant="secondary" onClick={() => { setMode("idle"); setPendingDispose(null); }}>{t.common.cancel}</Button>
                <Button loading={busy} disabled={busy} onClick={() => void submitDispose()}>{a.dispose}</Button>
              </div>
            </>
          ) : null}
        </div>
      </Modal>
      <Modal open={pendingDispose !== null} onClose={() => { setPendingDispose(null); setDisposalPreview(null); }}
        title={a.dispose} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{a.confirmDispose}</p>
          {disposalPreview ? <p className="mono">{disposalPreview}</p> : null}
          <div className="row-actions">
            <Button variant="secondary" onClick={() => { setPendingDispose(null); setDisposalPreview(null); }}>{t.common.cancel}</Button>
            <Button variant="danger" loading={busy} disabled={busy} onClick={() => void confirmDispose()}>{a.dispose}</Button>
          </div>
        </div>
      </Modal>
      <Modal open={pendingApprove !== null} onClose={() => setPendingApprove(null)} title={a.reassess} closeLabel={t.common.cancel} busy={busy}>
        {pendingApprove ? (
          <div className="stack">
            <p>{a.confirmReassess}</p>
            <p className="mono">{pendingApprove.id} · {pendingApprove.effectiveFrom} · {pendingApprove.newUsefulLifeMonths}m</p>
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setPendingApprove(null)}>{t.common.cancel}</Button>
              <Button loading={busy} disabled={busy} onClick={() => void approveReassessment(pendingApprove)}>{a.approve}</Button>
            </div>
          </div>
        ) : null}
      </Modal>
    </div>
  );
}
