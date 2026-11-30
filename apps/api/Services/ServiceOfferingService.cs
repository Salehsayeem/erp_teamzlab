using System.Text.Json;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// ASSETS-deep P6 — catalog (021), installed base (022), entitlements (025), taxonomy (033).
// Catalog maintenance (assets:write) is separated from request resolution (cases:read) per
// 021's security note; entitlements can never be altered by request-level users — rule
// maintenance is assets:write, determinations are cases:write and only EVALUATE.
public sealed class ServiceOfferingService(
    IServiceBackboneRepository repo, INumberSeries numbers, IAuditRepository audit, EntityContext ec) : IServiceOfferingService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // --- 021 offerings ---------------------------------------------------------------

    public (object? data, string? code, string? message) CreateOffering(CurrentUser user, CreateServiceOfferingRequest request)
    {
        var err = Guards.Check(request.Code, "Code") ?? Guards.Check(request.Name, "Name")
            ?? Guards.Check(request.Category, "Category")
            ?? (request.Channels.Count == 0 ? "At least one channel is required." : null)
            ?? (request.Version < 1 ? "Version must be >= 1." : null)
            ?? (repo.FindOfferingVersion(request.Code, request.Version) is not null
                ? $"Offering {request.Code} version {request.Version} already exists." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);

        var now = DateTimeOffset.UtcNow;
        var offering = new ServiceOffering(numbers.Next("SOF"), ec.TenantId, ec.EntityId,
            request.Code, request.Name, request.Version, request.Category, [.. request.Channels],
            request.DefaultPriority, OfferingStatus.Active, request.EffectiveFrom, request.EffectiveTo,
            user.Id, now);
        repo.AddOffering(offering);
        audit.Log(user, "create", "service_offering", offering.Id,
            $"Offering {request.Code} v{request.Version} ({request.Category}) active from {request.EffectiveFrom:u} — effective-dated catalog change (021)");
        repo.Save();
        return (ProjOffering(offering), null, null);
    }

    public object ListOfferings() => repo.AllOfferings().Select(ProjOffering).ToList();

    // AC1/AC2 + edge: the highest ACTIVE version inside its window resolves for new intake;
    // retired/expired rows resolve to OFFERING_NOT_ACTIVE but stay listed (history).
    public (object? data, string? code, string? message) ResolveOffering(string channel, string category, string? code)
    {
        var err = Guards.Check(channel, "Channel") ?? Guards.Check(category, "Category");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var now = DateTimeOffset.UtcNow;
        var candidates = repo.AllOfferings().Where(o => o.Category == category
            && (code is null || o.Code == code)
            && o.Status == OfferingStatus.Active
            && o.EffectiveFrom <= now
            && (o.EffectiveTo == null || now <= o.EffectiveTo));
        var active = candidates.OrderByDescending(o => o.Version).ToList();
        if (active.Count > 0)
            return active.Any(o => o.Channels.Contains(channel))
                ? (ProjOffering(active.First(o => o.Channels.Contains(channel))), null, null)
                : (null, "OFFERING_CHANNEL_INVALID",
                    $"No active offering in category '{category}' accepts channel '{channel}' (021 AC3).");
        return repo.AllOfferings().Any(o => o.Category == category && (code is null || o.Code == code))
            ? (null, "OFFERING_NOT_ACTIVE",
                $"Offering '{code ?? category}' is retired or expired — new intake resolves to the inactive-offering exception (021 edge).")
            : (null, "OFFERING_NOT_FOUND", "No offering exists for that category/code.");
    }

    public (object? data, string? code, string? message) RetireOffering(CurrentUser user, string offeringId)
    {
        var offering = repo.FindOffering(offeringId);
        if (offering is null) return (null, "OFFERING_NOT_FOUND", "Service offering not found.");
        if (offering.Status == OfferingStatus.Retired)
            return (null, "ASSET_STATE_ERROR", $"Offering {offeringId} is already retired.");
        repo.SetOfferingStatus(offering, OfferingStatus.Retired);
        audit.Log(user, "retire", "service_offering", offeringId,
            $"Offering {offering.Code} v{offering.Version} retired — visible on history only (021 AC2)");
        repo.Save();
        return (ProjOffering(offering), null, null);
    }

    // --- 022 installed base ----------------------------------------------------------

    public (object? data, string? code, string? message) CreateInstalledBase(CurrentUser user, CreateInstalledBaseAssetRequest request)
    {
        var err = Guards.Check(request.AccountId, "AccountId") ?? Guards.Check(request.Serial, "Serial")
            ?? Guards.Check(request.Tag, "Tag") ?? Guards.Check(request.Model, "Model")
            ?? (request.Status is null ? "Status is required." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        // AC2: the account link is access-checked — an out-of-scope account id does not resolve
        if (repo.FindCustomer(request.AccountId) is null)
            return (null, "ACCOUNT_NOT_ACCESSIBLE", "The caller cannot access that account (not found in scope).");
        // AC1: configurable serial-uniqueness scope; the manufacturer serial is preserved AS ENTERED.
        // shortcut: account/tenant scopes are app-side checks only — the unconditional entity-scope
        // unique index below also serializes account-scope same-serial races to 409; accepted at
        // pilot scale until a per-scope index design lands
        var scope = request.SerialScope ?? "entity";
        if (scope is not ("entity" or "tenant" or "account"))
            return (null, "VALIDATION_ERROR", "SerialScope must be entity, tenant or account.");
        var clash = scope switch
        {
            "tenant" => repo.InstalledBaseTenantWide(request.Serial).Count > 0,
            "account" => repo.InstalledBaseBySerial(request.Serial, request.AccountId).Count > 0,
            _ => repo.InstalledBaseBySerial(request.Serial, null).Count > 0,
        };
        if (clash) return (null, "SERIAL_DUPLICATE",
            $"Serial '{request.Serial}' is already registered within the '{scope}' uniqueness scope.");

        var asset = new InstalledBaseAsset(numbers.Next("IBA"), ec.TenantId, ec.EntityId,
            request.AccountId, request.Serial, request.Tag, request.Model, request.LocationId,
            request.Status, scope,
            JsonSerializer.Serialize(Array.Empty<IbaHistoryEntry>(), Json), user.Id, DateTimeOffset.UtcNow);
        repo.AddInstalledBase(asset);
        audit.Log(user, "create", "installed_base_asset", asset.Id,
            $"Installed-base {request.Tag} linked to {request.AccountId} (serial preserved as entered, scope '{scope}')");
        try
        {
            repo.Save();
        }
        catch (DbUpdateException) // 23505 on the (tenant, entity, serial) unique index — a racing
        // duplicate (or an account-scope same-serial insert) becomes a 409, never a 500
        {
            return (null, "SERIAL_DUPLICATE",
                $"Serial '{request.Serial}' is already registered within the '{scope}' uniqueness scope.");
        }
        return (ProjIba(asset), null, null);
    }

    public (object? data, string? code, string? message) InstalledBaseDetail(string id)
    {
        var asset = repo.FindInstalledBase(id);
        return asset is null ? (null, "INSTALLED_BASE_NOT_FOUND", "Installed-base asset not found.") : (ProjIba(asset), null, null);
    }

    // AC3: status/location history is effective-dated with prior values; the record keeps the trail.
    public (object? data, string? code, string? message) ChangeInstalledBaseState(CurrentUser user, string id, IbaStatusChangeRequest request)
    {
        var asset = repo.FindInstalledBase(id);
        if (asset is null) return (null, "INSTALLED_BASE_NOT_FOUND", "Installed-base asset not found.");
        if (Guards.Check(request.Status, "Status") is { } missing) return (null, "VALIDATION_ERROR", missing);
        var history = JsonSerializer.Deserialize<List<IbaHistoryEntry>>(asset.HistoryJson, Json) ?? [];
        var effectiveAt = request.EffectiveAt.ToUniversalTime();
        history.Add(new IbaHistoryEntry(effectiveAt, request.Status, request.LocationId,
            asset.Status, asset.LocationId));
        repo.SetInstalledBaseState(asset, request.Status, request.LocationId,
            JsonSerializer.Serialize(history, Json));
        audit.Log(user, "status-change", "installed_base_asset", id,
            $"{asset.Status}/{asset.LocationId ?? "-"} → {request.Status}/{request.LocationId ?? "-"} effective {effectiveAt:u}");
        repo.Save();
        return (ProjIba(asset), null, null);
    }

    // --- 025 entitlements ------------------------------------------------------------

    public (object? data, string? code, string? message) AddEntitlementRule(CurrentUser user, CreateEntitlementRuleRequest request)
    {
        var err = Guards.Check(request.ContractId, "ContractId")
            ?? (request.ContractVersion < 1 ? "ContractVersion must be >= 1." : null)
            ?? (request.Precedence < 1 ? "Precedence must be >= 1 (lower wins)." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var rule = new EntitlementRule(numbers.Next("ENT"), ec.TenantId, ec.EntityId,
            request.ContractId, request.ContractVersion, request.AccountId, request.AssetTag,
            request.OfferingCode, request.Geography, request.Precedence, request.EffectiveFrom,
            request.EffectiveTo, user.Id, DateTimeOffset.UtcNow);
        repo.AddEntitlementRule(rule);
        audit.Log(user, "create", "entitlement_rule", rule.Id,
            $"Entitlement rule for {request.ContractId} v{request.ContractVersion}, precedence {request.Precedence}");
        repo.Save();
        return (ProjRule(rule), null, null);
    }

    public (object? data, string? code, string? message) DetermineEntitlement(CurrentUser user, EntitlementDeterminationRequest request)
    {
        if (Guards.Check(request.AccountId, "AccountId") is { } missing) return (null, "VALIDATION_ERROR", missing);
        var at = request.At ?? DateTimeOffset.UtcNow;
        var matched = repo.ActiveEntitlementRules(at).Where(r => Matches(r.AccountId, request.AccountId)
                && Matches(r.AssetTag, request.AssetTag)
                && Matches(r.OfferingCode, request.OfferingCode)
                && Matches(r.Geography, request.Geography))
            .OrderBy(r => r.Precedence).ThenBy(r => r.Id).ToList();

        var inputs = new Dictionary<string, object?>
        {
            ["accountId"] = request.AccountId, ["assetTag"] = request.AssetTag,
            ["offeringCode"] = request.OfferingCode, ["geography"] = request.Geography, ["at"] = at,
        };
        EntitlementRule? selected;
        string coverage, reason;
        bool excluded;
        if (matched.Count == 0)
        {
            (coverage, reason, selected, excluded) = ("OutOfCoverage", "NO_MATCHING_CONTRACT", null, true);
        }
        else
        {
            // edge: equal lowest configured precedence → ambiguous-coverage exception, never a pick
            var top = matched.Where(r => r.Precedence == matched[0].Precedence).ToList();
            if (top.Count > 1)
                return (null, "AMBIGUOUS_COVERAGE",
                    $"Contracts {string.Join(", ", top.Select(r => r.ContractId))} match with equal precedence {top[0].Precedence} — resolve the precedence configuration instead of picking silently (025 edge).");
            (coverage, reason, selected, excluded) = ("Covered", "PRECEDENCE_SELECTED", top[0], false);
        }

        var result = new EntitlementResult(numbers.Next("ENT"), ec.TenantId, ec.EntityId, request.AccountId,
            JsonSerializer.Serialize(inputs, Json), coverage, reason,
            selected?.ContractId, selected?.ContractVersion,
            JsonSerializer.Serialize(matched.Select(r => r.Id).ToList(), Json), excluded,
            user.Id, DateTimeOffset.UtcNow);
        repo.AddEntitlementResult(result);
        audit.Log(user, "determine", "entitlement_result", result.Id,
            $"Coverage {coverage} ({reason}) for {request.AccountId} as of {at:u}; selected {selected?.ContractId ?? "-"}");
        repo.Save();
        return (new
        {
            result.Id, coverage = result.Coverage, reasonCode = result.ReasonCode,
            selectedContractId = result.SelectedContractId,
            selectedContractVersion = result.SelectedContractVersion,
            matchedRuleIds = JsonSerializer.Deserialize<List<string>>(result.MatchedRuleIdsJson, Json),
            excludedFromCoveredBilling = result.ExcludedFromCoveredBilling,
            inputs, determinedBy = result.DeterminedBy, determinedAt = result.DeterminedAt,
        }, null, null);
    }

    // --- 033 taxonomy ----------------------------------------------------------------

    public (object? data, string? code, string? message) CreateTaxonomyCode(CurrentUser user, CreateTaxonomyCodeRequest request)
    {
        if (Guards.Check(request.Code, "Code") is { } missing) return (null, "VALIDATION_ERROR", missing);
        if (repo.FindTaxonomyCodeByCode(request.Code, request.Kind) is not null)
            return (null, "TAXONOMY_CODE_DUPLICATE", $"Code {request.Code} already exists for kind {request.Kind}.");
        var code = new ServiceTaxonomyCode(numbers.Next("STC"), ec.TenantId, ec.EntityId,
            request.Code, request.Kind, request.Description, Active: true, user.Id, DateTimeOffset.UtcNow);
        repo.AddTaxonomyCode(code);
        audit.Log(user, "create", "service_taxonomy_code", code.Id, $"Taxonomy {request.Kind} code {request.Code} added");
        repo.Save();
        return (ProjCode(code), null, null);
    }

    public (object? data, string? code, string? message) RetireTaxonomyCode(CurrentUser user, string codeId)
    {
        var code = repo.FindTaxonomyCode(codeId);
        if (code is null) return (null, "TAXONOMY_CODE_NOT_FOUND", "Taxonomy code not found.");
        if (!code.Active) return (null, "ASSET_STATE_ERROR", $"Taxonomy code {codeId} is already inactive.");
        repo.SetTaxonomyCodeActive(code, false);
        audit.Log(user, "retire", "service_taxonomy_code", codeId,
            $"Code {code.Code} retired — historical records keep it, new selections are rejected (033 AC2)");
        repo.Save();
        return (ProjCode(code), null, null);
    }

    // The 033 gate behind case resolution + WO completion: only codes the taxonomy KNOWS are
    // enforced — an inactive known code is historical-only and rejected for NEW selections;
    // unknown (unconfigured) codes stay free-form so landed behavior never breaks.
    public (bool ok, string? code, string? message) ValidateTaxonomyCode(string? code, TaxonomyCodeKind kind)
    {
        if (code is null) return (true, null, null);
        var known = repo.FindTaxonomyCodeByCode(code, kind);
        return known is { Active: false }
            ? (false, "TAXONOMY_CODE_INVALID", $"Code {code} ({kind}) is retired — historical records keep it, new selections need an active code (033 AC2).")
            : (true, null, null);
    }

    private static bool Matches(string? ruleValue, string? input) => ruleValue is null || ruleValue == input;

    private static object ProjOffering(ServiceOffering o) => new
    {
        o.Id, o.Code, o.Name, o.Version, o.Category, channels = o.Channels,
        defaultPriority = o.DefaultPriority, status = o.Status.ToString(),
        o.EffectiveFrom, o.EffectiveTo, o.CreatedBy, o.CreatedAt,
    };

    private object ProjIba(InstalledBaseAsset a) => new
    {
        a.Id, a.AccountId, a.Serial, a.Tag, a.Model, a.LocationId, a.Status,
        serialScope = a.SerialScope,
        history = JsonSerializer.Deserialize<List<IbaHistoryEntry>>(a.HistoryJson, Json),
        a.CreatedBy, a.CreatedAt,
    };

    private static object ProjRule(EntitlementRule r) => new
    {
        r.Id, r.ContractId, r.ContractVersion, r.AccountId, r.AssetTag, r.OfferingCode,
        r.Geography, r.Precedence, r.EffectiveFrom, r.EffectiveTo, r.CreatedBy, r.CreatedAt,
    };

    private static object ProjCode(ServiceTaxonomyCode c) => new
    {
        c.Id, c.Code, kind = c.Kind.ToString(), c.Description, c.Active, c.CreatedBy, c.CreatedAt,
    };
}
