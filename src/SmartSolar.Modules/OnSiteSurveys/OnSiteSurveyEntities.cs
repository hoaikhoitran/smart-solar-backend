namespace SmartSolar.Modules.OnSiteSurveys;

/// <summary>
/// The technician's on-site survey for one survey request (Installation Flow step 1). Kept apart from the
/// customer's PreSurvey, which is never overwritten. One report per survey request; after
/// completion the report is locked and every correction goes through an <see cref="OnSiteSurveyAmendment"/>
/// that records the previous values and increments <see cref="Version"/>.
/// </summary>
public sealed class OnSiteSurveyReport
{
    public Guid Id { get; set; }
    public Guid SurveyRequestId { get; set; }

    /// <summary>
    /// The on-site survey appointment the technician measured the site in. Null only for a replacement purchase's survey that reuses the original
    /// installation's survey (<see cref="ReusedFromReportId"/>): nobody visited the site for it, so no appointment exists (2026-12-21).
    /// </summary>
    public Guid? AppointmentId { get; set; }
    public Guid TechnicianUserId { get; set; }

    /// <summary>
    /// Replacement purchase (2026-12-21): the original installation's completed survey report whose measurements, obstacles and criteria this report
    /// reuses, and that report's <see cref="Version"/> at the time. Both null for a survey measured on site.
    /// </summary>
    public Guid? ReusedFromReportId { get; set; }
    public int? ReusedFromVersion { get; set; }
    public string Status { get; set; } = null!;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public string? RoofType { get; set; }
    public string? RoofMaterial { get; set; }
    public decimal? RoofLengthM { get; set; }
    public decimal? RoofWidthM { get; set; }
    public decimal? UsableAreaM2 { get; set; }
    public decimal? TiltDegree { get; set; }
    public decimal? AzimuthDegree { get; set; }
    public string? RoofCondition { get; set; }
    public string? ElectricalCabinetNotes { get; set; }
    public string? ElectricalConnectionNotes { get; set; }
    public string? InstallationFeasibility { get; set; }

    // ---- structured technical assessment (Business V3, 2026-12-11): measured / assessed on site, never simulation estimates. Null on older reports.
    /// <summary><see cref="OnSiteSurveyVocabulary.Suitability"/>: the technician's structural assessment of the roof / mounting surface.</summary>
    public string? StructuralSuitability { get; set; }
    public string? StructuralAssessmentNotes { get; set; }
    /// <summary><see cref="OnSiteSurveyVocabulary.Suitability"/>: the electrical connection assessment.</summary>
    public string? ElectricalSuitability { get; set; }
    /// <summary>Safety requirements identified on site (access, working at height, fire separation…).</summary>
    public string? SafetyRequirements { get; set; }
    /// <summary>Why the installation is not feasible or feasible only with conditions (mandatory for NOT_FEASIBLE).</summary>
    public string? FeasibilityReasons { get; set; }

    // ---- the technician's three criteria (2026-12-12): fire safety (PCCC), roof structure, electrical connection — SUITABLE / NOT_SUITABLE each; the
    // feasibility is derived from them. Not a legal approval.
    /// <summary><see cref="OnSiteSurveyVocabulary.Assessment"/>: the technician's fire-safety (PCCC) assessment of the site.</summary>
    public string? FireSafetySuitability { get; set; }
    public string? ProposedInverterLocation { get; set; }
    public string? ProposedPanelLayoutNotes { get; set; }
    public decimal? MeasuredLatitude { get; set; }
    public decimal? MeasuredLongitude { get; set; }
    public string? Notes { get; set; }

    /// <summary>
    /// Technician-confirmed bill of materials (JSON of <see cref="BillOfMaterialsInput"/>): catalog product ids and quantities only,
    /// never prices. Null when the technician did not provide one (the quotation is then prepared by Sales as before).
    /// </summary>
    public string? BillOfMaterialsJson { get; set; }

    /// <summary>1 at completion, +1 per amendment. Quotations record the version they were based on.</summary>
    public int Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int Revision { get; set; }
}

public sealed class OnSiteSurveyObstacle
{
    public Guid Id { get; set; }
    public Guid ReportId { get; set; }
    public int SortOrder { get; set; }
    public string Kind { get; set; } = null!;
    public string? Description { get; set; }
    public decimal? HeightM { get; set; }
    public decimal? AreaM2 { get; set; }
}

