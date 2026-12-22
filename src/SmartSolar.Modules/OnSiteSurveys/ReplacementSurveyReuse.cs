namespace SmartSolar.Modules.OnSiteSurveys;

/// <summary>
/// Replacement purchase survey reuse (2026-12-21). A customer-paid whole-device replacement keeps the installation it replaces a device in: its survey is the
/// original installation's completed on-site survey, reused as it stands, not a new physical survey. The purchase still has its own report (the quotation,
/// contract and installation are tied to the purchase's survey request by the database), written COMPLETED when the purchase opens, with
/// <see cref="OnSiteSurveyReport.ReusedFromReportId"/> / <see cref="OnSiteSurveyReport.ReusedFromVersion"/> naming the original and no appointment.
/// <list type="bullet">
/// <item>Reused: the site and technical configuration, the obstacles, the three criteria and the FEASIBLE conclusion of the original — only when the original
/// is completed, FEASIBLE, has every criterion SUITABLE and passes the completion validation (a legacy, conditional or unfinished survey is never
/// reused or filled in).</item>
/// <item>Never copied: the bill of materials, the timestamps, the attachments (the purchase's quotation is a new cart).</item>
/// <item>The technician states that the replacement needs no structural, electrical or configuration change (<c>changesRequired: []</c>, from the
/// diagnosis of the damaged device); any change requires a new installation survey instead.</item>
/// </list>
/// </summary>
public static class ReplacementSurveyReuse
{
    /// <summary>after_sales_event type recorded on the purchase's report, the original device and the originating request when the survey is reused.</summary>
    public const string ReusedEvent = "REPLACEMENT_SURVEY_REUSED";

    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    /// <summary>Why the original survey cannot be reused (empty = it can), with the completion validation's missing fields when it is incomplete.</summary>
    public static (IReadOnlyList<string> Reasons, Dictionary<string, string[]>? Missing) Evaluate(OnSiteSurveyReport? original, IReadOnlyList<OnSiteSurveyObstacle> obstacles)
    {
        if (original is not { Status: OnSiteSurveyStatuses.Completed }) return ([ReplacementSurveyReasons.OriginalSurveyNotFound], null);
        var criteria = new[] { original.FireSafetySuitability, original.StructuralSuitability, original.ElectricalSuitability };
        if (criteria.Any(c => c is null)) return ([ReplacementSurveyReasons.OriginalSurveyIncomplete], null);
        if (original.InstallationFeasibility != "FEASIBLE" || criteria.Any(c => c != "SUITABLE"))
            return ([ReplacementSurveyReasons.OriginalSurveyNotFeasible], null);
        var missing = OnSiteSurveyHandlers.Validate(OnSiteSurveyHandlers.DataOf(original, obstacles) with { BillOfMaterials = null }, forCompletion: true);
        return (missing is null ? [] : [ReplacementSurveyReasons.OriginalSurveyIncomplete], missing);
    }

    /// <summary>The changes reported by the technician as reasons (each value must be a key of <see cref="ReplacementSurveyReasons.Changes"/>).</summary>
    public static IReadOnlyList<string> ChangeReasons(IReadOnlyList<string> changes)
        => changes.Select(c => c.Trim().ToUpperInvariant()).Distinct().Select(c => ReplacementSurveyReasons.Changes[c]).ToList();

    /// <summary>Validation of <c>changesRequired</c>: mandatory, each value one of STRUCTURAL / ELECTRICAL / CONFIGURATION; null when valid.</summary>
    public static string? ChangesProblem(IReadOnlyList<string>? changes)
    {
        if (changes is null) return "Required: [] when the replacement device needs no structural, electrical or configuration change (from your diagnosis).";
        if (changes.Any(c => c is null || !ReplacementSurveyReasons.Changes.ContainsKey(c.Trim().ToUpperInvariant())))
            return $"Each value must be one of {string.Join(", ", ReplacementSurveyReasons.Changes.Keys)}.";
        return null;
    }

