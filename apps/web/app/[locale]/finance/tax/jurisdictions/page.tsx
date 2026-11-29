"use client";

import { useCallback, useEffect, useState } from "react";
import { useParams } from "next/navigation";
import { getDictionary, isLocale, type Locale } from "@/lib/i18n";
import {
  createTaxJurisdiction,
  createTaxProfile,
  fetchTaxJurisdictions,
  fetchTaxProfiles,
  type TaxJurisdiction,
  type TaxProfile,
} from "@/lib/services/finance";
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

// Finance tax jurisdictions (ERP-FINANCE-033): the explicit jurisdiction registry (no universal
// country-rate fallback) and the profiles binding jurisdictions to treatments and rule codes.
export default function TaxJurisdictionsPage() {
  const params = useParams<{ locale: string }>();
  const locale: Locale = isLocale(params.locale) ? params.locale : "en";
  const t = getDictionary(locale);
  const f = t.fin.taxJur;
  const { token, ready } = useAuth(locale);
  const [jurisdictions, setJurisdictions] = useState<TaxJurisdiction[] | null>(null);
  const [profiles, setProfiles] = useState<TaxProfile[] | null>(null);
  const [phase, setPhase] = useState<Phase>("loading");
  const [banner, setBanner] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [form, setForm] = useState({ code: "", name: "", country: "", rounding: "HalfUp", facts: "", provisional: false });
  const [formError, setFormError] = useState<string | null>(null);
  const [profileCreating, setProfileCreating] = useState(false);
  const [profileForm, setProfileForm] = useState({ jurisdiction: "", name: "", treatment: "Standard", taxCode: "", rate: "" });
  const [profileError, setProfileError] = useState<string | null>(null);

  const load = useCallback(async () => {
    if (!token) return;
    setPhase("loading");
    const [jur, prof] = await Promise.all([fetchTaxJurisdictions(token), fetchTaxProfiles(token)]);
    if (jur.ok && prof.ok) {
      setJurisdictions(jur.data);
      setProfiles(prof.data);
      setPhase("success");
    } else {
      setJurisdictions(null);
      setProfiles(null);
      setPhase("error");
    }
  }, [token]);
  useEffect(() => { void load(); }, [load]);

  async function submitJurisdiction() {
    if (!token) return;
    setFormError(null);
    if (!form.code.trim() || !form.name.trim() || !form.country.trim()) { setFormError(f.invalidInput); return; }
    setCreating(true);
    const res = await createTaxJurisdiction(token, {
      code: form.code.trim().toUpperCase(),
      name: form.name.trim(),
      country: form.country.trim().toUpperCase(),
      roundingMethod: form.rounding,
      requiredFacts: form.facts.split(",").map((s) => s.trim()).filter(Boolean),
      allowProvisionalEvidence: form.provisional,
    });
    setCreating(false);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`); return; }
    setForm({ code: "", name: "", country: "", rounding: "HalfUp", facts: "", provisional: false });
    await load();
  }

  async function submitProfile() {
    if (!token) return;
    setProfileError(null);
    const rate = Number(profileForm.rate);
    if (!profileForm.jurisdiction || !profileForm.name.trim() || !profileForm.taxCode.trim()) { setProfileError(f.invalidInput); return; }
    if (profileForm.treatment === "Withholding" && (Number.isNaN(rate) || rate <= 0)) { setProfileError(f.invalidInput); return; }
    setProfileCreating(true);
    const res = await createTaxProfile(token, {
      jurisdictionCode: profileForm.jurisdiction,
      name: profileForm.name.trim(),
      treatment: profileForm.treatment,
      taxCodeCode: profileForm.taxCode.trim().toUpperCase(),
      withholdingRatePct: profileForm.treatment === "Withholding" ? rate : undefined,
    });
    setProfileCreating(false);
    if (!res.ok) { setBanner(res.code === "NETWORK" ? t.common.networkError : `${f.actionFailed}: ${res.message}`); return; }
    setProfileForm({ jurisdiction: "", name: "", treatment: "Standard", taxCode: "", rate: "" });
    await load();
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
      <section className="card">
        {jurisdictions !== null && jurisdictions.length === 0 ? (
          <EmptyState title={f.empty} />
        ) : (
          <Table
            caption={f.title}
            rows={jurisdictions ?? []}
            columns={[
              { key: "code", label: f.columns.code, mono: true, render: (j) => j.code },
              { key: "name", label: f.columns.name, render: (j) => j.name },
              { key: "country", label: f.columns.country, mono: true, render: (j) => j.country },
              { key: "rounding", label: f.columns.rounding, render: (j) => f.roundings[j.roundingMethod as keyof typeof f.roundings] ?? j.roundingMethod },
              { key: "facts", label: f.columns.facts, render: (j) =>
                j.requiredFacts.length === 0 ? f.factsNone : j.requiredFacts.join(", ") },
              { key: "provisional", label: f.columns.provisional, render: (j) => (
                <Badge tone={j.allowProvisionalEvidence ? "success" : "muted"}>
                  {j.allowProvisionalEvidence ? f.allowed : f.forbidden}
                </Badge>
              ) },
            ]}
          />
        )}
      </section>
      <section className="card">
        <h2 className="t-title">{f.createTitle}</h2>
        <div className="form">
          <Input id="jur-code" label={f.codeLabel} className="input mono" value={form.code}
            onChange={(e) => setForm({ ...form, code: e.target.value.toUpperCase() })} />
          <Input id="jur-name" label={f.nameLabel} value={form.name}
            onChange={(e) => setForm({ ...form, name: e.target.value })} />
          <Input id="jur-country" label={f.countryLabel} className="input mono" value={form.country}
            onChange={(e) => setForm({ ...form, country: e.target.value.toUpperCase() })} />
          <label className="field" htmlFor="jur-rounding">
            {f.roundingLabel}
            <select id="jur-rounding" value={form.rounding} onChange={(e) => setForm({ ...form, rounding: e.target.value })}>
              <option value="HalfUp">{f.roundings.HalfUp}</option>
              <option value="HalfEven">{f.roundings.HalfEven}</option>
            </select>
          </label>
          <Input id="jur-facts" label={f.factsLabel} value={form.facts}
            onChange={(e) => setForm({ ...form, facts: e.target.value })} />
          <label className="field" htmlFor="jur-provisional">
            {f.provisionalLabel}
            <input id="jur-provisional" type="checkbox" checked={form.provisional}
              onChange={(e) => setForm({ ...form, provisional: e.target.checked })} />
          </label>
          {formError ? <p className="banner" role="alert">{formError}</p> : null}
          <div>
            <Button loading={creating} disabled={creating} onClick={() => void submitJurisdiction()}>{f.create}</Button>
          </div>
        </div>
      </section>
      <section className="card">
        {profiles !== null && profiles.length === 0 ? (
          <EmptyState title={f.emptyProfiles} />
        ) : (
          <Table
            caption={f.profilesTitle}
            rows={profiles ?? []}
            columns={[
              { key: "id", label: f.profileColumns.id, mono: true, render: (p) => p.id },
              { key: "jurisdictionCode", label: f.profileColumns.jurisdiction, mono: true, render: (p) => p.jurisdictionCode },
              { key: "name", label: f.profileColumns.name, render: (p) => p.name },
              { key: "treatment", label: f.profileColumns.treatment, render: (p) => (
                <Badge tone="muted">{f.treatments[p.treatment as keyof typeof f.treatments] ?? p.treatment}</Badge>
              ) },
              { key: "taxCodeCode", label: f.profileColumns.taxCode, mono: true, render: (p) => p.taxCodeCode },
              { key: "withholdingRatePct", label: f.profileColumns.rate, mono: true, render: (p) => (p.withholdingRatePct !== null ? `${p.withholdingRatePct}%` : "—") },
            ]}
          />
        )}
      </section>
      <section className="card">
        <h2 className="t-title">{f.profileCreateTitle}</h2>
        <div className="form">
          <label className="field" htmlFor="prof-jurisdiction">
            {f.jurisdictionLabel}
            <select id="prof-jurisdiction" value={profileForm.jurisdiction}
              onChange={(e) => setProfileForm({ ...profileForm, jurisdiction: e.target.value })}>
              <option value="">—</option>
              {jurisdictions?.map((j) => <option key={j.code} value={j.code}>{j.code} — {j.name}</option>)}
            </select>
          </label>
          <Input id="prof-name" label={f.profileColumns.name} value={profileForm.name}
            onChange={(e) => setProfileForm({ ...profileForm, name: e.target.value })} />
          <label className="field" htmlFor="prof-treatment">
            {f.treatmentLabel}
            <select id="prof-treatment" value={profileForm.treatment}
              onChange={(e) => setProfileForm({ ...profileForm, treatment: e.target.value })}>
              <option value="Standard">{f.treatments.Standard}</option>
              <option value="Reduced">{f.treatments.Reduced}</option>
              <option value="Zero">{f.treatments.Zero}</option>
              <option value="Exempt">{f.treatments.Exempt}</option>
              <option value="Withholding">{f.treatments.Withholding}</option>
            </select>
          </label>
          <Input id="prof-taxcode" label={f.taxCodeLabel} className="input mono" value={profileForm.taxCode}
            onChange={(e) => setProfileForm({ ...profileForm, taxCode: e.target.value.toUpperCase() })} />
          <Input id="prof-rate" label={f.rateLabel} className="input mono" type="number" min="0" step="0.01" value={profileForm.rate}
            onChange={(e) => setProfileForm({ ...profileForm, rate: e.target.value })} />
          {profileError ? <p className="banner" role="alert">{profileError}</p> : null}
          <div>
            <Button loading={profileCreating} disabled={profileCreating} onClick={() => void submitProfile()}>{f.profileCreate}</Button>
          </div>
        </div>
      </section>
    </div>
  );
}
