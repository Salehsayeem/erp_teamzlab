"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  approvePaymentProposal,
  createPaymentProposal,
  fetchPaymentInstructions,
  fetchPaymentProposals,
  fetchPaymentReconciliationExceptions,
  revalidatePaymentProposal,
  releasePaymentProposal,
  type PaymentExceptionRow,
  type PaymentInstructionRow,
  type PaymentProposalRow,
} from "@/lib/services/finance";
import { useAuth } from "@/hooks/useAuth";
import { fmtDay, fmtMoney, fmtNumber } from "@/lib/format";
import { Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Modal, Table } from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// Payments board (ERP-FINANCE-023/024/025): proposals built from due undisputed payables with
// exclusion reasons, maker-checked approval, idempotent provider release over the outcome stub,
// and the instruction/exception boards. Binding actions confirm through a Modal.
export default function PaymentsPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const f = t.fin.pay;
  const { token, ready } = useAuth(locale);
  const [proposals, setProposals] = useState<PaymentProposalRow[] | null>(null);
  const [instructions, setInstructions] = useState<PaymentInstructionRow[] | null>(null);
  const [exceptions, setExceptions] = useState<PaymentExceptionRow[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [bank, setBank] = useState("");
  const [asOf, setAsOf] = useState("");
  const [outcome, setOutcome] = useState("");
  const [modal, setModal] = useState<{ kind: "approve" | "release"; id: string } | null>(null);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [prop, ins, exc] = await Promise.all([
      fetchPaymentProposals(token),
      fetchPaymentInstructions(token),
      fetchPaymentReconciliationExceptions(token),
    ]);
    if (prop.ok && ins.ok && exc.ok) {
      setProposals(prop.data);
      setInstructions(ins.data);
      setExceptions(exc.data);
      setPhase("success");
    } else {
      setProposals(null);
      setInstructions(null);
      setExceptions(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  async function build() {
    if (!token) return;
    setBanner(null);
    if (!bank.trim()) { setBanner(f.invalidInput); return; }
    setBusy(true);
    const res = await createPaymentProposal(token, { bankAccount: bank.trim(), asOf: asOf || undefined });
    setBusy(false);
    if (!res.ok) { setBanner(`${f.actionFailed}: ${res.message}`); return; }
    setBank("");
    setAsOf("");
    await load();
  }

  async function act(kind: "approve" | "release", id: string) {
    if (!token) return;
    setBusy(true);
    setBanner(null);
    const res = kind === "approve"
      ? await approvePaymentProposal(token, id)
      : await releasePaymentProposal(token, id, outcome ? { providerOutcome: outcome } : {});
    setBusy(false);
    setModal(null);
    if (!res.ok) { setBanner(`${f.actionFailed}: ${res.message}`); return; }
    // review minor 2: the next release modal opens clean, not preselected with the stale outcome
    setOutcome("");
    if (kind === "release") setBanner(f.released.replace("{id}", res.data.id));
    await load();
  }

  async function revalidate(id: string) {
    if (!token) return;
    setBusy(true);
    setBanner(null);
    const res = await revalidatePaymentProposal(token, id);
    setBusy(false);
    if (!res.ok) { setBanner(`${f.actionFailed}: ${res.message}`); return; }
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={f.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  // batch total per currency — a proposal can mix currencies, so one number would be a mixed-currency lie
  const proposalTotal = (p: PaymentProposalRow) => {
    const byCurrency = new Map<string, number>();
    for (const item of p.items) byCurrency.set(item.currency, (byCurrency.get(item.currency) ?? 0) + item.amount);
    return [...byCurrency].map(([c, total]) => fmtMoney(total, locale, c)).join(" + ");
  };

  // exclusions reasons are API data strings; the closed set routes through the dict, unknown
  // future reasons render as-is (data-vs-copy boundary, click-through F9)
  function exclusionReason(reason: string): string {
    if (reason === "not approved") return f.exclusionReasons.notApproved;
    if (reason === "already in another open proposal") return f.exclusionReasons.inOtherProposal;
    if (reason === "not selected on this proposal") return f.exclusionReasons.notSelected;
    if (reason.startsWith("on hold: ")) return f.exclusionReasons.onHold.replace("{hold}", reason.slice("on hold: ".length));
    const due = /^due (\S+) after the proposal as-of (\S+)$/.exec(reason);
    if (due) return f.exclusionReasons.dueAfterAsOf.replace("{due}", due[1] ?? "").replace("{asOf}", due[2] ?? "");
    return reason;
  }

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{f.title}</h1>
        <p className="t-caption">{f.subtitle}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      <section className="card">
        <h2 className="t-title">{f.proposalsTitle}</h2>
        {proposals !== null && proposals.length === 0 ? (
          <EmptyState title={f.emptyProposals} />
        ) : (
          proposals?.map((p) => (
            <div key={p.id} className="stack" style={{ borderBlockEnd: "1px solid var(--border)", paddingBlockEnd: 12, marginBlockEnd: 12 }}>
              <div style={{ display: "flex", gap: 12, flexWrap: "wrap", alignItems: "baseline" }}>
                <span className="mono t-body">{p.id}</span>
                <span className="mono">{p.bankAccount}</span>
                <Badge tone={p.status === "Approved" ? "success" : p.status === "Released" ? "warning" : "muted"}>
                  {f.statuses[p.status as keyof typeof f.statuses] ?? p.status}
                </Badge>
                <span className="t-caption">{f.proposalColumns.preparedBy}: {p.preparedBy}</span>
                <span className="t-caption mono">{f.proposalColumns.total}: {proposalTotal(p)}</span>
              </div>
              <Table caption={f.itemColumns.invoice} rows={p.items} columns={[
                { key: "invoiceId", label: f.itemColumns.invoice, mono: true, render: (i) => i.invoiceId },
                { key: "amount", label: f.itemColumns.amount, mono: true, render: (i) => fmtMoney(i.amount, locale, i.currency) },
                { key: "discountAmount", label: f.itemColumns.discount, mono: true, render: (i) => fmtMoney(i.discountAmount, locale, i.currency) },
                { key: "dueDate", label: f.itemColumns.due, mono: true, render: (i) => fmtDay(i.dueDate, locale) },
              ]} />
              {p.exclusions.length > 0 ? (
                <p className="t-caption">
                  {f.exclusionColumns.invoice}: {p.exclusions.map((e) => `${e.invoiceId} (${exclusionReason(e.reason)})`).join("; ")}
                </p>
              ) : null}
              <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                {p.status === "Proposed" ? (
                  <Button small onClick={() => setModal({ kind: "approve", id: p.id })}>{f.approve}</Button>
                ) : null}
                {p.status === "Proposed" || p.status === "Approved" ? (
                  <Button small variant="secondary" onClick={() => setModal({ kind: "release", id: p.id })}>{f.release}</Button>
                ) : null}
                {p.status === "Invalidated" ? (
                  <Button small variant="secondary" loading={busy} disabled={busy} onClick={() => void revalidate(p.id)}>{f.revalidate}</Button>
                ) : null}
              </div>
            </div>
          ))
        )}
      </section>
      <section className="card">
        <h2 className="t-title">{f.buildTitle}</h2>
        <div className="form">
          <Input id="pay-bank" label={f.bankLabel} className="input mono" value={bank}
            onChange={(e) => setBank(e.target.value)} />
          <Input id="pay-asof" label={f.asOfLabel} type="date" className="input mono" value={asOf}
            onChange={(e) => setAsOf(e.target.value)} />
          <div>
            <Button loading={busy} disabled={busy} onClick={() => void build()}>{f.build}</Button>
          </div>
        </div>
      </section>
      <section className="card">
        <h2 className="t-title">{f.instructionsTitle}</h2>
        {instructions !== null && instructions.length === 0 ? (
          <EmptyState title={f.emptyInstructions} />
        ) : (
          <Table caption={f.instructionsTitle} rows={instructions ?? []} columns={[
            { key: "id", label: f.instructionColumns.id, mono: true, render: (i) => i.id },
            { key: "proposalId", label: f.instructionColumns.proposal, mono: true, render: (i) => i.proposalId },
            { key: "invoiceId", label: f.instructionColumns.invoice, mono: true, render: (i) => i.invoiceId },
            { key: "amount", label: f.instructionColumns.amount, mono: true, render: (i) => fmtMoney(i.amount, locale, i.currency) },
            { key: "externalRef", label: f.instructionColumns.ref, mono: true, render: (i) => i.externalRef },
            { key: "status", label: f.instructionColumns.status, render: (i) => (
              <Badge tone={i.status === "Settled" ? "success" : i.status === "Rejected" || i.status === "Returned" ? "danger" : "muted"}>
                {f.outcomes[i.status as keyof typeof f.outcomes] ?? i.status}
              </Badge>
            ) },
            { key: "providerReason", label: f.instructionColumns.reason, render: (i) => i.providerReason ?? "—" },
          ]} />
        )}
      </section>
      <section className="card">
        <h2 className="t-title">{f.exceptionsTitle}</h2>
        {exceptions !== null && exceptions.length === 0 ? (
          <EmptyState title={f.emptyExceptions} />
        ) : (
          <Table caption={f.exceptionsTitle} rows={exceptions ?? []} columns={[
            { key: "id", label: f.exceptionColumns.id, mono: true, render: (e) => e.id },
            { key: "invoiceId", label: f.exceptionColumns.invoice, mono: true, render: (e) => e.invoiceId },
            { key: "amount", label: f.exceptionColumns.amount, mono: true, render: (e) => fmtNumber(e.amount, locale) },
            { key: "providerReason", label: f.exceptionColumns.reason, render: (e) => e.providerReason },
          ]} />
        )}
      </section>
      <Modal open={modal !== null} onClose={() => setModal(null)}
        title={modal?.kind === "approve" ? f.approveTitle : f.releaseTitle} closeLabel={f.cancel}>
        <p>{modal?.kind === "approve"
          ? f.approveBody
          : outcome
            ? f.releaseOutcomeBody.replace("{outcome}", f.outcomes[outcome as keyof typeof f.outcomes] ?? outcome)
            : f.releaseBody}</p>
        {modal?.kind === "release" ? (
          <label className="field" htmlFor="pay-outcome">
            {f.outcomeLabel}
            <select id="pay-outcome" value={outcome} onChange={(e) => setOutcome(e.target.value)}>
              <option value="">—</option>
              {Object.keys(f.outcomes).map((o) => <option key={o} value={o}>{f.outcomes[o as keyof typeof f.outcomes]}</option>)}
            </select>
          </label>
        ) : null}
        <div>
          <Button loading={busy} disabled={busy}
            onClick={() => void (modal ? act(modal.kind, modal.id) : Promise.resolve())}>{f.confirm}</Button>
        </div>
      </Modal>
    </div>
  );
}
