"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import { fetchBooks, createBook, addBookPolicy, type AssetBook } from "@/lib/services/assets";
import { fmtDay, fmtNumber } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import {
  Badge, Button, EmptyState, ErrorState, Input, LoadingSkeleton, Select, Table,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// ASSETS-deep P1 (brief §1 screen 14, books half): book + policy editor — create books
// (corporate/tax) and append effective-dated method versions. Policy creation is prospective
// (046 AC3): posted history keeps its version, future periods recalculate.
export default function AssetBooksPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const b = t.assets.books;
  const { token, ready } = useAuth(locale);
  const [books, setBooks] = useState<AssetBook[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [form, setForm] = useState({ code: "", name: "", currency: "BDT", basis: "tax" }); // corporate slot is taken by the seeded register book (Q-A1 cap)
  const [policy, setPolicy] = useState({ bookCode: "", method: "StraightLine", lifeMonths: "", rate: "", residualRate: "0", effectiveFrom: "" });

  // closed enum labels route through the dict (bn leak fix); unknown values render raw
  const basisLabel = (basis: string) => (t.assets.basis as Record<string, string>)[basis] ?? basis;
  const methodLabel = (m: string) => (t.assets.method as Record<string, string>)[m] ?? m;

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const res = await fetchBooks(token);
    if (res.ok) { setBooks(res.data); setPhase("success"); } else { setPhase("error"); }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  async function submitBook() {
    if (!token) return;
    if (!form.code.trim() || !form.name.trim()) { setBanner(`${b.submit}: ${b.columns.code}`); return; }
    setBusy(true);
    const res = await createBook(token, {
      code: form.code.trim().toUpperCase(), name: form.name.trim(),
      currency: form.currency.trim().toUpperCase() || "BDT", basis: form.basis,
    }, `ABK-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${b.submit}: ${res.message}`); return; }
    // success clears any stale error banner (finding 12) and confirms the change (finding 13)
    setBanner(b.bookCreated.replace("{code}", form.code.trim().toUpperCase()));
    setForm({ code: "", name: "", currency: "BDT", basis: form.basis });
    await load();
  }

  async function submitPolicy() {
    if (!token) return;
    const target = (books ?? []).find((x) => x.code === policy.bookCode) ?? books?.[0];
    if (!target) return;
    const months = Number(policy.lifeMonths);
    if (!Number.isFinite(months) || months <= 0) { setBanner(`${b.submitPolicy}: ${b.lifeMonths}`); return; }
    const rate = policy.rate === "" ? null : Number(policy.rate);
    setBusy(true);
    const res = await addBookPolicy(token, target.id, {
      method: policy.method,
      usefulLifeMonths: months,
      rate: rate !== null && Number.isFinite(rate) ? rate : null,
      residualRate: policy.residualRate === "" ? 0 : Number(policy.residualRate),
      effectiveFrom: policy.effectiveFrom || new Date().toISOString().slice(0, 10),
    }, `ABKP-${crypto.randomUUID()}`);
    setBusy(false);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${b.submitPolicy}: ${res.message}`); return; }
    // success clears any stale error banner (finding 12) and confirms the change (finding 13)
    setBanner(b.policyAdded.replace("{code}", target.code));
    setPolicy({ ...policy, lifeMonths: "", rate: "", effectiveFrom: "" });
    await load();
  }

  if (!ready || phase === "loading") return <LoadingSkeleton rows={6} label={t.common.loading} />;
  if (phase === "error") return <ErrorState message={b.loadFailed} retryLabel={t.common.retry} onRetry={() => void load()} />;

  return (
    <div className="stack">
      <div className="page-header">
        <h1 className="t-display">{b.title}</h1>
        <p className="t-caption">{b.subtitle}</p>
      </div>
      {banner ? <p className="banner" role="alert">{banner}</p> : null}
      <section className="card">
        <h2 className="t-title">{b.createTitle}</h2>
        <div className="form">
          <Input id="abk-code" label={b.columns.code} className="input mono" value={form.code}
            onChange={(e) => setForm({ ...form, code: e.target.value })} />
          <Input id="abk-name" label={b.columns.name} value={form.name}
            onChange={(e) => setForm({ ...form, name: e.target.value })} />
          <Input id="abk-currency" label={b.columns.currency} className="input mono" value={form.currency}
            onChange={(e) => setForm({ ...form, currency: e.target.value })} />
          <Select id="abk-basis" label={b.columns.basis} value={form.basis} onChange={(e) => setForm({ ...form, basis: e.target.value })}
            options={[{ value: "corporate", label: basisLabel("corporate") }, { value: "tax", label: basisLabel("tax") }]} />
          <div>
            <Button loading={busy} disabled={busy} onClick={() => void submitBook()}>{b.submit}</Button>
          </div>
        </div>
      </section>
      <section className="card">
        <h2 className="t-title">{b.policyTitle}</h2>
        <p className="t-caption">{b.fixturesNote}</p>
        <div className="form">
          <Select id="abkp-book" label={b.selectBook} value={policy.bookCode || books?.[0]?.code || ""}
            onChange={(e) => setPolicy({ ...policy, bookCode: e.target.value })}
            options={(books ?? []).map((x) => ({ value: x.code, label: x.code }))} />
          <Select id="abkp-method" label={b.method} value={policy.method}
            onChange={(e) => setPolicy({ ...policy, method: e.target.value })}
            options={[{ value: "StraightLine", label: methodLabel("StraightLine") }, { value: "ReducingBalance", label: methodLabel("ReducingBalance") }]} />
          <Input id="abkp-months" label={b.lifeMonths} type="number" min="1" step="1" className="input mono" value={policy.lifeMonths}
            onChange={(e) => setPolicy({ ...policy, lifeMonths: e.target.value })} />
          <Input id="abkp-rate" label={b.rate} type="number" min="0" max="1" step="0.01" className="input mono" value={policy.rate}
            onChange={(e) => setPolicy({ ...policy, rate: e.target.value })} />
          <Input id="abkp-residual" label={b.residualRate} type="number" min="0" max="1" step="0.01" className="input mono" value={policy.residualRate}
            onChange={(e) => setPolicy({ ...policy, residualRate: e.target.value })} />
          <Input id="abkp-from" label={b.effectiveFrom} type="date" className="input mono" value={policy.effectiveFrom}
            onChange={(e) => setPolicy({ ...policy, effectiveFrom: e.target.value })} />
          <div>
            <Button loading={busy} disabled={busy} onClick={() => void submitPolicy()}>{b.submitPolicy}</Button>
          </div>
        </div>
      </section>
      <section className="card">
        {books !== null && books.length === 0 ? (
          <EmptyState title={b.empty} />
        ) : (
          <Table
            caption={b.title}
            rows={books ?? []}
            columns={[
              { key: "code", label: b.columns.code, mono: true, render: (x) => x.code },
              { key: "name", label: b.columns.name, render: (x) => x.name },
              { key: "currency", label: b.columns.currency, mono: true, render: (x) => x.currency },
              { key: "basis", label: b.columns.basis, render: (x) => <Badge tone={x.basis === "corporate" ? "success" : "warning"}>{basisLabel(x.basis)}</Badge> },
              { key: "policy", label: b.columns.policy, mono: true, render: (x) => {
                const last = x.policies[x.policies.length - 1];
                return last ? `${methodLabel(last.method)}/${fmtNumber(last.usefulLifeMonths, locale)}m · r=${fmtNumber(last.rate, locale)} · res=${fmtNumber(last.residualRate, locale)}` : "—";
              } },
              { key: "from", label: b.columns.from, mono: true, render: (x) => {
                const from = x.policies[x.policies.length - 1]?.effectiveFrom;
                return from ? fmtDay(from, locale) : "—";
              } },
            ]}
          />
        )}
      </section>
    </div>
  );
}
