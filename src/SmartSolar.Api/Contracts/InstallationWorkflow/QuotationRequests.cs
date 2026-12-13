namespace SmartSolar.Api.Contracts.InstallationWorkflow;

public sealed record QuotationLineRequest(int Revision, Guid? ProductId, string? Name, string? Unit, decimal Quantity, decimal? UnitPrice, string? Description);

public sealed record ReasonRequest(string? Reason);

/// <summary>Issue a draft. <c>reviewNote</c>: only for an AUTOMATIC draft whose remaining pricing issues Sales accepts (see pricingReview).</summary>
public sealed record IssueQuotationRequest(int Revision, string? ReviewNote = null);

/// <summary>Sales closure: reasonCode NOT_FEASIBLE, CUSTOMER_DECLINED, NO_RESPONSE or OTHER (note required for OTHER).</summary>
public sealed record CloseSurveyRequestRequest(string? ReasonCode, string? Note);

/// <summary>Technician cart: optional notes for the customer (no price, discount or tax input exists).</summary>
public sealed record TechnicianCartCreateRequest(string? Notes);

/// <summary>Technician cart line: a catalog product and its quantity; the price always comes from the catalog.</summary>
public sealed record CartLineRequest(int? Revision, Guid? ProductId, decimal Quantity);

public sealed record CartLineQuantityRequest(int? Revision, decimal Quantity);

/// <summary>Chooses (or replaces) the bundled per-panel package of a kind; quantity and price come from the server.</summary>
public sealed record CartServicePackageRequest(Guid? PackageId, int? Revision);

/// <summary>
/// The technician records what the customer decided on site: decision AGREED, DECLINED or REVISION_NEEDED; <c>revision</c> = the quotation revision
/// shown to the customer; <c>note</c> is required for DECLINED / REVISION_NEEDED.
/// </summary>
public sealed record OnSiteDecisionRequest(string? Decision, int? Revision, string? Note);
