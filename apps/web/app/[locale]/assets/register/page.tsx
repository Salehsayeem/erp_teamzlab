"use client";

import { useCallback, useEffect, useState } from "react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import { fetchAssets, createAsset, type Asset } from "@/lib/services/assets";
import { fmtDay, fmtMoney } from "@/lib/format";
import { useAuth } from "@/hooks/useAuth";
import {
  Badge,
  Button,
  EmptyState,
  ErrorState,
  Input,
  LoadingSkeleton,
  Table,
} from "@/components/uikit";

type Phase = "loading" | "error" | "success";

// ASSETS-deep P1 (brief §1 screen 13): fixed-asset register — list + draft create. The detail
// view carries the books/schedules/events and all maker-checked actions. Four states explicit.
export default function AssetRegisterPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const a = t.assets.register;
  const { token, ready } = useAuth(locale);
  const [assets, setAssets] = useState<Asset[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [form, setForm] = useState({ tag: "", serial: "", name: "", category: "", cost: "", locationId: "LOC-A1" });
  const [formError, setFormError] = useState<string | null>(null);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const res = await fetchAssets(token);
    if (res.ok) {
      setAssets(res.data);
      setPhase("success");
    } else {
      setAssets(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  async function submit() {
    if (!token) return;
    setFormError(null);
    const cost = Number(form.cost);
    if (!form.tag.trim() || !form.name.trim() || !form.category.trim()) { setFormError(a.validation.requiredFields); return; }
    if (!Number.isFinite(cost) || cost <= 0) { setFormError(a.validation.costInvalid); return; }
    setCreating(true);
    const res = await createAsset(token, {
      tag: form.tag.trim(), serial: form.serial.trim(), name: form.name.trim(),
      category: form.category.trim(), cost, locationId: form.locationId.trim(),
    }, `ASSET-${crypto.randomUUID()}`);
    setCreating(false);
    if (!res.ok) {
      setBanner(res.code === "NETWORK" ? t.common.networkError : `${a.actionFailed}: ${res.message}`);
      return;
    }
    setForm({ tag: "", serial: "", name: "", category: "", cost: "", locationId: "LOC-A1" });
    await load();
  }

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
          <Input id="fa-tag" label={a.fields.tag} className="input mono" value={form.tag}
            onChange={(e) => setForm({ ...form, tag: e.target.value })} />
          <Input id="fa-serial" label={a.fields.serial} className="input mono" value={form.serial}
            onChange={(e) => setForm({ ...form, serial: e.target.value })} />
          <Input id="fa-name" label={a.fields.name} value={form.name}
            onChange={(e) => setForm({ ...form, name: e.target.value })} />
          <Input id="fa-category" label={a.fields.category} value={form.category}
            onChange={(e) => setForm({ ...form, category: e.target.value })} />
          <Input id="fa-cost" label={a.fields.cost} className="input mono" type="number" min="0" step="0.01" value={form.cost}
            onChange={(e) => setForm({ ...form, cost: e.target.value })} />
          <Input id="fa-location" label={a.fields.locationId} className="input mono" value={form.locationId}
            onChange={(e) => setForm({ ...form, locationId: e.target.value })} />
          <div>
            <Button loading={creating} disabled={creating} onClick={() => void submit()}>{a.submit}</Button>
          </div>
          {formError ? <p className="banner" role="alert">{formError}</p> : null}
          {assets !== null && assets.length === 0 ? <p className="t-caption">{a.empty}</p> : null}
        </div>
      </section>
      <section className="card">
        {assets !== null && assets.length === 0 ? (
          <EmptyState title={a.empty} />
        ) : (
          <Table
            caption={a.title}
            rows={assets ?? []}
            columns={[
              { key: "id", label: a.columns.id, mono: true, render: (x) => x.id },
              { key: "tag", label: a.columns.tag, mono: true, render: (x) => x.tag },
              { key: "name", label: a.columns.name, render: (x) => x.name },
              { key: "category", label: a.columns.category, render: (x) => x.category },
              { key: "cost", label: a.columns.cost, mono: true, render: (x) => fmtMoney(x.cost, locale, "BDT") },
              { key: "bookValue", label: a.columns.bookValue, mono: true, render: (x) => fmtMoney(x.bookValue, locale, "BDT") },
              { key: "status", label: a.columns.status, render: (x) => <Badge tone={statusToneSafe(x.status)}>{assetStatusLabel(t, x.status)}</Badge> },
              { key: "createdAt", label: a.columns.createdAt, render: (x) => <span className="t-caption">{fmtDay(x.createdAt, locale)}</span> },
              { key: "open", label: a.columns.open, render: (x) => (
                <Link className="link" href={`/${locale}/assets/register/${x.id}`}>{a.columns.open}</Link>
              ) },
            ]}
          />
        )}
      </section>
    </div>
  );
}

// status tone for the small closed set of asset states (uikit statusTone covers the rest)
function statusToneSafe(status: string): "success" | "muted" | "warning" | "danger" {
  if (status === "Active") return "success";
  if (status === "Disposed") return "danger";
  if (status === "Cip") return "warning";
  return "muted";
}

// asset status enums are a closed API set — dict label wins, unknown future values render raw
function assetStatusLabel(t: ReturnType<typeof getDictionary>, status: string): string {
  const labels = t.assets.status as Record<string, string>;
  return labels[status] ?? status;
}
