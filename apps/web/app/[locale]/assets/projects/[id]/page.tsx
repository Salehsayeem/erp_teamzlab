"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import type { ApiResult } from "@/lib/services/api";
import {
  fetchWbsGroups, createWbsGroup, reclassifyTask,
  fetchBaselines, fetchBaselineVariance, createBaseline, approveBaseline,
  fetchBudgetLines, createBudgetLine,
  fetchCommitments, createCommitment, amendCommitment, releaseCommitment, approveCommitment, unwrapWarned,
  fetchActuals, createActual, reverseActual, approveActual,
  fetchChangeRequests, createChangeRequest, approveChangeRequest, rejectChangeRequest,
  type WbsGroup, type Baseline, type BaselineVariance, type BudgetLine, type Commitment, type Actual, type ChangeRequest,
} from "@/lib/services/assets";
import { fmtDay, fmtMoney } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import { hasPermission, usePermissions } from "@/hooks/usePermissions";
import {
  Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Select, Table, Tabs,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";
type Banner = { text: string; kind: "alert" | "status" } | null;

// P4 (brief row 8): project detail — WBS groups, baselines + variance, budget lines,
// commitments (Warn-policy aware), actuals with reversals, and maker-checked change
// requests. Every consequential action confirms through a Modal naming the exact ids
// (ERP-NEXTJS-020); approve affordances render only for projects:approve holders.
export default function ProjectDetailPage() {
  const params = useParams<{ locale: string; id: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const d = t.assets.projects.detail;
  const { token, ready } = useAuth(locale);
  const id = decodeURIComponent(params.id);
  const permissions = usePermissions(token);
  const canApprove = hasPermission(permissions, "projects:approve");

  const [wbs, setWbs] = useState<WbsGroup[] | null>(null);
  const [baselines, setBaselines] = useState<Baseline[] | null>(null);
  const [variance, setVariance] = useState<BaselineVariance | null>(null);
  const [budgetLines, setBudgetLines] = useState<BudgetLine[] | null>(null);
  const [commitments, setCommitments] = useState<Commitment[] | null>(null);
  const [actuals, setActuals] = useState<Actual[] | null>(null);
  const [crs, setCrs] = useState<ChangeRequest[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<Banner>(null);
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState("wbs");

  const [wbsForm, setWbsForm] = useState({ code: "", name: "", budgetAmount: "" });
  const [reclass, setReclass] = useState<{ group: WbsGroup; taskId: string; reason: string } | null>(null);
  const [baselineForm, setBaselineForm] = useState({ effectiveDate: "", budgetAmount: "", finishDate: "", scopeNote: "", reason: "" });
  const [pendingBaseline, setPendingBaseline] = useState<Baseline | null>(null);
  const [budgetForm, setBudgetForm] = useState({ category: "", periodId: "", periodStart: "", periodEnd: "", amount: "", policy: "Block" });
  const [commitForm, setCommitForm] = useState({ sourceSystemId: "", sourceVersion: "", sourceType: "", category: "", periodId: "", amount: "" });
  const [amend, setAmend] = useState<{ c: Commitment; newVersion: string; amount: string; reason: string } | null>(null);
  const [release, setRelease] = useState<{ c: Commitment; amount: string; reason: string } | null>(null);
  const [pendingCommitment, setPendingCommitment] = useState<Commitment | null>(null);
  const [actualForm, setActualForm] = useState({ sourceKey: "", category: "", periodId: "", accountingDate: "", amount: "" });
  const [reverse, setReverse] = useState<{ a: Actual; reason: string } | null>(null);
  const [pendingActual, setPendingActual] = useState<Actual | null>(null);
  const [crForm, setCrForm] = useState({ title: "", scopeImpact: "", budgetImpact: "", requestedEffective: "" });
  const [pendingCr, setPendingCr] = useState<ChangeRequest | null>(null);
  const [rejecting, setRejecting] = useState<{ cr: ChangeRequest; reason: string } | null>(null);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [w, b, v, bl, cm, ac, cr] = await Promise.all([
      fetchWbsGroups(token, id), fetchBaselines(token, id), fetchBaselineVariance(token, id),
      fetchBudgetLines(token, id), fetchCommitments(token, id),
      fetchActuals(token, id), fetchChangeRequests(token, id),
    ]);
    // every read failed → page error; a single failed read renders as its empty copy (house idiom)
    if (!w.ok && !b.ok && !v.ok && !bl.ok && !cm.ok && !ac.ok && !cr.ok) { setPhase("error"); return; }
    setWbs(w.ok ? w.data : []);
    setBaselines(b.ok ? b.data : []);
    setVariance(v.ok ? v.data : null);
    setBudgetLines(bl.ok ? bl.data : []);
    setCommitments(cm.ok ? cm.data : []);
    setActuals(ac.ok ? ac.data : []);
    setCrs(cr.ok ? cr.data : []);
    setPhase("success");
  }, [token, id]);
  useEffect(() => { void load(); }, [load]);

  function fail(res: { code: string; message: string }) {
    setBanner({ text: res.code === "NETWORK" ? t.common.networkError : `${d.actions}: ${res.message}`, kind: "alert" });
  }

  // shared submit shape: call → banner (status) → reload; validation happens in the callers
  async function act<T>(call: () => Promise<ApiResult<T>>, message: (data: T) => string): Promise<boolean> {
    setBusy(true);
    const res = await call();
    setBusy(false);
    if (!res.ok) { fail(res); return false; }
    setBanner({ text: message(res.data), kind: "status" });
    await load();
    return true;
  }

  function statusLabel(status: string): string {
    return (d.statuses as Record<string, string>)[status] ?? status;
  }

  function tone(status: string): "muted" | "warning" | "success" | "danger" {
    return status === "Approved" || status === "Posted" || status === "Applied" ? "success"
      : status === "Pending" ? "warning" : status === "Rejected" ? "danger" : "muted";
  }

  const money = (v: number) => fmtMoney(v, locale, "BDT");

  async function submitWbs() {
    const amount = Number(wbsForm.budgetAmount);
    if (wbsForm.code.trim() === "" || wbsForm.code.trim().length > 40 || wbsForm.name.trim() === "" || wbsForm.budgetAmount.trim() === "" || !Number.isFinite(amount) || amount < 0) {
      setBanner({ text: `${d.actions}: ${d.wbs.code} · ${d.wbs.name} · ${d.wbs.budgetAmount}`, kind: "alert" }); return;
    }
    const done = await act(
      () => createWbsGroup(token ?? "", id, { code: wbsForm.code.trim(), name: wbsForm.name.trim(), budgetAmount: amount }, `WBS-${crypto.randomUUID()}`),
      (g) => d.wbs.created.replace("{id}", g.id),
    );
    if (done) setWbsForm({ code: "", name: "", budgetAmount: "" });
  }

  async function submitReclassify() {
    if (!reclass || reclass.taskId.trim() === "" || reclass.reason.trim() === "") {
      setBanner({ text: `${d.actions}: ${d.wbs.taskId} · ${d.wbs.reason}`, kind: "alert" }); return;
    }
    const target = reclass;
    setReclass(null);
    await act(
      () => reclassifyTask(token ?? "", id, target.group.id, { taskId: target.taskId.trim(), reason: target.reason.trim() }, `RCL-${crypto.randomUUID()}`),
      (r) => d.wbs.reclassified.replace("{taskId}", r.taskId).replace("{to}", r.toGroupId),
    );
  }

  async function submitBaseline() {
    const amount = Number(baselineForm.budgetAmount);
    if (!baselineForm.effectiveDate || baselineForm.budgetAmount.trim() === "" || !Number.isFinite(amount) || amount < 0) {
      setBanner({ text: `${d.actions}: ${d.baselines.effectiveDate} · ${d.baselines.budgetAmount}`, kind: "alert" }); return;
    }
    // API truth: reason becomes required once any baseline exists (400 BASELINE_REASON_REQUIRED)
    if (baselines !== null && baselines.length > 0 && baselineForm.reason.trim() === "") {
      setBanner({ text: `${d.actions}: ${d.baselines.reasonRequired}`, kind: "alert" }); return;
    }
    const done = await act(
      () => createBaseline(token ?? "", id, {
        effectiveDate: baselineForm.effectiveDate, budgetAmount: amount,
        ...(baselineForm.finishDate ? { finishDate: baselineForm.finishDate } : {}),
        ...(baselineForm.scopeNote.trim() ? { scopeNote: baselineForm.scopeNote.trim() } : {}),
        ...(baselineForm.reason.trim() ? { reason: baselineForm.reason.trim() } : {}),
      }, `BAS-${crypto.randomUUID()}`),
      (b) => d.baselines.proposed.replace("{id}", b.id),
    );
    if (done) setBaselineForm({ effectiveDate: "", budgetAmount: "", finishDate: "", scopeNote: "", reason: "" });
  }

  async function approveBaselineRow() {
    const target = pendingBaseline;
    if (!target) return;
    setPendingBaseline(null);
    await act(() => approveBaseline(token ?? "", id, target.id), (b) => d.baselines.approved.replace("{id}", b.id));
  }

  async function submitBudgetLine() {
    const amount = Number(budgetForm.amount);
    if (budgetForm.category.trim() === "" || budgetForm.category.trim().length > 60 || budgetForm.periodId.trim() === ""
      || !budgetForm.periodStart || !budgetForm.periodEnd || budgetForm.amount.trim() === "" || !Number.isFinite(amount) || amount < 0) {
      setBanner({ text: `${d.actions}: ${d.budget.category} · ${d.budget.periodId} · ${d.budget.amount}`, kind: "alert" }); return;
    }
    const done = await act(
      () => createBudgetLine(token ?? "", id, {
        category: budgetForm.category.trim(), periodId: budgetForm.periodId.trim(),
        periodStart: budgetForm.periodStart, periodEnd: budgetForm.periodEnd,
        amount, overLimitPolicy: budgetForm.policy,
      }, `BGT-${crypto.randomUUID()}`),
      (l) => d.budget.created.replace("{id}", l.id),
    );
    if (done) setBudgetForm({ category: "", periodId: "", periodStart: "", periodEnd: "", amount: "", policy: "Block" });
  }

  async function submitCommitment() {
    const version = Number(commitForm.sourceVersion);
    const amount = Number(commitForm.amount);
    if (commitForm.sourceSystemId.trim() === "" || !Number.isInteger(version) || version <= 0 || commitForm.sourceType.trim() === ""
      || commitForm.category.trim() === "" || commitForm.periodId.trim() === "" || !Number.isFinite(amount) || amount <= 0) {
      setBanner({ text: `${d.actions}: ${d.commitments.sourceSystemId} · ${d.commitments.sourceVersion} · ${d.commitments.amount}`, kind: "alert" }); return;
    }
    const done = await act(
      () => createCommitment(token ?? "", id, {
        sourceSystemId: commitForm.sourceSystemId.trim(), sourceVersion: version, sourceType: commitForm.sourceType.trim(),
        category: commitForm.category.trim(), periodId: commitForm.periodId.trim(), amount,
      }, `CMT-${crypto.randomUUID()}`),
      (raw) => {
        const { item, warning } = unwrapWarned(raw);
        return warning
          ? d.commitments.warning.replace("{id}", item.id).replace("{warning}", warning)
          : d.commitments.created.replace("{id}", item.id);
      },
    );
    if (done) setCommitForm({ sourceSystemId: "", sourceVersion: "", sourceType: "", category: "", periodId: "", amount: "" });
  }

  async function submitAmend() {
    if (!amend) return;
    const version = Number(amend.newVersion);
    const amount = Number(amend.amount);
    if (!Number.isInteger(version) || version <= 0 || !Number.isFinite(amount) || amount <= 0 || amend.reason.trim() === "") {
      setBanner({ text: `${d.actions}: ${d.commitments.newVersion} · ${d.commitments.amount} · ${d.commitments.reason}`, kind: "alert" }); return;
    }
    const target = amend;
    setAmend(null);
    await act(
      () => amendCommitment(token ?? "", id, target.c.id, { newVersion: version, amount, reason: target.reason.trim() }, `AMD-${crypto.randomUUID()}`),
      (c) => d.commitments.amended.replace("{id}", c.id),
    );
  }

  async function submitRelease() {
    if (!release) return;
    const amount = Number(release.amount);
    if (!Number.isFinite(amount) || amount <= 0 || release.reason.trim() === "") {
      setBanner({ text: `${d.actions}: ${d.commitments.amount} · ${d.commitments.reason}`, kind: "alert" }); return;
    }
    const target = release;
    setRelease(null);
    await act(
      () => releaseCommitment(token ?? "", id, target.c.id, { amount, reason: target.reason.trim() }, `REL-${crypto.randomUUID()}`),
      (c) => d.commitments.released.replace("{id}", c.id),
    );
  }

  async function approveCommitmentRow() {
    const target = pendingCommitment;
    if (!target) return;
    setPendingCommitment(null);
    await act(() => approveCommitment(token ?? "", id, target.id), (c) => d.commitments.approved.replace("{id}", c.id));
  }

  async function submitActual() {
    const amount = Number(actualForm.amount);
    if (actualForm.sourceKey.trim() === "" || actualForm.category.trim() === "" || actualForm.periodId.trim() === ""
      || !actualForm.accountingDate || !Number.isFinite(amount) || amount <= 0) {
      setBanner({ text: `${d.actions}: ${d.actuals.sourceKey} · ${d.actuals.amount}`, kind: "alert" }); return;
    }
    const done = await act(
      () => createActual(token ?? "", id, {
        sourceKey: actualForm.sourceKey.trim(), category: actualForm.category.trim(),
        periodId: actualForm.periodId.trim(), accountingDate: actualForm.accountingDate, amount,
      }, `ACT-${crypto.randomUUID()}`),
      (raw) => {
        const { item, warning } = unwrapWarned(raw);
        return warning
          ? d.actuals.warning.replace("{id}", item.id).replace("{warning}", warning)
          : d.actuals.created.replace("{id}", item.id);
      },
    );
    if (done) setActualForm({ sourceKey: "", category: "", periodId: "", accountingDate: "", amount: "" });
  }

  // only a Posted row without a reversal of its own can be reversed
  function canReverse(a: Actual): boolean {
    return a.status === "Posted" && a.reversalOfId === null && !(actuals ?? []).some((x) => x.reversalOfId === a.id);
  }

  async function submitReverse() {
    if (!reverse || reverse.reason.trim() === "") {
      setBanner({ text: `${d.actions}: ${d.actuals.reason}`, kind: "alert" }); return;
    }
    const target = reverse;
    setReverse(null);
    await act(
      () => reverseActual(token ?? "", id, target.a.id, target.reason.trim(), `REV-${crypto.randomUUID()}`),
      (r) => d.actuals.reversed.replace("{id}", r.id),
    );
  }

  async function approveActualRow() {
    const target = pendingActual;
    if (!target) return;
    setPendingActual(null);
    await act(() => approveActual(token ?? "", id, target.id), (a) => d.actuals.approved.replace("{id}", a.id));
  }

  async function submitCr() {
    const impact = crForm.budgetImpact === "" ? null : Number(crForm.budgetImpact);
    if (crForm.title.trim() === "" || crForm.title.trim().length > 200 || (impact !== null && (!Number.isFinite(impact) || impact < 0))) {
      setBanner({ text: `${d.actions}: ${d.crs.title} · ${d.crs.budgetImpact}`, kind: "alert" }); return;
    }
    const done = await act(
      () => createChangeRequest(token ?? "", id, {
        title: crForm.title.trim(),
        ...(crForm.scopeImpact.trim() ? { scopeImpact: crForm.scopeImpact.trim() } : {}),
        ...(impact !== null ? { budgetImpact: impact } : {}),
        ...(crForm.requestedEffective ? { requestedEffectiveDate: crForm.requestedEffective } : {}),
      }, `PJR-${crypto.randomUUID()}`),
      (cr) => d.crs.proposed.replace("{id}", cr.id),
    );
    if (done) setCrForm({ title: "", scopeImpact: "", budgetImpact: "", requestedEffective: "" });
  }

  async function approveCrRow() {
    const target = pendingCr;
    if (!target) return;
    setPendingCr(null);
    // TRIMMED projection: appliedBudgetImpact + the recomputed project budget
    await act(() => approveChangeRequest(token ?? "", id, target.id),
      (r) => d.crs.approved.replace("{amount}", money(r.appliedBudgetImpact)).replace("{budget}", money(r.projectBudget)));
  }

  async function submitReject() {
    if (!rejecting) return;
    if (rejecting.reason.trim() === "") {
      setBanner({ text: `${d.actions}: ${d.crs.reasonRequired}`, kind: "alert" }); return;
    }
    const target = rejecting;
    setRejecting(null);
    await act(
      () => rejectChangeRequest(token ?? "", id, target.cr.id, target.reason.trim(), `PJR-R-${crypto.randomUUID()}`),
      (cr) => d.crs.rejected.replace("{id}", cr.id),
    );
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={8} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={d.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  const pageEmpty = (wbs?.length ?? 0) === 0 && (baselines?.length ?? 0) === 0 && (budgetLines?.length ?? 0) === 0
    && (commitments?.length ?? 0) === 0 && (actuals?.length ?? 0) === 0 && (crs?.length ?? 0) === 0;

  const tabs = [
    {
      id: "wbs", label: d.tabs.wbs, content: (
        <section className="card">
          {wbs !== null && wbs.length === 0 ? <p className="t-caption">{d.wbs.empty}</p> : (
            <Table
              caption={d.wbs.createTitle}
              rows={wbs ?? []}
              columns={[
                { key: "code", label: d.columns.code, mono: true, render: (g) => g.code },
                { key: "name", label: d.columns.name, render: (g) => g.name },
                { key: "budget", label: d.columns.budget, mono: true, render: (g) => money(g.budgetAmount) },
                { key: "status", label: d.columns.status, render: (g) => <Badge tone={tone(g.status)}>{statusLabel(g.status)}</Badge> },
                { key: "hoursEst", label: d.columns.hoursEst, mono: true, render: (g) => g.rollupHoursEstimate },
                { key: "hoursAct", label: d.columns.hoursAct, mono: true, render: (g) => g.rollupHoursActual },
                { key: "tasks", label: d.columns.tasks, mono: true, render: (g) => g.tasks.length },
                { key: "actions", label: d.columns.actions, render: (g) => canApprove === true ? (
                  <Button small variant="secondary" onClick={() => setReclass({ group: g, taskId: "", reason: "" })}>{d.wbs.reclassify}</Button>
                ) : null },
              ]}
            />
          )}
          <h3 className="t-title">{d.wbs.createTitle}</h3>
          <div className="form">
            <Input id="wbs-code" label={d.wbs.code} className="input mono" maxLength={40} value={wbsForm.code}
              onChange={(e) => setWbsForm({ ...wbsForm, code: e.target.value })} />
            <Input id="wbs-name" label={d.wbs.name} value={wbsForm.name}
              onChange={(e) => setWbsForm({ ...wbsForm, name: e.target.value })} />
            <Input id="wbs-budget" label={d.wbs.budgetAmount} type="number" min="0" step="0.01" className="input mono" value={wbsForm.budgetAmount}
              onChange={(e) => setWbsForm({ ...wbsForm, budgetAmount: e.target.value })} />
            <div>
              <Button loading={busy} disabled={busy} onClick={() => void submitWbs()}>{d.wbs.create}</Button>
            </div>
          </div>
        </section>
      ),
    },
    {
      id: "baselines", label: d.tabs.baselines, content: (
        <section className="card">
          <h2 className="t-title">{d.baselines.varianceTitle}</h2>
          {variance === null || variance.basis === "unbaselined" ? (
            <p className="t-caption">{d.baselines.varianceUnbaselined}</p>
          ) : (
            <p>
              {d.baselines.snapshot}: <strong className="mono">{money(variance.snapshot?.budgetAmount ?? 0)}</strong>
              {" · "}{d.baselines.current}: <strong className="mono">{money(variance.current?.budgetAmount ?? 0)}</strong>
              {" · "}{d.baselines.variance}:{" "}
              <Badge tone={variance.variance?.budget === 0 ? "success" : "danger"}>{money(variance.variance?.budget ?? 0)}</Badge>
            </p>
          )}
          {baselines !== null && baselines.length === 0 ? <p className="t-caption">{d.baselines.empty}</p> : (
            <Table
              caption={d.baselines.proposeTitle}
              rows={baselines ?? []}
              columns={[
                { key: "version", label: d.columns.version, mono: true, render: (b) => `v${b.version}` },
                { key: "effectiveDate", label: d.columns.effectiveDate, mono: true, render: (b) => fmtDay(b.effectiveDate, locale) },
                { key: "budget", label: d.columns.budgetAmount, mono: true, render: (b) => money(b.budgetAmount) },
                { key: "status", label: d.columns.status, render: (b) => <Badge tone={tone(b.status)}>{statusLabel(b.status)}</Badge> },
                { key: "proposedBy", label: d.columns.proposedBy, mono: true, render: (b) => b.proposedBy },
                { key: "approvedBy", label: d.columns.approvedBy, mono: true, render: (b) => b.approvedBy ?? "—" },
                { key: "actions", label: d.columns.actions, render: (b) => b.status === "Pending" && canApprove === true ? (
                  <Button small onClick={() => setPendingBaseline(b)}>{d.baselines.approve}</Button>
                ) : null },
              ]}
            />
          )}
          <h3 className="t-title">{d.baselines.proposeTitle}</h3>
          <div className="form">
            <Input id="bl-effective" label={d.baselines.effectiveDate} type="date" className="input mono" value={baselineForm.effectiveDate}
              onChange={(e) => setBaselineForm({ ...baselineForm, effectiveDate: e.target.value })} />
            <Input id="bl-budget" label={d.baselines.budgetAmount} type="number" min="0" step="0.01" className="input mono" value={baselineForm.budgetAmount}
              onChange={(e) => setBaselineForm({ ...baselineForm, budgetAmount: e.target.value })} />
            <Input id="bl-finish" label={d.baselines.finishDate} type="date" className="input mono" value={baselineForm.finishDate}
              onChange={(e) => setBaselineForm({ ...baselineForm, finishDate: e.target.value })} />
            <Input id="bl-scope" label={d.baselines.scopeNote} value={baselineForm.scopeNote}
              onChange={(e) => setBaselineForm({ ...baselineForm, scopeNote: e.target.value })} />
            <Input id="bl-reason" label={d.baselines.reason} value={baselineForm.reason}
              onChange={(e) => setBaselineForm({ ...baselineForm, reason: e.target.value })} />
            <div>
              <Button loading={busy} disabled={busy} onClick={() => void submitBaseline()}>{d.baselines.propose}</Button>
            </div>
          </div>
        </section>
      ),
    },
    {
      id: "budget", label: d.tabs.budget, content: (
        <section className="card">
          {budgetLines !== null && budgetLines.length === 0 ? <p className="t-caption">{d.budget.empty}</p> : (
            <Table
              caption={d.budget.createTitle}
              rows={budgetLines ?? []}
              columns={[
                { key: "category", label: d.columns.category, render: (l) => l.category },
                { key: "period", label: d.columns.period, mono: true, render: (l) => `${l.periodId} (${fmtDay(l.periodStart, locale)} → ${fmtDay(l.periodEnd, locale)})` },
                { key: "amount", label: d.columns.amount, mono: true, render: (l) => money(l.amount) },
                { key: "consumedAct", label: d.columns.consumedAct, mono: true, render: (l) => money(l.consumedActuals) },
                { key: "consumedCmt", label: d.columns.consumedCmt, mono: true, render: (l) => money(l.consumedCommitments) },
                { key: "available", label: d.columns.available, mono: true, render: (l) => {
                  const available = l.available ?? l.amount - l.consumedActuals - l.consumedCommitments;
                  return <Badge tone={available < 0 ? "danger" : "muted"}>{money(available)}</Badge>;
                } },
              ]}
            />
          )}
          <h3 className="t-title">{d.budget.createTitle}</h3>
          <div className="form">
            <Input id="bgt-category" label={d.budget.category} maxLength={60} value={budgetForm.category}
              onChange={(e) => setBudgetForm({ ...budgetForm, category: e.target.value })} />
            <Input id="bgt-period" label={d.budget.periodId} className="input mono" value={budgetForm.periodId}
              onChange={(e) => setBudgetForm({ ...budgetForm, periodId: e.target.value })} />
            <Input id="bgt-start" label={d.budget.periodStart} type="date" className="input mono" value={budgetForm.periodStart}
              onChange={(e) => setBudgetForm({ ...budgetForm, periodStart: e.target.value })} />
            <Input id="bgt-end" label={d.budget.periodEnd} type="date" className="input mono" value={budgetForm.periodEnd}
              onChange={(e) => setBudgetForm({ ...budgetForm, periodEnd: e.target.value })} />
            <Input id="bgt-amount" label={d.budget.amount} type="number" min="0" step="0.01" className="input mono" value={budgetForm.amount}
              onChange={(e) => setBudgetForm({ ...budgetForm, amount: e.target.value })} />
            <Select id="bgt-policy" label={d.budget.policy} value={budgetForm.policy}
              onChange={(e) => setBudgetForm({ ...budgetForm, policy: e.target.value })}
              options={[
                { value: "Block", label: d.budget.policies.Block },
                { value: "Warn", label: d.budget.policies.Warn },
                { value: "Approve", label: d.budget.policies.Approve },
              ]} />
            <div>
              <Button loading={busy} disabled={busy} onClick={() => void submitBudgetLine()}>{d.budget.create}</Button>
            </div>
          </div>
        </section>
      ),
    },
    {
      id: "commitments", label: d.tabs.commitments, content: (
        <section className="card">
          {commitments !== null && commitments.length === 0 ? <p className="t-caption">{d.commitments.empty}</p> : (
            <Table
              caption={d.commitments.createTitle}
              rows={commitments ?? []}
              columns={[
                { key: "sourceSystemId", label: d.columns.sourceId, mono: true, render: (c) => c.sourceSystemId },
                { key: "sourceVersion", label: d.columns.sourceVersion, mono: true, render: (c) => `v${c.sourceVersion}` },
                { key: "sourceType", label: d.columns.sourceType, render: (c) => c.sourceType },
                { key: "category", label: d.columns.category, render: (c) => c.category },
                { key: "period", label: d.columns.period, mono: true, render: (c) => c.periodId },
                { key: "openAmount", label: d.columns.openAmount, mono: true, render: (c) => money(c.openAmount) },
                { key: "prior", label: d.columns.prior, mono: true, render: (c) => c.priorAmount !== 0 || c.priorVersion !== 0 ? `${money(c.priorAmount)} (v${c.priorVersion})` : "—" },
                { key: "status", label: d.columns.status, render: (c) => <Badge tone={tone(c.status)}>{statusLabel(c.status)}</Badge> },
                { key: "actions", label: d.columns.actions, render: (c) => (
                  <span className="row-actions">
                    {c.status === "Pending" && canApprove === true ? (
                      <Button small onClick={() => setPendingCommitment(c)}>{d.commitments.approve}</Button>
                    ) : null}
                    <Button small variant="secondary" onClick={() => setAmend({ c, newVersion: "", amount: "", reason: "" })}>{d.commitments.amend}</Button>
                    <Button small variant="secondary" onClick={() => setRelease({ c, amount: "", reason: "" })}>{d.commitments.release}</Button>
                  </span>
                ) },
              ]}
            />
          )}
          <h3 className="t-title">{d.commitments.createTitle}</h3>
          <div className="form">
            <Input id="cmt-source" label={d.commitments.sourceSystemId} className="input mono" value={commitForm.sourceSystemId}
              onChange={(e) => setCommitForm({ ...commitForm, sourceSystemId: e.target.value })} />
            <Input id="cmt-version" label={d.commitments.sourceVersion} type="number" min="1" step="1" className="input mono" value={commitForm.sourceVersion}
              onChange={(e) => setCommitForm({ ...commitForm, sourceVersion: e.target.value })} />
            <Input id="cmt-type" label={d.commitments.sourceType} value={commitForm.sourceType}
              onChange={(e) => setCommitForm({ ...commitForm, sourceType: e.target.value })} />
            <Input id="cmt-category" label={d.commitments.category} value={commitForm.category}
              onChange={(e) => setCommitForm({ ...commitForm, category: e.target.value })} />
            <Input id="cmt-period" label={d.commitments.periodId} className="input mono" value={commitForm.periodId}
              onChange={(e) => setCommitForm({ ...commitForm, periodId: e.target.value })} />
            <Input id="cmt-amount" label={d.commitments.amount} type="number" min="0.01" step="0.01" className="input mono" value={commitForm.amount}
              onChange={(e) => setCommitForm({ ...commitForm, amount: e.target.value })} />
            <div>
              <Button loading={busy} disabled={busy} onClick={() => void submitCommitment()}>{d.commitments.create}</Button>
            </div>
          </div>
        </section>
      ),
    },
    {
      id: "actuals", label: d.tabs.actuals, content: (
        <section className="card">
          {actuals !== null && actuals.length === 0 ? <p className="t-caption">{d.actuals.empty}</p> : (
            <Table
              caption={d.actuals.createTitle}
              rows={actuals ?? []}
              columns={[
                { key: "sourceKey", label: d.columns.sourceKey, mono: true, render: (a) => a.sourceKey },
                { key: "category", label: d.columns.category, render: (a) => a.category },
                { key: "period", label: d.columns.period, mono: true, render: (a) => a.periodId },
                { key: "accountingDate", label: d.columns.accountingDate, mono: true, render: (a) => fmtDay(a.accountingDate, locale) },
                { key: "amount", label: d.columns.amount, mono: true, render: (a) => money(a.amount) },
                { key: "reversalOf", label: d.columns.reversalOf, mono: true, render: (a) => a.reversalOfId ?? "—" },
                { key: "status", label: d.columns.status, render: (a) => <Badge tone={tone(a.status)}>{statusLabel(a.status)}</Badge> },
                { key: "actions", label: d.columns.actions, render: (a) => (
                  <span className="row-actions">
                    {a.status === "Pending" && canApprove === true ? (
                      <Button small onClick={() => setPendingActual(a)}>{d.actuals.approve}</Button>
                    ) : null}
                    {canReverse(a) ? (
                      <Button small variant="secondary" onClick={() => setReverse({ a, reason: "" })}>{d.actuals.reverse}</Button>
                    ) : null}
                  </span>
                ) },
              ]}
            />
          )}
          <h3 className="t-title">{d.actuals.createTitle}</h3>
          <div className="form">
            <Input id="act-source" label={d.actuals.sourceKey} className="input mono" value={actualForm.sourceKey}
              onChange={(e) => setActualForm({ ...actualForm, sourceKey: e.target.value })} />
            <Input id="act-category" label={d.actuals.category} value={actualForm.category}
              onChange={(e) => setActualForm({ ...actualForm, category: e.target.value })} />
            <Input id="act-period" label={d.actuals.periodId} className="input mono" value={actualForm.periodId}
              onChange={(e) => setActualForm({ ...actualForm, periodId: e.target.value })} />
            <Input id="act-date" label={d.actuals.accountingDate} type="date" className="input mono" value={actualForm.accountingDate}
              onChange={(e) => setActualForm({ ...actualForm, accountingDate: e.target.value })} />
            <Input id="act-amount" label={d.actuals.amount} type="number" min="0.01" step="0.01" className="input mono" value={actualForm.amount}
              onChange={(e) => setActualForm({ ...actualForm, amount: e.target.value })} />
            <div>
              <Button loading={busy} disabled={busy} onClick={() => void submitActual()}>{d.actuals.create}</Button>
            </div>
          </div>
        </section>
      ),
    },
    {
      id: "crs", label: d.tabs.crs, content: (
        <section className="card">
          {crs !== null && crs.length === 0 ? <p className="t-caption">{d.crs.empty}</p> : (
            <Table
              caption={d.crs.createTitle}
              rows={crs ?? []}
              columns={[
                { key: "title", label: d.columns.title, render: (cr) => cr.title },
                { key: "budgetImpact", label: d.columns.budgetImpact, mono: true, render: (cr) => cr.budgetImpact === null ? "—" : money(cr.budgetImpact) },
                { key: "effective", label: d.columns.requestedEffective, mono: true, render: (cr) => cr.requestedEffectiveDate ?? cr.effectiveDate ?? "—" },
                { key: "status", label: d.columns.status, render: (cr) => <Badge tone={tone(cr.status)}>{statusLabel(cr.status)}</Badge> },
                { key: "rationale", label: d.columns.rationale, render: (cr) => cr.rejectionRationale ?? "—" },
                { key: "actions", label: d.columns.actions, render: (cr) => cr.status === "Pending" && canApprove === true ? (
                  <span className="row-actions">
                    <Button small onClick={() => setPendingCr(cr)}>{d.crs.approve}</Button>
                    <Button small variant="danger" onClick={() => setRejecting({ cr, reason: "" })}>{d.crs.reject}</Button>
                  </span>
                ) : null },
              ]}
            />
          )}
          <h3 className="t-title">{d.crs.createTitle}</h3>
          <div className="form">
            <Input id="cr-title" label={d.crs.title} maxLength={200} value={crForm.title}
              onChange={(e) => setCrForm({ ...crForm, title: e.target.value })} />
            <Input id="cr-scope" label={d.crs.scopeImpact} value={crForm.scopeImpact}
              onChange={(e) => setCrForm({ ...crForm, scopeImpact: e.target.value })} />
            <Input id="cr-impact" label={d.crs.budgetImpact} type="number" min="0" step="0.01" className="input mono" value={crForm.budgetImpact}
              onChange={(e) => setCrForm({ ...crForm, budgetImpact: e.target.value })} />
            <Input id="cr-effective" label={d.crs.requestedEffective} type="date" className="input mono" value={crForm.requestedEffective}
              onChange={(e) => setCrForm({ ...crForm, requestedEffective: e.target.value })} />
            <div>
              <Button loading={busy} disabled={busy} onClick={() => void submitCr()}>{d.crs.propose}</Button>
            </div>
          </div>
        </section>
      ),
    },
  ];

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{d.heading}</h1>
        <p className="t-caption"><span className="mono">{id}</span> · {t.assets.projects.subtitle}</p>
      </div>
      {banner ? <p className="banner" role={banner.kind === "alert" ? "alert" : "status"}>{banner.text}</p> : null}
      {pageEmpty ? <EmptyState title={d.empty} /> : null}
      <Tabs label={d.heading} activeId={tab} onChange={setTab} tabs={tabs} />

      {/* reclassify (projects:approve) — names the target group before the call fires */}
      <Modal open={reclass !== null} onClose={() => setReclass(null)}
        title={reclass ? d.wbs.reclassifyTitle.replace("{id}", reclass.group.code) : d.wbs.reclassify}
        closeLabel={t.common.cancel} busy={busy}>
        {reclass ? (
          <div className="stack">
            <p>{d.wbs.confirmReclassify}</p>
            <p className="mono">{reclass.group.code} · {reclass.group.name}</p>
            <Input id="rcl-task" label={d.wbs.taskId} className="input mono" value={reclass.taskId}
              onChange={(e) => setReclass({ ...reclass, taskId: e.target.value })} />
            <Input id="rcl-reason" label={d.wbs.reason} value={reclass.reason}
              onChange={(e) => setReclass({ ...reclass, reason: e.target.value })} />
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setReclass(null)}>{t.common.cancel}</Button>
              <Button loading={busy} disabled={busy} onClick={() => void submitReclassify()}>{d.wbs.reclassify}</Button>
            </div>
          </div>
        ) : null}
      </Modal>

      {/* baseline approve — names id + version */}
      <Modal open={pendingBaseline !== null} onClose={() => setPendingBaseline(null)}
        title={d.baselines.approve} closeLabel={t.common.cancel} busy={busy}>
        {pendingBaseline ? (
          <div className="stack">
            <p>{d.baselines.confirmApprove}</p>
            <p className="mono">{pendingBaseline.id} · v{pendingBaseline.version} · {money(pendingBaseline.budgetAmount)}</p>
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setPendingBaseline(null)}>{t.common.cancel}</Button>
              <Button loading={busy} disabled={busy} onClick={() => void approveBaselineRow()}>{d.baselines.approve}</Button>
            </div>
          </div>
        ) : null}
      </Modal>

      {/* commitment amend */}
      <Modal open={amend !== null} onClose={() => setAmend(null)}
        title={amend ? d.commitments.amendTitle.replace("{id}", amend.c.id) : d.commitments.amend}
        closeLabel={t.common.cancel} busy={busy}>
        {amend ? (
          <div className="stack">
            <p className="mono">{amend.c.id} · {amend.c.sourceSystemId} v{amend.c.sourceVersion} · {money(amend.c.openAmount)}</p>
            <Input id="amd-version" label={d.commitments.newVersion} type="number" min="1" step="1" className="input mono" value={amend.newVersion}
              onChange={(e) => setAmend({ ...amend, newVersion: e.target.value })} />
            <Input id="amd-amount" label={d.commitments.amount} type="number" min="0.01" step="0.01" className="input mono" value={amend.amount}
              onChange={(e) => setAmend({ ...amend, amount: e.target.value })} />
            <Input id="amd-reason" label={d.commitments.reason} value={amend.reason}
              onChange={(e) => setAmend({ ...amend, reason: e.target.value })} />
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setAmend(null)}>{t.common.cancel}</Button>
              <Button loading={busy} disabled={busy} onClick={() => void submitAmend()}>{d.commitments.amend}</Button>
            </div>
          </div>
        ) : null}
      </Modal>

      {/* commitment release */}
      <Modal open={release !== null} onClose={() => setRelease(null)}
        title={release ? d.commitments.releaseTitle.replace("{id}", release.c.id) : d.commitments.release}
        closeLabel={t.common.cancel} busy={busy}>
        {release ? (
          <div className="stack">
            <p className="mono">{release.c.id} · {money(release.c.openAmount)}</p>
            <Input id="rel-amount" label={d.commitments.amount} type="number" min="0.01" step="0.01" className="input mono" value={release.amount}
              onChange={(e) => setRelease({ ...release, amount: e.target.value })} />
            <Input id="rel-reason" label={d.commitments.reason} value={release.reason}
              onChange={(e) => setRelease({ ...release, reason: e.target.value })} />
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setRelease(null)}>{t.common.cancel}</Button>
              <Button variant="danger" loading={busy} disabled={busy} onClick={() => void submitRelease()}>{d.commitments.release}</Button>
            </div>
          </div>
        ) : null}
      </Modal>

      {/* commitment approve — names id + amount */}
      <Modal open={pendingCommitment !== null} onClose={() => setPendingCommitment(null)}
        title={d.commitments.approve} closeLabel={t.common.cancel} busy={busy}>
        {pendingCommitment ? (
          <div className="stack">
            <p>{d.commitments.confirmApprove}</p>
            <p className="mono">{pendingCommitment.id} · {money(pendingCommitment.openAmount)}</p>
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setPendingCommitment(null)}>{t.common.cancel}</Button>
              <Button loading={busy} disabled={busy} onClick={() => void approveCommitmentRow()}>{d.commitments.approve}</Button>
            </div>
          </div>
        ) : null}
      </Modal>

      {/* actual reversal — API creates a new linked negative row */}
      <Modal open={reverse !== null} onClose={() => setReverse(null)}
        title={reverse ? d.actuals.reverseTitle.replace("{id}", reverse.a.id) : d.actuals.reverse}
        closeLabel={t.common.cancel} busy={busy}>
        {reverse ? (
          <div className="stack">
            <p>{d.actuals.confirmReverse}</p>
            <p className="mono">{reverse.a.id} · {reverse.a.sourceKey} · {money(reverse.a.amount)}</p>
            <Input id="rev-reason" label={d.actuals.reason} value={reverse.reason}
              onChange={(e) => setReverse({ ...reverse, reason: e.target.value })} />
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setReverse(null)}>{t.common.cancel}</Button>
              <Button variant="danger" loading={busy} disabled={busy} onClick={() => void submitReverse()}>{d.actuals.reverse}</Button>
            </div>
          </div>
        ) : null}
      </Modal>

      {/* actual approve — names id + amount */}
      <Modal open={pendingActual !== null} onClose={() => setPendingActual(null)}
        title={d.actuals.approve} closeLabel={t.common.cancel} busy={busy}>
        {pendingActual ? (
          <div className="stack">
            <p>{d.actuals.confirmApprove}</p>
            <p className="mono">{pendingActual.id} · {money(pendingActual.amount)}</p>
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setPendingActual(null)}>{t.common.cancel}</Button>
              <Button loading={busy} disabled={busy} onClick={() => void approveActualRow()}>{d.actuals.approve}</Button>
            </div>
          </div>
        ) : null}
      </Modal>

      {/* CR approve — names id + budget impact */}
      <Modal open={pendingCr !== null} onClose={() => setPendingCr(null)}
        title={d.crs.approve} closeLabel={t.common.cancel} busy={busy}>
        {pendingCr ? (
          <div className="stack">
            <p>{d.crs.confirmApprove}</p>
            <p className="mono">{pendingCr.id} · {pendingCr.budgetImpact === null ? "—" : money(pendingCr.budgetImpact)}</p>
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setPendingCr(null)}>{t.common.cancel}</Button>
              <Button loading={busy} disabled={busy} onClick={() => void approveCrRow()}>{d.crs.approve}</Button>
            </div>
          </div>
        ) : null}
      </Modal>

      {/* CR reject — rationale is required client-side (400 DECISION_REASON_REQUIRED) */}
      <Modal open={rejecting !== null} onClose={() => setRejecting(null)}
        title={rejecting ? d.crs.rejectTitle.replace("{id}", rejecting.cr.id) : d.crs.reject}
        closeLabel={t.common.cancel} busy={busy}>
        {rejecting ? (
          <div className="stack">
            <p className="mono">{rejecting.cr.id} · {rejecting.cr.title}</p>
            <Input id="rej-reason" label={d.crs.reason} value={rejecting.reason}
              onChange={(e) => setRejecting({ ...rejecting, reason: e.target.value })} />
            <div className="row-actions">
              <Button variant="secondary" onClick={() => setRejecting(null)}>{t.common.cancel}</Button>
              <Button variant="danger" loading={busy} disabled={busy} onClick={() => void submitReject()}>{d.crs.reject}</Button>
            </div>
          </div>
        ) : null}
      </Modal>
    </div>
  );
}
