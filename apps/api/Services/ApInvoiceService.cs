using Erp.Api.Data;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// FINANCE-deep P3 (019/020/021/022): supplier invoice capture with duplicate control, two-way
// match against procurement balances with named holds (Q-F2, Q-F3), jurisdictional tax
// resolution from the P2 registry supplier-side (never an assumed rate), and approval posting
// the balanced AP journal (Dr expense + input-VAT control / Cr AP) behind the FinanceGuards
// period lock — the whole multi-step write commits in ONE SaveChanges.
public sealed class ApInvoiceService(
    ErpDbContext db, EntityContext ec, INumberSeries numbers, IAuditRepository audit,
    IAccountRepository accounts, ITaxCodeRepository taxCodes) : IApInvoiceService
{
    // the same VAT control accounts JournalService posts to (rates live in tax_codes data, R9c)
    private const string ApAccount = "2100";
    private const string InputVatAccount = "1450";

    private const string NonPoPolicyKey = "finance.ap_non_po_policy";
    private const string ReverseChargeKey = "finance.reverse_charge_enabled";

    // 020/Q-F2 match tolerance defaults — configurable per match call
    private const decimal DefaultQtyTolerancePct = 5m;
    private const decimal DefaultPriceTolerancePct = 2m;

    public object List() => Scoped<SupplierInvoice>().OrderBy(i => i.Id).ToList();

    public object? Find(string invoiceId) => Scoped<SupplierInvoice>().FirstOrDefault(i => i.Id == invoiceId);

    // review fix I-3: read the stored two-way match so the detail board survives reloads
    public object? FindMatch(string invoiceId) => Scoped<InvoiceMatch>().FirstOrDefault(m => m.InvoiceId == invoiceId);

    // ---------- 020/021/022: capture ----------

    public (SupplierInvoice? invoice, string? priorInvoiceId, string? code, string? message) Capture(
        CurrentUser user, CaptureSupplierInvoiceRequest request)
    {
        var docError = Guards.Check(request.SupplierDocumentNo, "SupplierDocumentNo", 100)
            ?? Guards.Check(request.Currency, "Currency", 10);
        if (docError is not null) return (null, null, "VALIDATION_ERROR", docError);
        if (request.Lines is null || request.Lines.Count == 0)
            return (null, null, "VALIDATION_ERROR", "At least one invoice line is required.");
        if (request.Lines.Any(l => l.Qty <= 0 || l.UnitPrice < 0))
            return (null, null, "VALIDATION_ERROR", "Line qty must be > 0 and unit price must be >= 0.");

        var supplier = db.Suppliers.FirstOrDefault(s => s.TenantId == ec.TenantId && s.LegalEntityId == ec.EntityId
            && s.Id == request.SupplierId);
        if (supplier is null) return (null, null, "SUPPLIER_NOT_FOUND", $"Supplier {request.SupplierId} does not exist.");

        var currency = db.Currencies.FirstOrDefault(c => c.TenantId == ec.TenantId && c.LegalEntityId == ec.EntityId
            && c.Code == request.Currency.Trim().ToUpperInvariant());
        if (currency is null)
            return (null, null, "CURRENCY_NOT_FOUND", $"Currency {request.Currency} is not in the currency master.");
        if (!currency.Active)
            return (null, null, "VALIDATION_ERROR", $"Currency {currency.Code} is inactive; new invoices may not cite it.");

        // 020 edge coding requirement: every line carries an existing chart-of-accounts code
        foreach (var (line, index) in request.Lines.Select((l, i) => (l, i)))
            if (accounts.FindByCode(line.AccountCode) is null)
                return (null, null, "ACCOUNT_NOT_FOUND", $"Line {index + 1}: account {line.AccountCode} is not in the chart of accounts.");

        var invoiceDate = request.InvoiceDate;
        var lines = request.Lines.Select(l => new SupplierInvoiceLine(
            l.ItemSku.Trim(), l.Description?.Trim() ?? l.ItemSku, l.Qty, l.UnitPrice,
            decimal.Round(l.Qty * l.UnitPrice, 2), l.AccountCode)).ToList();

        // 021: tax resolves only from the jurisdictional profile + facts + registration —
        // unresolved facts flag the invoice and block approval, never an assumed rate
        var taxCode = (string?)null;
        string? jurisdictionCode = null;
        string? flagReason = null;
        if (request.TaxCountry is not null)
        {
            var resolution = ResolveTax(request.TaxCountry.Trim(), request.TaxFacts, request.SupplierId,
                invoiceDate, request.ReverseCharge ?? false);
            if (resolution.taxCodeCode is null) flagReason = resolution.flag;
            else
            {
                jurisdictionCode = resolution.jurisdictionCode;
                taxCode = resolution.taxCodeCode;
            }
        }
        var taxResolution = flagReason is not null ? ApTaxResolution.Unresolved
            : taxCode is not null ? ApTaxResolution.Resolved : ApTaxResolution.None;

        var amountNet = decimal.Round(lines.Sum(l => l.Amount), 2);
        var dueDate = request.DueDate ?? invoiceDate.AddDays(30);

        // 022: the duplicate key (supplier/document/currency/amount/date, entity-scoped) is
        // checked BEFORE approval — the duplicate is still captured and surfaced with the
        // prior-invoice link, and approval stays blocked until a documented override.
        // M7 backstop: identical keys serialize behind a transaction-scoped advisory lock and
        // the prior is re-read inside it, so concurrent identical captures resolve exactly like
        // the sequential flow (one unflagged winner, flagged duplicates with the prior link)
        // instead of N unflagged rows.
        var lockKey = $"{ec.TenantId}:{ec.EntityId}:cap:{request.SupplierId}:{request.SupplierDocumentNo.Trim()}:" +
            $"{currency.Code}:{amountNet}:{invoiceDate:yyyyMMdd}";
        // join Idem.Wrap's transaction when it opened one (nested BeginTransaction throws
        // "connection already in a transaction" — every UI capture sends a key); the M7 advisory
        // lock stays inside that ONE transaction either way (same shape as ReceiptService.Receive)
        var ownsTx = db.Database.CurrentTransaction is null;
        using var tx = ownsTx ? db.Database.BeginTransaction() : null;
        db.Database.ExecuteSql($"SELECT pg_advisory_xact_lock(hashtext({lockKey})::bigint)");
        var prior = Scoped<SupplierInvoice>().FirstOrDefault(i => i.SupplierId == request.SupplierId
            && i.SupplierDocumentNo == request.SupplierDocumentNo.Trim()
            && i.Currency == currency.Code && i.AmountNet == amountNet && i.InvoiceDate == invoiceDate);
        var invoice = new SupplierInvoice(numbers.Next("APV"), ec.TenantId, ec.EntityId, request.SupplierId,
            request.SupplierDocumentNo.Trim(), invoiceDate, dueDate, currency.Code, amountNet, 0m, amountNet,
            request.PoId, SupplierInvoiceStatus.Captured, taxResolution, jurisdictionCode, taxCode,
            request.ReverseCharge ?? false, request.DiscountDays ?? 0, request.DiscountPct ?? 0m,
            prior?.Id, null, null, null, flagReason, null,
            user.Id, DateTimeOffset.UtcNow);
        invoice.Lines = lines;
        db.SupplierInvoices.Add(invoice);
        // M2: stamp the owned-line shadow tenancy columns on the new rows
        foreach (var line in db.ChangeTracker.Entries<SupplierInvoiceLine>())
            if (line.State == EntityState.Added)
            {
                line.Property("TenantId").CurrentValue = ec.TenantId;
                line.Property("LegalEntityId").CurrentValue = ec.EntityId;
            }
        audit.Log(user, "create", "supplier_invoice", invoice.Id,
            prior is null
                ? $"Supplier invoice {invoice.Id} captured from {supplier.Name}: {invoice.Currency} {amountNet:0.00}, {lines.Count} line(s), tax {taxResolution}."
                : $"Supplier invoice {invoice.Id} captured from {supplier.Name}: DUPLICATE of {prior.Id} (same supplier/document/currency/amount/date key) — flagged before approval.");
        try
        {
            db.SaveChanges();
            if (ownsTx) tx!.Commit(); // releases the duplicate-key advisory lock; keyed requests commit in Idem.Wrap
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // APV ids come from a PG sequence so this is not a duplicate-id race, but a matched
            // concurrent capture stays a loud conflict rather than a 500
            return (null, null, "AP_INVOICE_STATE_ERROR", $"Supplier invoice {invoice.Id} collided with a concurrent capture; retry.");
        }
        return (invoice, prior?.Id, prior is null ? null : "DUPLICATE_SUPPLIER_INVOICE",
            prior is null ? null : $"Supplier invoice {invoice.Id} repeats the key of prior invoice {prior.Id} " +
            $"(supplier/document/currency/amount/date); resolved before approval — never auto-approved (022 AC1).");
    }

    // 021 supplier-side resolution: mirrors the P2 registry semantics (no fallback, conflicts
    // review-required, facts block) plus the 019 registration window resolved by tax point
    private (string? jurisdictionCode, string? taxCodeCode, string? flag) ResolveTax(
        string country, Dictionary<string, string>? facts, string supplierId, DateOnly taxPoint, bool reverseCharge)
    {
        var candidates = Scoped<TaxJurisdiction>().Where(j => j.Country == country).OrderBy(j => j.Code).ToList();
        if (candidates.Count == 0)
            return (null, null, $"no tax jurisdiction is configured for country {country}; resolution never falls back to a universal rate (021).");
        if (candidates.Count > 1)
            return (null, null, $"jurisdictions {string.Join(", ", candidates.Select(j => j.Code))} all claim country {country}; conflicting applicable profiles require review (021).");
        var jurisdiction = candidates[0];
        var missing = jurisdiction.RequiredFacts
            .Where(f => facts is null || !facts.ContainsKey(f)).ToList();
        if (missing.Count > 0)
            return (null, null, $"jurisdiction {jurisdiction.Code} requires mandatory facts the invoice does not carry: {string.Join(", ", missing)} (021).");
        var profiles = Scoped<TaxProfile>().Where(p => p.JurisdictionCode == jurisdiction.Code).ToList();
        if (profiles.Count == 0)
            return (null, null, $"no tax profile is configured for jurisdiction {jurisdiction.Code}; the invoice is flagged instead of assuming a rate (021).");
        if (profiles.Count > 1)
            return (null, null, $"multiple applicable tax profiles in {jurisdiction.Code} require review — never a silent pick (021).");

        // 019 AC2: when the supplier holds registrations in this jurisdiction, validity is
        // resolved against the INVOICE TAX POINT date
        var registrations = Scoped<SupplierTaxRegistration>()
            .Where(r => r.SupplierId == supplierId && r.JurisdictionCode == jurisdiction.Code).ToList();
        if (registrations.Count > 0 && registrations.All(r => r.ValidFrom > taxPoint || r.ValidTo < taxPoint))
            return (null, null, $"no {jurisdiction.Code} tax registration is valid at the tax point {taxPoint:yyyy-MM-dd} " +
                $"(registered window(s): {string.Join("; ", registrations.Select(r => $"{r.ValidFrom:yyyy-MM-dd}..{r.ValidTo:yyyy-MM-dd}"))}) (019 AC2).");

        if (reverseCharge && Setting(ReverseChargeKey) != "true")
            return (null, null, "reverse-charge self-assessment is not enabled by this entity's local tax configuration (021 edge).");
        return (jurisdiction.Code, profiles[0].TaxCodeCode, null);
    }

    private string? Setting(string key) => db.FinanceSettings
        .FirstOrDefault(s => s.TenantId == ec.TenantId && s.LegalEntityId == ec.EntityId && s.Key == key)?.Value;

    // ---------- 020: two-way match ----------

    public (object? match, string? code, string? message) Match(CurrentUser user, string invoiceId,
        MatchSupplierInvoiceRequest request)
    {
        var invoice = Scoped<SupplierInvoice>().FirstOrDefault(i => i.Id == invoiceId);
        if (invoice is null) return (null, "AP_INVOICE_NOT_FOUND", $"Supplier invoice {invoiceId} does not exist.");
        if (invoice.Status is not SupplierInvoiceStatus.Captured)
            return (null, "AP_MATCH_STATE_ERROR",
                $"Invoice {invoiceId} is {invoice.Status}; only a captured invoice can be matched, and matching happens once.");
        if (invoice.PoId is null)
            return (null, "AP_MATCH_SOURCE_MISSING", "A non-PO invoice has no procurement balances to match against (020 edge).");

        var po = db.PurchaseOrders.Include(p => p.Lines)
            .FirstOrDefault(p => p.Id == invoice.PoId && p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);
        if (po is null)
            return (null, "AP_MATCH_SOURCE_MISSING", $"Purchase order {invoice.PoId} does not exist.");

        var qtyTolerance = request.QtyTolerancePct ?? DefaultQtyTolerancePct;
        var priceTolerance = request.PriceTolerancePct ?? DefaultPriceTolerancePct;
        var (result, holdReason, qtyInvoiced, qtyOrdered, qtyAccepted, priceVariance) =
            EvaluateMatch(invoice, po, invoice.Currency, qtyTolerance, priceTolerance);

        var match = new InvoiceMatch($"{invoiceId}:MATCH", ec.TenantId, ec.EntityId, invoiceId, po.Id,
            qtyOrdered, qtyAccepted, qtyInvoiced, qtyTolerance, priceVariance, priceTolerance, result,
            holdReason, user.Id, DateTimeOffset.UtcNow);
        db.InvoiceMatches.Add(match);
        var matchStatus = result == InvoiceMatchResult.Matched ? SupplierInvoiceStatus.Matched : SupplierInvoiceStatus.OnHold;
        db.SupplierInvoices.Entry(invoice).CurrentValues.SetValues(invoice with { Status = matchStatus, HoldReason = holdReason });
        audit.Log(user, "match", "supplier_invoice", invoiceId,
            result == InvoiceMatchResult.Matched
                ? $"Invoice {invoiceId} matched two-way against {po.Id}: qty {qtyInvoiced:0.##}/{qtyAccepted:0.##} and price variance {priceVariance:0.##}% inside tolerances ({qtyTolerance:0.##}%/{priceTolerance:0.##}%)."
                : $"Invoice {invoiceId} FAILED two-way match against {po.Id}: {holdReason} — held, never a clean match (020 AC2).");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: "23505",
            ConstraintName: "PK_invoice_matches",
        })
        {
            return (null, "AP_MATCH_STATE_ERROR", $"Invoice {invoiceId} was matched concurrently; reload and retry.");
        }
        return (match, null, null);
    }

    // O-1 (ruled): the re-match path — goods that landed after capture re-run the two-way match,
    // clearing or refreshing the hold and the stored match row (same deterministic PK, updated
    // in place). Blocked once the invoice feeds an open payment proposal — the batch's item
    // amounts are approval evidence; amend/revalidate that batch instead. Audited like the
    // first match; idempotent: a retry recomputes the same state.
    public (object? match, string? code, string? message) Rematch(CurrentUser user, string invoiceId,
        MatchSupplierInvoiceRequest request)
    {
        var invoice = Scoped<SupplierInvoice>().FirstOrDefault(i => i.Id == invoiceId);
        if (invoice is null) return (null, "AP_INVOICE_NOT_FOUND", $"Supplier invoice {invoiceId} does not exist.");
        if (Scoped<PaymentProposal>().Any(p =>
                (p.Status == PaymentProposalStatus.Proposed || p.Status == PaymentProposalStatus.Approved)
                && p.Items.Any(i => i.InvoiceId == invoiceId)))
            return (null, "AP_INVOICE_STATE_ERROR",
                $"Invoice {invoiceId} is itemized in an open payment proposal; amend/revalidate that batch instead of re-matching.");
        if (invoice.Status is not (SupplierInvoiceStatus.Captured or SupplierInvoiceStatus.Matched
                or SupplierInvoiceStatus.OnHold))
            return (null, "AP_INVOICE_STATE_ERROR",
                $"Invoice {invoiceId} is {invoice.Status}; only a captured, matched or held invoice can re-match.");
        if (invoice.PoId is null)
            return (null, "AP_MATCH_SOURCE_MISSING", "A non-PO invoice has no procurement balances to match against (020 edge).");

        var po = db.PurchaseOrders.Include(p => p.Lines)
            .FirstOrDefault(p => p.Id == invoice.PoId && p.TenantId == ec.TenantId && p.LegalEntityId == ec.EntityId);
        if (po is null)
            return (null, "AP_MATCH_SOURCE_MISSING", $"Purchase order {invoice.PoId} does not exist.");

        var qtyTolerance = request.QtyTolerancePct ?? DefaultQtyTolerancePct;
        var priceTolerance = request.PriceTolerancePct ?? DefaultPriceTolerancePct;
        var (result, holdReason, qtyInvoiced, qtyOrdered, qtyAccepted, priceVariance) =
            EvaluateMatch(invoice, po, invoice.Currency, qtyTolerance, priceTolerance);

        var match = new InvoiceMatch($"{invoiceId}:MATCH", ec.TenantId, ec.EntityId, invoiceId, po.Id,
            qtyOrdered, qtyAccepted, qtyInvoiced, qtyTolerance, priceVariance, priceTolerance, result,
            holdReason, user.Id, DateTimeOffset.UtcNow);
        var prior = Scoped<InvoiceMatch>().FirstOrDefault(m => m.InvoiceId == invoiceId);
        if (prior is null) db.InvoiceMatches.Add(match);
        else db.InvoiceMatches.Entry(prior).CurrentValues.SetValues(match); // re-issue the same deterministic PK
        var matchStatus = result == InvoiceMatchResult.Matched ? SupplierInvoiceStatus.Matched : SupplierInvoiceStatus.OnHold;
        db.SupplierInvoices.Entry(invoice).CurrentValues.SetValues(invoice with { Status = matchStatus, HoldReason = holdReason });
        audit.Log(user, "rematch", "supplier_invoice", invoiceId,
            result == InvoiceMatchResult.Matched
                ? $"Invoice {invoiceId} re-matched two-way against {po.Id}: qty {qtyInvoiced:0.##}/{qtyAccepted:0.##} and price variance {priceVariance:0.##}% inside tolerances ({qtyTolerance:0.##}%/{priceTolerance:0.##}%) — hold cleared (O-1 re-match)."
                : $"Invoice {invoiceId} re-matched two-way against {po.Id}: still held — {holdReason} (O-1 re-match).");
        db.SaveChanges();
        return (match, null, null);
    }

    private (InvoiceMatchResult result, string? holdReason, decimal qtyInvoiced, decimal qtyOrdered,
        decimal qtyAccepted, decimal priceVariance) EvaluateMatch(
        SupplierInvoice invoice, PurchaseOrder po, string invoiceCurrency, decimal qtyTolerance, decimal priceTolerance)
    {
        var ordered = po.Lines.Sum(l => l.Qty);
        // the same balances identity ReceiptInspectionService publishes: accepted = received − rejected
        var received = db.Receipts.Where(r => r.TenantId == ec.TenantId && r.LegalEntityId == ec.EntityId
            && r.PurchaseOrderId == po.Id).Sum(r => r.Qty);
        var rejected = db.ReceiptInspections.Where(i => i.TenantId == ec.TenantId && i.LegalEntityId == ec.EntityId
            && i.PoId == po.Id).Sum(i => i.QtyRejected);
        var accepted = received - rejected;
        var invoiced = invoice.Lines.Sum(l => l.Qty);

        // Q-F3: the PO now carries a currency — a mismatch is a named hold, never a clean match
        if (po.Currency != invoiceCurrency)
            return (InvoiceMatchResult.OnHold,
                $"currency: PO {po.Id} is {po.Currency} but invoice {invoice.Id} is {invoiceCurrency} — currency-blind matching is closed (Q-F3).",
                invoiced, ordered, accepted, 0m);

        // 020 qty tolerance: |invoiced − accepted| inside tolerance, never above ordered+tolerance.
        // Review fix I-1: with NOTHING accepted, any invoiced qty is MAXIMALLY outside tolerance —
        // the old accepted>0 guard waved it through as a clean match on price alone.
        if (accepted <= 0m)
            return (InvoiceMatchResult.OnHold,
                $"qty: invoiced {invoiced:0.##} vs accepted 0 — nothing has been received/accepted against PO {po.Id}, maximally outside the {qtyTolerance:0.##}% tolerance.",
                invoiced, ordered, accepted, 0m);
        var qtyVariance = Math.Abs(invoiced - accepted) / accepted * 100m;
        if (qtyVariance > qtyTolerance || invoiced > ordered * (1 + qtyTolerance / 100m))
            return (InvoiceMatchResult.OnHold,
                $"qty: invoiced {invoiced:0.##} vs accepted {accepted:0.##} (ordered {ordered:0.##}) exceeds the {qtyTolerance:0.##}% tolerance.",
                invoiced, ordered, accepted, 0m);

        // price tolerance: worst per-SKU variance vs the PO line price
        decimal worst = 0m;
        string? worstSku = null;
        foreach (var line in invoice.Lines)
        {
            var poLine = po.Lines.FirstOrDefault(l => l.ItemSku == line.ItemSku);
            if (poLine is null || poLine.UnitPrice == 0m)
                return (InvoiceMatchResult.OnHold,
                    $"price: item {line.ItemSku} is not on PO {po.Id} — no price to match against.",
                    invoiced, ordered, accepted, 0m);
            var variance = Math.Abs(line.UnitPrice - poLine.UnitPrice) / poLine.UnitPrice * 100m;
            if (variance > worst) { worst = variance; worstSku = line.ItemSku; }
        }
        if (worst > priceTolerance)
            return (InvoiceMatchResult.OnHold,
                $"price: item {worstSku} variance {worst:0.##}% exceeds the {priceTolerance:0.##}% tolerance vs PO {po.Id}.",
                invoiced, ordered, accepted, worst);

        return (InvoiceMatchResult.Matched, null, invoiced, ordered, accepted, worst);
    }

    // ---------- 022: duplicate override ----------

    public (SupplierInvoice? invoice, string? code, string? message) OverrideDuplicate(CurrentUser user, string invoiceId,
        DuplicateOverrideRequest request)
    {
        if (Guards.Check(request.Reason, "Reason", 500) is { } reasonError)
            return (null, "AP_OVERRIDE_REASON_REQUIRED", reasonError);
        var invoice = Scoped<SupplierInvoice>().FirstOrDefault(i => i.Id == invoiceId);
        if (invoice is null) return (null, "AP_INVOICE_NOT_FOUND", $"Supplier invoice {invoiceId} does not exist.");
        if (invoice.DuplicateOfId is null)
            return (null, "AP_OVERRIDE_STATE_ERROR", $"Invoice {invoiceId} carries no duplicate warning to override.");
        if (invoice.DuplicateOverrideBy is not null)
            return (null, "AP_OVERRIDE_STATE_ERROR", $"Invoice {invoiceId} was already overridden; the original override is retained evidence.");

        var overridden = invoice with
        {
            DuplicateOverrideReason = request.Reason.Trim(),
            DuplicateOverrideBy = user.Id,
            DuplicateOverrideAt = DateTimeOffset.UtcNow,
        };
        db.SupplierInvoices.Entry(invoice).CurrentValues.SetValues(overridden);
        // the warning is NEVER deleted: DuplicateOfId stays set — the override only unblocks approval
        audit.Log(user, "override", "supplier_invoice", invoiceId,
            $"Duplicate warning on {invoiceId} (prior {invoice.DuplicateOfId}) overridden: \"{request.Reason.Trim()}\" by {user.Email}; warning retained (022 AC2).");
        db.SaveChanges();
        return (overridden, null, null);
    }

    // ---------- 020 AC1 / 021 AC1: approval posts the AP journal ----------

    public (object?, string?, string?) Approve(CurrentUser user, string invoiceId)
    {
        if (!user.Has("ap:approve"))
            return (null, "FORBIDDEN", "ap:approve permission required.");
        var invoice = Scoped<SupplierInvoice>().FirstOrDefault(i => i.Id == invoiceId);
        if (invoice is null) return (null, "AP_INVOICE_NOT_FOUND", $"Supplier invoice {invoiceId} does not exist.");
        if (invoice.Status is SupplierInvoiceStatus.Approved or SupplierInvoiceStatus.Settled)
            return (null, "AP_INVOICE_APPROVAL_ERROR", $"Invoice {invoiceId} is already {invoice.Status}; approval is maker-checked and terminal.");
        if (invoice.PreparedBy == user.Id)
            return (null, "AP_INVOICE_APPROVAL_ERROR", "Maker-checker: the preparer cannot approve their own supplier invoice.");
        if (invoice.DuplicateOfId is not null && invoice.DuplicateOverrideBy is null)
            return (null, "AP_DUPLICATE_UNRESOLVED",
                $"Invoice {invoiceId} duplicates {invoice.DuplicateOfId}; a documented override is required before approval (022 AC1).");
        if (invoice.Status == SupplierInvoiceStatus.OnHold)
            return (null, "AP_INVOICE_ON_HOLD", $"Invoice {invoiceId} is on hold: {invoice.HoldReason} — a held invoice never proceeds as a clean match (020 AC2).");
        if (invoice.PoId is not null && invoice.Status is not SupplierInvoiceStatus.Matched)
            return (null, "AP_INVOICE_NOT_MATCHED", $"PO invoice {invoiceId} must complete the two-way match before approval (020 AC1).");
        if (invoice.TaxResolution == ApTaxResolution.Unresolved)
            return (null, "AP_TAX_UNRESOLVED", $"Invoice {invoiceId} carries unresolved tax facts and cannot be approved at an assumed rate: {invoice.TaxFlagReason} (021 AC2).");
        if (invoice.PoId is null && Setting(NonPoPolicyKey) == "block")
            return (null, "AP_NON_PO_BLOCKED", "The entity's workflow policy blocks non-PO invoices (020 edge).");

        // tax materializes at approval from the rule revision EFFECTIVE at the tax point —
        // no effective revision is an unresolved state, never an assumed rate (021 AC1)
        var taxAmount = 0m;
        string? taxCodeId = null;
        decimal rate = 0m;
        TaxRoundingMethod method = TaxRoundingMethod.HalfUp;
        if (invoice.TaxResolution == ApTaxResolution.Resolved)
        {
            var revision = taxCodes.EffectiveFor(invoice.TaxCodeCode!, invoice.InvoiceDate);
            if (revision is null)
                return (null, "AP_TAX_UNRESOLVED",
                    $"Tax code {invoice.TaxCodeCode} has no rule revision effective {invoice.InvoiceDate:yyyy-MM-dd}; approval blocked instead of assuming a rate (021 AC1).");
            method = Scoped<TaxJurisdiction>().FirstOrDefault(j => j.Code == invoice.TaxJurisdictionCode)?.RoundingMethod
                ?? TaxRoundingMethod.HalfUp;
            rate = revision.RatePct;
            taxAmount = invoice.Lines.Sum(l => TaxMath.Component(l.Amount, rate, method));
            taxCodeId = revision.Id;
        }
        var total = decimal.Round(invoice.AmountNet + taxAmount, 2);

        var (guardCode, guardMsg) = FinanceGuards.EnsurePeriodOpen(db, ec, invoice.InvoiceDate);
        if (guardCode is not null) return (null, guardCode, guardMsg);

        // O-7/M16': lines carry the invoice currency — the GL labels unmarked lines BDT, so an
        // unstamped 2100 credit mislabels a non-BDT payable in AP recon
        var journalLines = new List<JournalLine>();
        foreach (var line in invoice.Lines)
        {
            var account = accounts.FindByCode(line.AccountCode)!;
            var lineTax = taxCodeId is null ? 0m : TaxMath.Component(line.Amount, rate, method);
            journalLines.Add(new JournalLine(line.AccountCode, account.Name, line.Amount, 0m, taxCodeId, lineTax,
                invoice.Currency));
        }
        if (taxAmount > 0m)
        {
            var inputVat = accounts.FindByCode(InputVatAccount)!;
            journalLines.Add(new JournalLine(InputVatAccount, inputVat.Name, taxAmount, 0m, taxCodeId, taxAmount,
                invoice.Currency));
        }
        var ap = accounts.FindByCode(ApAccount)!;
        journalLines.Add(new JournalLine(ApAccount, ap.Name, 0m, total, Currency: invoice.Currency));

        var journal = new Journal(numbers.Next("J"), ec.TenantId, ec.EntityId, JournalStatus.Posted,
            $"AP invoice {invoice.Id} {invoice.SupplierDocumentNo}", journalLines, DateTimeOffset.UtcNow, user.Id,
            accountingDate: invoice.InvoiceDate);
        db.Journals.Add(journal);

        var approved = invoice with
        {
            Status = SupplierInvoiceStatus.Approved,
            TaxAmount = taxAmount,
            AmountTotal = total,
            ApprovedBy = user.Id,
            ApprovedAt = DateTimeOffset.UtcNow,
            JournalId = journal.Id,
        };
        db.SupplierInvoices.Entry(invoice).CurrentValues.SetValues(approved);
        audit.Log(user, "approve", "supplier_invoice", invoiceId,
            $"Invoice {invoiceId} approved by {user.Email}: journal {journal.Id} posted Dr expense {invoice.AmountNet:0.00} + input VAT {taxAmount:0.00} / Cr AP {total:0.00} ({invoice.Currency}), tax rule {taxCodeId ?? "n/a"} — ONE SaveChanges.");
        audit.Emit(user, "finance.ap_invoice.approved", new { invoiceId, journalId = journal.Id, total, taxAmount });
        try
        {
            db.SaveChanges(); // invoice flip + journal + audit + outbox in ONE write
        }
        catch (DbUpdateConcurrencyException)
        {
            // the Status token matched ZERO rows — another officer approved concurrently
            return (null, "AP_INVOICE_APPROVAL_ERROR",
                $"Invoice {invoiceId} was approved concurrently; the retry carried a stale snapshot and wrote nothing.");
        }
        return (approved, null, null);
    }

    // ---------- 019: supplier tax registration + activation ----------

    public (SupplierTaxRegistration?, string?, string?) RegisterTax(CurrentUser user, string supplierId,
        SupplierTaxRegistrationRequest request)
    {
        var regError = Guards.Check(request.RegistrationNo, "RegistrationNo", 100)
            ?? (request.ValidTo < request.ValidFrom ? "ValidTo must be on or after ValidFrom." : null);
        if (regError is not null) return (null, "VALIDATION_ERROR", regError);
        if (db.Suppliers.FirstOrDefault(s => s.TenantId == ec.TenantId && s.LegalEntityId == ec.EntityId
                && s.Id == supplierId) is null)
            return (null, "SUPPLIER_NOT_FOUND", $"Supplier {supplierId} does not exist.");
        if (Scoped<TaxJurisdiction>().FirstOrDefault(j => j.Code == request.JurisdictionCode) is null)
            return (null, "TAX_JURISDICTION_NOT_FOUND", $"Tax jurisdiction {request.JurisdictionCode} does not exist.");

        // 019: registration is effective-dated — the id is the natural key (supplier, jurisdiction, from)
        var registration = new SupplierTaxRegistration(
            $"{supplierId}:{request.JurisdictionCode}:{request.ValidFrom:yyyyMMdd}", ec.TenantId, ec.EntityId,
            supplierId, request.JurisdictionCode, request.RegistrationNo.Trim(), request.ValidFrom, request.ValidTo,
            user.Id, DateTimeOffset.UtcNow);
        db.SupplierTaxRegistrations.Add(registration);
        audit.Log(user, "create", "supplier_tax_registration", registration.Id,
            $"Tax registration {registration.RegistrationNo} recorded for supplier {supplierId} in {registration.JurisdictionCode} ({registration.ValidFrom:yyyy-MM-dd}..{registration.ValidTo:yyyy-MM-dd}).");
        try
        {
            db.SaveChanges();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
        {
            SqlState: "23505",
            ConstraintName: "PK_supplier_tax_registrations",
        })
        {
            return (null, "AP_TAX_REGISTRATION_EXISTS",
                $"A registration for {supplierId} in {request.JurisdictionCode} valid from {request.ValidFrom:yyyy-MM-dd} already exists.");
        }
        return (registration, null, null);
    }

    public (object?, string?, string?) ActivateTax(CurrentUser user, string supplierId)
    {
        if (!user.Has("ap:approve"))
            return (null, "FORBIDDEN", "ap:approve permission required.");
        var supplier = db.Suppliers.FirstOrDefault(s => s.TenantId == ec.TenantId && s.LegalEntityId == ec.EntityId
            && s.Id == supplierId);
        if (supplier is null) return (null, "SUPPLIER_NOT_FOUND", $"Supplier {supplierId} does not exist.");
        var registrations = Scoped<SupplierTaxRegistration>().Where(r => r.SupplierId == supplierId).ToList();
        if (registrations.Count == 0)
            return (null, "SUPPLIER_TAX_REGISTRATION_MISSING",
                $"Supplier {supplierId} holds no tax registration; a tax-registered supplier cannot activate with missing jurisdiction fields (019 AC1).");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var current = registrations.Where(r => r.ValidFrom <= today && r.ValidTo >= today).ToList();
        if (current.Count == 0)
            return (null, "SUPPLIER_TAX_REGISTRATION_INVALID",
                $"Supplier {supplierId} registrations fail configured validation today: " +
                string.Join("; ", registrations.Select(r => $"{r.JurisdictionCode} {r.ValidFrom:yyyy-MM-dd}..{r.ValidTo:yyyy-MM-dd}")) + " (019 AC1).");
        audit.Log(user, "activate", "supplier_tax_registration", supplierId,
            $"Supplier {supplierId} activated for tax-controlled transactions on {string.Join(", ", current.Select(r => $"{r.JurisdictionCode} {r.RegistrationNo}"))}.");
        db.SaveChanges();
        return (supplier, null, null);
    }

    private IQueryable<T> Scoped<T>() where T : class => db.Set<T>().Where(t =>
        EF.Property<string>(t, "TenantId") == ec.TenantId && EF.Property<string>(t, "LegalEntityId") == ec.EntityId);
}
