"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  approveTaxPublication,
  createTaxCode,
  draftTaxPublication,
  fetchTaxCodes,
  fetchTaxImpactPreview,
  fetchTaxPublications,
  type ImpactPreview,
  type TaxCodeRow,
  type TaxRulePublication,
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
  Modal,
  statusTone,
  Table,
  Tabs,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// Finance tax registry (ERP-FINANCE-032ext/042): effective-dated code revisions and the
// controlled publication workflow — a draft applies to nothing until another finance officer
// approves and publishes it, and the impact preview lists affected OPEN documents only.
export default function TaxPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const f = t.fin.tax;
  const { token, ready } = useAuth(locale);
  const [codes, setCodes] = useState<TaxCodeRow[] | null>(null);
  const [publications, setPublications] = useState<TaxRulePublication[] | null>(null);
  // P2: the publications fetch has its own phase — one failed fetch must not flip the whole page
  const [pubPhase, setPubPhase] = useState<Phase>("loading");
  const [selected, setSelected] = useState<TaxCodeRow | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [tab, setTab] = useState("registry");
  const [banner, setBanner] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [form, setForm] = useState({ code: "", rate: "10", basis: "Standard", recoverable: true, from: "", to: "", reason: "" });
  const [formError, setFormError] = useState<string | null>(null);
  const [drafting, setDrafting] = useState(false);
  const [draftConfirm, setDraftConfirm] = useState(false);
  const [draftForm, setDraftForm] = useState({ rate: "", basis: "Standard", recoverable: true, from: "", to: "", reason: "" });
  const [draftError, setDraftError] = useState<string | null>(null);
  const [approving, setApproving] = useState<TaxRulePublication | null>(null);
  const [approveBusy, setApproveBusy] = useState(false);
  const [preview, setPreview] = useState<ImpactPreview | null>(null);
  const [previewBusy, setPreviewBusy] = useState(false);

  const loadPublications = useCallback(async (codeId: string | null) => {
    if (!token || !codeId) { setPublications(null); setPubPhase("loading"); return; }
    setPubPhase("loading");
    const res = await fetchTaxPublications(token, codeId);
    if (res.ok) {
      setPublications(res.data);
      setPubPhase("success");
    } else {
      setPublications(null);
      setPubPhase("error");
    }
  }, [token]);
  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const res = await fetchTaxCodes(token);
    if (res.ok) {
      setCodes(res.data);
      setPhase("success");
    } else {
      setCodes(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);
  useEffect(() => { void loadPublications(selected?.id ?? null); }, [selected, loadPublications]);

  async function submitCode() {
    if (!token) return;
    setFormError(null);
    const rate = Number(form.rate);
    if (!form.code.trim()) { setFormError(f.invalidInput); return; }
    if (Number.isNaN(rate) || rate < 0) { setFormError(f.invalidInput); return; }
    if ((form.basis === "Zero" || form.basis === "Exempt") && (rate !== 0 || !form.reason.trim())) { setFormError(f.zeroExemptNote); return; }
    setCreating(true);
    const res = await createTaxCode(token, {
      code: form.code.trim().toUpperCase(),
      ratePct: rate,
      basis: form.basis,
      recoverable: form.recoverable,
      effectiveFrom: form.from,
      effectiveTo: form.to || undefined,
      reason: form.reason || undefined,
    });
    setCreating(false);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`); return; }
    setForm({ code: "", rate: "10", basis: "Standard", recoverable: true, from: "", to: "", reason: "" });
    await load();
  }

  async function submitDraft() {
    if (!token || !selected) return;
    setDraftError(null);
    const rate = Number(draftForm.rate);
    if (Number.isNaN(rate) || rate < 0 || !draftForm.from) { setDraftError(f.invalidInput); return; }
    if ((draftForm.basis === "Zero" || draftForm.basis === "Exempt") && (rate !== 0 || !draftForm.reason.trim())) { setDraftError(f.zeroExemptNote); return; }
    setDrafting(true);
    const res = await draftTaxPublication(token, selected.id, {
      ratePct: rate,
      basis: draftForm.basis,
      recoverable: draftForm.recoverable,
      effectiveFrom: draftForm.from,
      effectiveTo: draftForm.to || undefined,
      reason: draftForm.reason || undefined,
    });
    setDrafting(false);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`); return; }
    setDraftForm({ rate: "", basis: "Standard", recoverable: true, from: "", to: "", reason: "" });
    await loadPublications(selected.id);
  }

  async function confirmApprove() {
    if (!token || !selected || !approving) return;
    setApproveBusy(true);
    const res = await approveTaxPublication(token, selected.id, approving.id);
    setApproveBusy(false);
    setApproving(null);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`); return; }
    await Promise.all([load(), loadPublications(selected.id)]);
  }

  async function showPreview(publication: TaxRulePublication | null) {
    if (!token || !selected) return;
    setPreviewBusy(true);
    const from = publication?.effectiveFrom ?? new Date().toISOString().slice(0, 10);
    const res = await fetchTaxImpactPreview(token, selected.id, from);
    setPreviewBusy(false);
    if (res.ok) setPreview(res.data);
    else setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`);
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
      <Tabs
        label={f.title}
        activeId={tab}
        onChange={setTab}
        tabs={[
          {
            id: "registry",
            label: f.registryTab,
            content: (
              <div className="stack">
                <section className="card">
                  {codes !== null && codes.length === 0 ? (
                    <EmptyState title={f.empty} />
                  ) : (
                    <Table
                      caption={f.registryTab}
                      rows={codes ?? []}
                      columns={[
                        { key: "code", label: f.columns.code, mono: true, render: (c) => c.code },
                        { key: "id", label: f.columns.id, mono: true, render: (c) => (
                          <button type="button" className="link" onClick={() => { setSelected(c); setTab("publications"); }}>{c.id}</button>
                        ) },
                        { key: "jurisdiction", label: f.columns.jurisdiction, render: (c) => c.jurisdiction },
                        { key: "rate", label: f.columns.rate, mono: true, render: (c) => `${c.ratePct}%` },
                        { key: "basis", label: f.columns.basis, render: (c) => <Badge tone="muted">{f.bases[c.basis as keyof typeof f.bases] ?? c.basis}</Badge> },
                        { key: "recoverable", label: f.columns.recoverable, render: (c) => (c.recoverable ? f.columns.recoverable : "—") },
                        { key: "from", label: f.columns.from, mono: true, render: (c) => c.effectiveFrom },
                        { key: "to", label: f.columns.to, mono: true, render: (c) => c.effectiveTo ?? "—" },
                      ]}
                    />
                  )}
                </section>
                <section className="card">
                  <h2 className="t-title">{f.createTitle}</h2>
                  <div className="form">
                    <Input id="tax-code" label={f.codeLabel} className="input mono" value={form.code}
                      onChange={(e) => setForm({ ...form, code: e.target.value.toUpperCase() })} />
                    <Input id="tax-rate" label={f.rateLabel} className="input mono" type="number" min="0" step="0.01"
                      value={form.rate} onChange={(e) => setForm({ ...form, rate: e.target.value })} />
                    <label className="field" htmlFor="tax-basis">
                      {f.basisLabel}
                      <select id="tax-basis" value={form.basis} onChange={(e) => setForm({ ...form, basis: e.target.value })}>
                        <option value="Standard">{f.bases.Standard}</option>
                        <option value="Zero">{f.bases.Zero}</option>
                        <option value="Exempt">{f.bases.Exempt}</option>
                      </select>
                    </label>
                    <label className="field" htmlFor="tax-recoverable">
                      {f.recoverableLabel}
                      <input id="tax-recoverable" type="checkbox" checked={form.recoverable}
                        onChange={(e) => setForm({ ...form, recoverable: e.target.checked })} />
                    </label>
                    <Input id="tax-from" label={f.fromLabel} className="input mono" type="date" value={form.from}
                      onChange={(e) => setForm({ ...form, from: e.target.value })} />
                    <Input id="tax-to" label={f.toLabel} className="input mono" type="date" value={form.to}
                      onChange={(e) => setForm({ ...form, to: e.target.value })} />
                    <Input id="tax-reason" label={f.reasonLabel} value={form.reason}
                      onChange={(e) => setForm({ ...form, reason: e.target.value })} />
                    {formError ? <p className="banner" role="alert">{formError}</p> : null}
                    <div>
                      <Button loading={creating} disabled={creating} onClick={() => void submitCode()}>{f.create}</Button>
                    </div>
                  </div>
                </section>
              </div>
            ),
          },
          {
            id: "publications",
            label: f.publicationsTab,
            content: (
              <div className="stack">
                {selected ? (
                  <>
                    <section className="card">
                      <h2 className="t-title">{f.publishTitle}</h2>
                      <div className="form">
                        <Input id="pub-rate" label={`${f.rateLabel} — ${selected.code}`} className="input mono" type="number" min="0" step="0.01"
                          value={draftForm.rate} onChange={(e) => setDraftForm({ ...draftForm, rate: e.target.value })} />
                        <label className="field" htmlFor="pub-basis">
                          {f.basisLabel}
                          <select id="pub-basis" value={draftForm.basis} onChange={(e) => setDraftForm({ ...draftForm, basis: e.target.value })}>
                            <option value="Standard">{f.bases.Standard}</option>
                            <option value="Zero">{f.bases.Zero}</option>
                            <option value="Exempt">{f.bases.Exempt}</option>
                          </select>
                        </label>
                        <label className="field" htmlFor="pub-recoverable">
                          {f.recoverableLabel}
                          <input id="pub-recoverable" type="checkbox" checked={draftForm.recoverable}
                            onChange={(e) => setDraftForm({ ...draftForm, recoverable: e.target.checked })} />
                        </label>
                        <Input id="pub-from" label={f.fromLabel} className="input mono" type="date" value={draftForm.from}
                          onChange={(e) => setDraftForm({ ...draftForm, from: e.target.value })} />
                        <Input id="pub-to" label={f.toLabel} className="input mono" type="date" value={draftForm.to}
                          onChange={(e) => setDraftForm({ ...draftForm, to: e.target.value })} />
                        <Input id="pub-reason" label={f.reasonLabel} value={draftForm.reason}
                          onChange={(e) => setDraftForm({ ...draftForm, reason: e.target.value })} />
                        {draftError ? <p className="banner" role="alert">{draftError}</p> : null}
                        <div className="row-actions">
                          <Button loading={false} disabled={drafting} onClick={() => setDraftConfirm(true)}>{f.publishAction}</Button>
                          <Button variant="secondary" loading={previewBusy} disabled={previewBusy} onClick={() => void showPreview(null)}>
                            {f.previewAction}
                          </Button>
                        </div>
                      </div>
                    </section>
                    <section className="card">
                      {pubPhase === "loading" ? (
                        <LoadingSkeleton rows={4} label={t.common.loading} />
                      ) : pubPhase === "error" ? (
                        <ErrorState message={f.loadFailed} retryLabel={t.common.retry}
                          onRetry={() => void loadPublications(selected.id)} />
                      ) : publications !== null && publications.length === 0 ? (
                        <EmptyState title={f.emptyPublications} />
                      ) : (
                        <Table
                          caption={f.publicationsTab}
                          rows={publications ?? []}
                          columns={[
                            { key: "id", label: f.columns.id, mono: true, render: (p) => p.id },
                            { key: "rate", label: f.columns.rate, mono: true, render: (p) => `${p.ratePct}%` },
                            { key: "from", label: f.columns.from, mono: true, render: (p) => p.effectiveFrom },
                            { key: "status", label: f.columns.status, render: (p) => <Badge tone={statusTone(p.status)}>{f.statuses[p.status as keyof typeof f.statuses] ?? p.status}</Badge> },
                            { key: "preparedBy", label: f.columns.preparedBy, render: (p) => p.preparedBy },
                            { key: "approvedBy", label: f.columns.approvedBy, render: (p) => p.approvedBy ?? "—" },
                            { key: "revision", label: f.columns.revision, mono: true, render: (p) => p.publishedRevisionId ?? "—" },
                            { key: "actions", label: f.columns.actions, render: (p) => (
                              p.status === "Draft" ? (
                                <div className="row-actions">
                                  <Button small onClick={() => setApproving(p)}>{f.approveAction}</Button>
                                  <Button small variant="secondary" onClick={() => void showPreview(p)}>{f.previewAction}</Button>
                                </div>
                              ) : null
                            ) },
                          ]}
                        />
                      )}
                    </section>
                  </>
                ) : (
                  <EmptyState title={f.emptyPublications} />
                )}
              </div>
            ),
          },
        ]}
      />
