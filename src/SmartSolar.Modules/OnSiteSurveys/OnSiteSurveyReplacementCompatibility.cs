using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;

namespace SmartSolar.Modules.OnSiteSurveys;

/// <summary>
/// The technician's minimal compatibility confirmation of a replacement purchase. <see cref="ChangesRequired"/> is mandatory: <c>[]</c> confirms that the
/// replacement device needs no structural, electrical or configuration change; any of <c>STRUCTURAL</c>, <c>ELECTRICAL</c>, <c>CONFIGURATION</c> requires the
/// full on-site survey instead. The three criteria are re-assessed now (SUITABLE / NOT_SUITABLE, never copied); <see cref="FeasibilityReasons"/> is required
/// when one is NOT_SUITABLE. <see cref="EvidenceFileId"/>: a new verified ONSITE_SURVEY_EVIDENCE photo of the replacement position (category
/// <see cref="EvidenceCategory"/>, default SITE), unless the purchase survey already has an attachment. <see cref="ExpectedRevision"/>: the purchase survey's
/// revision when a draft exists (omit when none).
/// </summary>
public sealed record ReplacementCompatibilityInput(IReadOnlyList<string>? ChangesRequired, string? FireSafetySuitability, string? StructuralSuitability,
    string? ElectricalSuitability, string? FeasibilityReasons, Guid? EvidenceFileId, string? EvidenceCategory, string? Notes, int? ExpectedRevision);

/// <summary>
/// What the technician sees before confirming: whether the original installation's survey can be reused (<see cref="CanConfirm"/>), otherwise why the full
/// survey is needed (<see cref="ReassessmentReasons"/>, <see cref="ReplacementSurveyReasons"/>), and the original survey's measurements (never its bill of
/// materials). <see cref="Confirmed"/>: the purchase survey was completed by a compatibility confirmation; <see cref="PurchaseSurveyStatus"/>: status of the
/// purchase's own survey, null when none exists yet.
/// </summary>
public sealed record ReplacementSurveyBasisView(Guid SurveyRequestId, Guid AppointmentId, Guid OriginalAssetId, string? OriginalSerialNumber, bool CanConfirm,
    IReadOnlyList<string> ReassessmentReasons, Guid? OriginalSurveyRequestId, Guid? OriginalReportId, int? OriginalVersion, DateTimeOffset? OriginalCompletedAt,
    OnSiteSurveyData? OriginalData, IReadOnlyList<ObstacleView> OriginalObstacles, string? PurchaseSurveyStatus, bool Confirmed);