/// <summary>Links a VERIFIED file to the report. A file can be attached to one report only.</summary>
public sealed class OnSiteSurveyAttachment
{
    public Guid Id { get; set; }
    public Guid ReportId { get; set; }
    public Guid FileId { get; set; }
    public string Category { get; set; } = null!;
    public string? Caption { get; set; }
    public Guid AddedByUserId { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    /// <summary>Set when the attachment was added through an amendment after completion.</summary>
    public Guid? AmendmentId { get; set; }
}

/// <summary>Correction to a completed report: what changed, why and by whom (previous values kept).</summary>
public sealed class OnSiteSurveyAmendment
{
    public Guid Id { get; set; }
    public Guid ReportId { get; set; }
    public int AmendmentNumber { get; set; }
    public Guid AuthorUserId { get; set; }
    public string Reason { get; set; } = null!;
    /// <summary>JSON object: field → { "old": …, "new": … }.</summary>
    public string ChangesJson { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
}

public static class OnSiteSurveyStatuses
{
    public const string Draft = "DRAFT";
    public const string InProgress = "IN_PROGRESS";
    public const string Completed = "COMPLETED";
}

public static class OnSiteSurveyVocabulary
{
    public const string NotFeasible = "NOT_FEASIBLE";

    /// <summary>Customer-facing label of a stored conclusion.</summary>
    public static string FeasibilityLabel(string? feasibility) => feasibility switch
    {
        "FEASIBLE" => "Đủ điều kiện lắp đặt",
        "FEASIBLE_WITH_CONDITIONS" => "Đủ điều kiện lắp đặt, kèm điều kiện",
        NotFeasible => "Không đủ điều kiện lắp đặt",
        _ => "Chưa có kết luận",
    };

    /// <summary>The three criteria (API name, customer-facing label), in display order.</summary>
    public static readonly IReadOnlyList<(string Criterion, string Label)> Criteria =
        [("fireSafetySuitability", "Phòng cháy chữa cháy"), ("structuralSuitability", "Kết cấu mái"), ("electricalSuitability", "Khả năng đấu nối điện")];