<Modal open={draftConfirm} onClose={() => setDraftConfirm(false)} title={f.publishTitle} closeLabel={t.common.cancel}>
        <div className="stack">
          <p>{f.publishBody
            .replace("{code}", selected?.code ?? "")
            .replace("{rate}", draftForm.rate || "—")
            .replace("{from}", draftForm.from || "—")}</p>
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setDraftConfirm(false)}>{t.common.cancel}</Button>
            <Button loading={drafting} disabled={drafting} onClick={() => { setDraftConfirm(false); void submitDraft(); }}>{f.publishAction}</Button>
          </div>
        </div>
      </Modal>
      <Modal open={approving !== null} onClose={() => setApproving(null)} title={f.approveTitle} closeLabel={t.common.cancel} busy={approveBusy}>
        {approving && selected ? (
          <div className="stack">
            <p>{f.approveBody
              .replace("{id}", approving.id)
              .replace("{code}", selected.code)
              // the en/bn templates already carry the % sign after {rate}
              .replace("{rate}", String(approving.ratePct))
              .replace("{from}", approving.effectiveFrom)}</p>
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setApproving(null)}>{t.common.cancel}</Button>
              <Button loading={approveBusy} disabled={approveBusy} onClick={() => void confirmApprove()}>{f.approveAction}</Button>
            </div>
          </div>
        ) : null}
      </Modal>
      <Modal open={preview !== null} onClose={() => setPreview(null)} title={f.previewTitle} closeLabel={t.common.cancel}>
        {preview ? (
          <div className="stack">
            <p className="t-caption">{f.openDocs.replace("{count}", String(preview.count)).replace("{from}", preview.effectiveFrom)}</p>
            {preview.count === 0 ? <EmptyState title={f.previewEmpty} /> : (
              <Table
                caption={f.previewTitle}
                rows={preview.openDocuments}
                columns={[
                  { key: "journalId", label: f.columns.id, mono: true, render: (d) => d.journalId },
                  { key: "memo", label: f.columns.code, render: (d) => d.memo },
                  { key: "accountingDate", label: f.columns.from, mono: true, render: (d) => d.accountingDate },
                  { key: "lines", label: f.columns.rate, mono: true, render: (d) => d.lines.map((l) => l.amount).join(", ") },
                ]}
              />
            )}
            <p className="t-caption">{fmtDate(new Date().toISOString(), locale)}</p>
          </div>
        ) : null}
      </Modal>
    </div>
  );
}
