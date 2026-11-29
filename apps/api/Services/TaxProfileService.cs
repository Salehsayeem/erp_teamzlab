using System.Text.Json;
using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// FINANCE-deep P2 tax engine. Resolution never falls back (033): no configured jurisdiction, a
// fact gap or competing applicable profiles resolve to explicit blocked/review-required states —
// never a silent pick. Exemption finalization is evidence-gated on the test date with an
// explicit provisional-hold path (034). Publications are maker-checked and materialize the
// landed Version++ revision rows only at approval (042); workpapers snapshot box totals from
// eligible posted components (036); reconciliation FLAGS missing/duplicate sources and never
// mutates posted data (041); recovery splits sum exactly by construction (039); withholding
// computes per transaction under certificate gating (040, Q-F9).
public sealed class TaxProfileService(
    ErpDbContext db, EntityContext ec, INumberSeries numbers, IAuditRepository audit,
    ITaxCodeRepository taxCodes) : ITaxProfileService
{
    // the same VAT control accounts JournalService posts to — mirrors, never double-counted
    private const string OutputVatAccount = "2200";
    private const string InputVatAccount = "1450";

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // ---------- 033: jurisdictions, profiles, resolution ----------

    public object ListJurisdictions() => Scoped<TaxJurisdiction>().OrderBy(j => j.Code).ToList();

    public (TaxJurisdiction?, string?, string?) CreateJurisdiction(CurrentUser user, CreateTaxJurisdictionRequest request)
    {
        var err = Guards.Check(request.Code, "Code", 50)
            ?? Guards.Check(request.Name, "Name", 200)
            ?? Guards.Check(request.Country, "Country", 50);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (Scoped<TaxJurisdiction>().Any(j => j.Code == request.Code))
            return (null, "TAX_JURISDICTION_EXISTS", $"Tax jurisdiction {request.Code} already exists.");
        var jurisdiction = new TaxJurisdiction(numbers.Next("TJR"), ec.TenantId, ec.EntityId,
            request.Code.Trim(), request.Name.Trim(), request.Country.Trim(), request.RoundingMethod,
            request.RequiredFacts ?? [], request.AllowProvisionalEvidence ?? false, user.Id, DateTimeOffset.UtcNow);
        db.TaxJurisdictions.Add(jurisdiction);
        audit.Log(user, "create", "tax_jurisdiction", jurisdiction.Id,
            $"Tax jurisdiction {jurisdiction.Code} ({jurisdiction.Country}) created with {jurisdiction.RequiredFacts.Length} mandatory fact(s), rounding {jurisdiction.RoundingMethod}.");
        db.SaveChanges();
        return (jurisdiction, null, null);
    }

    public object ListProfiles() => Scoped<TaxProfile>().OrderBy(p => p.JurisdictionCode).ThenBy(p => p.Id).ToList();

    public (TaxProfile?, string?, string?) CreateProfile(CurrentUser user, CreateTaxProfileRequest request)
    {
        if (Guards.Check(request.Name, "Name", 200) is { } nameError) return (null, "VALIDATION_ERROR", nameError);
        if (Scoped<TaxJurisdiction>().FirstOrDefault(j => j.Code == request.JurisdictionCode) is null)
            return (null, "TAX_JURISDICTION_NOT_FOUND", $"Tax jurisdiction {request.JurisdictionCode} does not exist.");
        if (!Scoped<TaxCode>().Any(c => c.Code == request.TaxCodeCode))
            return (null, "TAX_CODE_NOT_FOUND", $"Tax code {request.TaxCodeCode} does not exist.");
        if (request.Treatment == TaxTreatment.Withholding && request.WithholdingRatePct is not > 0)
            return (null, "VALIDATION_ERROR", "A withholding profile requires a positive withholdingRatePct.");
        var profile = new TaxProfile(numbers.Next("TPF"), ec.TenantId, ec.EntityId,
            request.JurisdictionCode, request.Name.Trim(), request.Treatment, request.TaxCodeCode,
            request.WithholdingRatePct, user.Id, DateTimeOffset.UtcNow);
        db.TaxProfiles.Add(profile);
        audit.Log(user, "create", "tax_profile", profile.Id,
            $"Tax profile {profile.Id} created for jurisdiction {profile.JurisdictionCode}: {profile.Treatment} → {profile.TaxCodeCode}.");
        db.SaveChanges();
        return (profile, null, null);
    }

    public (object?, string?, string?) Resolve(CurrentUser user, ResolveTaxProfileRequest request)
    {
        if (Guards.Check(request.Country, "Country", 50) is { } countryError) return (null, "VALIDATION_ERROR", countryError);
        var candidates = Scoped<TaxJurisdiction>().Where(j => j.Country == request.Country.Trim()).OrderBy(j => j.Code).ToList();
        if (candidates.Count == 0)
            return (null, "TAX_JURISDICTION_UNRESOLVED",
                $"No tax jurisdiction is configured for country {request.Country}; resolution never falls back to a universal rate (033).");
        if (candidates.Count > 1)
            return (null, "TAX_PROFILE_REVIEW_REQUIRED",
                $"Jurisdictions {string.Join(", ", candidates.Select(j => j.Code))} all claim country {request.Country}; conflicting applicable profiles require review — never a silent pick (033 AC2).");
        var jurisdiction = candidates[0];

        var missing = jurisdiction.RequiredFacts
            .Where(f => request.Facts is null || !request.Facts.ContainsKey(f)).ToList();
        if (missing.Count > 0)
            return (null, "TAX_FACTS_MISSING",
                $"Jurisdiction {jurisdiction.Code} requires the facts {string.Join(", ", missing)}; the transaction is blocked until they are supplied (033 AC1).");

        var profiles = Scoped<TaxProfile>().Where(p => p.JurisdictionCode == jurisdiction.Code).ToList();
        if (request.Treatment is { } treatment) profiles = profiles.Where(p => p.Treatment == treatment).ToList();
        if (profiles.Count == 0)
            return (null, "TAX_PROFILE_NOT_FOUND",
                $"No {(request.Treatment is { } t ? $"{t} " : "")}tax profile is configured for jurisdiction {jurisdiction.Code} (033).");
        if (profiles.Count > 1)
            return (null, "TAX_PROFILE_REVIEW_REQUIRED",
                $"Jurisdiction {jurisdiction.Code} has {profiles.Count} applicable profiles ({string.Join(", ", profiles.Select(p => p.Id))}); review required — never a silent pick (033 AC2).");
        var profile = profiles[0];

        var status = "Final";
        string? evidenceRef = null;
        if (profile.Treatment is TaxTreatment.Zero or TaxTreatment.Exempt)
        {
            var gate = GateExemptionEvidence(user, jurisdiction, request);
            if (gate.code is not null) return (null, gate.code, gate.message);
            status = gate.status!;
            evidenceRef = request.EvidenceRef;
        }
        return (new
        {
            jurisdiction = new { jurisdiction.Code, jurisdiction.Name, jurisdiction.Country, roundingMethod = jurisdiction.RoundingMethod.ToString() },
            profile = new { profile.Id, profile.Name, treatment = profile.Treatment.ToString(), profile.TaxCodeCode, profile.WithholdingRatePct },
            status,
            evidenceRef,
        }, null, null);
    }

    // 034: valid evidence + reason finalize; expired/mismatched/missing → blocked (or an explicit
    // provisional hold where jurisdiction policy allows — never a silent final exemption)
    private (string? code, string? message, string? status) GateExemptionEvidence(CurrentUser user, TaxJurisdiction jurisdiction, ResolveTaxProfileRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.EvidenceRef))
        {
            if (jurisdiction.AllowProvisionalEvidence && request.ProvisionalHold == true)
            {
                // the hold decision is audited and committed — a provisional exemption must never be silent
                audit.Emit(user, "finance.tax.evidence.provisional",
                    new { jurisdiction = jurisdiction.Code, counterpartyId = request.CounterpartyId, testDate = request.TestDate });
                db.SaveChanges();
                return (null, null, "ProvisionalHold");
            }
            return ("TAX_EVIDENCE_INVALID",
                $"Jurisdiction {jurisdiction.Code} requires a valid exemption evidence reference and reason before finalization; none was supplied (034 AC1).", null);
        }
        var evidence = Scoped<TaxEvidence>().FirstOrDefault(e => e.EvidenceRef == request.EvidenceRef);
        if (evidence is null)
            return ("TAX_EVIDENCE_INVALID", $"Evidence '{request.EvidenceRef}' does not exist for this legal entity (034).", null);
        if (evidence.Kind != TaxEvidenceKind.Exemption)
            return ("TAX_EVIDENCE_INVALID", $"Evidence '{evidence.EvidenceRef}' is a {evidence.Kind} certificate, not an exemption certificate (034).", null);
        if (evidence.JurisdictionCode != jurisdiction.Code)
            return ("TAX_EVIDENCE_INVALID",
                $"Evidence '{evidence.EvidenceRef}' covers jurisdiction {evidence.JurisdictionCode}, not {jurisdiction.Code} (034 AC2).", null);
        if (!string.Equals(evidence.CounterpartyId, request.CounterpartyId, StringComparison.Ordinal))
            return ("TAX_EVIDENCE_INVALID",
                $"Evidence '{evidence.EvidenceRef}' covers counterparty {evidence.CounterpartyId}, not {request.CounterpartyId ?? "unspecified"} — counterparty-mismatched certificates never validate (034 AC2).", null);
        if (request.TestDate is null)
            return ("TAX_EVIDENCE_INVALID", "A testDate is required to validate evidence validity on the transaction date (034 AC2).", null);
        if (evidence.ValidFrom > request.TestDate || evidence.ValidTo < request.TestDate)
            return ("TAX_EVIDENCE_INVALID",
                $"Evidence '{evidence.EvidenceRef}' is valid {evidence.ValidFrom:yyyy-MM-dd}..{evidence.ValidTo:yyyy-MM-dd} and is expired or not yet valid on test date {request.TestDate:yyyy-MM-dd} (034 AC2).", null);
        if (string.IsNullOrWhiteSpace(evidence.Reason))
            return ("TAX_EVIDENCE_INVALID", $"Evidence '{evidence.EvidenceRef}' carries no reason; a final exemption requires one (034 AC1).", null);
        return (null, null, "Final");
    }

    // ---------- 034: evidence registry ----------

    public object ListEvidences() => Scoped<TaxEvidence>().OrderBy(e => e.Id).ToList();

    public (TaxEvidence?, string?, string?) CreateEvidence(CurrentUser user, CreateTaxEvidenceRequest request)
    {
        var err = Guards.Check(request.CounterpartyId, "CounterpartyId", 200)
            ?? Guards.Check(request.Reason, "Reason", 500)
            ?? Guards.Check(request.EvidenceRef, "EvidenceRef", 200)
            ?? (request.ValidFrom > request.ValidTo ? "ValidFrom must be on or before ValidTo." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (Scoped<TaxJurisdiction>().FirstOrDefault(j => j.Code == request.JurisdictionCode) is null)
            return (null, "TAX_JURISDICTION_NOT_FOUND", $"Tax jurisdiction {request.JurisdictionCode} does not exist.");
        if (Scoped<TaxEvidence>().Any(e => e.EvidenceRef == request.EvidenceRef))
            return (null, "TAX_EVIDENCE_EXISTS", $"Evidence reference '{request.EvidenceRef}' is already registered.");
        var evidence = new TaxEvidence(numbers.Next("TEV"), ec.TenantId, ec.EntityId, request.Kind,
            request.JurisdictionCode, request.CounterpartyId, request.Reason.Trim(), request.EvidenceRef.Trim(),
            request.ValidFrom, request.ValidTo, user.Id, DateTimeOffset.UtcNow);
        db.TaxEvidences.Add(evidence);
        audit.Log(user, "create", "tax_evidence", evidence.Id,
            $"{evidence.Kind} evidence {evidence.EvidenceRef} registered for {evidence.JurisdictionCode}/{evidence.CounterpartyId}, valid {evidence.ValidFrom:yyyy-MM-dd}..{evidence.ValidTo:yyyy-MM-dd}.");
        db.SaveChanges();
        return (evidence, null, null);
    }

    // ---------- 042: controlled publications + impact preview ----------

    public object ListPublications(string code) =>
        Scoped<TaxRulePublication>().Where(p => p.Code == code).OrderBy(p => p.Id).ToList();

    public (object?, string?, string?) ImpactPreview(string code, DateOnly effectiveFrom)
    {
        var preview = PreviewCore(code, effectiveFrom);
        return (preview, null, null);
    }

    // open documents affected by a rule change: PENDING journals citing any revision of the code
    // family on/after the effective date — posted history is never listed, never rewritten
    private object PreviewCore(string code, DateOnly effectiveFrom)
    {
        var revisionIds = Scoped<TaxCode>().Where(c => c.Code == code).Select(c => c.Id).ToList();
        var openDocuments = Scoped<Journal>().Where(j => j.Status == JournalStatus.Pending).ToList()
            .Where(j => j.EffectiveDate >= effectiveFrom)
            .Select(j => (Journal: j, Lines: j.Lines.Select((l, i) => (Line: l, Index: i))
                .Where(x => x.Line.TaxCodeId != null && revisionIds.Contains(x.Line.TaxCodeId!)).ToList()))
            .Where(x => x.Lines.Count > 0)
            .Select(x => new
            {
                journalId = x.Journal.Id,
                memo = x.Journal.Memo,
                accountingDate = x.Journal.EffectiveDate,
                lines = x.Lines.Select(l => new { lineIndex = l.Index, amount = l.Line.Debit - l.Line.Credit }),
            })
            .OrderBy(x => x.journalId)
            .ToList();
        return new { code, effectiveFrom, count = openDocuments.Count, openDocuments };
    }

    public (TaxRulePublication?, string?, string?) DraftPublication(CurrentUser user, string taxCodeId, DraftTaxPublicationRequest request)
    {
        var anchor = taxCodes.Find(taxCodeId);
        if (anchor is null) return (null, "TAX_CODE_NOT_FOUND", $"Tax code {taxCodeId} does not exist.");
        var effectiveFrom = request.EffectiveFrom ?? DateOnly.FromDateTime(DateTime.UtcNow);
        // 032 edge rules carry over: zero/exempt revisions need a reason and must carry rate 0
        var err = (request.RatePct < 0 ? "RatePct must be >= 0." : null)
            ?? (request.Basis is TaxBasis.Zero or TaxBasis.Exempt && string.IsNullOrWhiteSpace(request.Reason)
                ? "A reason is required for Zero or Exempt basis tax codes." : null)
            ?? (request.Basis is TaxBasis.Zero or TaxBasis.Exempt && request.RatePct != 0m
                ? "Zero-rated and exempt tax codes must carry rate 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (OverlapsForPublication(anchor.Code, effectiveFrom, request.EffectiveTo))
            return (null, "TAX_CODE_OVERLAP",
                $"Tax code {anchor.Code} already has an effective range overlapping {effectiveFrom:yyyy-MM-dd}..{request.EffectiveTo?.ToString("yyyy-MM-dd") ?? "open end"}.");

        var seq = Scoped<TaxRulePublication>().Count(p => p.Code == anchor.Code) + 1;
        var publication = new TaxRulePublication($"{anchor.Code}:PUB:{seq}", ec.TenantId, ec.EntityId,
            anchor.Code, request.RatePct, request.Basis, request.Recoverable, effectiveFrom, request.EffectiveTo,
            request.Reason?.Trim(), TaxPublicationStatus.Draft, user.Id);
        db.TaxRulePublications.Add(publication);
        audit.Log(user, "draft", "tax_publication", publication.Id,
            $"Publication {publication.Id} drafted for {publication.Code}: {publication.RatePct:0.##}% ({publication.Basis}), effective {publication.EffectiveFrom:yyyy-MM-dd}, prepared by {user.Email}.");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: "23505",
            ConstraintName: "PK_tax_rule_publications",
        })
        {
            // review fix 2 — {code}:PUB:{n} is deterministic and the PK is global while ids stay
            // unsegmented (R14): the entity-scoped Count pre-check cannot see another entity's
            // same-numbered draft, so the PK is the real guard. Loud 409, never a 500.
            return (null, "TAX_PUBLICATION_STATE_ERROR",
                $"Publication {publication.Id} was created concurrently (global id collision); reload and retry.");
        }
        return (publication, null, null);
    }

    public (object?, string?, string?) ApprovePublication(CurrentUser user, string pubId)
    {
        var publication = Scoped<TaxRulePublication>().FirstOrDefault(p => p.Id == pubId);
        if (publication is null) return (null, "TAX_PUBLICATION_NOT_FOUND", $"Tax rule publication {pubId} does not exist.");
        if (publication.Status != TaxPublicationStatus.Draft)
            return (null, "TAX_PUBLICATION_STATE_ERROR", $"Publication {publication.Id} is already {publication.Status}; terminal publications are immutable evidence.");
        if (publication.PreparedBy == user.Id)
            return (null, "TAX_PUBLICATION_APPROVAL_ERROR", "Maker-checker: the preparer cannot approve their own tax rule publication.");
        if (OverlapsForPublication(publication.Code, publication.EffectiveFrom, publication.EffectiveTo))
            return (null, "TAX_CODE_OVERLAP",
                $"Tax code {publication.Code} has an effective range overlapping {publication.EffectiveFrom:yyyy-MM-dd}..{publication.EffectiveTo?.ToString("yyyy-MM-dd") ?? "open end"}; the draft cannot publish.");

        // materialize the landed Version++ revision row — until this moment the draft rule simply
        // does not exist for the effective-dated engine (042 AC1). The revision inherits the
        // family's jurisdiction (revisions of a code share it — 032).
        var anchor = Scoped<TaxCode>().First(c => c.Code == publication.Code);
        var version = taxCodes.NextVersion(publication.Code);
        var revision = new TaxCode($"TC-{publication.Code}-V{version}", ec.TenantId, ec.EntityId,
            publication.Code, anchor.Jurisdiction, publication.RatePct, publication.Basis,
            publication.Recoverable, publication.EffectiveFrom, publication.EffectiveTo, version, user.Id, DateTimeOffset.UtcNow);
        taxCodes.Add(revision);

        // 042 supersede: the approved successor closes an open-ended predecessor at its own
        // from-date (day precision — ranges stay disjoint) in the SAME SaveChanges; the ERP
        // meaning of a revision, and the only way the seeded open-ended rules can ever change
        foreach (var predecessor in taxCodes.ByCode(publication.Code)
                     .Where(t => t.EffectiveTo == null && t.EffectiveFrom < publication.EffectiveFrom))
            db.TaxCodes.Entry(predecessor).CurrentValues.SetValues(
                predecessor with { EffectiveTo = publication.EffectiveFrom.AddDays(-1) });

        var preview = PreviewCore(publication.Code, publication.EffectiveFrom);
        var published = publication with
        {
            Status = TaxPublicationStatus.Published,
            ApprovedBy = user.Id,
            ApprovedAt = DateTimeOffset.UtcNow,
            PublishedRevisionId = revision.Id,
            ImpactJson = JsonSerializer.Serialize(preview, JsonOpts),
        };
        db.TaxRulePublications.Entry(publication).CurrentValues.SetValues(published);
        audit.Log(user, "publish", "tax_publication", publication.Id,
            $"Publication {publication.Id} approved and published by {user.Email}: revision {revision.Id} ({publication.RatePct:0.##}%, effective {publication.EffectiveFrom:yyyy-MM-dd}), impact preview over {PublicationCount(published.ImpactJson)} open document(s); posted history untouched.");
        audit.Emit(user, "finance.taxrule.published",
            new { publicationId = publication.Id, code = publication.Code, revisionId = revision.Id, effectiveFrom = publication.EffectiveFrom, approver = user.Id });
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateConcurrencyException)
        {
            // status is a concurrency token — a stale approve of an already-published rule writes nothing
            return (null, "TAX_PUBLICATION_STATE_ERROR", $"Publication {publication.Id} was resolved concurrently; reload and re-decide.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: "23505",
            ConstraintName: "PK_tax_codes",
        })
        {
            // review fix 2 — NextVersion is entity-scoped, the revision id PK is global (R14):
            // two publishes (or another entity's revision) can claim the same TC-<code>-V<n>;
            // the loser commits nothing (revision + status flip + audit are one SaveChanges)
            return (null, "TAX_PUBLICATION_STATE_ERROR",
                $"Revision {revision.Id} already exists globally; this publish lost the race and committed nothing — reload and re-decide.");
        }
        return (PublicationProjection(published, preview), null, null);
    }

    private static int PublicationCount(string? impactJson)
    {
        if (string.IsNullOrEmpty(impactJson)) return 0;
        using var doc = JsonDocument.Parse(impactJson);
        return doc.RootElement.GetProperty("count").GetInt32();
    }

    // 042 — the publication-path overlap guard with supersede semantics: an open-ended revision
    // that starts BEFORE the candidate is the revision the candidate replaces (closed at
    // approval), so it cannot block; a candidate starting at/before the open end still competes
    // with it and is refused (032 AC1). Direct revision registration keeps the strict Overlaps.
    private bool OverlapsForPublication(string code, DateOnly from, DateOnly? to) =>
        taxCodes.ByCode(code).Any(t => !(t.EffectiveTo == null && t.EffectiveFrom < from)
            && t.EffectiveFrom <= (to ?? DateOnly.MaxValue)
            && (t.EffectiveTo == null || t.EffectiveTo >= from));

    private static object PublicationProjection(TaxRulePublication p, object? preview) => new
    {
        p.Id, p.Code, p.RatePct, basis = p.Basis.ToString(), p.Recoverable, p.EffectiveFrom, p.EffectiveTo,
        p.Reason, status = p.Status.ToString(), p.PreparedBy, p.ApprovedBy, p.ApprovedAt, p.PublishedRevisionId,
        impactPreview = preview,
    };

    // ---------- 036/041: mappings, workpapers, reconciliation ----------

    public object ListMappings(string? jurisdictionCode) =>
        (string.IsNullOrWhiteSpace(jurisdictionCode)
            ? Scoped<TaxReturnMapping>().OrderBy(m => m.JurisdictionCode).ThenBy(m => m.Version).ToList()
            : Scoped<TaxReturnMapping>().Where(m => m.JurisdictionCode == jurisdictionCode).OrderBy(m => m.Version).ToList())
        .Select(MappingProjection).ToList();

    public (object?, string?, string?) CreateMapping(CurrentUser user, CreateTaxReturnMappingRequest request)
    {
        if (Scoped<TaxJurisdiction>().FirstOrDefault(j => j.Code == request.JurisdictionCode) is null)
            return (null, "TAX_JURISDICTION_NOT_FOUND", $"Tax jurisdiction {request.JurisdictionCode} does not exist.");
        if (request.Boxes.Count == 0) return (null, "VALIDATION_ERROR", "At least one return box mapping is required.");
        foreach (var box in request.Boxes)
        {
            var boxErr = Guards.Check(box.Box, "Box", 50) ?? Guards.Check(box.TaxCodeCode, "TaxCodeCode", 50)
                ?? (box.Direction is not ("output" or "input") ? "Direction must be 'output' or 'input'." : null);
            if (boxErr is not null) return (null, "VALIDATION_ERROR", boxErr);
            if (!Scoped<TaxCode>().Any(c => c.Code == box.TaxCodeCode))
                return (null, "TAX_CODE_NOT_FOUND", $"Tax code {box.TaxCodeCode} does not exist.");
        }
        var version = Scoped<TaxReturnMapping>().Where(m => m.JurisdictionCode == request.JurisdictionCode)
            .Select(m => (int?)m.Version).Max() ?? 0;
        var mapping = new TaxReturnMapping(numbers.Next("TRN"), ec.TenantId, ec.EntityId,
            request.JurisdictionCode, version + 1,
            JsonSerializer.Serialize(request.Boxes, JsonOpts), user.Id, DateTimeOffset.UtcNow);
        db.TaxReturnMappings.Add(mapping);
        audit.Log(user, "create", "tax_return_mapping", mapping.Id,
            $"Return mapping {mapping.Id} v{mapping.Version} created for {mapping.JurisdictionCode}: {request.Boxes.Count} box assignment(s). A changed mapping is a new version — existing snapshots are never altered.");
        db.SaveChanges();
        return (MappingProjection(mapping), null, null);
    }

    // FINDING-1 contract: mappings expose the stored boxesJson as a `boxes` array — the shape the
    // workpaper rows and the web client type already use; a raw JSON string crashes the UI
    private object MappingProjection(TaxReturnMapping m) => new
    {
        m.Id, m.JurisdictionCode, m.Version,
        boxes = JsonSerializer.Deserialize<List<MappingBoxShape>>(m.BoxesJson, JsonOpts) ?? [],
    };

    public object ListWorkpapers(string periodId) =>
        Scoped<TaxWorkpaper>().Where(w => w.PeriodId == periodId).OrderBy(w => w.CreatedAt).ThenBy(w => w.Id).ToList()
            .Select(w => WorkpaperProjection(w)).ToList();

    public (object?, string?, string?) CreateWorkpaper(CurrentUser user, string periodId, CreateTaxWorkpaperRequest request)
    {
        var period = Scoped<FiscalPeriod>().FirstOrDefault(p => p.Id == periodId);
        if (period is null) return (null, "PERIOD_NOT_FOUND", "Fiscal period not found.");
        var mapping = Scoped<TaxReturnMapping>().FirstOrDefault(m => m.Id == request.MappingId);
        if (mapping is null) return (null, "TAX_MAPPING_NOT_FOUND", $"Return mapping {request.MappingId} does not exist.");
        var id = $"{mapping.Id}:{periodId}";
        if (Scoped<TaxWorkpaper>().Any(w => w.Id == id))
            return (null, "TAX_WORKPAPER_EXISTS", $"Period {periodId} already has a workpaper for mapping {mapping.Id} v{mapping.Version}; recreate only through a new mapping version.");

        var components = PeriodComponents(period.StartDate, period.EndDate);
        var boxes = JsonSerializer.Deserialize<List<MappingBoxShape>>(mapping.BoxesJson, JsonOpts) ?? [];
        var byFamily = FamilyLookup();
        var snapshot = boxes.Select(box => new
        {
            box = box.Box,
            sources = components.Where(c => byFamily.GetValueOrDefault(c.TaxCodeId) == box.TaxCodeCode)
                .Select(c => new { sourceId = c.SourceId, journalId = c.JournalId, lineIndex = c.LineIndex, amount = c.Amount }).ToList(),
            amount = components.Where(c => byFamily.GetValueOrDefault(c.TaxCodeId) == box.TaxCodeCode).Sum(c => c.Amount),
        }).Where(b => b.sources.Count > 0).ToList();
        var mappedSources = snapshot.Sum(b => b.sources.Count);

        var workpaper = new TaxWorkpaper(id, ec.TenantId, ec.EntityId, periodId, mapping.Id, mapping.Version,
            mapping.JurisdictionCode, JsonSerializer.Serialize(snapshot, JsonOpts),
            mappedSources, snapshot.Sum(b => b.amount), user.Id, DateTimeOffset.UtcNow);
        db.TaxWorkpapers.Add(workpaper);
        audit.Log(user, "create", "tax_workpaper", workpaper.Id,
            $"Workpaper {workpaper.Id} created for period {period.Name} from mapping {mapping.Id} v{mapping.Version}: {mappedSources} source component(s) across {snapshot.Count} box(es), total {workpaper.Total:0.00}.");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: "23505",
            ConstraintName: "PK_tax_workpapers",
        })
        {
            // review fix 2 — deterministic {mappingId}:{periodId} id, global PK (R14); the scoped
            // pre-check cannot see another entity's same-named workpaper
            return (null, "TAX_WORKPAPER_EXISTS",
                $"Period {periodId} already has a workpaper for mapping {mapping.Id} (created concurrently); recreate only through a new mapping version.");
        }
        return (WorkpaperProjection(workpaper), null, null);
    }

    private object WorkpaperProjection(TaxWorkpaper w)
    {
        using var doc = JsonDocument.Parse(w.BoxesJson);
        // materialize INSIDE the using scope — JsonElement dies with the document
        var boxes = doc.RootElement.EnumerateArray().Select(b => new
        {
            box = b.GetProperty("box").GetString(),
            amount = b.GetProperty("amount").GetDecimal(),
            sources = b.GetProperty("sources").EnumerateArray().Select(s => new
            {
                sourceId = s.GetProperty("sourceId").GetString(),
                journalId = s.GetProperty("journalId").GetString(),
                amount = s.GetProperty("amount").GetDecimal(),
            }).ToList(),
        }).ToList();
        return new
        {
            w.Id, w.PeriodId, w.MappingId, w.MappingVersion, w.JurisdictionCode, boxes,
            w.SourceCount, w.Total, w.CreatedBy, w.CreatedAt,
        };
    }

    // 041 — flag-only reconciliation: compares the CURRENT GL components with the chosen
    // workpaper snapshot; missing/duplicate source lines carry id + amount; unexplained =
    // the residual after the flags explain it. Reads never write.
    public (object?, string?, string?) Reconcile(string periodId)
    {
        var period = Scoped<FiscalPeriod>().FirstOrDefault(p => p.Id == periodId);
        if (period is null) return (null, "PERIOD_NOT_FOUND", "Fiscal period not found.");
        var workpaper = Scoped<TaxWorkpaper>().Where(w => w.PeriodId == periodId)
            .OrderByDescending(w => w.CreatedAt).ThenByDescending(w => w.Id).FirstOrDefault();
        if (workpaper is null)
            return (null, "TAX_WORKPAPER_NOT_FOUND", $"Period {periodId} has no tax workpaper to reconcile against; create one from a return mapping first.");

        var gl = PeriodComponents(period.StartDate, period.EndDate);
        var snapshot = SnapshotSources(workpaper.BoxesJson);
        var snapshotIds = snapshot.Select(s => s.SourceId).ToHashSet();

        // missing = a GL component the snapshot never counted; duplicate = a source the snapshot
        // counted more than once (duplicated mapping entries). glTotal − returnTotal equals
        // Σmissing − Σ(count−1)×dupAmount, so the duplicate over-count combines with the OPPOSITE
        // sign to the missing sum — review fix 1 (the old single-sum formula reported +20.00
        // unexplained on the double-counted fixture instead of the true 0).
        var missing = gl.Where(c => !snapshotIds.Contains(c.SourceId))
            .Select(c => new ReconFlag("missing", c.SourceId, c.Amount)).ToList();
        var duplicates = snapshot.GroupBy(s => s.SourceId).Where(g => g.Count() > 1)
            .Select(g => (Flag: new ReconFlag("duplicate", g.Key, g.First().Amount),
                OverCount: (g.Count() - 1) * g.First().Amount)).ToList();
        var flags = missing.Concat(duplicates.Select(d => d.Flag)).ToList();

        var glTotal = gl.Sum(c => c.Amount);
        var returnTotal = snapshot.Sum(s => s.Amount);
        var unexplained = glTotal - returnTotal - missing.Sum(f => f.Amount)
            + duplicates.Sum(d => d.OverCount);
        var recon = new
        {
            periodId, workpaperId = workpaper.Id, workpaper.MappingId, workpaper.MappingVersion, workpaper.JurisdictionCode,
            glTotal, returnTotal, unexplainedDifference = unexplained,
            flags, checkedAt = DateTimeOffset.UtcNow,
        };
        return (recon, null, null);
    }

    // ---------- 039: recovery classifications ----------

    public (TaxRecoveryClassification?, string?, string?) CreateClassification(CurrentUser user, CreateRecoveryClassificationRequest request)
    {
        var journal = Scoped<Journal>().FirstOrDefault(j => j.Id == request.JournalId);
        if (journal is null) return (null, "JOURNAL_NOT_FOUND", "Journal not found.");
        if (journal.Status != JournalStatus.Posted)
            return (null, "TAX_RECOVERY_STATE_ERROR", $"Journal {journal.Id} is not posted; recovery decisions classify final components only.");
        if (request.LineIndex < 0 || request.LineIndex >= journal.Lines.Count)
            return (null, "VALIDATION_ERROR", $"LineIndex {request.LineIndex} is out of range for journal {journal.Id} ({journal.Lines.Count} line(s)).");
        if (request.RecoverablePct is < 0 or > 100)
            return (null, "VALIDATION_ERROR", "RecoverablePct must be between 0 and 100.");
        var line = journal.Lines[request.LineIndex];
        if (line.TaxAmount == 0m || string.IsNullOrWhiteSpace(line.TaxCodeId))
            return (null, "TAX_RECOVERY_STATE_ERROR", $"Line {request.LineIndex} of journal {journal.Id} carries no tax component to classify.");
        if (line.AccountCode is OutputVatAccount or InputVatAccount)
            return (null, "TAX_RECOVERY_STATE_ERROR", $"Line {request.LineIndex} is a VAT control line; classify the source line instead.");
        var revision = taxCodes.Find(line.TaxCodeId!);
        if (revision is null) return (null, "TAX_CODE_NOT_FOUND", $"Tax code {line.TaxCodeId} does not exist.");
        var account = Scoped<Account>().FirstOrDefault(a => a.Code == line.AccountCode);
        if (account is { Type: AccountType.Revenue })
            return (null, "TAX_RECOVERY_STATE_ERROR", $"Line {request.LineIndex} is output tax (revenue side); recovery decisions apply to input tax only.");
        if (!revision.Recoverable)
            return (null, "TAX_RECOVERY_STATE_ERROR",
                $"Tax code {revision.Code} is non-recoverable; the whole component stays in cost and no recovery decision is required.");

        var id = $"TRC:{journal.Id}:{request.LineIndex}";
        if (Scoped<TaxRecoveryClassification>().Any(c => c.Id == id))
            return (null, "TAX_RECOVERY_STATE_ERROR", $"Line {request.LineIndex} of journal {journal.Id} already has a recovery classification ({id}); re-decisions are new corrections, never overwrites.");

        // exact split by construction: non = source − recoverable (039 AC1)
        var recoverable = TaxMath.Component(line.TaxAmount, request.RecoverablePct, TaxRoundingMethod.HalfUp);
        var classification = new TaxRecoveryClassification(id, ec.TenantId, ec.EntityId, journal.Id, request.LineIndex,
            revision.Id, line.TaxAmount, request.RecoverablePct, recoverable, line.TaxAmount - recoverable,
            request.Reason, user.Id, DateTimeOffset.UtcNow);
        db.TaxRecoveryClassifications.Add(classification);
        audit.Log(user, "create", "tax_recovery_classification", classification.Id,
            $"Recovery classification {id}: {classification.RecoverablePct:0.##}% of {classification.SourceAmount:0.00} → recoverable {classification.RecoverableAmount:0.00} + nonrecoverable {classification.NonrecoverableAmount:0.00} (exact split) by {user.Email}.");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: "23505",
            ConstraintName: "PK_tax_recovery_classifications",
        })
        {
            // review fix 2 — deterministic TRC:{journal}:{line} id, global PK (R14)
            return (null, "TAX_RECOVERY_STATE_ERROR",
                $"Line {request.LineIndex} of journal {journal.Id} got a recovery classification concurrently ({id}); re-decisions are new corrections, never overwrites.");
        }
        return (classification, null, null);
    }

    public (object?, string?, string?) RecoveryView(string periodId)
    {
        var period = Scoped<FiscalPeriod>().FirstOrDefault(p => p.Id == periodId);
        if (period is null) return (null, "PERIOD_NOT_FOUND", "Fiscal period not found.");
        var byFamily = FamilyLookup();
        var components = PeriodComponents(period.StartDate, period.EndDate).ToList();
        var required = components.Where(c => RequiresRecoveryDecision(c)).ToList();
        var classifications = Scoped<TaxRecoveryClassification>()
            .Where(c => required.Select(r => r.JournalId).Distinct().Contains(c.JournalId)).ToList();
        var classifiedIds = classifications.Select(c => c.Id).ToHashSet();
        var unclassified = required.Where(c => !classifiedIds.Contains($"TRC:{c.JournalId}:{c.LineIndex}"))
            .Select(c => new { journalId = c.JournalId, lineIndex = c.LineIndex, sourceId = c.SourceId, amount = c.Amount }).ToList();
        var view = new
        {
            periodId, period = period.Name,
            classifications,
            unclassified,
            heldFromReporting = unclassified.Count,
        };
        return (view, null, null);
    }

    // 039: input-tax components on a recoverable code carry a REQUIRED recovery decision —
    // output tax and non-recoverable codes never need one
    private bool RequiresRecoveryDecision(TaxComponent c)
    {
        if (c.AccountCode == OutputVatAccount || c.AccountCode == InputVatAccount) return false;
        var account = Scoped<Account>().FirstOrDefault(a => a.Code == c.AccountCode);
        if (account is { Type: AccountType.Revenue }) return false;
        var revision = taxCodes.Find(c.TaxCodeId);
        return revision is { Recoverable: true };
    }

    // ---------- 040: withholding ----------

    public object ListWithholdings() => Scoped<WithholdingLiability>().OrderBy(w => w.Id).ToList();

    public (WithholdingLiability?, string?, string?) ComputeWithholding(CurrentUser user, CreateWithholdingRequest request)
    {
        var err = Guards.Check(request.PaymentRef, "PaymentRef", 200)
            ?? Guards.Check(request.CounterpartyId, "CounterpartyId", 200)
            ?? (request.Basis < 0 ? "Basis must be >= 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var jurisdiction = Scoped<TaxJurisdiction>().FirstOrDefault(j => j.Code == request.JurisdictionCode);
        if (jurisdiction is null)
            return (null, "TAX_JURISDICTION_NOT_FOUND", $"Tax jurisdiction {request.JurisdictionCode} does not exist.");
        var profile = Scoped<TaxProfile>().FirstOrDefault(p => p.JurisdictionCode == jurisdiction.Code && p.Treatment == TaxTreatment.Withholding);
        if (profile is null || profile.WithholdingRatePct is not > 0)
            return (null, "WITHHOLDING_PROFILE_MISSING",
                $"Jurisdiction {jurisdiction.Code} has no effective withholding profile; the computation is blocked per policy (040 AC2).");
        var certificate = GateWithholdingCertificate(request, jurisdiction.Code);
        if (certificate is not null) return (null, certificate.Value.code, certificate.Value.message);

        var withheld = TaxMath.Component(request.Basis, profile.WithholdingRatePct.Value, jurisdiction.RoundingMethod);
        var liability = new WithholdingLiability(numbers.Next("WHL"), ec.TenantId, ec.EntityId,
            request.PaymentRef.Trim(), jurisdiction.Code, request.CounterpartyId, request.Basis,
            profile.WithholdingRatePct.Value, withheld, jurisdiction.RoundingMethod, request.CertificateRef!.Trim(),
            user.Id, DateTimeOffset.UtcNow);
        db.WithholdingLiabilities.Add(liability);
        audit.Log(user, "create", "withholding_liability", liability.Id,
            $"Withholding liability {liability.Id} computed for payment {liability.PaymentRef}: {liability.Basis:0.00} × {liability.RatePct:0.##}% = {liability.Withheld:0.00} ({liability.Method}), certificate {liability.CertificateRef}.");
        db.SaveChanges();
        return (liability, null, null);
    }

    private (string code, string message)? GateWithholdingCertificate(CreateWithholdingRequest request, string jurisdictionCode)
    {
        const string code = "WITHHOLDING_CERTIFICATE_REQUIRED";
        if (string.IsNullOrWhiteSpace(request.CertificateRef))
            return (code, $"A withholding certificate is required for jurisdiction {jurisdictionCode}; none was supplied (040 AC2).");
        var evidence = Scoped<TaxEvidence>().FirstOrDefault(e => e.EvidenceRef == request.CertificateRef);
        if (evidence is null)
            return (code, $"Certificate '{request.CertificateRef}' does not exist for this legal entity (040 AC2).");
        if (evidence.Kind != TaxEvidenceKind.Withholding)
            return (code, $"Certificate '{evidence.EvidenceRef}' is a {evidence.Kind} certificate, not a withholding certificate (040 AC2).");
        if (evidence.JurisdictionCode != jurisdictionCode)
            return (code, $"Certificate '{evidence.EvidenceRef}' covers jurisdiction {evidence.JurisdictionCode}, not {jurisdictionCode} (040 AC2).");
        if (!string.Equals(evidence.CounterpartyId, request.CounterpartyId, StringComparison.Ordinal))
            return (code, $"Certificate '{evidence.EvidenceRef}' covers counterparty {evidence.CounterpartyId}, not {request.CounterpartyId} (040 AC2).");
        if (evidence.ValidFrom > request.TestDate || evidence.ValidTo < request.TestDate)
            return (code,
                $"Certificate '{evidence.EvidenceRef}' is valid {evidence.ValidFrom:yyyy-MM-dd}..{evidence.ValidTo:yyyy-MM-dd} and is missing or expired for the transaction on {request.TestDate:yyyy-MM-dd} (040 AC2).");
        return null;
    }

    // ---------- 037/038: monitors ----------

    public object EinvoiceBoard()
    {
        var submissions = Scoped<EinvoiceSubmission>().OrderBy(s => s.SubmittedAt).ToList();
        var counts = submissions.GroupBy(s => s.Status)
            .ToDictionary(g => g.Key.ToString(), g => g.Count());
        return new
        {
            counts,
            submissions = submissions.Select(s => new
            {
                s.Id, s.InvoiceId, s.Jurisdiction, s.SchemaVersion, s.CorrelationId, status = s.Status.ToString(),
                s.ErrorsJson, s.SubmittedBy, s.SubmittedAt,
            }),
        };
    }

    // 038: SAF-T-style structured export — approved schema only; superseded versions are blocked
    // naming the approved one (finadmin:export itself stays deferred with Q-F5, tax:read gates this)
    private static readonly string[] ApprovedAuditSchemas = ["SAF-T-BD-2026"];
    private static readonly (string Schema, string SupersededBy)[] SupersededAuditSchemas = [("SAF-T-BD-2025", "SAF-T-BD-2026")];

    public (object?, string?, string?) AuditExport(CurrentUser user, string? schema, string periodId)
    {
        if (Guards.Check(schema, "Schema", 100) is { } schemaError) return (null, "VALIDATION_ERROR", schemaError);
        var trimmed = schema!.Trim();
        if (SupersededAuditSchemas.Any(s => s.Schema == trimmed))
            return (null, "TAX_AUDIT_SCHEMA_UNSUPPORTED",
                $"Schema {trimmed} is superseded; the currently approved schema is {SupersededAuditSchemas.First(s => s.Schema == trimmed).SupersededBy} — an authorized re-selection with logged rationale is required (038 AC2).");
        if (!ApprovedAuditSchemas.Contains(trimmed))
            return (null, "TAX_AUDIT_SCHEMA_UNSUPPORTED",
                $"Schema {trimmed} is not an approved audit export schema; approved: {string.Join(", ", ApprovedAuditSchemas)} (038 AC2).");
        var period = Scoped<FiscalPeriod>().FirstOrDefault(p => p.Id == periodId);
        if (period is null) return (null, "PERIOD_NOT_FOUND", "Fiscal period not found.");

        var journals = Scoped<Journal>().Where(j => j.Status == JournalStatus.Posted).ToList()
            .Where(j => j.EffectiveDate >= period.StartDate && j.EffectiveDate <= period.EndDate)
            .OrderBy(j => j.Id).ToList();
        var lines = journals.SelectMany(j => j.Lines).ToList();
        var outputVat = lines.Where(l => l.AccountCode == OutputVatAccount).Sum(l => l.Credit - l.Debit);
        var inputVat = lines.Where(l => l.AccountCode == InputVatAccount).Sum(l => l.Debit - l.Credit);
        var taxComponents = lines.Count(l => l.TaxAmount != 0m);
        var export = new
        {
            schema = trimmed,
            schemaVersion = "1.0",
            period = new { period.Id, period.Name, period.StartDate, period.EndDate },
            entity = ec.EntityId,
            generatedAt = DateTimeOffset.UtcNow,
            validation = "passed",
            recordCounts = new
            {
                taxCodeRevisions = Scoped<TaxCode>().Count(),
                postedJournals = journals.Count,
                taxComponents,
                einvoiceSubmissions = Scoped<EinvoiceSubmission>().Count(),
            },
            totals = new { outputVat, inputVat, taxComponents = lines.Where(l => l.TaxAmount != 0m).Sum(l => l.TaxAmount) },
            lineage = journals.Select(j => j.Id).ToList(),
        };
        audit.Log(user, "export", "tax_audit_export", period.Id,
            $"Tax audit export generated for {trimmed} over period {period.Name}: {journals.Count} journal(s), {taxComponents} component(s).");
        db.SaveChanges();
        return (export, null, null);
    }

    // ---------- shared helpers ----------

    private IQueryable<T> Scoped<T>() where T : class
    {
        var set = db.Set<T>();
        return set.Where(t => EF.Property<string>(t, "TenantId") == ec.TenantId
            && EF.Property<string>(t, "LegalEntityId") == ec.EntityId);
    }

    private Dictionary<string, string> FamilyLookup() =>
        Scoped<TaxCode>().Select(c => new { c.Id, c.Code }).ToDictionary(x => x.Id, x => x.Code);

    // a posted tax component: any non-control line carrying a signed rounded tax amount
    // (control lines mirror their source and are excluded so totals never double-count)
    private sealed record TaxComponent(string JournalId, int LineIndex, string SourceId, string AccountCode,
        string TaxCodeId, decimal Amount);

    private List<TaxComponent> PeriodComponents(DateOnly start, DateOnly end)
    {
        var journals = Scoped<Journal>().Where(j => j.Status == JournalStatus.Posted).ToList()
            .Where(j => j.EffectiveDate >= start && j.EffectiveDate <= end) // EffectiveDate coalesce runs in memory
            .OrderBy(j => j.Id).ToList();
        return journals.SelectMany(j => j.Lines.Select((l, i) => (Line: l, Index: i))
                .Where(x => x.Line.TaxAmount != 0m && x.Line.TaxCodeId != null
                    && x.Line.AccountCode is not OutputVatAccount and not InputVatAccount)
                .Select(x => new TaxComponent(j.Id, x.Index, $"{j.Id}:{x.Index}", x.Line.AccountCode,
                    x.Line.TaxCodeId!, x.Line.TaxAmount)))
            .OrderBy(c => c.SourceId).ToList();
    }

    private List<SnapshotSource> SnapshotSources(string boxesJson)
    {
        var boxes = JsonSerializer.Deserialize<List<SnapshotBox>>(boxesJson, JsonOpts) ?? [];
        return boxes.SelectMany(b => b.Sources ?? []).ToList();
    }

    private sealed record MappingBoxShape(string Box, string TaxCodeCode, string Direction);
    private sealed record SnapshotSource(string SourceId, string JournalId, int LineIndex, decimal Amount);
    private sealed record SnapshotBox(string Box, decimal Amount, List<SnapshotSource>? Sources);
    private sealed record ReconFlag(string Kind, string SourceId, decimal Amount);
}
