"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  fetchProjects, createProject, addProjectTask, completeProjectTask,
  transitionProject, closeProject, fetchProjectWaiver, grantProjectWaiver,
  reopenProject, type Project, type ProjectWaiver,
} from "@/lib/services/assets";
import { fmtDate, fmtMoney } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import { hasPermission, usePermissions } from "@/hooks/usePermissions";
import {
  Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Select, Table,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";
type Pending = "transition" | "close" | "waiver" | "reopen" | null;

// ASSETS-deep P4 (brief row 7): project list + lifecycle panel. Approve-class affordances
// (close request, waiver grant, reopen) render only when canApprove === true — hidden while
// permissions load, never merely disabled (review-mandated gating). Every consequential
// action confirms through a Modal naming the exact project id (ERP-NEXTJS-020).
export default function AssetProjectsPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const a = t.assets.projects;
  const { token, ready } = useAuth(locale);
  const permissions = usePermissions(token);
  const canApprove = hasPermission(permissions, "projects:approve");

  const [projects, setProjects] = useState<Project[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [filter, setFilter] = useState("all");

  const [form, setForm] = useState({ name: "", budget: "", managerId: "", customerId: "" });
  const [creating, setCreating] = useState(false);

  const [selected, setSelected] = useState<string | null>(null);
  const [waiver, setWaiver] = useState<ProjectWaiver | null>(null);
  const [busy, setBusy] = useState(false);
  const [taskForm, setTaskForm] = useState({ name: "", hours: "" });
  const [doneForm, setDoneForm] = useState({ taskId: "", hoursActual: "" });
  const [transitionTo, setTransitionTo] = useState("Active");
  const [pending, setPending] = useState<Pending>(null);
  const [waiverForm, setWaiverForm] = useState({ reason: "", expiresAt: "" });
  const [reopenReason, setReopenReason] = useState("");

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const res = await fetchProjects(token, filter === "all" ? undefined : filter);
    if (res.ok) {
      setProjects(res.data);
      setPhase("success");
    } else {
      setProjects(null);
      setPhase("error");
    }
  }, [token, filter]);
  useEffect(() => { void load(); }, [load]);

  // In-place list sync after mutations — load() would flash the whole page back to skeleton.
  const refreshList = useCallback(async () => {
    if (!token) return;
    const res = await fetchProjects(token, filter === "all" ? undefined : filter);
    if (res.ok) setProjects(res.data);
  }, [token, filter]);

  const openProject = useCallback(async (id: string) => {
    if (!token) return;
    setSelected(id);
    setWaiver(null);
    const res = await fetchProjectWaiver(token, id);
    if (res.ok) setWaiver(res.data);
  }, [token]);

  const refreshWaiver = useCallback(async () => {
    if (!token || !selected) return;
    const res = await fetchProjectWaiver(token, selected);
    if (res.ok) setWaiver(res.data);
  }, [token, selected]);

  function fail(res: { code: string; message: string }) {
    setBanner(res.code === "NETWORK" ? t.common.networkError : `${a.actionFailed}: ${res.message}`);
  }

  async function submitCreate() {
    if (!token) return;
    setBanner(null);
    const budget = Number(form.budget);
    if (!form.name.trim() || !form.managerId.trim() || form.budget === "" || !Number.isFinite(budget) || budget < 0) {
      setBanner(`${a.actionFailed}: ${a.fields.name} · ${a.fields.budget} · ${a.fields.managerId}`);
      return;
    }
    setCreating(true);
    const res = await createProject(token, {
      name: form.name.trim(),
      budget,
      managerId: form.managerId.trim(),
      ...(form.customerId.trim() ? { customerId: form.customerId.trim() } : {}),
    }, `PRJ-${crypto.randomUUID()}`);
    setCreating(false);
    if (!res.ok) { fail(res); return; }
    setForm({ name: "", budget: "", managerId: "", customerId: "" });
    await refreshList();
  }

  async function submitAddTask() {
    if (!token || !selected) return;
    setBanner(null);
    const hours = Number(taskForm.hours);
    if (!taskForm.name.trim() || taskForm.hours === "" || !Number.isFinite(hours) || hours <= 0) {
      setBanner(`${a.actionFailed}: ${a.taskName} · ${a.taskHours}`);
      return;
    }
    setBusy(true);
    const res = await addProjectTask(token, selected, { name: taskForm.name.trim(), hoursEstimate: hours }, `TSK-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    setTaskForm({ name: "", hours: "" });
    await refreshList();
  }

  async function submitCompleteTask() {
    if (!token || !selected) return;
    setBanner(null);
    const hours = Number(doneForm.hoursActual);
    if (!doneForm.taskId.trim() || doneForm.hoursActual === "" || !Number.isFinite(hours) || hours < 0) {
      setBanner(`${a.actionFailed}: ${a.taskId} · ${a.taskHoursActual}`);
      return;
    }
    setBusy(true);
    const res = await completeProjectTask(token, selected, doneForm.taskId.trim(), hours);
    setBusy(false);
    if (!res.ok) { fail(res); return; }
    setDoneForm({ taskId: "", hoursActual: "" });
    await refreshList();
  }

  async function runPending() {
    if (!token || !selected || pending === null) return;
    setBusy(true);
    if (pending === "waiver") {
      const res = await grantProjectWaiver(token, selected, { reason: waiverForm.reason.trim(), expiresAt: waiverForm.expiresAt }, `WVR-${crypto.randomUUID()}`);
      setBusy(false);
      setPending(null);
      if (!res.ok) { fail(res); return; }
      setWaiverForm({ reason: "", expiresAt: "" });
      setWaiver(res.data);
      await refreshList();
      return;
    }
    if (pending === "reopen") {
      const res = await reopenProject(token, selected, reopenReason.trim());
      setBusy(false);
      setPending(null);
      if (!res.ok) { fail(res); return; }
      setReopenReason("");
      await Promise.all([refreshList(), refreshWaiver()]);
      return;
    }
    const res = pending === "transition"
      ? await transitionProject(token, selected, transitionTo)
      : await closeProject(token, selected);
    setBusy(false);
    setPending(null);
    if (!res.ok) { fail(res); return; }
    await Promise.all([refreshList(), refreshWaiver()]);
  }

  const statusLabel = (s: string) => (a.status as Record<string, string>)[s] ?? s;
  const projectTone = (s: string): "muted" | "warning" | "success" =>
    s === "Active" || s === "Completed" ? "success" : s === "OnHold" ? "warning" : "muted";
  const transitionOptions = (["Planned", "Active", "OnHold", "Completed"] as const)
    .map((v) => ({ value: v, label: statusLabel(v) }));
  const pendingCopy: Record<Exclude<Pending, null>, { label: string; confirm: string }> = {
    transition: { label: a.transition, confirm: a.confirmTransition },
    close: { label: a.close, confirm: a.confirmClose },
    waiver: { label: a.grantWaiver, confirm: a.confirmWaiver },
    reopen: { label: a.reopen, confirm: a.confirmReopen },
  };
  const meta = pending !== null ? pendingCopy[pending] : null;
  const canConfirm = pending === "waiver"
    ? Boolean(waiverForm.reason.trim() && waiverForm.expiresAt)
    : pending === "reopen"
      ? Boolean(reopenReason.trim())
      : true;
  const project = projects?.find((p) => p.id === selected) ?? null;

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
          <Input id="prj-name" label={a.fields.name} value={form.name}
            onChange={(e) => setForm({ ...form, name: e.target.value })} />
          <Input id="prj-budget" label={a.fields.budget} type="number" min={0} step="0.01" className="input mono" value={form.budget}
            onChange={(e) => setForm({ ...form, budget: e.target.value })} />
          <Input id="prj-manager" label={a.fields.managerId} className="input mono" value={form.managerId}
            onChange={(e) => setForm({ ...form, managerId: e.target.value })} />
          <Input id="prj-customer" label={a.fields.customerId} className="input mono" value={form.customerId}
            onChange={(e) => setForm({ ...form, customerId: e.target.value })} />
          <div>
            <Button loading={creating} disabled={creating} onClick={() => void submitCreate()}>{a.submit}</Button>
          </div>
        </div>
      </section>

      <section className="card">
        <div className="form">
          <Select id="prj-filter" label={a.filterLabel} value={filter}
            options={[{ value: "all", label: a.filterAll }, ...Object.entries(a.status).map(([v, l]) => ({ value: v, label: l }))]}
            onChange={(e) => setFilter(e.target.value)} />
        </div>
        {projects !== null && projects.length === 0 ? (
          <EmptyState title={a.empty} />
        ) : (
          <Table
            caption={a.title}
            rows={projects ?? []}
            columns={[
              { key: "id", label: a.columns.id, mono: true, render: (p) => p.id },
              { key: "name", label: a.columns.name, render: (p) => p.name },
              { key: "status", label: a.columns.status, render: (p) => <Badge tone={projectTone(p.status)}>{statusLabel(p.status)}</Badge> },
              { key: "budget", label: a.columns.budget, mono: true, render: (p) => fmtMoney(p.budget, locale, "BDT") },
              { key: "manager", label: a.columns.manager, mono: true, render: (p) => p.managerId },
              { key: "open", label: a.columns.open, render: (p) => (
                <Button small variant="secondary" onClick={() => void openProject(p.id)}>{a.columns.open}</Button>
              ) },
            ]}
          />
        )}
      </section>

      {selected !== null ? (
        <section className="card">
          <h2 className="t-title"><span className="mono">{selected}</span></h2>
          {project ? (
            <p className="t-caption">{a.columns.status}: <Badge tone={projectTone(project.status)}>{statusLabel(project.status)}</Badge></p>
          ) : null}

          <h3 className="t-title">{a.tasksTitle}</h3>
          <div className="form">
            <Input id="prj-task-name" label={a.taskName} value={taskForm.name}
              onChange={(e) => setTaskForm({ ...taskForm, name: e.target.value })} />
            <Input id="prj-task-hours" label={a.taskHours} type="number" min={0} step="0.01" className="input mono" value={taskForm.hours}
              onChange={(e) => setTaskForm({ ...taskForm, hours: e.target.value })} />
            <div>
              <Button loading={busy} disabled={busy} onClick={() => void submitAddTask()}>{a.addTask}</Button>
            </div>
          </div>
          <div className="form">
            <Input id="prj-task-id" label={a.taskId} className="input mono" value={doneForm.taskId}
              onChange={(e) => setDoneForm({ ...doneForm, taskId: e.target.value })} />
            <Input id="prj-task-actual" label={a.taskHoursActual} type="number" min={0} step="0.01" className="input mono" value={doneForm.hoursActual}
              onChange={(e) => setDoneForm({ ...doneForm, hoursActual: e.target.value })} />
            <div>
              <Button loading={busy} disabled={busy} onClick={() => void submitCompleteTask()}>{a.completeTask}</Button>
            </div>
          </div>

          <h3 className="t-title">{a.transition}</h3>
          <div className="form">
            <Select id="prj-transition" label={a.transitionTo} value={transitionTo} options={transitionOptions}
              onChange={(e) => setTransitionTo(e.target.value)} />
            <div>
              <Button loading={busy} disabled={busy || project?.status === "Closed"}
                onClick={() => setPending("transition")}>{a.transition}</Button>
            </div>
          </div>

          <h3 className="t-title">{a.waiverTitle}</h3>
          {waiver === null ? (
            <p className="t-caption">{a.waiverNone}</p>
          ) : (
            <div className="form">
              <span>{a.waiverReason}: <strong>{waiver.reason}</strong></span>
              <span>{a.waiverGrantedBy}: <span className="mono">{waiver.grantedBy}</span></span>
              <span>{a.waiverExpiresAt}: <span className="mono">{fmtDate(waiver.expiresAt, locale)}</span></span>
            </div>
          )}

          <div className="row-actions">
            {canApprove === true && project?.status !== "Closed" ? (
              <Button onClick={() => setPending("close")}>{a.close}</Button>
            ) : null}
            {canApprove === true ? (
              <Button variant="secondary" onClick={() => { setWaiverForm({ reason: "", expiresAt: "" }); setPending("waiver"); }}>{a.grantWaiver}</Button>
            ) : null}
            {canApprove === true && project?.status === "Closed" ? (
              <Button variant="secondary" onClick={() => { setReopenReason(""); setPending("reopen"); }}>{a.reopen}</Button>
            ) : null}
          </div>
        </section>
      ) : null}

      <Modal open={meta !== null} onClose={() => setPending(null)} title={meta?.label ?? ""} closeLabel={t.common.cancel} busy={busy}>
        <div className="stack">
          <p>{meta?.confirm}</p>
          <p className="mono">
            {selected}
            {pending === "waiver" ? ` · ${a.waiverExpiresAt}: ${waiverForm.expiresAt || "—"}` : ""}
          </p>
          {pending === "waiver" ? (
            <>
              <Input id="prj-wvr-reason" label={a.waiverReason} value={waiverForm.reason}
                onChange={(e) => setWaiverForm({ ...waiverForm, reason: e.target.value })} />
              <Input id="prj-wvr-exp" label={a.waiverExpiresAt} type="datetime-local" className="input mono" value={waiverForm.expiresAt}
                onChange={(e) => setWaiverForm({ ...waiverForm, expiresAt: e.target.value })} />
            </>
          ) : null}
          {pending === "reopen" ? (
            <Input id="prj-rpn-reason" label={a.reopenReason} value={reopenReason}
              onChange={(e) => setReopenReason(e.target.value)} />
          ) : null}
          <div className="row-actions">
            <Button variant="secondary" onClick={() => setPending(null)}>{t.common.cancel}</Button>
            <Button loading={busy} disabled={busy || !canConfirm} onClick={() => void runPending()}>{meta?.label}</Button>
          </div>
        </div>
      </Modal>
    </div>
  );
}
