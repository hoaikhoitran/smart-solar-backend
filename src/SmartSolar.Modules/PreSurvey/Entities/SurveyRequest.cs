using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.PreSurvey.Enums;

namespace SmartSolar.Modules.PreSurvey.Entities;

public sealed class SurveyRequest
{
    public Guid Id { get; set; }

    /// <summary>The submitted pre-survey (Option A, <see cref="SurveyRequestSources.PreSurvey"/>); null for a direct booking (Option B).</summary>
    public Guid? PreSurveyId { get; set; }

    /// <summary>The surveyed site. For a pre-survey request it is the pre-survey's property (copied at submission).</summary>
    public Guid PropertySiteId { get; set; }

    /// <summary>How the request started: one of <see cref="SurveyRequestSources"/>.</summary>
    public string Source { get; set; } = SurveyRequestSources.PreSurvey;

    /// <summary>On-site contact for the visit when it differs from the account holder (direct booking); null = the account's name / phone.</summary>
    public string? ContactName { get; set; }

    public string? ContactPhone { get; set; }

    public Guid? AssignedSaleId { get; set; }

    public SurveyRequestStatus Status { get; set; }

    public DateTimeOffset SubmittedAt { get; set; }

    public DateTimeOffset? AssignedAt { get; set; }

    public DateTimeOffset? ScheduledAt { get; set; }

    public string? SalesNote { get; set; }

    // ---- terminal outcome (Cancelled by the customer or Closed by Sales); null while the request is open

    public DateTimeOffset? ClosedAt { get; set; }

    public Guid? ClosedByUserId { get; set; }

    /// <summary>One of <see cref="SurveyRequestClosureReasons"/>.</summary>
    public string? ClosureReasonCode { get; set; }

    public string? ClosureNote { get; set; }

    // ---- REPLACEMENT_PURCHASE only (2026-12-13): the after-sales context the customer's paid replacement purchase started from. The purchase is a new
    // installation contract (Flow 2: survey → quotation → contract → signatures → 30/70 → installation → acceptance); these links keep it traceable to the
    // original request and the irreparable device (pickup item → asset → original contract). Null for every other source.

    /// <summary>The original after-sales request (service_request) whose device could not be repaired.</summary>
    public Guid? OriginServiceRequestId { get; set; }

    /// <summary>The off-site pickup item of the irreparable device (its asset stays on the original contract); null for an on-site purchase (no pickup).</summary>
    public Guid? OriginPickupItemId { get; set; }

    /// <summary>
    /// The original installed device being replaced (2026-12-18): always set on a replacement purchase (on-site or off-site origin). One open purchase per
    /// device across both origins; it becomes REPLACED only when the new installation is accepted by the customer.
    /// </summary>
    public Guid? OriginAssetId { get; set; }

    /// <summary>The diagnosed after-sales item (fault, entitlement) the purchase was opened for.</summary>
    public Guid? OriginServiceItemId { get; set; }

    public PreSurvey? PreSurvey { get; set; }

    public PropertySite PropertySite { get; set; } = null!;

    public UserAccount? AssignedSale { get; set; }
}

/// <summary>How a survey request started. Both converge on the same scheduling, on-site survey and quotation workflow.</summary>
public static class SurveyRequestSources
{
    /// <summary>Option A: the customer's submitted pre-survey (surface data, optional simulation).</summary>
    public const string PreSurvey = "PRE_SURVEY";

    /// <summary>Option B: booked directly for a property site, without a pre-survey, surface assessment or simulation.</summary>
    public const string DirectBooking = "DIRECT_BOOKING";

    /// <summary>
    /// The customer buys a new device to replace one that could not be repaired (opened by the technician during the equipment-return visit): the same
    /// on-site survey, quotation, contract and 30/70 flow, as a NEW contract (the original contract is never changed).
    /// </summary>
    public const string ReplacementPurchase = "REPLACEMENT_PURCHASE";

    public static readonly IReadOnlyList<string> All = [PreSurvey, DirectBooking, ReplacementPurchase];
}

/// <summary>Why a survey request ended without an installation.</summary>
public static class SurveyRequestClosureReasons
{
    /// <summary>The customer withdrew the request (status Cancelled).</summary>
    public const string CustomerWithdrew = "CUSTOMER_WITHDREW";
    /// <summary>The on-site survey concluded the installation is NOT_FEASIBLE.</summary>
    public const string NotFeasible = "NOT_FEASIBLE";
    /// <summary>The customer declined the offer.</summary>
    public const string CustomerDeclined = "CUSTOMER_DECLINED";
    /// <summary>The customer stopped responding.</summary>
    public const string NoResponse = "NO_RESPONSE";
    /// <summary>Any other reason; a note is required.</summary>
    public const string Other = "OTHER";

    /// <summary>Reasons a Sales owner may close a request with.</summary>
    public static readonly IReadOnlyList<string> SalesClosure = [NotFeasible, CustomerDeclined, NoResponse, Other];

    public static readonly IReadOnlyList<string> All = [CustomerWithdrew, NotFeasible, CustomerDeclined, NoResponse, Other];
}