    /// <summary>
    /// Writes the reused survey into <paramref name="target"/> (a new report, or a legacy purchase's unfinished draft): measurements, criteria and conclusion
    /// of <paramref name="original"/>, no bill of materials, no appointment, COMPLETED version 1 now (started now unless a draft was started earlier), the
    /// provenance in the notes and in <see cref="OnSiteSurveyReport.ReusedFromReportId"/>. Returns the copied obstacles for <paramref name="target"/>.
    /// </summary>
    public static List<OnSiteSurveyObstacle> Apply(OnSiteSurveyReport original, IReadOnlyList<OnSiteSurveyObstacle> obstacles, OnSiteSurveyReport target,
        string? originalSerialNumber, string? technicianNote, DateTimeOffset now)
    {
        target.RoofType = original.RoofType; target.RoofMaterial = original.RoofMaterial; target.RoofLengthM = original.RoofLengthM;
        target.RoofWidthM = original.RoofWidthM; target.UsableAreaM2 = original.UsableAreaM2; target.TiltDegree = original.TiltDegree;
        target.AzimuthDegree = original.AzimuthDegree; target.RoofCondition = original.RoofCondition;
        target.ElectricalCabinetNotes = original.ElectricalCabinetNotes; target.ElectricalConnectionNotes = original.ElectricalConnectionNotes;
        target.StructuralAssessmentNotes = original.StructuralAssessmentNotes; target.SafetyRequirements = original.SafetyRequirements;
        target.ProposedInverterLocation = original.ProposedInverterLocation; target.ProposedPanelLayoutNotes = original.ProposedPanelLayoutNotes;
        target.MeasuredLatitude = original.MeasuredLatitude; target.MeasuredLongitude = original.MeasuredLongitude;
        target.FireSafetySuitability = original.FireSafetySuitability; target.StructuralSuitability = original.StructuralSuitability;
        target.ElectricalSuitability = original.ElectricalSuitability; target.InstallationFeasibility = original.InstallationFeasibility;
        target.FeasibilityReasons = null;
        target.BillOfMaterialsJson = null;
        target.Notes = Provenance(original, originalSerialNumber, technicianNote);
        target.AppointmentId = null;
        target.ReusedFromReportId = original.Id;
        target.ReusedFromVersion = original.Version;
        target.Status = OnSiteSurveyStatuses.Completed;
        target.StartedAt ??= now;
        target.CompletedAt = now;
        target.Version = 1;
        target.UpdatedAt = now;
        return obstacles.OrderBy(o => o.SortOrder).Select((o, i) => new OnSiteSurveyObstacle
        {
            Id = Guid.NewGuid(), ReportId = target.Id, SortOrder = i, Kind = o.Kind, Description = o.Description, HeightM = o.HeightM, AreaM2 = o.AreaM2,
        }).ToList();
    }

    /// <summary>The audit line of a reuse (report, original and its version, device, the technician's statement).</summary>
    public static string AuditDetail(OnSiteSurveyReport report, OnSiteSurveyReport original, Guid? originalSurveyRequestId, string? serialNumber, string basis)
        => $"purchase survey report {report.Id} (request {report.SurveyRequestId}) reuses original survey report {original.Id} v{original.Version} "
           + $"(request {originalSurveyRequestId}) of {serialNumber ?? "-"}: no new site survey, no appointment; criteria and FEASIBLE conclusion of the original; "
           + $"no structural, electrical or configuration change stated by the technician ({basis})";

    /// <summary>Notes of the purchase survey: where every figure comes from (Vietnamese, at most 4000 characters).</summary>
    private static string Provenance(OnSiteSurveyReport original, string? serialNumber, string? technicianNote)
    {
        var text = $"Khảo sát kế thừa cho thiết bị thay thế {serialNumber ?? "-"}: toàn bộ số liệu đo đạc, vật cản, ba tiêu chí (phòng cháy chữa cháy, kết cấu mái, "
                   + $"khả năng đấu nối điện) và kết luận khả thi lấy từ biên bản khảo sát kỹ thuật lần {original.Version} của công trình hiện hữu "
                   + $"(hoàn tất ngày {original.CompletedAt?.ToOffset(VietnamOffset):dd/MM/yyyy}); không khảo sát lại tại hiện trường. Kỹ thuật viên xác nhận từ "
                   + "kết quả chẩn đoán thiết bị hỏng rằng thiết bị thay thế không cần thay đổi kết cấu, đấu nối điện hay cấu hình hệ thống."
                   + (Trim(technicianNote, 1000) is { } note ? $" Ghi chú: {note}" : "")
                   + (Trim(original.Notes, 4000) is { } earlier ? $" Ghi chú khảo sát gốc: {earlier}" : "");
        return text.Length <= 4000 ? text : text[..4000];
    }

    private static string? Trim(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Trim() is var t && t.Length > max ? t[..max] : value.Trim();
}
