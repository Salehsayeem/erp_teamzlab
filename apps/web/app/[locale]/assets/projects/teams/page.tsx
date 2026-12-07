"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  fetchProjects, fetchAssignments, createAssignment,
  fetchTimeEntries, createTimeEntry, adjustTimeEntry,
  fetchTimesheets, createTimesheet, submitTimesheet, approveTimesheet, returnTimesheet,
  fetchExpenses, createExpense,
  type Project, type Assignment, type TimeEntry, type Timesheet, type Expense,
} from "@/lib/services/assets";
import { fmtMoney } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import { hasPermission, usePermissions } from "@/hooks/usePermissions";
import {
  Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Select, Table,
  type BadgeTone,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";
type AdjustRow = { entryId: string; hours: string };
type ApprovedLine = { entryId: string; enteredHours: number; approvedHours: number };

// ASSETS P4 (brief row 9): project teams & time — assignments, time entries, timesheets and
// expenses all ride the per-project {id} routes (ERP-ASSETS-008/009 seam). Approve/return are
// checker-only (projects:approve) and render only for approved===true; every consequential
// action confirms through a Modal naming exact ids (ERP-NEXTJS-020).
export default function ProjectTeamsPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const a = t.assets.projects.teams;
  const { token, ready } = useAuth(locale);
  const permissions = usePermissions(token);
  const canApprove = hasPermission(permissions, "projects:approve");

  const [projects, setProjects] = useState<Project[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [projectId, setProjectId] = useState("");
  const [sectionsPhase, setSectionsPhase] = useState<Phase>("loading");
  const [assignments, setAssignments] = useState<Assignment[] | null>(null);
  const [entries, setEntries] = useState<TimeEntry[] | null>(null);
  const [sheets, setSheets] = useState<Timesheet[] | null>(null);
  const [expenses, setExpenses] = useState<Expense[] | null>(null);
  const [banner, setBanner] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [modalError, setModalError] = useState<string | null>(null);

  const [asgForm, setAsgForm] = useState({ workerId: "", roleDemand: "", capacityPercent: "", fromDate: "", toDate: "" });
  const [entryForm, setEntryForm] = useState({ workerId: "", workDate: "", hours: "", taskId: "", billable: false });
  const [sheetForm, setSheetForm] = useState({ workerId: "", periodStart: "", periodEnd: "" });
  const [expForm, setExpForm] = useState({ category: "", expenseDate: "", amount: "", currency: "", taskId: "", reimbursable: false, billable: false, attachmentRef: "", waiverReason: "" });

  const [adjustEntry, setAdjustEntry] = useState<TimeEntry | null>(null);
  const [adjustHours, setAdjustHours] = useState("");
  const [submitSheet, setSubmitSheet] = useState<Timesheet | null>(null);
  const [submitEntryIds, setSubmitEntryIds] = useState("");
  const [approveSheet, setApproveSheet] = useState<Timesheet | null>(null);
  const [adjustRows, setAdjustRows] = useState<AdjustRow[]>([]);
  const [approvedLines, setApprovedLines] = useState<ApprovedLine[] | null>(null);
  const [returnSheet, setReturnSheet] = useState<Timesheet | null>(null);
  const [returnReason, setReturnReason] = useState("");

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const res = await fetchProjects(token);
    if (res.ok) {
      setProjects(res.data);
      setProjectId((prev) => prev || res.data[0]?.id || "");
      setPhase("success");
    } else {
      setProjects(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  // One parallel fetch per selected project; mutations refresh their own section in place
  // afterwards so the page never flashes back to skeleton (counts-page ruling).
  const loadSections = useCallback(async () => {
    if (!token || !projectId) return;
    setSectionsPhase("loading");
    const [asg, ent, sht, exp] = await Promise.all([
      fetchAssignments(token, projectId),
      fetchTimeEntries(token, projectId),
      fetchTimesheets(token, projectId),
      fetchExpenses(token, projectId),
    ]);
    if (asg.ok && ent.ok && sht.ok && exp.ok) {
      setAssignments(asg.data);
      setEntries(ent.data);
      setSheets(sht.data);
      setExpenses(exp.data);
      setSectionsPhase("success");
    } else {
      setSectionsPhase("error");
    }
  }, [token, projectId]);
  useEffect(() => { void loadSections(); }, [loadSections]);

  const refreshAssignments = useCallback(async () => {
    if (!token || !projectId) return;
    const r = await fetchAssignments(token, projectId);
    if (r.ok) setAssignments(r.data);
  }, [token, projectId]);
  const refreshEntries = useCallback(async () => {
    if (!token || !projectId) return;
    const r = await fetchTimeEntries(token, projectId);
    if (r.ok) setEntries(r.data);
  }, [token, projectId]);
  const refreshSheets = useCallback(async () => {
    if (!token || !projectId) return;
    const r = await fetchTimesheets(token, projectId);
    if (r.ok) setSheets(r.data);
  }, [token, projectId]);
  const refreshExpenses = useCallback(async () => {
    if (!token || !projectId) return;
    const r = await fetchExpenses(token, projectId);
    if (r.ok) setExpenses(r.data);
  }, [token, projectId]);

  function fail(res: { code: string; message: string }) {
    setBanner(res.code === "NETWORK" ? t.common.networkError : `${a.actionFailed}: ${res.message}`);
  }

  async function submitAssignment() {
    if (!token || !projectId) return;
    setBanner(null);
    const workerId = asgForm.workerId.trim();
    const roleDemand = asgForm.roleDemand.trim();
    const cap = Number(asgForm.capacityPercent);
    if ((workerId ? 1 : 0) + (roleDemand ? 1 : 0) !== 1) { setBanner(`${a.actionFailed}: ${a.workerOrRole}`); return; }
    if (Number.isNaN(cap) || !(cap > 0) || cap > 100) { setBanner(`${a.actionFailed}: ${a.capacityRange}`); return; }
    if (!asgForm.fromDate || !asgForm.toDate) { setBanner(`${a.actionFailed}: ${a.fields.fromDate} / ${a.fields.toDate}`); return; }
    setBusy(true);
    const res = await createAssignment(token, projectId, {
      capacityPercent: cap, fromDate: asgForm.fromDate, toDate: asgForm.toDate,
      ...(workerId ? { workerId } : {}), ...(roleDemand ? { roleDemand } : {}),
    }, `ASG-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    setAsgForm({ workerId: "", roleDemand: "", capacityPercent: "", fromDate: "", toDate: "" });
    await refreshAssignments();
  }

  async function submitEntry() {
    if (!token || !projectId) return;
    setBanner(null);
    const hours = Number(entryForm.hours);
    if (!entryForm.workerId.trim() || !entryForm.workDate) { setBanner(`${a.actionFailed}: ${a.fields.workerId} / ${a.fields.workDate}`); return; }
    if (Number.isNaN(hours) || !(hours > 0)) { setBanner(`${a.actionFailed}: ${a.hoursPositive}`); return; }
    setBusy(true);
    const res = await createTimeEntry(token, projectId, {
      workerId: entryForm.workerId.trim(),
      workDate: entryForm.workDate,
      hours,
      ...(entryForm.taskId.trim() ? { taskId: entryForm.taskId.trim() } : {}),
      ...(entryForm.billable ? { billable: true } : {}),
    }, `PTE-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    setEntryForm({ workerId: "", workDate: "", hours: "", taskId: "", billable: false });
    await refreshEntries();
    // 009: the create response echoes the rounding rule it applied — surface it, never an error.
    if (res.data.appliedRule) setBanner(a.ruleApplied.replace("{rule}", res.data.appliedRule));
  }

  async function confirmAdjust() {
    if (!token || !projectId || !adjustEntry) return;
    const hours = Number(adjustHours);
    if (Number.isNaN(hours) || !(hours > 0)) { setBanner(`${a.actionFailed}: ${a.hoursPositive}`); return; }
    setBusy(true);
    const res = await adjustTimeEntry(token, projectId, adjustEntry.id, hours, `PTEA-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { setAdjustEntry(null); setAdjustHours(""); fail(res); return; }
    setBanner(a.adjustDone.replace("{id}", adjustEntry.id).replace("{hours}", String(hours)));
    setAdjustEntry(null);
    setAdjustHours("");
    await refreshEntries();
  }

  async function submitSheetCreate() {
    if (!token || !projectId) return;
    setBanner(null);
    if (!sheetForm.workerId.trim() || !sheetForm.periodStart || !sheetForm.periodEnd) {
      setBanner(`${a.actionFailed}: ${a.fields.workerId} / ${a.fields.periodStart} / ${a.fields.periodEnd}`);
      return;
    }
    setBusy(true);
    const res = await createTimesheet(token, projectId, {
      workerId: sheetForm.workerId.trim(), periodStart: sheetForm.periodStart, periodEnd: sheetForm.periodEnd,
    }, `PTS-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    setSheetForm({ workerId: "", periodStart: "", periodEnd: "" });
    await refreshSheets();
  }

  async function confirmSubmit() {
    if (!token || !projectId || !submitSheet) return;
    const entryIds = submitEntryIds.split(",").map((s) => s.trim()).filter(Boolean);
    setBusy(true);
    const res = await submitTimesheet(token, projectId, submitSheet.id, entryIds, `PTSS-${crypto.randomUUID()}`);
    setBusy(false);
    setSubmitSheet(null);
    setSubmitEntryIds("");
    if (!res.ok) { fail(res); return; }
    setBanner(a.submitDone.replace("{id}", res.data.id).replace("{count}", String(res.data.lineIds.length)));
    await refreshSheets();
  }

  async function confirmApprove() {
    if (!token || !projectId || !approveSheet) return;
    const filled = adjustRows.filter((r) => r.entryId.trim() || r.hours.trim());
    if (filled.some((r) => !r.entryId.trim() || Number.isNaN(Number(r.hours)) || !(Number(r.hours) > 0))) {
      setModalError(a.adjustmentInvalid);
      return;
    }
    const adjustments = filled.length > 0
      ? filled.map((r) => ({ entryId: r.entryId.trim(), approvedHours: Number(r.hours) }))
      : null;
    setBusy(true);
    const res = await approveTimesheet(token, projectId, approveSheet.id, adjustments);
    setBusy(false);
    setApproveSheet(null);
    setAdjustRows([]);
    setModalError(null);
    if (!res.ok) { fail(res); return; }
    setBanner(a.approveDone.replace("{id}", res.data.id).replace("{by}", res.data.approvedBy));
    // entered vs approved side by side — the checker sees what the rule changed.
    setApprovedLines(res.data.lines);
    await refreshSheets();
  }

  async function confirmReturn() {
    if (!token || !projectId || !returnSheet) return;
    setBusy(true);
    const res = await returnTimesheet(token, projectId, returnSheet.id, returnReason.trim(), `PTR-${crypto.randomUUID()}`);
    setBusy(false);
    setReturnSheet(null);
    setReturnReason("");
    if (!res.ok) { fail(res); return; }
    setBanner(a.returnDone.replace("{id}", res.data.id));
    await refreshSheets();
  }

  async function submitExpense() {
    if (!token || !projectId) return;
    setBanner(null);
    const amount = Number(expForm.amount);
    if (!expForm.category.trim() || !expForm.expenseDate || !expForm.currency.trim()) {
      setBanner(`${a.actionFailed}: ${a.fields.category} / ${a.fields.expenseDate} / ${a.fields.currency}`);
      return;
    }
    if (Number.isNaN(amount) || !(amount > 0)) { setBanner(`${a.actionFailed}: ${a.amountPositive}`); return; }
    setBusy(true);
    const res = await createExpense(token, projectId, {
      category: expForm.category.trim(),
      expenseDate: expForm.expenseDate,
      amount,
      currency: expForm.currency.trim(),
      taskId: expForm.taskId.trim() || undefined,
      reimbursable: expForm.reimbursable,
      billable: expForm.billable,
      attachmentRef: expForm.attachmentRef.trim() || undefined,
      // waiverReason only takes effect for projects:approve holders — the API enforces, the
      // field stays visible so the evidence-required 400 names the missing piece.
      waiverReason: expForm.waiverReason.trim() || undefined,
    }, `PEX-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    setExpForm({ category: "", expenseDate: "", amount: "", currency: "", taskId: "", reimbursable: false, billable: false, attachmentRef: "", waiverReason: "" });
    await refreshExpenses();
  }

  const statusLabel = (s: string) => (a.status as Record<string, string>)[s] ?? s;
  const sheetTone = (s: string): BadgeTone =>
    s === "Approved" ? "success" : s === "Submitted" ? "warning" : s === "Returned" ? "danger" : "muted";
  const yesNo = (v: boolean) => <Badge tone={v ? "success" : "muted"}>{v ? t.common.yes : t.common.no}</Badge>;
  const parsedEntryIds = submitEntryIds.split(",").map((s) => s.trim()).filter(Boolean);

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={a.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;
  if (projects === null || projects.length === 0) {
    return (
      <div className="stack">
        <div className="page-header">
          <h1 className="t-display">{a.title}</h1>
          <p className="t-caption">{a.subtitle}</p>
        </div>
        <EmptyState title={a.noProjects} />
      </div>
    );
  }

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{a.title}</h1>
        <p className="t-caption">{a.subtitle}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      <section className="card">
        <Select id="ptm-project" label={a.projectLabel} value={projectId}
          onChange={(e) => setProjectId(e.target.value)}
          options={projects.map((p) => ({ value: p.id, label: `${p.name} · ${p.id}` }))} />
      </section>

      {sectionsPhase === "loading" ? <LoadingSkeleton rows={6} label={t.common.loading} /> : null}
      {sectionsPhase === "error" ? (
        <ErrorState message={a.loadFailed} retryLabel={t.common.retry} onRetry={() => void loadSections()} />
      ) : null}

      {sectionsPhase === "success" ? (
        <>
          <section className="card">
            <h2 className="t-title">{a.assignmentsTitle}</h2>
            {assignments !== null && assignments.length === 0 ? <EmptyState title={a.assignmentsEmpty} /> : (
              <Table
                caption={a.assignmentsTitle}
                rows={assignments ?? []}
                columns={[
                  { key: "id", label: a.columns.id, mono: true, render: (r) => r.id },
                  { key: "workerId", label: a.columns.worker, mono: true, render: (r) => r.workerId ?? "—" },
                  { key: "roleDemand", label: a.columns.role, mono: true, render: (r) => r.roleDemand ?? "—" },
                  { key: "capacityPercent", label: a.columns.capacity, mono: true, render: (r) => String(r.capacityPercent) },
                  { key: "fromDate", label: a.columns.from, mono: true, render: (r) => r.fromDate },
                  { key: "toDate", label: a.columns.to, mono: true, render: (r) => r.toDate },
                  { key: "unfilled", label: a.columns.unfilled, render: (r) => (r.unfilled ? <Badge tone="warning">{a.columns.unfilled}</Badge> : "—") },
                  { key: "overCapacity", label: a.columns.overCapacity, render: (r) => (r.overCapacity ? <Badge tone="warning">{a.columns.overCapacity}</Badge> : "—") },
                ]}
              />
            )}
            <h3 className="t-title">{a.assignmentsCreate}</h3>
            <div className="form">
              <Input id="ptm-asg-worker" label={a.fields.workerId} className="input mono" value={asgForm.workerId}
                onChange={(e) => setAsgForm({ ...asgForm, workerId: e.target.value })} />
              <Input id="ptm-asg-role" label={a.fields.roleDemand} className="input mono" value={asgForm.roleDemand}
                onChange={(e) => setAsgForm({ ...asgForm, roleDemand: e.target.value })} />
              <Input id="ptm-asg-cap" label={a.fields.capacityPercent} type="number" className="input mono" value={asgForm.capacityPercent}
                onChange={(e) => setAsgForm({ ...asgForm, capacityPercent: e.target.value })} />
              <Input id="ptm-asg-from" label={a.fields.fromDate} type="date" className="input mono" value={asgForm.fromDate}
                onChange={(e) => setAsgForm({ ...asgForm, fromDate: e.target.value })} />
              <Input id="ptm-asg-to" label={a.fields.toDate} type="date" className="input mono" value={asgForm.toDate}
                onChange={(e) => setAsgForm({ ...asgForm, toDate: e.target.value })} />
              <div>
                <Button loading={busy} disabled={busy} onClick={() => void submitAssignment()}>{a.submit}</Button>
              </div>
            </div>
          </section>

          <section className="card">
            <h2 className="t-title">{a.timeTitle}</h2>
            {entries !== null && entries.length === 0 ? <EmptyState title={a.timeEmpty} /> : (
              <Table
                caption={a.timeTitle}
                rows={entries ?? []}
                columns={[
                  { key: "id", label: a.columns.id, mono: true, render: (r) => r.id },
                  { key: "workerId", label: a.columns.worker, mono: true, render: (r) => r.workerId },
                  { key: "workDate", label: a.columns.workDate, mono: true, render: (r) => r.workDate },
                  { key: "enteredHours", label: a.columns.entered, mono: true, render: (r) => String(r.enteredHours) },
                  { key: "approvedHours", label: a.columns.approved, mono: true, render: (r) => (r.approvedHours === null ? "—" : String(r.approvedHours)) },
                  { key: "appliedRule", label: a.columns.rule, mono: true, render: (r) => r.appliedRule ?? "—" },
                  { key: "billable", label: a.columns.billable, render: (r) => yesNo(r.billable === true) },
                  { key: "timesheetId", label: a.columns.sheet, mono: true, render: (r) => r.timesheetId ?? "—" },
                  { key: "adjust", label: a.adjust, render: (r) => (
                    <Button small variant="secondary" onClick={() => { setAdjustEntry(r); setAdjustHours(String(r.enteredHours)); setModalError(null); }}>{a.adjust}</Button>
                  ) },
                ]}
              />
            )}
            <h3 className="t-title">{a.timeCreate}</h3>
            <div className="form">
              <Input id="ptm-ent-worker" label={a.fields.workerId} className="input mono" value={entryForm.workerId}
                onChange={(e) => setEntryForm({ ...entryForm, workerId: e.target.value })} />
              <Input id="ptm-ent-date" label={a.fields.workDate} type="date" className="input mono" value={entryForm.workDate}
                onChange={(e) => setEntryForm({ ...entryForm, workDate: e.target.value })} />
              <Input id="ptm-ent-hours" label={a.fields.hours} type="number" className="input mono" value={entryForm.hours}
                onChange={(e) => setEntryForm({ ...entryForm, hours: e.target.value })} />
              <Input id="ptm-ent-task" label={a.fields.taskId} className="input mono" value={entryForm.taskId}
                onChange={(e) => setEntryForm({ ...entryForm, taskId: e.target.value })} />
              <label className="field" htmlFor="ptm-ent-billable">
                <span>
                  <input id="ptm-ent-billable" type="checkbox" checked={entryForm.billable}
                    onChange={(e) => setEntryForm({ ...entryForm, billable: e.target.checked })} />
                  {" "}{a.fields.billable}
                </span>
              </label>
              <div>
                <Button loading={busy} disabled={busy} onClick={() => void submitEntry()}>{a.submit}</Button>
              </div>
            </div>
          </section>

          <section className="card">
            <h2 className="t-title">{a.sheetsTitle}</h2>
            {sheets !== null && sheets.length === 0 ? <EmptyState title={a.sheetsEmpty} /> : (
              <Table
                caption={a.sheetsTitle}
                rows={sheets ?? []}
                columns={[
                  { key: "id", label: a.columns.id, mono: true, render: (r) => r.id },
                  { key: "workerId", label: a.columns.worker, mono: true, render: (r) => r.workerId },
                  { key: "period", label: a.columns.period, mono: true, render: (r) => `${r.periodStart} → ${r.periodEnd}` },
                  { key: "status", label: a.columns.status, render: (r) => <Badge tone={sheetTone(r.status)}>{statusLabel(r.status)}</Badge> },
                  { key: "submittedBy", label: a.columns.submittedBy, mono: true, render: (r) => r.submittedBy ?? "—" },
                  { key: "approvedBy", label: a.columns.approvedBy, mono: true, render: (r) => r.approvedBy ?? "—" },
                  { key: "actions", label: a.actions, render: (r) => (
                    <span className="row-actions">
                      {r.status === "Draft" ? (
                        <Button small variant="secondary" onClick={() => { setSubmitSheet(r); setSubmitEntryIds(""); setModalError(null); }}>{a.submitSheet}</Button>
                      ) : null}
                      {r.status === "Submitted" && canApprove === true ? (
                        <>
                          <Button small onClick={() => { setApproveSheet(r); setAdjustRows([]); setModalError(null); }}>{a.approve}</Button>
                          <Button small variant="secondary" onClick={() => { setReturnSheet(r); setReturnReason(""); setModalError(null); }}>{a.return}</Button>
                        </>
                      ) : null}
                    </span>
                  ) },
                ]}
              />
            )}
            {approvedLines !== null && approvedLines.length > 0 ? (
              <div className="stack">
                <h3 className="t-title">{a.approvedLines}</h3>
                <ul>
                  {approvedLines.map((l) => (
                    <li key={l.entryId} className="mono">
                      {l.entryId} · {a.columns.entered}: {l.enteredHours} → {a.columns.approved}: {l.approvedHours}
                    </li>
                  ))}
                </ul>
              </div>
            ) : null}
            <h3 className="t-title">{a.sheetsCreate}</h3>
            <div className="form">
              <Input id="ptm-sht-worker" label={a.fields.workerId} className="input mono" value={sheetForm.workerId}
                onChange={(e) => setSheetForm({ ...sheetForm, workerId: e.target.value })} />
              <Input id="ptm-sht-start" label={a.fields.periodStart} type="date" className="input mono" value={sheetForm.periodStart}
                onChange={(e) => setSheetForm({ ...sheetForm, periodStart: e.target.value })} />
              <Input id="ptm-sht-end" label={a.fields.periodEnd} type="date" className="input mono" value={sheetForm.periodEnd}
                onChange={(e) => setSheetForm({ ...sheetForm, periodEnd: e.target.value })} />
              <div>
                <Button loading={busy} disabled={busy} onClick={() => void submitSheetCreate()}>{a.submit}</Button>
              </div>
            </div>
          </section>

          <section className="card">
            <h2 className="t-title">{a.expensesTitle}</h2>
            {expenses !== null && expenses.length === 0 ? <EmptyState title={a.expensesEmpty} /> : (
              <Table
                caption={a.expensesTitle}
                rows={expenses ?? []}
                columns={[
                  { key: "id", label: a.columns.id, mono: true, render: (r) => r.id },
                  { key: "category", label: a.columns.category, render: (r) => r.category },
                  { key: "expenseDate", label: a.columns.date, mono: true, render: (r) => r.expenseDate },
                  { key: "originalAmount", label: a.columns.original, mono: true, render: (r) => fmtMoney(r.originalAmount, locale, r.currency) },
                  { key: "functionalAmount", label: a.columns.functional, mono: true, render: (r) => fmtMoney(r.functionalAmount, locale, r.functionalCurrency) },
                  { key: "fxRateRef", label: a.columns.fxRate, mono: true, render: (r) => r.fxRateRef ?? "—" },
                  { key: "reimbursable", label: a.fields.reimbursable, render: (r) => yesNo(r.reimbursable) },
                  { key: "billable", label: a.columns.billable, render: (r) => yesNo(r.billable) },
                  { key: "attachmentRef", label: a.columns.attachment, mono: true, render: (r) => r.attachmentRef ?? "—" },
                  { key: "waiverReason", label: a.columns.waiver, render: (r) => r.waiverReason ?? "—" },
                ]}
              />
            )}
            <h3 className="t-title">{a.expensesCreate}</h3>
            <div className="form">
              <Input id="ptm-exp-cat" label={a.fields.category} value={expForm.category}
                onChange={(e) => setExpForm({ ...expForm, category: e.target.value })} />
              <Input id="ptm-exp-date" label={a.fields.expenseDate} type="date" className="input mono" value={expForm.expenseDate}
                onChange={(e) => setExpForm({ ...expForm, expenseDate: e.target.value })} />
              <Input id="ptm-exp-amount" label={a.fields.amount} type="number" className="input mono" value={expForm.amount}
                onChange={(e) => setExpForm({ ...expForm, amount: e.target.value })} />
              <Input id="ptm-exp-cur" label={a.fields.currency} className="input mono" value={expForm.currency}
                onChange={(e) => setExpForm({ ...expForm, currency: e.target.value })} />
              <Input id="ptm-exp-task" label={a.fields.taskId} className="input mono" value={expForm.taskId}
                onChange={(e) => setExpForm({ ...expForm, taskId: e.target.value })} />
              <Input id="ptm-exp-att" label={a.fields.attachmentRef} className="input mono" value={expForm.attachmentRef}
                onChange={(e) => setExpForm({ ...expForm, attachmentRef: e.target.value })} />
              <Input id="ptm-exp-waiver" label={a.fields.waiverReason} value={expForm.waiverReason}
                onChange={(e) => setExpForm({ ...expForm, waiverReason: e.target.value })} />
              <label className="field" htmlFor="ptm-exp-reimb">
                <span>
                  <input id="ptm-exp-reimb" type="checkbox" checked={expForm.reimbursable}
                    onChange={(e) => setExpForm({ ...expForm, reimbursable: e.target.checked })} />
                  {" "}{a.fields.reimbursable}
                </span>
              </label>
              <label className="field" htmlFor="ptm-exp-bill">
                <span>
                  <input id="ptm-exp-bill" type="checkbox" checked={expForm.billable}
                    onChange={(e) => setExpForm({ ...expForm, billable: e.target.checked })} />
                  {" "}{a.fields.billable}
                </span>
              </label>
              <div>
                <Button loading={busy} disabled={busy} onClick={() => void submitExpense()}>{a.submit}</Button>
              </div>
            </div>
          </section>
        </>
      ) : null}

      <Modal open={adjustEntry !== null} onClose={() => setAdjustEntry(null)} title={a.adjustTitle} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{a.confirmAdjust.replace("{id}", adjustEntry?.id ?? "—")}</p>
          <Input id="ptm-adj-hours" label={a.adjustEnteredHours} type="number" className="input mono" value={adjustHours}
            onChange={(e) => setAdjustHours(e.target.value)} />
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setAdjustEntry(null)}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy || !(Number(adjustHours) > 0)} onClick={() => void confirmAdjust()}>{a.adjust}</Button>
          </div>
        </div>
      </Modal>

      <Modal open={submitSheet !== null} onClose={() => setSubmitSheet(null)} title={a.submitSheetTitle} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{a.confirmSubmit.replace("{id}", submitSheet?.id ?? "—")}</p>
          <Input id="ptm-sub-entries" label={a.fields.entryIds} hint={a.entryIdsHint} className="input mono" value={submitEntryIds}
            onChange={(e) => setSubmitEntryIds(e.target.value)} />
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setSubmitSheet(null)}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy || parsedEntryIds.length === 0} onClick={() => void confirmSubmit()}>{a.submitSheet}</Button>
          </div>
        </div>
      </Modal>

      <Modal open={approveSheet !== null} onClose={() => setApproveSheet(null)} title={a.approveTitle} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{a.confirmApprove.replace("{id}", approveSheet?.id ?? "—")}</p>
          <p className="t-caption">{a.adjustments}</p>
          {adjustRows.map((r, i) => (
            <div className="row-actions" key={`adj-${i}`}>
              <Input id={`ptm-app-entry-${i}`} label={a.columns.entryId} className="input mono" value={r.entryId}
                onChange={(e) => setAdjustRows(adjustRows.map((x, j) => (j === i ? { ...x, entryId: e.target.value } : x)))} />
              <Input id={`ptm-app-hours-${i}`} label={a.adjustHours} type="number" className="input mono" value={r.hours}
                onChange={(e) => setAdjustRows(adjustRows.map((x, j) => (j === i ? { ...x, hours: e.target.value } : x)))} />
              <div>
                <Button small variant="secondary" onClick={() => setAdjustRows(adjustRows.filter((_, j) => j !== i))}>{a.removeAdjustment}</Button>
              </div>
            </div>
          ))}
          <div>
            <Button small variant="secondary" onClick={() => setAdjustRows([...adjustRows, { entryId: "", hours: "" }])}>{a.addAdjustment}</Button>
          </div>
          {modalError ? <p className="banner" role="alert">{modalError}</p> : null}
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setApproveSheet(null)}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy} onClick={() => void confirmApprove()}>{a.approve}</Button>
          </div>
        </div>
      </Modal>

      <Modal open={returnSheet !== null} onClose={() => setReturnSheet(null)} title={a.returnTitle} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{a.confirmReturn.replace("{id}", returnSheet?.id ?? "—")}</p>
          <Input id="ptm-ret-reason" label={a.returnReason} value={returnReason}
            onChange={(e) => setReturnReason(e.target.value)} />
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setReturnSheet(null)}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy || !returnReason.trim()} onClick={() => void confirmReturn()}>{a.return}</Button>
          </div>
        </div>
      </Modal>
    </div>
  );
}