/// <summary>
/// Replacement purchase survey shortcut (2026-12-19). A REPLACEMENT_PURCHASE survey request (opened on site or from an equipment return) gets its own
/// COMPLETED on-site survey without repeating the measurement: the original installation's verified survey (original device → its installation project →
/// that project's survey) is carried over, the technician confirms on site that the replacement needs no structural, electrical or configuration change,
/// re-assesses the three criteria and adds one new photo. The purchase survey is a real report of the purchase request and its appointment (the database
/// ties the quotation, contract and installation to it), so the existing Flow 2 continues unchanged: cart, issue, on-site decision, new 30/70 contract,
/// signatures, deposit, installation and acceptance. Nothing is invented: the measurements are labelled
/// <see cref="TechnicalDataSources.ConfirmedOriginalSurvey"/> and the report's notes name the original survey and version; the bill of materials, quotation
/// lines, packages and timestamps of the original are never copied. When the original survey cannot be reused or a change is reported, nothing is written
/// and the normal on-site survey runs on the same appointment.
/// </summary>
public sealed partial class OnSiteSurveyHandlers
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    /// <summary>The reuse basis of the appointment's replacement purchase (technician of the appointment).</summary>
    public async Task<OperationResult<ReplacementSurveyBasisView>> GetReplacementBasisAsync(Guid technicianUserId, Guid appointmentId, CancellationToken cancellationToken)
    {
        var (context, error) = await AuthorizeAsync(technicianUserId, appointmentId, requireConfirmed: false, cancellationToken);
        if (error is not null) return error.As<ReplacementSurveyBasisView>();
        if (await unitOfWork.GetReplacementOriginAsync(context!.SurveyRequestId, cancellationToken) is not { } origin) return NotReplacementPurchase<ReplacementSurveyBasisView>();
        var original = await OriginalSurveyAsync(origin, cancellationToken);
        var own = await unitOfWork.FindReportBySurveyRequestAsync(context.SurveyRequestId, false, cancellationToken);
        var confirmed = own is { Status: OnSiteSurveyStatuses.Completed } && await unitOfWork.IsReplacementCompatibilityConfirmedAsync(own.Id, cancellationToken);
        var data = original.Report is { } r ? DataOf(r, original.Obstacles) with { BillOfMaterials = null } : null;
        return OperationResult<ReplacementSurveyBasisView>.Ok(new ReplacementSurveyBasisView(context.SurveyRequestId, context.AppointmentId, origin.OriginAssetId,
            origin.OriginalSerialNumber, original.Reasons.Count == 0 && own?.Status != OnSiteSurveyStatuses.Completed, original.Reasons, origin.OriginalSurveyRequestId,
            original.Report?.Id, original.Report?.Version, original.Report?.CompletedAt, data,
            original.Obstacles.Select(o => new ObstacleView(o.Kind, o.Description, o.HeightM, o.AreaM2)).ToList(), own?.Status, confirmed));
    }

    /// <summary>
    /// Completes the replacement purchase's survey from the original installation's verified survey and the technician's on-site confirmation, in one
    /// transaction: report COMPLETED (version 1), appointment COMPLETED, survey request Completed, a NOT_FEASIBLE result notified to the customer, and the
    /// confirmation audited on the report, the original device and the originating after-sales request. Repeating it returns the confirmed report.
    /// </summary>
    public async Task<OperationResult<OnSiteSurveyView>> ConfirmReplacementCompatibilityAsync(Guid technicianUserId, Guid appointmentId, ReplacementCompatibilityInput input,
        CancellationToken cancellationToken)
    {
        var category = string.IsNullOrWhiteSpace(input.EvidenceCategory) ? "SITE" : input.EvidenceCategory.Trim().ToUpperInvariant();
        if (ValidateCompatibility(input, category) is { } invalid)
            return OperationResult<OnSiteSurveyView>.Fail(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.", invalid);
        var (context, error) = await AuthorizeAsync(technicianUserId, appointmentId, requireConfirmed: true, cancellationToken);
        if (error is not null) return error.As<OnSiteSurveyView>();
        if (await unitOfWork.GetReplacementOriginAsync(context!.SurveyRequestId, cancellationToken) is not { } origin) return NotReplacementPurchase<OnSiteSurveyView>();

        var existing = await unitOfWork.FindReportBySurveyRequestAsync(context.SurveyRequestId, false, cancellationToken);
        if (existing is { Status: OnSiteSurveyStatuses.Completed })
            return await unitOfWork.IsReplacementCompatibilityConfirmedAsync(existing.Id, cancellationToken)
                ? OperationResult<OnSiteSurveyView>.Ok(await ViewAsync(existing, cancellationToken))
                : OperationResult<OnSiteSurveyView>.Fail(OnSiteSurveyErrorCodes.AlreadyCompleted, "The purchase survey was completed by the full on-site survey; amend it instead.");

        var original = await OriginalSurveyAsync(origin, cancellationToken);
        var reasons = original.Reasons.ToList();
        foreach (var change in input.ChangesRequired!.Select(c => c.Trim().ToUpperInvariant()).Distinct())
            reasons.Add(ReplacementSurveyReasons.Changes[change]);
        if (reasons.Count > 0)
            return OperationResult<OnSiteSurveyView>.Fail(OnSiteSurveyErrorCodes.ReassessmentRequired,
                "The original installation's survey cannot be reused for this replacement: complete the on-site survey on this appointment (start, save, attachments, complete).",
                new { reasons, originalSurveyRequestId = origin.OriginalSurveyRequestId, originalReportId = original.Report?.Id, missing = original.Missing });
        if (input.EvidenceFileId is { } evidence)
        {
            var verified = await files.RequireVerifiedAsync([evidence], FilePurposes.OnSiteSurveyEvidence, technicianUserId, cancellationToken);
            if (!verified.Succeeded) return verified.As<OnSiteSurveyView>();
        }

        var source = original.Report!;
        var completed = await MutateAsync(context, input.ExpectedRevision, allowCreate: true, async (report, now, token) =>
        {
            if (report.Status == OnSiteSurveyStatuses.Completed)
                return OperationResult<bool>.Fail(OnSiteSurveyErrorCodes.AlreadyCompleted, "The survey is completed; submit an amendment instead.");
            var attachments = await unitOfWork.GetAttachmentsAsync(report.Id, token);
            if (input.EvidenceFileId is { } file)
            {
                if (await unitOfWork.IsFileAttachedAsync(file, token)) return OperationResult<bool>.Fail(FileErrorCodes.AlreadyLinked, "This file is already attached.");
                unitOfWork.AddAttachment(new OnSiteSurveyAttachment
                {
                    Id = Guid.NewGuid(), ReportId = report.Id, FileId = file, Category = category, Caption = "Vị trí lắp thiết bị thay thế",
                    AddedByUserId = technicianUserId, AddedAt = now,
                });
            }
            else if (attachments.Count == 0)
                return OperationResult<bool>.Fail(OnSiteSurveyErrorCodes.EvidenceRequired, "Attach one new verified photo of the replacement position (evidenceFileId).");

            CarryOver(source, report);
            report.FireSafetySuitability = input.FireSafetySuitability!.Trim().ToUpperInvariant();
            report.StructuralSuitability = input.StructuralSuitability!.Trim().ToUpperInvariant();
            report.ElectricalSuitability = input.ElectricalSuitability!.Trim().ToUpperInvariant();
            report.InstallationFeasibility = OnSiteSurveyVocabulary.DeriveFeasibility(report.FireSafetySuitability, report.StructuralSuitability, report.ElectricalSuitability);
            report.FeasibilityReasons = report.InstallationFeasibility == OnSiteSurveyVocabulary.NotFeasible ? Trim(input.FeasibilityReasons, 2000) : null;
            report.BillOfMaterialsJson = null;
            report.Notes = Provenance(origin, source, input.Notes, now);
            var obstacles = original.Obstacles.Select((o, i) => new OnSiteSurveyObstacle
            {
                Id = Guid.NewGuid(), ReportId = report.Id, SortOrder = i, Kind = o.Kind, Description = o.Description, HeightM = o.HeightM, AreaM2 = o.AreaM2,
            }).ToList();
            await unitOfWork.ReplaceObstaclesAsync(report.Id, obstacles, token);
            if (Validate(DataOf(report, obstacles), forCompletion: true) is { } missing)
                return OperationResult<bool>.Fail(OnSiteSurveyErrorCodes.ReassessmentRequired, "The carried-over survey is incomplete: complete the on-site survey on this appointment.",
                    new { reasons = new[] { ReplacementSurveyReasons.OriginalSurveyIncomplete }, missing });

            report.Status = OnSiteSurveyStatuses.Completed;
            report.StartedAt ??= now;
            report.CompletedAt = now;
            report.Version = 1;
            if (!await unitOfWork.TryCompleteAppointmentAsync(report.AppointmentId, technicianUserId, now, token))
                return OperationResult<bool>.Fail(CommonErrorCodes.InvalidState, "The appointment is no longer accepted or assigned to you.");
            if (!await unitOfWork.TryCompleteSurveyRequestAsync(report.SurveyRequestId, token))
                return OperationResult<bool>.Fail(CommonErrorCodes.InvalidState, "The survey request is not in the Scheduled state.");
            await NotifyNotFeasibleAsync(report, now, token);
            unitOfWork.RecordReplacementCompatibility(report.Id, origin, technicianUserId,
                $"purchase survey report {report.Id} (request {report.SurveyRequestId}) completed from original survey report {source.Id} v{source.Version} "
                + $"(request {origin.OriginalSurveyRequestId}) of {origin.OriginalSerialNumber ?? origin.OriginAssetId.ToString()}; no structural, electrical or "
                + $"configuration change; fire safety {report.FireSafetySuitability}, structure {report.StructuralSuitability}, electrical {report.ElectricalSuitability} "
                + $"→ {report.InstallationFeasibility}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return completed;
    }

    /// <summary>
    /// The original installation's completed survey and why it cannot be reused (empty = reusable): it must exist, carry the three criteria all SUITABLE
    /// with a FEASIBLE conclusion (legacy null or conditional values are re-assessed, never filled in) and pass the completion validation.
    /// </summary>
    private async Task<(OnSiteSurveyReport? Report, IReadOnlyList<OnSiteSurveyObstacle> Obstacles, IReadOnlyList<string> Reasons, Dictionary<string, string[]>? Missing)>
        OriginalSurveyAsync(ReplacementSurveyOrigin origin, CancellationToken cancellationToken)
    {
        var report = origin.OriginalSurveyRequestId is { } original ? await unitOfWork.FindReportBySurveyRequestAsync(original, false, cancellationToken) : null;
        if (report is not { Status: OnSiteSurveyStatuses.Completed }) return (null, [], [ReplacementSurveyReasons.OriginalSurveyNotFound], null);
        var obstacles = await unitOfWork.GetObstaclesAsync(report.Id, cancellationToken);
        var criteria = new[] { report.FireSafetySuitability, report.StructuralSuitability, report.ElectricalSuitability };
        if (criteria.Any(c => c is null)) return (report, obstacles, [ReplacementSurveyReasons.OriginalSurveyIncomplete], null);
        if (report.InstallationFeasibility != "FEASIBLE" || criteria.Any(c => c != "SUITABLE")) return (report, obstacles, [ReplacementSurveyReasons.OriginalSurveyNotFeasible], null);
        var missing = Validate(DataOf(report, obstacles) with { BillOfMaterials = null }, forCompletion: true);
        return (report, obstacles, missing is null ? [] : [ReplacementSurveyReasons.OriginalSurveyIncomplete], missing);
    }

    /// <summary>The site and technical configuration measured by the original survey (never its criteria, conclusion, bill of materials or timestamps).</summary>
    private static void CarryOver(OnSiteSurveyReport from, OnSiteSurveyReport to)
    {
        to.RoofType = from.RoofType; to.RoofMaterial = from.RoofMaterial; to.RoofLengthM = from.RoofLengthM; to.RoofWidthM = from.RoofWidthM;
        to.UsableAreaM2 = from.UsableAreaM2; to.TiltDegree = from.TiltDegree; to.AzimuthDegree = from.AzimuthDegree; to.RoofCondition = from.RoofCondition;
        to.ElectricalCabinetNotes = from.ElectricalCabinetNotes; to.ElectricalConnectionNotes = from.ElectricalConnectionNotes;
        to.StructuralAssessmentNotes = from.StructuralAssessmentNotes; to.SafetyRequirements = from.SafetyRequirements;
        to.ProposedInverterLocation = from.ProposedInverterLocation; to.ProposedPanelLayoutNotes = from.ProposedPanelLayoutNotes;
        to.MeasuredLatitude = from.MeasuredLatitude; to.MeasuredLongitude = from.MeasuredLongitude;
    }

    /// <summary>Notes of the purchase survey: where the measurements come from and what the technician confirmed (Vietnamese, at most 4000 characters).</summary>
    private static string Provenance(ReplacementSurveyOrigin origin, OnSiteSurveyReport source, string? technicianNotes, DateTimeOffset now)
    {
        var text = $"Khảo sát kế thừa cho thiết bị thay thế {origin.OriginalSerialNumber ?? "-"}: số liệu đo đạc lấy từ biên bản khảo sát kỹ thuật lần {source.Version} "
                   + $"của công trình hiện hữu (hoàn tất ngày {source.CompletedAt?.ToOffset(VietnamOffset):dd/MM/yyyy}), không đo lại. Ngày {now.ToOffset(VietnamOffset):dd/MM/yyyy} "
                   + "kỹ thuật viên xác nhận tại chỗ thiết bị thay thế không cần thay đổi kết cấu, đấu nối điện hay cấu hình hệ thống và đánh giá lại ba tiêu chí "
                   + "(phòng cháy chữa cháy, kết cấu mái, khả năng đấu nối điện)."
                   + (Trim(technicianNotes, 1000) is { } notes ? $" Ghi chú: {notes}" : "")
                   + (Trim(source.Notes, 4000) is { } earlier ? $" Ghi chú khảo sát gốc: {earlier}" : "");
        return text.Length <= 4000 ? text : text[..4000];
    }

    private static Dictionary<string, string[]>? ValidateCompatibility(ReplacementCompatibilityInput input, string category)
    {
        var errors = new Dictionary<string, string[]>();
        if (input.ChangesRequired is null)
            errors["changesRequired"] = ["Required: [] when the replacement needs no structural, electrical or configuration change."];
        else if (input.ChangesRequired.Any(c => c is null || !ReplacementSurveyReasons.Changes.ContainsKey(c.Trim().ToUpperInvariant())))
            errors["changesRequired"] = [$"Each value must be one of {string.Join(", ", ReplacementSurveyReasons.Changes.Keys)}."];
        foreach (var (value, field) in new[] { (input.FireSafetySuitability, "fireSafetySuitability"), (input.StructuralSuitability, "structuralSuitability"),
                     (input.ElectricalSuitability, "electricalSuitability") })
            if (value is null || !OnSiteSurveyVocabulary.Assessment.Contains(value.Trim().ToUpperInvariant()))
                errors[field] = [$"Required: one of {string.Join(", ", OnSiteSurveyVocabulary.Assessment)} (assessed now, on site)."];
        if (errors.Count == 0 && OnSiteSurveyVocabulary.DeriveFeasibility(input.FireSafetySuitability, input.StructuralSuitability, input.ElectricalSuitability)
                == OnSiteSurveyVocabulary.NotFeasible && string.IsNullOrWhiteSpace(input.FeasibilityReasons))
            errors["feasibilityReasons"] = ["Required when a criterion is NOT_SUITABLE (the installation is NOT_FEASIBLE)."];
        if (input.FeasibilityReasons is { Length: > 2000 }) errors["feasibilityReasons"] = ["At most 2000 characters."];
        if (input.Notes is { Length: > 1000 }) errors["notes"] = ["At most 1000 characters."];
        if (!OnSiteSurveyVocabulary.AttachmentCategories.Contains(category))
            errors["evidenceCategory"] = [$"Must be one of {string.Join(", ", OnSiteSurveyVocabulary.AttachmentCategories)}."];
        return errors.Count == 0 ? null : errors;
    }

    private static OperationResult<T> NotReplacementPurchase<T>()
        => OperationResult<T>.Fail(OnSiteSurveyErrorCodes.NotReplacementPurchase,
            "This appointment is not a replacement purchase: complete the on-site survey (the compatibility confirmation applies only to REPLACEMENT_PURCHASE).");
}
