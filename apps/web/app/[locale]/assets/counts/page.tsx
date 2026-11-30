"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  fetchCountCampaigns, fetchCountCampaign, createCountCampaign, scanCountCampaign,
  reconcileCountCampaign, approveCountReconciliation,
  type CampaignDetail, type CountCampaign,
} from "@/lib/services/assets";
import { fmtDate } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import {
  Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Table,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// ASSETS-deep P2 (brief §4 counts): physical-verification campaigns — snapshot population,
// scan sheet, variance review, propose-changes confirm. Approval ratifies the proposals and
// never overwrites the register (ERP-ASSETS-052 AC3). Four states explicit everywhere.
export default function AssetCountsPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const a = t.assets.counts;
  const { token, ready } = useAuth(locale);

  const [campaigns, setCampaigns] = useState<CountCampaign[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [form, setForm] = useState({ name: "", snapshotDate: "", locationId: "" });
  const [formError, setFormError] = useState<string | null>(null);

  const [selected, setSelected] = useState<string | null>(null);
  const [detail, setDetail] = useState<CampaignDetail | null>(null);
  const [detailPhase, setDetailPhase] = useState<Phase>("loading");
  const [scanForm, setScanForm] = useState({ assetId: "", countedLocationId: "", note: "" });
  const [scanFlag, setScanFlag] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [pendingApprove, setPendingApprove] = useState(false);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const res = await fetchCountCampaigns(token);
    if (res.ok) {
      setCampaigns(res.data);
      setPhase("success");
    } else {
      setCampaigns(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  // In-place list sync after mutations — load() would flash the whole page back to skeleton.
  const refreshList = useCallback(async () => {
    if (!token) return;
    const res = await fetchCountCampaigns(token);
    if (res.ok) setCampaigns(res.data);
  }, [token]);

  const openDetail = useCallback(async (id: string) => {
    if (!token) return;
    setSelected(id);
    setDetailPhase("loading");
    setScanFlag(null);
    const res = await fetchCountCampaign(token, id);
    if (res.ok) {
      setDetail(res.data);
      setDetailPhase("success");
    } else {
      setDetail(null);
      setDetailPhase("error");
    }
  }, [token]);

  function fail(message: string) {
    setBanner(message);
  }

  async function submitCreate() {
    if (!token) return;
    setFormError(null);
    if (!form.name.trim() || !form.snapshotDate) { setFormError(`${a.fields.name} / ${a.fields.snapshotDate}`); return; }
    setCreating(true);
    const res = await createCountCampaign(token, {
      name: form.name.trim(),
      snapshotDate: form.snapshotDate,
      ...(form.locationId.trim() ? { locationId: form.locationId.trim() } : {}),
    }, `CCM-${crypto.randomUUID()}`);
    setCreating(false);
    if (!res.ok) {
      fail(res.code === "NETWORK" ? t.common.networkError : `${a.actionFailed}: ${res.message}`);
      return;
    }
    setForm({ name: "", snapshotDate: "", locationId: "" });
    await load();
    await openDetail(res.data.id);
  }

  async function submitScan() {
    if (!token || !selected) return;
    setScanFlag(null);
    if (!scanForm.assetId.trim()) { setScanFlag(`${a.scanAsset}`); return; }
    setBusy(true);
    const res = await scanCountCampaign(token, selected, {
      assetId: scanForm.assetId.trim(),
      ...(scanForm.countedLocationId.trim() ? { countedLocationId: scanForm.countedLocationId.trim() } : {}),
      ...(scanForm.note.trim() ? { note: scanForm.note.trim() } : {}),
    });
    setBusy(false);
    if (!res.ok) {
      fail(res.code === "NETWORK" ? t.common.networkError : `${a.actionFailed}: ${res.message}`);
      return;
    }
    await openDetail(selected);
    // 052 AC2: a re-scan is a FLAG (200 duplicate=true), never an error or a second count.
    // Set after the refresh — openDetail clears scanFlag, so setting before would be wiped.
    if (res.data.duplicate) setScanFlag(a.duplicateFlag);
    else setScanForm({ assetId: "", countedLocationId: "", note: "" });
  }

  async function propose() {
    if (!token || !selected) return;
    setBusy(true);
    const res = await reconcileCountCampaign(token, selected);
    setBusy(false);
    if (!res.ok) {
      fail(res.code === "NETWORK" ? t.common.networkError : `${a.actionFailed}: ${res.message}`);
      return;
    }
    await Promise.all([refreshList(), openDetail(selected)]);
  }

  async function confirmApprove() {
    if (!token || !selected) return;
    setBusy(true);
    const res = await approveCountReconciliation(token, selected);
    setBusy(false);
    setPendingApprove(false);
    if (!res.ok) {
      fail(res.code === "NETWORK" ? t.common.networkError : `${a.actionFailed}: ${res.message}`);
      return;
    }
    await Promise.all([refreshList(), openDetail(selected)]);
  }

  const statusLabel = (s: string) => (a.status as Record<string, string>)[s] ?? s;
  const outcomeLabel = (o: string) => (a.outcomes as Record<string, string>)[o] ?? o;
  const statusTone = (s: string): "muted" | "warning" | "success" =>
    s === "Approved" ? "success" : s === "Proposed" ? "warning" : "muted";

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={a.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{a.title}</h1>
        <p className="t-caption">{a.subtitle}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      <section className="card">
        <h2 className="t-title">{a.createTitle}</h2>
        <div className="form">
          <Input id="cc-name" label={a.fields.name} value={form.name}
            onChange={(e) => setForm({ ...form, name: e.target.value })} />
          <Input id="cc-snapshot" label={a.fields.snapshotDate} type="date" className="input mono" value={form.snapshotDate}
            onChange={(e) => setForm({ ...form, snapshotDate: e.target.value })} />
          <Input id="cc-location" label={a.fields.locationId} className="input mono" value={form.locationId}
            onChange={(e) => setForm({ ...form, locationId: e.target.value })} />
          <div>
            <Button loading={creating} disabled={creating} onClick={() => void submitCreate()}>{a.submit}</Button>
          </div>
          {formError ? <p className="banner" role="alert">{formError}</p> : null}
        </div>
      </section>
      <section className="card">
        {campaigns !== null && campaigns.length === 0 ? (
          <EmptyState title={a.empty} />
        ) : (
          <Table
            caption={a.title}
            rows={campaigns ?? []}
            columns={[
              { key: "id", label: a.columns.id, mono: true, render: (c) => c.id },
              { key: "name", label: a.columns.name, render: (c) => c.name },
              { key: "snapshotDate", label: a.columns.snapshot, mono: true, render: (c) => c.snapshotDate },
              { key: "populationSize", label: a.columns.population, mono: true, render: (c) => String(c.populationSize) },
              { key: "scanCount", label: a.columns.scans, mono: true, render: (c) => String(c.scanCount) },
              { key: "duplicateScans", label: a.columns.duplicates, mono: true, render: (c) => String(c.duplicateScans) },
              { key: "status", label: a.columns.status, render: (c) => <Badge tone={statusTone(c.status)}>{statusLabel(c.status)}</Badge> },
              { key: "open", label: a.columns.open, render: (c) => (
                <Button small variant="secondary" onClick={() => void openDetail(c.id)}>{a.columns.open}</Button>
              ) },
            ]}
          />
        )}
      </section>
      {selected !== null ? (
        <section className="card">
          <h2 className="t-title">{a.detailTitle} · <span className="mono">{selected}</span></h2>
          {detailPhase === "loading" ? <LoadingSkeleton rows={4} label={t.common.loading} /> : null}
          {detailPhase === "error" ? (
            <ErrorState message={a.loadFailed} retryLabel={t.common.retry} onRetry={() => void openDetail(selected)} />
          ) : null}
          {detailPhase === "success" && detail !== null ? (
            <div className="stack">
              <p className="t-caption">{a.columns.status}: <Badge tone={statusTone(detail.campaign.status)}>{statusLabel(detail.campaign.status)}</Badge></p>
              <h3 className="t-title">{a.scansTitle}</h3>
              <div className="form">
                <Input id="cc-scan-asset" label={a.scanAsset} className="input mono" value={scanForm.assetId}
                  onChange={(e) => setScanForm({ ...scanForm, assetId: e.target.value })} />
                <Input id="cc-scan-loc" label={a.scanLocation} className="input mono" value={scanForm.countedLocationId}
                  onChange={(e) => setScanForm({ ...scanForm, countedLocationId: e.target.value })} />
                <Input id="cc-scan-note" label={a.scanNote} value={scanForm.note}
                  onChange={(e) => setScanForm({ ...scanForm, note: e.target.value })} />
                <div>
                  <Button loading={busy} disabled={busy || detail.campaign.status !== "Open"}
                    onClick={() => void submitScan()}>{a.scan}</Button>
                </div>
              </div>
              {scanFlag ? <p className="banner" role="status">{scanFlag}</p> : null}
              {detail.scans.length === 0 ? <EmptyState title={a.scansEmpty} /> : (
                <Table
                  caption={a.scansTitle}
                  rows={detail.scans}
                  columns={[
                    { key: "id", label: a.columns.id, mono: true, render: (s) => s.id },
                    { key: "assetId", label: a.scanAsset, mono: true, render: (s) => s.assetId },
                    { key: "countedLocationId", label: a.scanLocation, mono: true, render: (s) => s.countedLocationId ?? "—" },
                    { key: "at", label: a.scanAt, render: (s) => <span className="t-caption">{fmtDate(s.at, locale)}</span> },
                  ]}
                />
              )}
              <h3 className="t-title">{a.reconTitle}</h3>
              {detail.recon === null ? (
                <div className="stack">
                  <p className="t-caption">{a.reconEmpty}</p>
                  <div>
                    <Button loading={busy} disabled={busy || detail.campaign.status !== "Open"}
                      onClick={() => void propose()}>{a.propose}</Button>
                  </div>
                </div>
              ) : (
                <div className="stack">
                  <p className="t-caption">{a.duplicateScans}: {detail.recon.duplicateScans}</p>
                  <Table
                    caption={a.reconTitle}
                    rows={detail.recon.outcomes}
                    columns={[
                      { key: "assetId", label: a.scanAsset, mono: true, render: (o) => o.assetId },
                      { key: "outcome", label: a.outcome, render: (o) => (
                        <Badge tone={o.outcome === "Found" ? "success" : o.outcome === "Mismatch" ? "warning" : "danger"}>
                          {outcomeLabel(o.outcome)}
                        </Badge>
                      ) },
                      { key: "expectedLocation", label: a.expected, mono: true, render: (o) => o.expectedLocation ?? "—" },
                      { key: "scannedLocation", label: a.scanned, mono: true, render: (o) => o.scannedLocation ?? "—" },
                      { key: "proposedLocationId", label: a.proposed, mono: true, render: (o) => o.proposedLocationId ?? "—" },
                    ]}
                  />
                  <h4 className="t-title">{a.proposalsTitle}</h4>
                  <ul>
                    {detail.recon.proposals.map((p, i) => (
                      <li key={`${p.assetId}-${i}`}>
                        <span className="mono">{p.type === "relocate" ? a.relocate : a.investigate}</span>
                        {" · "}<span className="mono">{p.assetId}</span>
                        {p.toLocationId ? ` · ${a.proposed}: ${p.toLocationId}` : ""}
                        {p.reason ? ` · ${p.reason}` : ""}
                      </li>
                    ))}
                  </ul>
                  {detail.campaign.status === "Proposed" ? (
                    <div>
                      <Button loading={busy} disabled={busy} onClick={() => setPendingApprove(true)}>{a.approve}</Button>
                    </div>
                  ) : null}
                </div>
              )}
            </div>
          ) : null}
        </section>
      ) : null}
      <Modal open={pendingApprove} onClose={() => setPendingApprove(false)} title={a.approve} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{a.confirmApprove}</p>
          <p className="mono">{selected} · {detail?.recon?.proposals.length ?? 0}</p>
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setPendingApprove(false)}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy} onClick={() => void confirmApprove()}>{a.approve}</Button>
          </div>
        </div>
      </Modal>
    </div>
  );
}
