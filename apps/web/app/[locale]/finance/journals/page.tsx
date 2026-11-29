"use client";

import { Fragment, useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import { fetchJournals, reverseJournal, type Journal } from "@/lib/services/api";
import {
  fetchRecurringTemplates,
  createJournal,
  approveJournal,
  createRecurringTemplate,
  approveRecurringTemplate,
  generateRecurring,
  type JournalLineInputRow,
  type RecurringTemplateRow,
  type GenerationResult,
} from "@/lib/services/finance";
import { fmtDate, fmtMoney } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import {
  Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Table, Tabs, statusTone,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";
type LineRow = { accountCode: string; accountName: string; debit: string; credit: string };

function fill(template: string, values: Record<string, string>): string {
  return Object.entries(values).reduce(
    (acc, [key, value]) => acc.replaceAll(`{${key}}`, value), template);
}

function parseLines(lines: LineRow[]): JournalLineInputRow[] {
  return lines
    .filter((l) => l.accountCode.trim() !== "")
    .map((l) => ({
      accountCode: l.accountCode.trim(),
      accountName: l.accountName.trim(),
      debit: l.debit === "" ? 0 : Number(l.debit),
      credit: l.credit === "" ? 0 : Number(l.credit),
    }));
}

// shared line editor for the entry form and the recurring-template form (module level so the
// sections do not remount and drop focus on every keystroke — P1 lesson). `idScope` keeps DOM
// ids unique between the two forms on one page (click-through F10).
function LinesEditor({ lines, onChange, f, idScope }: {
  lines: LineRow[];
  onChange: (lines: LineRow[]) => void;
  f: ReturnType<typeof getDictionary>["fin"]["journalsExt"];
  idScope: string;
}) {
  return (
    <div className="stack">
      <h3 className="t-caption">{f.linesTitle}</h3>
      <div className="table-scroll">
        <table className="table">
          <thead>
            <tr>
              <th scope="col">{f.lineColumns.account}</th>
              <th scope="col">{f.lineColumns.name}</th>
              <th scope="col">{f.lineColumns.debit}</th>
              <th scope="col">{f.lineColumns.credit}</th>
              <th scope="col"><span className="visually-hidden">{f.removeLine}</span></th>
            </tr>
          </thead>
          <tbody>
            {lines.map((l, idx) => (
              <tr key={idx}>
                <td data-label={f.lineColumns.account}>
                  <Input id={`${idScope}-line-account-${idx}`} label={f.lineColumns.account} className="input mono"
                    value={l.accountCode}
                    onChange={(e) => onChange(lines.map((x, i) => (i === idx ? { ...x, accountCode: e.target.value.toUpperCase() } : x)))} />
                </td>
                <td data-label={f.lineColumns.name}>
                  <Input id={`${idScope}-line-name-${idx}`} label={f.lineColumns.name}
                    value={l.accountName}
                    onChange={(e) => onChange(lines.map((x, i) => (i === idx ? { ...x, accountName: e.target.value } : x)))} />
                </td>
                <td data-label={f.lineColumns.debit}>
                  <Input id={`${idScope}-line-debit-${idx}`} label={f.lineColumns.debit} className="input mono" type="number" min="0" step="0.01"
                    value={l.debit}
                    onChange={(e) => onChange(lines.map((x, i) => (i === idx ? { ...x, debit: e.target.value } : x)))} />
                </td>
                <td data-label={f.lineColumns.credit}>
                  <Input id={`${idScope}-line-credit-${idx}`} label={f.lineColumns.credit} className="input mono" type="number" min="0" step="0.01"
                    value={l.credit}
                    onChange={(e) => onChange(lines.map((x, i) => (i === idx ? { ...x, credit: e.target.value } : x)))} />
                </td>
                <td data-label="">
                  <Button small variant="secondary" onClick={() => onChange(lines.filter((_, i) => i !== idx))}>
                    {f.removeLine}
                  </Button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <div>
        <Button small variant="secondary" onClick={() => onChange([...lines, { accountCode: "", accountName: "", debit: "", credit: "" }])}>
          {f.addLine}
        </Button>
      </div>
    </div>
  );
}

// the LANDED list + reverse surface — kept intact, now inside the first tab
function JournalListSection({ journals, locale, t, busyId, expandedId, setExpandedId, reverse }: {
  journals: Journal[];
  locale: Locale;
  t: ReturnType<typeof getDictionary>;
  busyId: string | null;
  expandedId: string | null;
  setExpandedId: (id: string | null) => void;
  reverse: (j: Journal) => Promise<void>;
}) {
  const tJ = t.journals;
  // F7: reverse confirms through the app Modal (ids + body copy), never a bare window.confirm
  const [confirming, setConfirming] = useState<Journal | null>(null);
  return (
    <section className="card">
      {journals.length === 0 ? (
        <EmptyState title={tJ.empty} />
      ) : (
        <div className="table-scroll">
          <table className="table">
            <thead>
              <tr>
                <th scope="col">{tJ.id}</th>
                <th scope="col">{tJ.memo}</th>
                <th scope="col">{tJ.status}</th>
                <th scope="col">{tJ.created}</th>
                <th scope="col">{tJ.actions}</th>
              </tr>
            </thead>
            <tbody>
              {journals.map((j) => (
                <Fragment key={j.id}>
                  <tr>
                    <td data-label={tJ.id} className="mono">{j.id}</td>
                    <td data-label={tJ.memo}>{j.memo}</td>
                    <td data-label={tJ.status}><Badge tone={statusTone(j.status)}>{statusLabel(t, j.status)}</Badge></td>
                    <td data-label={tJ.created}><span className="t-caption">{fmtDate(j.createdAt, locale)}</span></td>
                    <td data-label={tJ.actions}>
                      <div className="row-actions">
                        <Button small variant="secondary" aria-expanded={expandedId === j.id}
                          onClick={() => setExpandedId(expandedId === j.id ? null : j.id)}>
                          {expandedId === j.id ? tJ.hideLines : tJ.showLines}
                        </Button>
                        {j.status === "Posted" ? (
                          <Button small loading={busyId === j.id} disabled={busyId !== null}
                            onClick={() => setConfirming(j)}>
                            {tJ.reverse}
                          </Button>
                        ) : null}
                      </div>
                    </td>
                  </tr>
                  {expandedId === j.id ? (
                    <tr className="sub-row">
                      <td colSpan={5}>
                        <table className="table table--lines">
                          <thead>
                            <tr>
                              <th scope="col">{tJ.line.account}</th>
                              <th scope="col">{tJ.line.name}</th>
                              <th scope="col">{tJ.line.debit}</th>
                              <th scope="col">{tJ.line.credit}</th>
                            </tr>
                          </thead>
                          <tbody>
                            {j.lines.map((ln, idx) => (
                              <tr key={idx}>
                                <td data-label={tJ.line.account} className="mono">{ln.accountCode}</td>
                                <td data-label={tJ.line.name}>{ln.accountName}</td>
                                <td data-label={tJ.line.debit} className="mono">{fmtMoney(ln.debit, locale, "BDT")}</td>
                                <td data-label={tJ.line.credit} className="mono">{fmtMoney(ln.credit, locale, "BDT")}</td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </td>
                    </tr>
                  ) : null}
                </Fragment>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <Modal open={confirming !== null} onClose={() => setConfirming(null)} closeLabel={t.common.cancel}
        busy={busyId !== null} title={tJ.confirmReverse}>
        <p>{confirming ? fill(tJ.reverseBody, { id: confirming.id }) : ""}</p>
        <div>
          <Button loading={busyId !== null} disabled={busyId !== null}
            onClick={() => { const target = confirming; setConfirming(null); if (target) void reverse(target); }}>
            {tJ.reverse}
          </Button>
        </div>
      </Modal>
    </section>
  );
}

function statusLabel(t: ReturnType<typeof getDictionary>, s: string): string {
  const labels = t.common.status as Record<string, string>;
  return labels[s] ?? s;
}

// P4 journals UI extension — entry form: balanced client-side, the server re-checks everything
function EntrySection({ token, t, onDone }: {
  token: string;
  t: ReturnType<typeof getDictionary>;
  onDone: () => Promise<void>;
}) {
  const f = t.fin.journalsExt;
  const [memo, setMemo] = useState("");
  const [date, setDate] = useState("");
  const [lines, setLines] = useState<LineRow[]>([
    { accountCode: "", accountName: "", debit: "", credit: "" },
    { accountCode: "", accountName: "", debit: "", credit: "" },
  ]);
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const debits = lines.reduce((a, l) => a + (l.debit === "" ? 0 : Number(l.debit) || 0), 0);
  const credits = lines.reduce((a, l) => a + (l.credit === "" ? 0 : Number(l.credit) || 0), 0);
  const balanced = debits > 0 && Math.abs(debits - credits) < 0.005;

  async function submit() {
    setFormError(null);
    const parsed = parseLines(lines);
    if (!memo.trim() || parsed.length === 0) { setFormError(f.entryInvalid); return; }
    if (!balanced) { setFormError(fill(f.balancedBad, { debits: debits.toFixed(2), credits: credits.toFixed(2) })); return; }
    setBusy(true);
    const res = await createJournal(token, {
      memo: memo.trim(),
      lines: parsed,
      ...(date.trim() === "" ? {} : { date: date.trim() }),
    });
    setBusy(false);
    if (!res.ok) { setFormError(`${f.actionFailed}: ${res.message}`); return; }
    setMemo("");
    setDate("");
    setLines([
      { accountCode: "", accountName: "", debit: "", credit: "" },
      { accountCode: "", accountName: "", debit: "", credit: "" },
    ]);
    await onDone();
  }

  return (
    <section className="card">
      <h2 className="t-title">{f.entryTitle}</h2>
      <div className="form">
        <Input id="entry-memo" label={f.memoLabel} value={memo} onChange={(e) => setMemo(e.target.value)} />
        <Input id="entry-date" label={f.dateLabel} className="input mono" type="date" value={date}
          onChange={(e) => setDate(e.target.value)} />
      </div>
      <LinesEditor lines={lines} onChange={setLines} f={f} idScope="entry" />
      <p className="t-caption" aria-live="polite">
        {balanced ? f.balancedOk : fill(f.balancedBad, { debits: debits.toFixed(2), credits: credits.toFixed(2) })}
      </p>
      {formError ? <p className="banner" role="alert">{formError}</p> : null}
      <div>
        <Button loading={busy} disabled={busy || !balanced} onClick={() => void submit()}>{f.submit}</Button>
      </div>
    </section>
  );
}

// P4 journals UI extension — the approval queue over Pending journals
function ApprovalsSection({ journals, token, locale, t, onDone }: {
  journals: Journal[];
  token: string;
  locale: Locale;
  t: ReturnType<typeof getDictionary>;
  onDone: () => Promise<void>;
}) {
  const f = t.fin.journalsExt;
  const pending = journals.filter((j) => j.status === "Pending");
  const [confirm, setConfirm] = useState<Journal | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function approve() {
    if (!confirm) return;
    setBusy(true);
    const res = await approveJournal(token, confirm.id);
    setBusy(false);
    if (!res.ok) { setError(`${f.actionFailed}: ${res.message}`); setConfirm(null); return; }
    setConfirm(null);
    await onDone();
  }

  return (
    <section className="card">
      <h2 className="t-title">{f.approvalsTitle}</h2>
      <p className="t-caption">{f.approvalsHint}</p>
      {error ? <p className="banner" role="alert">{error}</p> : null}
      {pending.length === 0 ? (
        <EmptyState title={f.emptyApprovals} />
      ) : (
        <Table
          caption={f.approvalsTitle}
          rows={pending}
          columns={[
            { key: "id", label: t.journals.id, mono: true, render: (j) => j.id },
            { key: "memo", label: t.journals.memo, render: (j) => j.memo },
            { key: "lines", label: t.journals.showLines, mono: true, render: (j) => String(j.lines.length) },
            { key: "created", label: t.journals.created, render: (j) => (
              <span className="t-caption">{fmtDate(j.createdAt, locale)}</span>
            ) },
            { key: "actions", label: t.journals.actions, render: (j) => (
              <Button small onClick={() => setConfirm(j)}>{f.approveAction}</Button>
            ) },
          ]}
        />
      )}
      <Modal open={confirm !== null} onClose={() => setConfirm(null)} closeLabel={t.common.cancel} busy={busy}
        title={f.approveTitle}>
        <p>{confirm ? fill(f.approveBody, {
          id: confirm.id, lines: String(confirm.lines.length), total: confirm.lines.reduce((a, l) => a + l.debit, 0).toFixed(2),
        }) : ""}</p>
        <div>
          <Button loading={busy} disabled={busy} onClick={() => void approve()}>{f.approveAction}</Button>
        </div>
      </Modal>
    </section>
  );
}

// P4 journals UI extension — recurring templates (012): draft, approve, generate
function RecurringSection({ token, t, onDone }: {
  token: string;
  t: ReturnType<typeof getDictionary>;
  onDone: () => Promise<void>;
}) {
  const f = t.fin.journalsExt;
  const [templates, setTemplates] = useState<RecurringTemplateRow[] | null>(null);
  const [loadFailed, setLoadFailed] = useState(false);
  const [form, setForm] = useState({ name: "", memo: "", startPeriod: "" });
  const [lines, setLines] = useState<LineRow[]>([
    { accountCode: "", accountName: "", debit: "", credit: "" },
    { accountCode: "", accountName: "", debit: "", credit: "" },
  ]);
  const [formError, setFormError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [approveConfirm, setApproveConfirm] = useState<RecurringTemplateRow | null>(null);
  const [generateTarget, setGenerateTarget] = useState<RecurringTemplateRow | null>(null);
  const [periods, setPeriods] = useState("");
  const [result, setResult] = useState<GenerationResult | null>(null);
  const [confirmBusy, setConfirmBusy] = useState(false);

  const debits = lines.reduce((a, l) => a + (l.debit === "" ? 0 : Number(l.debit) || 0), 0);
  const credits = lines.reduce((a, l) => a + (l.credit === "" ? 0 : Number(l.credit) || 0), 0);
  const balanced = debits > 0 && Math.abs(debits - credits) < 0.005;

  const load = useCallback(async () => {
    const res = await fetchRecurringTemplates(token);
    if (res.ok) { setTemplates(res.data); setLoadFailed(false); }
    else { setTemplates(null); setLoadFailed(true); }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  async function submitTemplate() {
    setFormError(null);
    const parsed = parseLines(lines);
    const periodOk = /^\d{4}-\d{2}$/.test(form.startPeriod.trim());
    if (!form.name.trim() || !form.memo.trim() || !periodOk || parsed.length === 0 || !balanced) {
      setFormError(f.templateInvalid);
      return;
    }
    setBusy(true);
    const res = await createRecurringTemplate(token, {
      name: form.name.trim(),
      memo: form.memo.trim(),
      startPeriod: form.startPeriod.trim(),
      lines: parsed,
    });
    setBusy(false);
    if (!res.ok) { setFormError(`${f.actionFailed}: ${res.message}`); return; }
    setForm({ name: "", memo: "", startPeriod: "" });
    await load();
  }

  async function runApprove() {
    if (!approveConfirm) return;
    setConfirmBusy(true);
    const res = await approveRecurringTemplate(token, approveConfirm.id);
    setConfirmBusy(false);
    if (!res.ok) { setFormError(`${f.actionFailed}: ${res.message}`); setApproveConfirm(null); return; }
    setApproveConfirm(null);
    await load();
  }

  async function runGenerate() {
    if (!generateTarget) return;
    const keys = periods.split(",").map((p) => p.trim()).filter(Boolean);
    if (keys.length === 0) { setFormError(f.generateNeeds); return; }
    setConfirmBusy(true);
    const res = await generateRecurring(token, generateTarget.id, keys);
    setConfirmBusy(false);
    if (!res.ok) { setFormError(`${f.actionFailed}: ${res.message}`); return; }
    setResult(res.data);
    setGenerateTarget(null);
    setPeriods("");
    await load();
  }

  return (
    <div className="stack">
      <section className="card">
        <h2 className="t-title">{f.templatesTitle}</h2>
        {loadFailed ? (
          <ErrorState message={f.actionFailed} retryLabel={t.common.retry} onRetry={() => void load()} />
        ) : templates !== null && templates.length === 0 ? (
          <EmptyState title={f.emptyTemplates} />
        ) : (
          <Table
            caption={f.templatesTitle}
            rows={templates ?? []}
            columns={[
              { key: "id", label: f.templateColumns.id, mono: true, render: (r) => r.id },
              { key: "name", label: f.templateColumns.name, render: (r) => r.name },
              { key: "startPeriod", label: f.templateColumns.start, mono: true, render: (r) => r.startPeriod },
              { key: "version", label: f.templateColumns.version, mono: true, render: (r) => `V${r.version}` },
              { key: "status", label: f.templateColumns.status, render: (r) => (
                <Badge tone={r.status === "Approved" ? "success" : "muted"}>{statusLabel(t, r.status)}</Badge>
              ) },
              { key: "actions", label: f.templateColumns.actions, render: (r) => (
                <div className="row-actions">
                  {r.status === "Draft" ? (
                    <Button small variant="secondary" onClick={() => setApproveConfirm(r)}>{f.approveAction}</Button>
                  ) : (
                    <Button small onClick={() => { setGenerateTarget(r); setResult(null); setFormError(null); }}>{f.generateAction}</Button>
                  )}
                </div>
              ) },
            ]}
          />
        )}
      </section>
      <section className="card">
        <h2 className="t-title">{f.templateTitle}</h2>
        <div className="form">
          <Input id="rjt-name" label={f.nameLabel} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} />
          <Input id="rjt-memo" label={f.templateMemoLabel} value={form.memo} onChange={(e) => setForm({ ...form, memo: e.target.value })} />
          <Input id="rjt-start" label={f.startLabel} className="input mono" value={form.startPeriod}
            onChange={(e) => setForm({ ...form, startPeriod: e.target.value })} />
        </div>
        <LinesEditor lines={lines} onChange={setLines} f={f} idScope="rjt" />
        <p className="t-caption" aria-live="polite">
          {balanced ? f.balancedOk : fill(f.balancedBad, { debits: debits.toFixed(2), credits: credits.toFixed(2) })}
        </p>
        {formError ? <p className="banner" role="alert">{formError}</p> : null}
        <div>
          <Button loading={busy} disabled={busy} onClick={() => void submitTemplate()}>{f.templateAction}</Button>
        </div>
      </section>
      {result ? (
        <section className="card">
          <h2 className="t-title">{f.generateTitle}</h2>
          <Table
            caption={f.generateTitle}
            rows={result.generations}
            columns={[
              { key: "periodKey", label: f.periodsLabel, mono: true, render: (g) => g.periodKey },
              { key: "status", label: f.templateColumns.status, render: (g) => (
                <Badge tone={g.status === "Generated" ? "success" : "danger"}>
                  {g.status === "Generated" ? statusLabel(t, "Pending") : f.heldBadge}
                </Badge>
              ) },
              { key: "journalId", label: t.journals.id, mono: true, render: (g) => g.journalId ?? "—" },
              { key: "note", label: "", render: (g) => g.note ?? "" },
            ]}
          />
        </section>
      ) : null}
      <Modal open={approveConfirm !== null} onClose={() => setApproveConfirm(null)} closeLabel={t.common.cancel}
        busy={confirmBusy} title={f.approveTitle}>
        <p>{approveConfirm ? fill(f.templateBody, { name: approveConfirm.name, start: approveConfirm.startPeriod }) : ""}</p>
        <div>
          <Button loading={confirmBusy} disabled={confirmBusy} onClick={() => void runApprove()}>{f.approveAction}</Button>
        </div>
      </Modal>
      <Modal open={generateTarget !== null} onClose={() => setGenerateTarget(null)} closeLabel={t.common.cancel}
        busy={confirmBusy} title={f.generateTitle}>
        <p>{generateTarget ? fill(f.generateBody, { id: generateTarget.id }) : ""}</p>
        <Input id="rjt-periods" label={f.periodsLabel} className="input mono" value={periods}
          onChange={(e) => setPeriods(e.target.value)} />
        {formError ? <p className="banner" role="alert">{formError}</p> : null}
        <div>
          <Button loading={confirmBusy} disabled={confirmBusy} onClick={() => void runGenerate()}>{f.generateAction}</Button>
        </div>
      </Modal>
    </div>
  );
}

// the page: the landed list/reverse tab, plus the P4 entry form, approval queue and
// recurring-template tabs (existing journals.* dict keys untouched)
export default function JournalsPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const x = t.fin.journalsExt;
  const { token, ready } = useAuth(locale);
  const [journals, setJournals] = useState<Journal[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [tab, setTab] = useState("list");
  const [expandedId, setExpandedId] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const res = await fetchJournals(token);
    if (res.ok) {
      setJournals(res.data);
      setPhase("success");
    } else {
      setJournals(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  async function reverse(j: Journal) {
    if (!token) return;
    setBusyId(j.id);
    setActionError(null);
    const res = await reverseJournal(token, j.id);
    setBusyId(null);
    if (!res.ok) {
      setActionError(res.code === "NETWORK" ? t.common.networkError : `${t.journals.actionFailed}: ${res.message}`);
      return;
    }
    // finding 13: state change alone is not success feedback — name the reversal journal
    setActionError(t.journals.reversed.replace("{id}", j.id).replace("{reversal}", res.data.id));
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} />;
  if (phase === "error") return <ErrorState message={t.journals.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  const tabs = [
    {
      id: "list",
      label: x.tabs.list,
      content: journals === null ? null : (
        <JournalListSection
          journals={journals}
          locale={locale}
          t={t}
          busyId={busyId}
          expandedId={expandedId}
          setExpandedId={setExpandedId}
          reverse={reverse}
        />
      ),
    },
    { id: "entry", label: x.tabs.entry, content: token ? <EntrySection token={token} t={t} onDone={load} /> : null },
    {
      id: "approvals",
      label: x.tabs.approvals,
      content: token && journals !== null ? (
        <ApprovalsSection journals={journals} token={token} locale={locale} t={t} onDone={load} />
      ) : null,
    },
    { id: "recurring", label: x.tabs.recurring, content: token ? <RecurringSection token={token} t={t} onDone={load} /> : null },
  ];

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{t.journals.title}</h1>
        <p className="t-caption">{t.journals.subtitle}</p>
      </div>
      {actionError ? <p className="banner" role="alert">{actionError}</p> : null}
      <Tabs tabs={tabs} activeId={tab} onChange={setTab} label={t.journals.title} />
    </div>
  );
}
