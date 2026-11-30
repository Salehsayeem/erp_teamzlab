using System.Text.Json;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Erp.Api.Services;

// ASSETS-deep P7 — the technician loop (031/032), communication discipline (034/035),
// charge-candidate preparation (038, Q-A3: preparation only — invoices stay FINANCE/SALES)
// and acceptance evidence (039 + the 066 checksum minimal). The INVENTORY stock ledger is
// consumed through IInventoryRepository (never reshaped); technicians reuse the P6
// technician_profiles table read-only.
public sealed class FieldOpsService(
    IFieldOpsRepository repo, IServiceBackboneRepository backbone, IAssetsRepository cases,
    IInventoryRepository inventory, INumberSeries numbers, IAuditRepository audit,
    EntityContext ec) : IFieldOpsService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // 035 configured template registry: event → (template, en version, bn version|null).
    // A requested language without a translation resolves the en fallback and is MARKED (AC2).
    private static readonly Dictionary<string, (string Id, int En, int? Bn)> Templates = new()
    {
        ["case.updated"] = ("TPL-CASE-UPD", 3, 2),
        ["case.survey"] = ("TPL-CASE-SRV", 1, null),
        ["case.dispatch"] = ("TPL-CASE-DSP", 2, 1),
    };

    // --- 031 parts -----------------------------------------------------------------------

    public (object? data, string? code, string? message) ReservePart(CurrentUser user, string workOrderId, CreatePartReservationRequest request)
    {
        var err = Guards.Check(request.ItemSku, "ItemSku") ?? Guards.Check(request.LocationId, "LocationId")
            ?? (request.Qty <= 0 ? "Qty must be greater than 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (backbone.FindWorkOrder(workOrderId) is null)
            return (null, "WORK_ORDER_NOT_FOUND", "Work order not found.");
        var location = inventory.FindLocation(request.LocationId);
        if (location is null) return (null, "LOCATION_NOT_FOUND", "Stock location not found.");

        // AC1: eligible stock = on-hand − quality holds − OPEN WO reservations (031 bounded)
        var eligible = inventory.QtyAt(location.Id, request.ItemSku) - inventory.HeldQtyFor(request.ItemSku)
            - repo.OpenReservedQty(location.Id, request.ItemSku);
        if (request.Qty > eligible)
            return (null, "INSUFFICIENT_STOCK",
                $"Insufficient eligible stock for {request.ItemSku} at {location.Code}: available {eligible}, requested {request.Qty} (031 AC1).");

        var tx = new WoPartTransaction(numbers.Next("WPT"), ec.TenantId, ec.EntityId, workOrderId,
            WoPartTxKind.Reserve, request.ItemSku, location.Id, request.Qty, WoPartTxStatus.Reserved,
            null, null, request.ReservedUntil.ToUniversalTime(), null, user.Id, DateTimeOffset.UtcNow);
        repo.AddPartTx(tx);
        audit.Log(user, "reserve", "wo_part_transaction", tx.Id,
            $"Reserved {request.Qty} x {request.ItemSku} at {location.Code} for work order {workOrderId} until {request.ReservedUntil:u}");
        repo.Save();
        return (ProjPart(tx), null, null);
    }

    public (object? data, string? code, string? message) IssuePart(CurrentUser user, string workOrderId, CreatePartIssueRequest request)
    {
        var err = Guards.Check(request.ReservationId, "ReservationId")
            ?? (request.Qty <= 0 ? "Qty must be greater than 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (backbone.FindWorkOrder(workOrderId) is null)
            return (null, "WORK_ORDER_NOT_FOUND", "Work order not found.");
        var reservation = repo.FindPartTx(request.ReservationId);
        if (reservation is null || reservation.Kind != WoPartTxKind.Reserve || reservation.WorkOrderId != workOrderId)
            return (null, "RESERVATION_NOT_FOUND", "Part reservation not found for this work order.");
        if (reservation.ReservedUntil < DateTimeOffset.UtcNow)
        {
            // edge: expired reserved lot → released per policy, exception recorded on the row
            repo.SetPartTxStatus(reservation, WoPartTxStatus.Expired,
                "Expired reserved lot released per inventory policy — reserve again to issue.");
            repo.Save();
            return (null, "RESERVATION_EXPIRED",
                $"Reservation {reservation.Id} expired {reservation.ReservedUntil:u} and was released per policy; reserve again.");
        }
        if (reservation.Status != WoPartTxStatus.Reserved)
            return (null, "ASSET_STATE_ERROR", $"Reservation {reservation.Id} is no longer open (current: {reservation.Status}).");
        if (request.Qty > reservation.Qty)
            return (null, "ISSUE_QTY_EXCEEDED",
                $"Issue qty {request.Qty} exceeds the open reservation {reservation.Qty}.");

        var location = inventory.FindLocation(reservation.LocationId)!;
        var issueId = numbers.Next("WPT");
        var movementRef = $"stock:{location.Id}:{reservation.ItemSku}:{issueId}";
        // the INVENTORY-owned ledger is the quantity authority — consumed, never bypassed
        inventory.ApplyStock(location.WarehouseId, location.Id, reservation.ItemSku, -request.Qty);
        var issue = new WoPartTransaction(issueId, ec.TenantId, ec.EntityId, workOrderId,
            WoPartTxKind.Issue, reservation.ItemSku, location.Id, request.Qty, WoPartTxStatus.Issued,
            reservation.Id, movementRef, null, null, user.Id, DateTimeOffset.UtcNow);
        repo.AddPartTx(issue);
        var remaining = reservation.Qty - request.Qty;
        if (remaining <= 0) repo.SetPartTxStatus(reservation, WoPartTxStatus.Issued);
        else repo.SetPartTxQty(reservation, remaining);
        audit.Log(user, "issue", "wo_part_transaction", issue.Id,
            $"Issued {request.Qty} x {reservation.ItemSku} to work order {workOrderId} — movement {movementRef}");
        audit.Emit(user, "assets.work_order.part_issued", new
        {
            workOrderId, issueId, reservationId = reservation.Id, itemSku = reservation.ItemSku,
            qty = request.Qty, movementRef,
        });
        try
        {
            repo.Save();
        }
        catch (DbUpdateConcurrencyException) // F-1: Status/Qty tokens — a concurrent issue won
        {
            return (null, "ASSET_STATE_ERROR",
                $"Reservation {reservation.Id} was consumed by a concurrent issue; this retry wrote nothing.");
        }
        return (ProjPart(issue), null, null);
    }

    public (object? data, string? code, string? message) ReturnPart(CurrentUser user, string workOrderId, CreatePartReturnRequest request)
    {
        var err = Guards.Check(request.IssueId, "IssueId")
            ?? (request.Qty <= 0 ? "Qty must be greater than 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var issue = repo.FindPartTx(request.IssueId);
        if (issue is null || issue.Kind != WoPartTxKind.Issue || issue.WorkOrderId != workOrderId)
            return (null, "ISSUE_NOT_FOUND", "Part issue not found for this work order.");
        // AC2: returns reconcile — never more than was issued and not already returned
        var outstanding = issue.Qty - repo.PartTxsFor(workOrderId)
            .Where(t => t.Kind == WoPartTxKind.Return && t.ReservationId == issue.Id)
            .Sum(t => t.Qty);
        if (request.Qty > outstanding)
            return (null, "RETURN_QTY_EXCEEDED",
                $"Return qty {request.Qty} exceeds the outstanding issued quantity {outstanding}.");

        var location = inventory.FindLocation(issue.LocationId)!;
        var returnId = numbers.Next("WPT");
        var movementRef = $"stock:{location.Id}:{issue.ItemSku}:{returnId}";
        inventory.ApplyStock(location.WarehouseId, location.Id, issue.ItemSku, request.Qty);
        var ret = new WoPartTransaction(returnId, ec.TenantId, ec.EntityId, workOrderId,
            WoPartTxKind.Return, issue.ItemSku, location.Id, request.Qty, WoPartTxStatus.Returned,
            issue.Id, movementRef, null, null, user.Id, DateTimeOffset.UtcNow);
        repo.AddPartTx(ret);
        audit.Log(user, "return", "wo_part_transaction", ret.Id,
            $"Returned {request.Qty} x {issue.ItemSku} from work order {workOrderId} — movement {movementRef}");
        try
        {
            repo.Save();
        }
        catch (DbUpdateConcurrencyException) // F-1: the issue row moved under a concurrent return
        {
            return (null, "ASSET_STATE_ERROR",
                $"Issue {issue.Id} was reconciled by a concurrent return; this retry wrote nothing.");
        }
        return (ProjPart(ret), null, null);
    }

    public object PartTxsFor(string workOrderId, string kind) =>
        repo.PartTxsFor(workOrderId)
            .Where(t => kind switch
            {
                "reservations" => t.Kind == WoPartTxKind.Reserve,
                "issues" => t.Kind is WoPartTxKind.Issue or WoPartTxKind.Return,
                _ => true,
            })
            .Select(ProjPart).ToList();

    // --- 032 labor + expenses -------------------------------------------------------------

    public (object? data, string? code, string? message) SubmitLabor(CurrentUser user, string workOrderId, CreateLaborLineRequest request)
    {
        var err = Guards.Check(request.TechnicianId, "TechnicianId")
            ?? (request.EndAt <= request.StartAt ? "EndAt must be after StartAt (offsets are retained per endpoint)." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (backbone.FindWorkOrder(workOrderId) is null)
            return (null, "WORK_ORDER_NOT_FOUND", "Work order not found.");
        // technicians reuse the P6 capacity config table, read-only
        if (backbone.FindProfile(request.TechnicianId) is null)
            return (null, "TECHNICIAN_PROFILE_NOT_FOUND",
                $"Technician {request.TechnicianId} has no capacity profile — configure one first.");

        // AC1: overlapping intervals for the same technician are rejected unless an authorized
        // exception applies — the exception itself is approve-class, never maker-claimable; the
        // reason is optional provenance, the RIGHT is what 032 gates
        if (repo.LaborLinesForTechnician(request.TechnicianId)
                .Any(l => l.Status != WoLineStatus.Rejected
                    && l.StartAt < request.EndAt.ToUniversalTime() && request.StartAt.ToUniversalTime() < l.EndAt))
        {
            if (!request.Exception)
                return (null, "LABOR_INTERVAL_OVERLAP",
                    $"Technician {request.TechnicianId} already holds an overlapping labor interval (032 AC1).");
            if (!user.Has("swo:approve"))
                return (null, "FORBIDDEN", "Recording an overlapping labor interval requires the swo:approve exception right.");
        }

        var line = new WoLaborLine(numbers.Next("WLL"), ec.TenantId, ec.EntityId, workOrderId,
            request.TechnicianId, request.StartAt.ToUniversalTime(), request.EndAt.ToUniversalTime(),
            request.Exception, request.ExceptionReason, WoLineStatus.Submitted, request.CostCategory,
            request.ChargeCategory, null, null, user.Id, DateTimeOffset.UtcNow);
        repo.AddLaborLine(line);
        audit.Log(user, "submit", "wo_labor_line", line.Id,
            $"Labor {request.StartAt:u}–{request.EndAt:u} for {request.TechnicianId} on work order {workOrderId}"
            + (request.Exception ? $" (authorized exception: {request.ExceptionReason})" : ""));
        repo.Save();
        return (ProjLabor(line), null, null);
    }

    public (object? data, string? code, string? message) ApproveLabor(CurrentUser user, string workOrderId, string lineId, ApproveLaborLineRequest request)
    {
        var line = repo.FindLaborLine(lineId);
        if (line is null || line.WorkOrderId != workOrderId)
            return (null, "LABOR_LINE_NOT_FOUND", "Labor line not found for this work order.");
        if (line.Status == WoLineStatus.Approved)
            return (null, "ASSET_STATE_ERROR", $"Labor line {lineId} is already approved.");
        if (line.CreatedBy == user.Id)
            return (null, "FORBIDDEN", "Maker-checker: the submitting technician cannot approve their own labor line.");
        // AC2: approval maps the line onto the configured cost and charge categories
        var err = Guards.Check(request.CostCategory, "CostCategory") ?? Guards.Check(request.ChargeCategory, "ChargeCategory");
        if (err is not null) return (null, "WO_LINE_CATEGORY_REQUIRED",
            $"Approval requires the cost/charge category mapping — {err}");
        audit.Log(user, "approve", "wo_labor_line", lineId,
            $"Approved for {line.TechnicianId} — cost {request.CostCategory} / charge {request.ChargeCategory} (source values untouched)");
        try
        {
            repo.SetLaborApproved(line, request.CostCategory, request.ChargeCategory, user.Id, DateTimeOffset.UtcNow);
            repo.Save(); // inside the try — the Status token fires HERE, at the database
        }
        catch (DbUpdateConcurrencyException) // Status token — double-approval race
        {
            return (null, "ASSET_STATE_ERROR", $"Labor line {lineId} was already approved; the retry wrote nothing.");
        }
        return (ProjLabor(line), null, null);
    }

    public (object? data, string? code, string? message) SubmitExpense(CurrentUser user, string workOrderId, CreateExpenseLineRequest request)
    {
        var err = Guards.Check(request.TechnicianId, "TechnicianId") ?? Guards.Check(request.Category, "Category")
            ?? (request.Amount <= 0 ? "Amount must be greater than 0." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (backbone.FindWorkOrder(workOrderId) is null)
            return (null, "WORK_ORDER_NOT_FOUND", "Work order not found.");
        if (backbone.FindProfile(request.TechnicianId) is null)
            return (null, "TECHNICIAN_PROFILE_NOT_FOUND",
                $"Technician {request.TechnicianId} has no capacity profile — configure one first.");

        var line = new WoExpenseLine(numbers.Next("WEL"), ec.TenantId, ec.EntityId, workOrderId,
            request.TechnicianId, request.Category, request.Amount, request.Billable,
            WoLineStatus.Submitted, null, null, null, user.Id, DateTimeOffset.UtcNow);
        repo.AddExpenseLine(line);
        audit.Log(user, "submit", "wo_expense_line", line.Id,
            $"Expense {request.Amount} ({request.Category}, billable: {request.Billable}) on work order {workOrderId}");
        repo.Save();
        return (ProjExpense(line), null, null);
    }

    public (object? data, string? code, string? message) ApproveExpense(CurrentUser user, string workOrderId, string lineId, ApproveExpenseLineRequest request)
    {
        var line = repo.FindExpenseLine(lineId);
        if (line is null || line.WorkOrderId != workOrderId)
            return (null, "EXPENSE_LINE_NOT_FOUND", "Expense line not found for this work order.");
        if (line.Status == WoLineStatus.Approved)
            return (null, "ASSET_STATE_ERROR", $"Expense line {lineId} is already approved.");
        if (line.CreatedBy == user.Id)
            return (null, "FORBIDDEN", "Maker-checker: the submitting technician cannot approve their own expense line.");
        var err = Guards.Check(request.ChargeCategory, "ChargeCategory");
        if (err is not null) return (null, "WO_LINE_CATEGORY_REQUIRED",
            $"Approval requires the charge category mapping — {err}");
        audit.Log(user, "approve", "wo_expense_line", lineId,
            $"Approved {line.Amount} ({line.Category} → charge {request.ChargeCategory}; submitted values untouched)");
        try
        {
            repo.SetExpenseApproved(line, request.ChargeCategory, user.Id, DateTimeOffset.UtcNow);
            repo.Save(); // Status token — the double-approval race surfaces here
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "ASSET_STATE_ERROR", $"Expense line {lineId} was already approved; the retry wrote nothing.");
        }
        return (ProjExpense(line), null, null);
    }

    // --- 034 notes -----------------------------------------------------------------------

    public (object? data, string? code, string? message) AddNote(CurrentUser user, string caseId, CreateCaseNoteRequest request)
    {
        var err = Guards.Check(request.Body, "Body");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (cases.FindCase(caseId) is null) return (null, "CASE_NOT_FOUND", "Service case not found.");
        if (request.Visibility is not (NoteVisibility.Internal or NoteVisibility.CustomerVisible))
            return (null, "VALIDATION_ERROR", "Visibility must be Internal or CustomerVisible.");

        var note = new ServiceCaseNote(numbers.Next("SCNO"), ec.TenantId, ec.EntityId, caseId,
            request.Body, request.Visibility, request.AttachmentChecksum, null, null,
            user.Id, DateTimeOffset.UtcNow);
        repo.AddNote(note);
        audit.Log(user, "note", "service_case_note", note.Id,
            $"{request.Visibility} note on case {caseId}"
            + (request.AttachmentChecksum is null ? "" : " (checksum-linked attachment)"));
        repo.Save();
        return (ProjNote(note), null, null);
    }

    // AC1: the filter is SERVER-side — callers without the approval-class right (the
    // customer-portal principal class) never receive internal-only rows or their attachments
    private static bool SeesInternal(CurrentUser user) => user.Has("cases:approve");

    public object NotesFor(CurrentUser user, string caseId) =>
        repo.NotesFor(caseId)
            .Where(n => SeesInternal(user) || n.Visibility == NoteVisibility.CustomerVisible)
            .Select(ProjNote).ToList();

    public (object? data, string? code, string? message) ChangeNoteVisibility(CurrentUser user, string noteId, ChangeNoteVisibilityRequest request)
    {
        var note = repo.FindNote(noteId);
        if (note is null) return (null, "NOTE_NOT_FOUND", "Case note not found.");
        // AC2: authorized role + audited — the gate rides cases:approve (controller-checked too)
        var priorVisibility = note.Visibility; // M-4: captured BEFORE the flip, so the audit logs prior → new
        repo.SetNoteVisibility(note, request.Visibility, user.Id, DateTimeOffset.UtcNow);
        audit.Log(user, "visibility-change", "service_case_note", noteId,
            $"Visibility {priorVisibility} → {request.Visibility} on case {note.CaseId}: {request.Reason}");
        repo.Save();
        return (ProjNote(note), null, null);
    }

    public (object? data, string? code, string? message) NoteAttachment(CurrentUser user, string noteId)
    {
        var note = repo.FindNote(noteId);
        // an internal-only note's attachment is not even revealed to non-internal callers (404,
        // never 403 — no existence leak, 034 AC1/AC3)
        if (note is null || (note.Visibility == NoteVisibility.Internal && !SeesInternal(user)))
            return (null, "NOTE_NOT_FOUND", "Case note not found.");
        if (note.AttachmentChecksum is null)
            return (null, "NOTE_NOT_FOUND", "The note carries no checksum-linked attachment.");
        return (new { noteId = note.Id, caseId = note.CaseId, visibility = note.Visibility.ToString(),
            checksum = note.AttachmentChecksum }, null, null);
    }

    // --- 035 notifications ----------------------------------------------------------------

    public (object? data, string? code, string? message) UpsertPreference(CurrentUser user, UpsertNotificationPreferenceRequest request)
    {
        var err = Guards.Check(request.RecipientId, "RecipientId") ?? Guards.Check(request.Language, "Language");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        var preference = new ServiceNotificationPreference(request.RecipientId, ec.TenantId, ec.EntityId,
            request.Language, [.. request.Channels], [.. request.OptedOutEvents], user.Id, DateTimeOffset.UtcNow);
        repo.UpsertPreference(preference);
        audit.Log(user, "preference", "service_notification_preference", request.RecipientId,
            $"Language {request.Language}, {request.Channels.Count} channel(s), opt-outs: {string.Join(",", request.OptedOutEvents)}");
        repo.Save();
        return (ProjPreference(preference), null, null);
    }

    public (object? data, string? code, string? message) Send(CurrentUser user, SendNotificationRequest request)
    {
        var err = Guards.Check(request.CaseId, "CaseId") ?? Guards.Check(request.RecipientId, "RecipientId")
            ?? Guards.Check(request.Event, "Event");
        if (err is not null) return (null, "VALIDATION_ERROR", err);
        if (!Templates.TryGetValue(request.Event, out var template))
            return (null, "NOTIFICATION_EVENT_UNKNOWN",
                $"Event {request.Event} has no configured template — notifications send configured events only.");
        var preference = repo.FindPreference(request.RecipientId);

        // AC3: opt-out and channel preferences apply BEFORE any non-mandatory send — the
        // decision itself is stored, nothing goes out
        var channel = preference?.Channels.FirstOrDefault() ?? "Email";
        var suppressed = !request.Mandatory && preference is not null
            && preference.OptedOutEvents.Contains(request.Event);
        // AC2: requested language without a translation → configured fallback, marked
        var requestedLanguage = request.Language ?? preference?.Language ?? "en";
        var useBn = requestedLanguage == "bn" && template.Bn is not null;
        var language = useBn ? "bn" : "en";
        var fallbackUsed = language != requestedLanguage;
        var correlationId = string.IsNullOrWhiteSpace(request.CorrelationId)
            ? Guid.NewGuid().ToString("N") : request.CorrelationId;

        var log = new ServiceNotificationLog(numbers.Next("SNL"), ec.TenantId, ec.EntityId, request.CaseId,
            request.RecipientId, request.Event, template.Id, useBn ? template.Bn!.Value : template.En,
            language, channel, request.Mandatory, suppressed ? "Suppressed" : "Sent", fallbackUsed,
            correlationId,
            suppressed ? $"Recipient opted out of {request.Event} — non-mandatory send suppressed (035 AC3)." : null,
            DateTimeOffset.UtcNow, user.Id);
        repo.AddNotificationLog(log);
        // the delivery/retry loop rides the outbox (escalation EMISSION is P6's; 035 owns delivery)
        audit.Emit(user, "assets.notification.dispatched", new
        {
            notificationId = log.Id, caseId = request.CaseId, recipientId = request.RecipientId,
            @event = request.Event, language, channel, result = log.Result, templateVersion = log.TemplateVersion,
            fallbackUsed, correlationId, mandatory = request.Mandatory,
        });
        repo.Save();
        return (ProjNotification(log), null, null);
    }

    public object NotificationsFor(string caseId) =>
        repo.NotificationsFor(caseId).Select(ProjNotification).ToList();

    // --- 038 charge candidates ------------------------------------------------------------

    public (object? data, bool existing, string? code, string? message) CreateChargeCandidates(
        CurrentUser user, string workOrderId, CreateChargeCandidatesRequest request)
    {
        var err = Guards.Check(request.RateRuleId, "RateRuleId")
            ?? (request.Lines.Count == 0 ? "At least one charge line is required." : null);
        if (err is not null) return (null, false, "VALIDATION_ERROR", err);
        // M-2b: the same source entry twice in ONE payload is a request-shape error, not a
        // unique-index violation
        if (request.Lines.GroupBy(l => (l.SourceEntryType, l.SourceEntryId)).Any(g => g.Count() > 1))
            return (null, false, "VALIDATION_ERROR",
                "Each source entry may appear at most once in one charge-candidate request.");
        if (backbone.FindWorkOrder(workOrderId) is null)
            return (null, false, "WORK_ORDER_NOT_FOUND", "Work order not found.");

        var rows = new List<WoChargeCandidate>();
        var createdIds = new HashSet<string>();
        foreach (var line in request.Lines)
        {
            // AC edge: every source line classifies independently — an ineligible line fails the
            // request WITH its reason instead of suppressing the whole charge set
            var (ok, reason) = ValidateSourceLine(workOrderId, line);
            if (!ok) return (null, false, "SOURCE_ENTRY_INELIGIBLE", reason);
            // AC3: duplicate processing never duplicates — the first candidate is the row;
            // M-3: a replay with drifted values is a conflict, never a silent stale set
            var existing = repo.FindChargeCandidate(workOrderId, line.SourceEntryType, line.SourceEntryId);
            if (existing is not null)
            {
                if (existing.Classification != line.Classification || existing.Quantity != line.Quantity
                    || existing.UnitPrice != line.UnitPrice)
                    return (null, false, "IDEMPOTENCY_CONFLICT",
                        $"Source entry {line.SourceEntryId} already carries a charge candidate with different classification/quantity/price — a replay must repeat the original values.");
                rows.Add(existing);
                continue;
            }
            var candidate = new WoChargeCandidate(numbers.Next("WCC"), ec.TenantId, ec.EntityId,
                workOrderId, line.SourceEntryType, line.SourceEntryId, line.Classification,
                line.Quantity, line.UnitPrice,
                line.Classification == ChargeClassification.Billable ? line.Quantity * line.UnitPrice : 0m,
                line.Classification == ChargeClassification.Billable, request.RateRuleId,
                user.Id, DateTimeOffset.UtcNow);
            repo.AddChargeCandidate(candidate);
            rows.Add(candidate);
            createdIds.Add(candidate.Id);
        }
        audit.Log(user, createdIds.Count > 0 ? "create" : "replay", "wo_charge_candidates", workOrderId,
            $"{createdIds.Count} new candidate(s) over rate rule {request.RateRuleId} (preparation only — Q-A3)");
        repo.Save();
        return (rows.Select(c => ProjCharge(c, existing: !createdIds.Contains(c.Id))).ToList(),
            createdIds.Count == 0, null, null);
    }

    private (bool ok, string reason) ValidateSourceLine(string workOrderId, ChargeLineRequest line)
    {
        return line.SourceEntryType switch
        {
            "Labor" => repo.LaborLinesFor(workOrderId).Any(l =>
                    l.Id == line.SourceEntryId && l.Status == WoLineStatus.Approved)
                ? (true, "")
                : (false, $"Labor entry {line.SourceEntryId} is not an approved line on work order {workOrderId} — charge candidates derive from approved labor (038)."),
            "Part" => repo.PartTxsFor(workOrderId).Any(t =>
                    t.Id == line.SourceEntryId && t.Kind == WoPartTxKind.Issue && t.Status == WoPartTxStatus.Issued)
                ? (true, "")
                : (false, $"Part entry {line.SourceEntryId} is not an issued consumption on work order {workOrderId} — charge candidates derive from issued parts (038)."),
            _ => (false, "SourceEntryType must be Labor or Part."),
        };
    }

    public object ChargeCandidatesFor(string workOrderId) =>
        repo.ChargeCandidatesFor(workOrderId).Select(c => ProjCharge(c, existing: false)).ToList();

    // --- 039 acceptance evidence (+ 066 checksum minimal) ----------------------------------

    public (object? data, string? code, string? message) AddAcceptanceEvidence(
        CurrentUser user, string workOrderId, CreateAcceptanceEvidenceRequest request)
    {
        if (backbone.FindWorkOrder(workOrderId) is null)
            return (null, "WORK_ORDER_NOT_FOUND", "Work order not found.");

        if (request.Method == EvidenceMethod.Exception)
        {
            // AC3: the exception path needs a reason code AND the authorized approver —
            // a fabricated signature is never recorded (no checksum: nothing was uploaded)
            if (!user.Has("cases:approve"))
                return (null, "FORBIDDEN", "Recording acceptance-exception evidence requires the cases:approve approver right.");
            if (Guards.Check(request.ReasonCode, "ReasonCode") is not null)
                return (null, "EXCEPTION_REASON_REQUIRED",
                    "Acceptance-exception evidence requires a configured reason code (039 AC3).");
        }
        else
        {
            // capture evidence (066 minimal) checksum-links the uploaded artifact
            var err = Guards.Check(request.Checksum, "Checksum") ?? Guards.Check(request.SignerName, "SignerName");
            if (err is not null) return (null, "VALIDATION_ERROR", err);
        }

        // AC2: server time is stamped HERE — never accepted from the client
        var evidence = new WoAcceptanceEvidence(numbers.Next("WAE"), ec.TenantId, ec.EntityId,
            workOrderId, request.Method, request.SignerName, request.Checksum, request.ReasonCode,
            DateTimeOffset.UtcNow, user.Id, DateTimeOffset.UtcNow);
        repo.AddEvidence(evidence);
        audit.Log(user, request.Method == EvidenceMethod.Exception ? "exception-evidence" : "evidence",
            "wo_acceptance_evidence", evidence.Id,
            $"{request.Method} evidence on work order {workOrderId} — checksum-linked upload (066 minimal)"
            + (request.ReasonCode is null ? "" : $" — exception reason {request.ReasonCode}"));
        repo.Save();
        return (ProjEvidence(evidence), null, null);
    }

    public (object? data, string? code, string? message) EvidenceDetail(string workOrderId, string evidenceId)
    {
        var evidence = repo.FindEvidence(evidenceId);
        if (evidence is null || evidence.WorkOrderId != workOrderId)
            return (null, "EVIDENCE_NOT_FOUND", "Acceptance evidence not found for this work order.");
        return (ProjEvidence(evidence), null, null);
    }

    // --- projections -----------------------------------------------------------------------

    private static object ProjPart(WoPartTransaction t) => new
    {
        t.Id, workOrderId = t.WorkOrderId, kind = t.Kind.ToString(), status = t.Status.ToString(),
        t.ItemSku, t.LocationId, t.Qty, t.ReservationId, t.MovementRef, t.ReservedUntil, t.PolicyNote,
        t.CreatedBy, t.CreatedAt,
    };

    // startAt/endAt are stored as UTC instants and serialize with an explicit +00:00 offset
    // (STJ would render the zero offset as Z) — clients get a byte-stable UTC representation
    private static object ProjLabor(WoLaborLine l) => new
    {
        l.Id, workOrderId = l.WorkOrderId, l.TechnicianId,
        startAt = l.StartAt.ToString("yyyy-MM-dd'T'HH:mm:sszzz"),
        endAt = l.EndAt.ToString("yyyy-MM-dd'T'HH:mm:sszzz"),
        l.ExceptionFlag, l.ExceptionReason, status = l.Status.ToString(),
        l.CostCategory, l.ChargeCategory, l.ApprovedBy, l.ApprovedAt, l.CreatedBy, l.CreatedAt,
    };

    private static object ProjExpense(WoExpenseLine e) => new
    {
        e.Id, workOrderId = e.WorkOrderId, e.TechnicianId, e.Category, e.Amount, e.Billable,
        status = e.Status.ToString(), e.ChargeCategory, e.ApprovedBy, e.ApprovedAt, e.CreatedBy, e.CreatedAt,
    };

    private static object ProjNote(ServiceCaseNote n) => new
    {
        n.Id, n.CaseId, n.Body, visibility = n.Visibility.ToString(), n.AttachmentChecksum,
        n.VisibilityChangedBy, n.VisibilityChangedAt, n.CreatedBy, n.CreatedAt,
    };

    private static object ProjPreference(ServiceNotificationPreference p) => new
    {
        p.RecipientId, p.Language, p.Channels, p.OptedOutEvents, p.UpdatedBy, p.UpdatedAt,
    };

    private static object ProjNotification(ServiceNotificationLog l) => new
    {
        l.Id, l.CaseId, l.RecipientId, l.Event, templateId = l.TemplateId, l.TemplateVersion,
        l.Language, l.Channel, l.Mandatory, l.Result, l.FallbackUsed, l.CorrelationId,
        l.DecisionReason, l.SentAt,
    };

    private static object ProjCharge(WoChargeCandidate c, bool existing) => new
    {
        c.Id, workOrderId = c.WorkOrderId, c.SourceEntryType, c.SourceEntryId,
        classification = c.Classification.ToString(), c.Quantity, c.UnitPrice, c.Amount,
        c.ChargeEligible, c.RateRuleId, c.CreatedBy, c.CreatedAt, existing,
    };

    private static object ProjEvidence(WoAcceptanceEvidence e) => new
    {
        e.Id, workOrderId = e.WorkOrderId, method = e.Method.ToString(), e.SignerName, e.Checksum,
        e.ReasonCode, serverTime = e.ServerTime, e.CreatedBy, e.CreatedAt,
    };
}
