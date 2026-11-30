namespace Erp.Api.Dtos;

// ASSETS request DTOs — validated in the controllers via Guards before the services run
public record CreateAssetRequest(string Tag, string Serial, string Name, string Category, decimal Cost, string LocationId);
public record CapitalizeAssetRequest(string? SourceProjectId, decimal Amount);
// P1 (048 ext): Book is optional — null/absent keeps the landed default (the corporate book)
// so the landed call sites and smoke keep working
public record RunDepreciationRequest(string PeriodId, string? Book = null);
public record TransferAssetRequest(string ToLocationId, DateTimeOffset EffectiveAt);
public record ImpairAssetRequest(decimal Amount, string Reason);
public record DisposeAssetRequest(decimal Proceeds, string Reason);

public record CreateProjectRequest(string Name, decimal Budget, string ManagerId, string? CustomerId);
public record CreateTaskRequest(string Name, decimal HoursEstimate);
public record CompleteTaskRequest(decimal HoursActual);

public record CreateCaseRequest(string Title, string Channel, string RequesterId, CasePriority Priority);
public record AssignCaseRequest(string AssigneeId);
public record TransitionCaseRequest(CaseStatus Status, string? Reason, string? ResolutionCode = null);
public record ResolveCaseRequest(string ResolutionCode);

// --- P1: books & depreciation engine (ERP-ASSETS-042/046/047/049/050) -------------------------

public record CreateAssetBookRequest(string Code, string Name, string Currency, string Basis);
public record AddBookPolicyRequest(string Method, int UsefulLifeMonths, decimal? Rate, decimal? ResidualRate, DateOnly EffectiveFrom);
public record ProposeLifeReassessmentRequest(DateOnly EffectiveFrom, int UsefulLifeMonths, decimal? ResidualRate, string Reason, string? BookCode);
// NOT CreateTaxProfileRequest — FINANCE-deep P2 already owns that name (Dtos/FinanceRequests.cs)
public record CreateAssetTaxProfileRequest(string BookCode, string Jurisdiction, string ProfileVersion, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string? Convention);
