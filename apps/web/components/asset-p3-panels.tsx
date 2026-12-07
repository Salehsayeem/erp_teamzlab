"use client";

import { useCallback, useEffect, useState } from "react";
import { getDictionary, type Locale } from "@/lib/i18n";
import {
  fetchCustodyAsOf, fetchRevaluations, proposeRevaluation, approveRevaluation,
  fetchLeaseFacts, importLease, fetchInsuranceReport, addInsurancePolicy,
  type AssetBook, type AssetRevaluation, type CustodyAsOf, type LeaseFacts, type InsuranceReport,
} from "@/lib/services/assets";
import { fmtMoney } from "@/lib/format";
import { hasPermission, usePermissions } from "@/hooks/usePermissions";
import { Badge, Button, Input, Modal, Select, Table } from "@/components/uikit";

type P3Props = {
  locale: Locale;
  token: string | null;
  assetId: string;
  books: AssetBook[] | null;
  onBanner: (message: string) => void;
  onChanged: () => void;
};

// ASSETS-deep P3 panels (brief row 6c): custody-as-of query (051), book revaluations with
// maker-checked approvals (053), lease facts + import (057), insurance facts (058). Owns its
// reads, forms and confirm modals; the parent supplies token/books and banner/refresh callbacks.
export default function AssetP3Panels({ locale, token, assetId, books, onBanner, onChanged }: P3Props) {
  const t = getDictionary(locale);
  const a = t.assets.register.detail;
  const permissions = usePermissions(token);
  const canApprove = hasPermission(permissions, "assets:approve");

  const [revals, setRevals] = useState<AssetRevaluation[] | null>(null);
  const [lease, setLease] = useState<LeaseFacts | null>(null);
  const [insurance, setInsurance] = useState<InsuranceReport | null>(null);
  const [busy, setBusy] = useState(false);
  const [mode, setMode] = useState<"idle" | "propose" | "reverse">("idle");
  const [revalBook, setRevalBook] = useState("");
  const [revalAmount, setRevalAmount] = useState("");
  const [revalEvidence, setRevalEvidence] = useState("");
  const [revalReason, setRevalReason] = useState("");
  const [revalTarget, setRevalTarget] = useState<AssetRevaluation | null>(null);
  const [pendingRevalApprove, setPendingRevalApprove] = useState<AssetRevaluation | null>(null);
  const [custodyDate, setCustodyDate] = useState(new Date().toLocaleDateString("en-CA"));
  const [custody, setCustody] = useState<CustodyAsOf | null>(null);
  const [leaseForm, setLeaseForm] = useState({ contractRef: "", lessor: "", startDate: "", endDate: "", effectiveDate: "", bookCode: "", sourceVersion: "" });
  const [policyForm, setPolicyForm] = useState({ policyNumber: "", provider: "", insuredValue: "", valuationDate: "", coverageScope: "", evidenceRef: "", effectiveFrom: "", effectiveTo: "" });

  const load = useCallback(async () => {
    if (!token) return;
    const [rv, ls, ins] = await Promise.all([
      fetchRevaluations(token, assetId), fetchLeaseFacts(token, assetId), fetchInsuranceReport(token, assetId),
    ]);
    // house idiom: a failed panel read renders as its empty copy, never an endless skeleton
    setRevals(rv.ok ? rv.data : []);
    setLease(ls.ok ? ls.data : null);
    setInsurance(ins.ok ? ins.data : null);
  }, [token, assetId]);
  useEffect(() => { void load(); }, [load]);

  function fail(res: { code: string; message: string }) {
    onBanner(res.code === "NETWORK" ? t.common.networkError : `${a.actions}: ${res.message}`);
  }

  async function queryCustody() {
    if (!token) return;
    if (!custodyDate) { onBanner(`${a.actions}: ${a.custodyDate}`); return; }
    setBusy(true);
    const res = await fetchCustodyAsOf(token, assetId, custodyDate);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    setCustody(res.data);
  }

  function openPropose(): void {
    setRevalTarget(null);
    setRevalBook("");
    setRevalAmount("");
    setRevalEvidence("");
    setRevalReason("");
    setMode("propose");
  }

  function openReversal(r: AssetRevaluation): void {
    // 053 AC3: a correction pairs the posted target exactly (−amount) and references it
    setRevalTarget(r);
    setRevalBook(r.bookCode ?? "");
    setRevalAmount(String(-r.adjustmentAmount));
    setRevalEvidence("");
    setRevalReason("");
    setMode("reverse");
  }

  async function submitRevalue() {
    if (!token) return;
    const v = Number(revalAmount);
    if (revalBook === "" || !Number.isFinite(v) || v === 0 || revalEvidence.trim() === "") {
      onBanner(`${a.actions}: ${a.revalBook} · ${a.revalAmount} · ${a.revalEvidence}`);
      return;
    }
    setBusy(true);
    const res = await proposeRevaluation(token, assetId, {
      bookCode: revalBook, adjustmentAmount: v,
      evidenceRef: revalEvidence.trim(), reason: revalReason.trim(),
      ...(revalTarget ? { reversalOfRevaluationId: revalTarget.id } : {}),
    }, `ARV-${crypto.randomUUID()}`);
    setBusy(false);
    setMode("idle");
    setRevalTarget(null);
    if (!res.ok) { fail(res); return; }
    onBanner(a.proposed.replace("{id}", res.data.revaluation.id));
    await load();
  }

  async function confirmRevalApprove() {
    if (!token || !pendingRevalApprove) return;
    setBusy(true);
    const res = await approveRevaluation(token, assetId, pendingRevalApprove.id);
    setBusy(false);
    setPendingRevalApprove(null);
    if (!res.ok) { fail(res); return; }
    onBanner(a.approvedEvent.replace("{id}", res.data.revaluation.id).replace("{journal}", res.data.journalId));
    await Promise.all([load(), onChanged()]);
  }

  async function submitLease() {
    if (!token) return;
    const f = leaseForm;
    if (f.contractRef.trim() === "" || f.sourceVersion.trim() === "" || f.bookCode === "" || !f.startDate || !f.effectiveDate) {
      onBanner(`${a.actions}: ${a.leaseFields.contractRef} · ${a.leaseFields.sourceVersion} · ${a.leaseFields.bookCode}`);
      return;
    }
    setBusy(true);
    const res = await importLease(token, {
      assetId, contractRef: f.contractRef.trim(),
      ...(f.lessor.trim() ? { lessor: f.lessor.trim() } : {}),
      startDate: f.startDate,
      ...(f.endDate ? { endDate: f.endDate } : {}),
      effectiveDate: f.effectiveDate, bookCode: f.bookCode,
      sourceVersion: f.sourceVersion.trim(),
    }, `ALE-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    onBanner(`${a.importLease}: ${res.data.contractRef}`);
    await load();
  }

  async function submitPolicy() {
    if (!token) return;
    const f = policyForm;
    const value = Number(f.insuredValue);
    if (f.policyNumber.trim() === "" || f.provider.trim() === "" || !Number.isFinite(value) || value <= 0 || !f.valuationDate || !f.effectiveFrom) {
      onBanner(`${a.actions}: ${a.policyFields.policyNumber} · ${a.policyFields.provider} · ${a.policyFields.insuredValue}`);
      return;
    }
    setBusy(true);
    const res = await addInsurancePolicy(token, {
      assetId, policyNumber: f.policyNumber.trim(), provider: f.provider.trim(),
      insuredValue: value, valuationDate: f.valuationDate,
      ...(f.coverageScope.trim() ? { coverageScope: f.coverageScope.trim() } : {}),
      ...(f.evidenceRef.trim() ? { evidenceRef: f.evidenceRef.trim() } : {}),
      effectiveFrom: f.effectiveFrom,
      ...(f.effectiveTo ? { effectiveTo: f.effectiveTo } : {}),
    }, `AIP-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    onBanner(`${a.addPolicy}: ${res.data.policyNumber}`);
    await load();
  }

  return (
    <div className="stack">

      <section className="card">
        <h2 className="t-title">{a.revaluationsTitle}</h2>
        {revals !== null && revals.length === 0 ? <p className="t-caption">{a.revalsEmpty}</p> : (
          <Table
            caption={a.revaluationsTitle}
            rows={revals ?? []}
            columns={[
              { key: "id", label: t.assets.register.columns.id, mono: true, render: (r) => r.id },
              { key: "bookCode", label: a.revalBook, mono: true, render: (r) => r.bookCode ?? "—" },
              { key: "adjustmentAmount", label: a.revalAmount, mono: true, render: (r) => fmtMoney(r.adjustmentAmount, locale, "BDT") },
              { key: "status", label: a.status, render: (r) => (
                <Badge tone={r.status === "Approved" ? "success" : "warning"}>
                  {(t.common.status as Record<string, string>)[r.status] ?? r.status}
                </Badge>
              ) },
              { key: "journalId", label: a.journal, mono: true, render: (r) => r.journalId || "—" },
              { key: "reason", label: a.reason, render: (r) => r.reason },
              { key: "actions", label: a.actions, render: (r) => r.status === "Pending" ? (
                canApprove === true ? (
                  <Button small onClick={() => setPendingRevalApprove(r)}>{a.approve}</Button>
                ) : null
              ) : (r.status === "Approved" && r.reversalOfId === null && !(revals ?? []).some((x) => x.reversalOfId === r.id)) ? (
                <Button small variant="secondary" onClick={() => openReversal(r)}>{a.reverse}</Button>
              ) : null },
            ]}
          />
        )}
        <div className="row-actions">
          <Button onClick={() => openPropose()}>{a.revalue}</Button>
        </div>
      </section>

      <section className="card">
        <h2 className="t-title">{a.custodyTitle}</h2>
        <div className="form">
          <Input id="p3-custody-date" label={a.custodyDate} type="date" className="input mono" value={custodyDate}
            onChange={(e) => setCustodyDate(e.target.value)} />
          <div>
            <Button loading={busy} disabled={busy} onClick={() => void queryCustody()}>{a.custodyQuery}</Button>
          </div>
        </div>
        {custody === null ? <p className="t-caption">{a.custodyEmpty}</p> : (
          <div className="form">
            <span>{a.custodyCustodian}: <strong className="mono">{custody.custodianId ?? "—"}</strong></span>
            <span>{a.custodyLocation}: <strong className="mono">{custody.locationId ?? "—"}</strong></span>
            <span>{a.custodyBasis}: <span className="mono">{custody.basis}</span></span>
          </div>
        )}
      </section>

      <section className="card">
        <h2 className="t-title">{a.leaseTitle}</h2>
        {lease === null ? (
          <p className="t-caption">{a.leaseEmpty}</p>
        ) : (
          <div className="stack">
            <p className="t-caption">
              {a.ownership}: <Badge tone={lease.ownershipStatus === "Leased" ? "warning" : "muted"}>{lease.ownershipStatus}</Badge>
              {lease.leaseContractRef ? <> · <span className="mono">{lease.leaseContractRef}</span></> : null}
            </p>
            <Table
              caption={a.leaseTitle}
              rows={lease.leases}
              columns={[
                { key: "contractRef", label: a.leaseFields.contractRef, mono: true, render: (l) => l.contractRef },
                { key: "lessor", label: a.leaseFields.lessor, render: (l) => l.lessor ?? "—" },
                { key: "window", label: a.window, mono: true, render: (l) => `${l.startDate} → ${l.endDate ?? "—"}` },
                { key: "effectiveDate", label: a.leaseFields.effectiveDate, mono: true, render: (l) => l.effectiveDate },
                { key: "sourceVersion", label: a.leaseFields.sourceVersion, mono: true, render: (l) => l.sourceVersion },
              ]}
            />
            <h3 className="t-title">{a.importLease}</h3>
            <div className="form">
              <Input id="ls-contract" label={a.leaseFields.contractRef} className="input mono" value={leaseForm.contractRef}
                onChange={(e) => setLeaseForm({ ...leaseForm, contractRef: e.target.value })} />
              <Input id="ls-lessor" label={a.leaseFields.lessor} value={leaseForm.lessor}
                onChange={(e) => setLeaseForm({ ...leaseForm, lessor: e.target.value })} />
              <Input id="ls-start" label={a.leaseFields.startDate} type="date" className="input mono" value={leaseForm.startDate}
                onChange={(e) => setLeaseForm({ ...leaseForm, startDate: e.target.value })} />
              <Input id="ls-end" label={a.leaseFields.endDate} type="date" className="input mono" value={leaseForm.endDate}
                onChange={(e) => setLeaseForm({ ...leaseForm, endDate: e.target.value })} />
              <Input id="ls-effective" label={a.leaseFields.effectiveDate} type="date" className="input mono" value={leaseForm.effectiveDate}
                onChange={(e) => setLeaseForm({ ...leaseForm, effectiveDate: e.target.value })} />
              <Select id="ls-book" label={a.leaseFields.bookCode} value={leaseForm.bookCode} onChange={(e) => setLeaseForm({ ...leaseForm, bookCode: e.target.value })}
                placeholder="—" options={(books ?? []).map((b) => ({ value: b.code, label: `${b.code} (${b.basis})` }))} />
              <Input id="ls-version" label={a.leaseFields.sourceVersion} className="input mono" value={leaseForm.sourceVersion}
                onChange={(e) => setLeaseForm({ ...leaseForm, sourceVersion: e.target.value })} />
              <div>
                <Button loading={busy} disabled={busy} onClick={() => void submitLease()}>{a.importLease}</Button>
              </div>
            </div>
          </div>
        )}
      </section>

      <section className="card">
        <h2 className="t-title">{a.insuranceTitle}</h2>
        {insurance === null ? (
          <p className="t-caption">{a.policiesEmpty}</p>
        ) : (
          <div className="stack">
            <p>
              {a.insuranceValue}: <strong className="mono">{fmtMoney(insurance.measures.insuranceValue, locale, "BDT")}</strong>
              {" · "}{a.carryingValue}: <strong className="mono">{fmtMoney(insurance.measures.carryingValue, locale, "BDT")}</strong>
            </p>
            <p className="t-caption">{a.measuresNote}</p>
            <Table
              caption={a.insuranceTitle}
              rows={insurance.policies}
              columns={[
                { key: "policyNumber", label: a.policyFields.policyNumber, mono: true, render: (p) => p.policyNumber },
                { key: "provider", label: a.policyFields.provider, render: (p) => p.provider },
                { key: "insuredValue", label: a.policyFields.insuredValue, mono: true, render: (p) => fmtMoney(p.insuredValue, locale, "BDT") },
                { key: "window", label: a.window, mono: true, render: (p) => `${p.effectiveFrom} → ${p.effectiveTo ?? "—"}` },
                { key: "coverageState", label: a.status, render: (p) => (
                  <Badge tone={p.coverageState === "Active" ? "success" : p.coverageState === "Expiring" ? "warning" : "danger"}>
                    {(a.coverageStates as Record<string, string>)[p.coverageState] ?? p.coverageState}
                  </Badge>
                ) },
                { key: "evidenceRef", label: a.policyFields.evidenceRef, render: (p) => p.evidenceRef ?? "—" },
              ]}
            />
            <h3 className="t-title">{a.addPolicy}</h3>
            <div className="form">
              <Input id="ip-number" label={a.policyFields.policyNumber} className="input mono" value={policyForm.policyNumber}
                onChange={(e) => setPolicyForm({ ...policyForm, policyNumber: e.target.value })} />
              <Input id="ip-provider" label={a.policyFields.provider} value={policyForm.provider}
                onChange={(e) => setPolicyForm({ ...policyForm, provider: e.target.value })} />
              <Input id="ip-value" label={a.policyFields.insuredValue} type="number" min="0" step="0.01" className="input mono" value={policyForm.insuredValue}
                onChange={(e) => setPolicyForm({ ...policyForm, insuredValue: e.target.value })} />
              <Input id="ip-valdate" label={a.policyFields.valuationDate} type="date" className="input mono" value={policyForm.valuationDate}
                onChange={(e) => setPolicyForm({ ...policyForm, valuationDate: e.target.value })} />
              <Input id="ip-scope" label={a.policyFields.coverageScope} value={policyForm.coverageScope}
                onChange={(e) => setPolicyForm({ ...policyForm, coverageScope: e.target.value })} />
              <Input id="ip-evidence" label={a.policyFields.evidenceRef} value={policyForm.evidenceRef}
                onChange={(e) => setPolicyForm({ ...policyForm, evidenceRef: e.target.value })} />
              <Input id="ip-from" label={a.policyFields.effectiveFrom} type="date" className="input mono" value={policyForm.effectiveFrom}
                onChange={(e) => setPolicyForm({ ...policyForm, effectiveFrom: e.target.value })} />
              <Input id="ip-to" label={a.policyFields.effectiveTo} type="date" className="input mono" value={policyForm.effectiveTo}
                onChange={(e) => setPolicyForm({ ...policyForm, effectiveTo: e.target.value })} />
              <div>
                <Button loading={busy} disabled={busy} onClick={() => void submitPolicy()}>{a.addPolicy}</Button>
              </div>
            </div>
          </div>
        )}
      </section>
      <Modal open={mode !== "idle"} onClose={() => setMode("idle")} title={a.revalTitle} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          {revalTarget ? (
            <>
              <p className="mono">{a.reverse}: {revalTarget.id} · {fmtMoney(-revalTarget.adjustmentAmount, locale, "BDT")}</p>
              <p className="t-caption">{a.revalNote}</p>
            </>
          ) : <p>{a.confirmReval}</p>}
          <Select id="rv-book" label={a.revalBook} value={revalBook} onChange={(e) => setRevalBook(e.target.value)}
            placeholder="—" options={(books ?? []).map((b) => ({ value: b.code, label: `${b.code} (${b.basis})` }))} />
          <Input id="rv-amount" label={a.revalAmount} type="number" step="0.01" className="input mono" value={revalAmount}
            onChange={(e) => setRevalAmount(e.target.value)} />
          <Input id="rv-evidence" label={a.revalEvidence} value={revalEvidence}
            onChange={(e) => setRevalEvidence(e.target.value)} />
          <Input id="rv-reason" label={a.reason} value={revalReason}
            onChange={(e) => setRevalReason(e.target.value)} />
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setMode("idle")}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy} onClick={() => void submitRevalue()}>{a.revalTitle}</Button>
          </div>
        </div>
      </Modal>
      <Modal open={pendingRevalApprove !== null} onClose={() => setPendingRevalApprove(null)} title={a.revalTitle} closeLabel={t.common.cancel} busy={busy}>
        {pendingRevalApprove ? (
          <div className="stack">
            <p>{a.confirmRevalApprove}</p>
            <p className="mono">{pendingRevalApprove.id} · {pendingRevalApprove.bookCode} · {fmtMoney(pendingRevalApprove.adjustmentAmount, locale, "BDT")}</p>
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setPendingRevalApprove(null)}>{t.common.cancel}</Button>
              <Button loading={busy} disabled={busy} onClick={() => void confirmRevalApprove()}>{a.approve}</Button>
            </div>
          </div>
        ) : null}
      </Modal>
    </div>
  );
}