    /// <summary>The criteria assessed NOT_SUITABLE (API name, customer-facing label).</summary>
    public static IReadOnlyList<(string Criterion, string Label)> FailedCriteria(string? fireSafety, string? structural, string? electrical)
    {
        var values = new[] { fireSafety, structural, electrical };
        return Criteria.Where((_, i) => string.Equals(values[i]?.Trim(), "NOT_SUITABLE", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>The customer notification of a NOT_FEASIBLE result: the failed criteria and the technician's own explanation (at most 500 characters).</summary>
    public static string NotFeasibleMessage(IReadOnlyList<(string Criterion, string Label)> failed, string? reason)
    {
        var text = "Kết quả khảo sát cho thấy địa điểm chưa đủ điều kiện lắp đặt hệ thống điện mặt trời."
                   + (failed.Count > 0 ? $" Tiêu chí chưa đạt: {string.Join(", ", failed.Select(f => f.Label))}." : "")
                   + $" Lý do: {reason?.Trim()}";
        return text.Length <= 500 ? text : text[..497] + "...";
    }

    public static readonly IReadOnlyList<string> RoofConditions = ["GOOD", "FAIR", "POOR"];
    /// <summary>Stored conclusions (FEASIBLE_WITH_CONDITIONS = history before 2026-12-12; the conclusion is derived as FEASIBLE / NOT_FEASIBLE now).</summary>
    public static readonly IReadOnlyList<string> Feasibility = ["FEASIBLE", "FEASIBLE_WITH_CONDITIONS", "NOT_FEASIBLE"];
    /// <summary>Structural / electrical assessment outcome (the technician's professional assessment; no universal threshold is applied by the system).</summary>
    /// <summary>Values the database accepts (SUITABLE_WITH_CONDITIONS = history of reports before 2026-12-12; never accepted as input any more).</summary>
    public static readonly IReadOnlyList<string> Suitability = ["SUITABLE", "SUITABLE_WITH_CONDITIONS", "NOT_SUITABLE"];
    /// <summary>The technician's answer per criterion (PCCC, roof structure, electrical connection): met or not met.</summary>
    public static readonly IReadOnlyList<string> Assessment = ["SUITABLE", "NOT_SUITABLE"];

    /// <summary>The conclusion the backend derives: FEASIBLE when the three criteria are SUITABLE, NOT_FEASIBLE when one is NOT_SUITABLE, null while incomplete.</summary>
    public static string? DeriveFeasibility(string? fireSafety, string? structural, string? electrical)
    {
        var all = new[] { fireSafety, structural, electrical }.Select(v => v?.Trim().ToUpperInvariant()).ToList();
        if (all.Contains("NOT_SUITABLE")) return "NOT_FEASIBLE";
        return all.All(v => v == "SUITABLE") ? "FEASIBLE" : null;
    }
    public static readonly IReadOnlyList<string> AttachmentCategories = ["ROOF", "ELECTRICAL", "OBSTACLE", "SITE", "DOCUMENT"];
    public static readonly IReadOnlyList<string> ObstacleKinds = ["CHIMNEY", "WATER_TANK", "SKYLIGHT", "ANTENNA", "VENT", "TREE_SHADE", "BUILDING_SHADE", "OTHER"];
}

public static class OnSiteSurveyErrorCodes
{
    public const string AppointmentNotFound = "ONSITE_APPOINTMENT_NOT_FOUND";
    public const string NotConfirmed = "ONSITE_APPOINTMENT_NOT_CONFIRMED";
    public const string TooEarly = "ONSITE_SURVEY_TOO_EARLY";
    public const string ReportNotFound = "ONSITE_SURVEY_NOT_FOUND";
    public const string AlreadyCompleted = "ONSITE_SURVEY_ALREADY_COMPLETED";
    public const string NotStarted = "ONSITE_SURVEY_NOT_STARTED";
    public const string Incomplete = "ONSITE_SURVEY_INCOMPLETE";
    public const string NotCompleted = "ONSITE_SURVEY_NOT_COMPLETED";
    public const string StaleRevision = "ONSITE_SURVEY_STALE_REVISION";
    public const string EvidenceRequired = "ONSITE_SURVEY_EVIDENCE_REQUIRED";
    /// <summary>The bill of materials names an unknown, inactive or wrong-kind catalog product (400).</summary>
    public const string BillOfMaterialsInvalid = "ONSITE_SURVEY_BOM_VALIDATION_FAILED";
    public const string AttachmentNotFound = "ONSITE_SURVEY_ATTACHMENT_NOT_FOUND";
    /// <summary>A contract (not superseded) exists for the request: the survey is locked; changes need a commercial change process (409).</summary>
    public const string CommerciallyLocked = "ONSITE_SURVEY_COMMERCIALLY_LOCKED";
    /// <summary>The survey request was withdrawn or closed (409).</summary>
    public const string RequestClosed = "ONSITE_SURVEY_REQUEST_CLOSED";
    /// <summary>The compatibility confirmation applies only to a REPLACEMENT_PURCHASE survey request (409).</summary>
    public const string NotReplacementPurchase = "ONSITE_SURVEY_NOT_REPLACEMENT_PURCHASE";
    /// <summary>
    /// The original installation's survey cannot be reused (missing, incomplete, not FEASIBLE) or the technician reported structural, electrical or
    /// configuration changes: nothing was written; run the normal on-site survey on the same appointment (409, <c>details.reasons</c> =
    /// <see cref="ReplacementSurveyReasons"/>).
    /// </summary>
    public const string ReassessmentRequired = "ONSITE_SURVEY_REASSESSMENT_REQUIRED";
}

/// <summary>Why a replacement purchase needs the full on-site survey instead of the compatibility confirmation (2026-12-19).</summary>
public static class ReplacementSurveyReasons
{
    /// <summary>after_sales_event type of the confirmation (on the purchase's report, the original device and the originating after-sales request).</summary>
    public const string ConfirmedEvent = "REPLACEMENT_COMPATIBILITY_CONFIRMED";

    /// <summary>The original device's installation has no completed on-site survey (for example a legacy installation).</summary>
    public const string OriginalSurveyNotFound = "ORIGINAL_SURVEY_NOT_FOUND";
    /// <summary>The original survey misses a mandatory measurement or one of the three criteria (fire safety, roof structure, electrical connection).</summary>
    public const string OriginalSurveyIncomplete = "ORIGINAL_SURVEY_INCOMPLETE";
    /// <summary>The original survey is not FEASIBLE, or carries a criterion NOT_SUITABLE / an older conditional value.</summary>
    public const string OriginalSurveyNotFeasible = "ORIGINAL_SURVEY_NOT_FEASIBLE";
    public const string StructuralChange = "STRUCTURAL_CHANGE_REQUIRED";
    public const string ElectricalChange = "ELECTRICAL_CHANGE_REQUIRED";
    public const string ConfigurationChange = "CONFIGURATION_CHANGE_REQUIRED";
    /// <summary>An older purchase's confirmation sent a criterion other than SUITABLE: the site is re-assessed by the full survey (2026-12-21).</summary>
    public const string CriterionNotSuitable = "CRITERION_NOT_SUITABLE";

    /// <summary>The changes a technician can report (<c>changesRequired</c>) and the reason each one gives.</summary>
    public static readonly IReadOnlyDictionary<string, string> Changes = new Dictionary<string, string>
    {
        ["STRUCTURAL"] = StructuralChange, ["ELECTRICAL"] = ElectricalChange, ["CONFIGURATION"] = ConfigurationChange,
    };
}
