namespace Erp.Api;

public static class ErrorStatus
{
    // finding 5: status derives from the error code (400 body/qty validation, 404 missing record, 403 permission, 409 state conflict)
    public static int StatusFor(string code) => code switch
    {
        "VALIDATION_ERROR" => 400,
        // deferred PROCUREMENT wave — brief-named 400s + validation-shaped codes
        "CATEGORY_CYCLE" or "CATEGORY_DEPRECATED" or "QTY_PRECISION" or "UOM_CONVERSION_INVALID"
            or "DECISION_REASON_REQUIRED" or "EXCEPTION_REASON_REQUIRED" or "DELEGATION_INVALID"
            or "CLAIM_OUTCOME_REQUIRED" or "REVIEW_OUTCOME_REQUIRED" => 400,
        // deferred SALES wave — brief-pinned 400s: price-book interval overlap (024 AC2),
        // customer hierarchy cycle/self-parent (012 AC1) — request-shaped, not state conflicts
        "PRICE_OVERLAP" or "CUSTOMER_HIERARCHY_CYCLE" => 400,
        // fix round: missing reference data is a 404, not a state conflict (FX_RATE_AMBIGUOUS stays 409)
        "FX_RATE_MISSING" => 404,
        // FINANCE-deep P1 — brief-pinned 400s: calendar coverage validation (004 AC2) and the
        // 062 evidence/N-A reason gates are request-shaped, not state conflicts
        "CALENDAR_OVERLAP" or "CALENDAR_GAP" or "CALENDAR_VALIDATION"
            or "CLOSE_TASK_EVIDENCE_REQUIRED" or "CLOSE_TASK_REASON_REQUIRED" => 400,
        // FINANCE-deep P2 — request-shaped 400s: missing mandatory jurisdiction facts (033 AC1),
        // invalid/expired/mismatched evidence (034, brief-pinned), unsupported audit schema (038 AC2)
        "TAX_FACTS_MISSING" or "TAX_EVIDENCE_INVALID" or "TAX_AUDIT_SCHEMA_UNSUPPORTED" => 400,
        // FINANCE-deep P3 — request-shaped 400s: an override without a documented reason (022 AC2)
        // and an emergency release without a reason (024 edge) are request gaps, not state conflicts
        "AP_OVERRIDE_REASON_REQUIRED" or "EMERGENCY_REASON_REQUIRED" => 400,
        // FINANCE-deep P4 — brief-pinned 400: allocation against a closed/reversed/wrong-customer
        // invoice (029 AC2) is a request-shaped target-identity failure
        "ALLOCATION_TARGET_INVALID" => 400,
        // ASSETS-deep P1 — brief-pinned 400s (050 AC2): a missing or expired tax profile is a
        // validation error, never a silent accounting-book substitution
        "TAX_PROFILE_MISSING" or "TAX_PROFILE_EXPIRED" => 400,
        // ASSETS-deep P2 — brief-pinned 400 (043 AC1): an unapproved source cost is a
        // request-shape failure (hold it out with a reason), not a stored-state conflict
        "SOURCE_LINE_INELIGIBLE" => 400,
        // ASSETS-deep P4 — request-shaped 400s: re-baselining without a reason (005 AC3) and an
        // over-threshold expense without attachment or an authorized waiver (010 AC2) are
        // request gaps, not stored-state conflicts
        "BASELINE_REASON_REQUIRED" or "EXPENSE_EVIDENCE_REQUIRED" => 400,
        // ASSETS-deep P5 — a milestone set whose percentages exceed the contract agreement rule
        // (015 AC3) is a request-shape failure; a missing rate card blocks billing as missing
        // reference data (016 AC1, the FX_RATE_MISSING precedent) — 404, never a silent default
        "MILESTONE_PERCENTAGE_TOTAL_INVALID" => 400,
        "RATE_MISSING" => 404,
        // ASSETS-deep P6 — request-shaped 400s: an invalid channel/category combo (021 AC3), an
        // inaccessible installed-base account (022 AC2), and a retired taxonomy code offered on
        // a NEW selection (033 AC2) are request gaps, not stored-state conflicts
        "OFFERING_CHANNEL_INVALID" or "ACCOUNT_NOT_ACCESSIBLE" or "TAXONOMY_CODE_INVALID" => 400,
        // ASSETS-deep P7 — request-shaped 400s: approval without the cost/charge category map
        // (032 AC2), an unknown notification event (035), and an ineligible charge source line
        // (038) are request gaps; SYNC_PERMISSION_EXPIRED (036 AC3) is an actionable 403, not a
        // generic gate rejection
        "WO_LINE_CATEGORY_REQUIRED" or "NOTIFICATION_EVENT_UNKNOWN" or "SOURCE_ENTRY_INELIGIBLE" => 400,
        "SYNC_PERMISSION_EXPIRED" => 403,
        // ASSETS-deep P3 — brief-pinned 400 (057 AC3): lease liability/term derivation is refused
        // as a request-shape error — the fixed-asset module never measures leases itself
        "LEASE_MEASUREMENT_UNSUPPORTED" => 400,
        "FORBIDDEN" or "DELEGATION_SCOPE_DENIED" or "DISPOSITION_SOD_ERROR" => 403,
        _ when code.EndsWith("_NOT_FOUND", StringComparison.Ordinal) => 404,
        _ => 409,
    };
}
