using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;

namespace SmartSolar.Modules.OnSiteSurveys;

/// <summary>
/// Completion of a replacement purchase opened before 2026-12-21, whose survey still waits on the appointment created then (2026-12-21: the survey is reused,
/// not repeated). <see cref="ChangesRequired"/> is mandatory: <c>[]</c> states that the replacement device needs no structural, electrical or
/// configuration change; any of <c>STRUCTURAL</c>, <c>ELECTRICAL</c>, <c>CONFIGURATION</c> requires the full on-site survey on that appointment instead.
/// Optional (older clients): the three criteria — the original survey's criteria are reused, and any value other than SUITABLE sent here requires the full
/// survey; <see cref="EvidenceFileId"/>, a verified ONSITE_SURVEY_EVIDENCE photo kept with the report (no longer required). <see cref="ExpectedRevision"/>:
/// the purchase survey's revision when a draft exists (omit when none).
/// </summary>
public sealed record ReplacementCompatibilityInput(IReadOnlyList<string>? ChangesRequired, string? FireSafetySuitability = null, string? StructuralSuitability = null,
    string? ElectricalSuitability = null, string? FeasibilityReasons = null, Guid? EvidenceFileId = null, string? EvidenceCategory = null, string? Notes = null,
    int? ExpectedRevision = null);

/// <summary>
/// What the technician sees for a replacement purchase's appointment: whether the original installation's survey can be reused (<see cref="CanConfirm"/>),
/// otherwise why the full survey is needed (<see cref="ReassessmentReasons"/>, <see cref="ReplacementSurveyReasons"/>), and the original survey's
/// measurements (never its bill of materials). <see cref="Confirmed"/>: the purchase survey was completed from the original survey;
/// <see cref="PurchaseSurveyStatus"/>: status of the purchase's own survey, null when none exists yet.
/// </summary>
public sealed record ReplacementSurveyBasisView(Guid SurveyRequestId, Guid AppointmentId, Guid OriginalAssetId, string? OriginalSerialNumber, bool CanConfirm,
    IReadOnlyList<string> ReassessmentReasons, Guid? OriginalSurveyRequestId, Guid? OriginalReportId, int? OriginalVersion, DateTimeOffset? OriginalCompletedAt,
    OnSiteSurveyData? OriginalData, IReadOnlyList<ObstacleView> OriginalObstacles, string? PurchaseSurveyStatus, bool Confirmed);

/// <summary>
/// Replacement purchases opened before 2026-12-21 (a REPLACEMENT_PURCHASE survey request in Scheduled with the technician's accepted on-site survey
/// appointment). Since 2026-12-21 a new purchase reuses the original installation's survey when it opens (<see cref="ReplacementSurveyReuse"/>, no
/// appointment). A purchase still waiting on its appointment is completed the same way here, on that appointment, by its technician: the purchase's report
/// reuses the original survey (measurements, obstacles, criteria, FEASIBLE; never the bill of materials) with no appointment, the survey request becomes
/// Completed, and the appointment is CANCELLED with the reason recorded (no survey took place in it; the technician's calendar is released). An unfinished
/// draft the technician had started is completed in place (its start time and photos are kept). When the original survey cannot be reused or a change is
/// stated, nothing is written and the full on-site survey runs on the same appointment. Normal surveys never take this path.
/// </summary>
public sealed partial class OnSiteSurveyHandlers
{
    /// <summary>Reason recorded on the appointment of an older purchase when its survey is reused instead of performed.</summary>
    public const string ReuseCancellationReason = "SURVEY_REUSED: không cần khảo sát lại — dùng biên bản khảo sát của hệ thống hiện hữu cho thiết bị thay thế";

    /// <summary>The reuse basis of the appointment's replacement purchase (technician of the appointment).</summary>
    public async Task<OperationResult<ReplacementSurveyBasisView>> GetReplacementBasisAsync(Guid technicianUserId, Guid appointmentId, CancellationToken cancellationToken)
    {
        var (context, error) = await AuthorizeAsync(technicianUserId, appointmentId, requireConfirmed: false, cancellationToken);
        if (error is not null) return error.As<ReplacementSurveyBasisView>();
        if (await unitOfWork.GetReplacementOriginAsync(context!.SurveyRequestId, cancellationToken) is not { } origin) return NotReplacementPurchase<ReplacementSurveyBasisView>();
        var original = await OriginalSurveyAsync(origin, cancellationToken);
        var own = await unitOfWork.FindReportBySurveyRequestAsync(context.SurveyRequestId, false, cancellationToken);
        var confirmed = own is { Status: OnSiteSurveyStatuses.Completed } && await IsReusedAsync(own, cancellationToken);
        var data = original.Report is { } r ? DataOf(r, original.Obstacles) with { BillOfMaterials = null } : null;
        return OperationResult<ReplacementSurveyBasisView>.Ok(new ReplacementSurveyBasisView(context.SurveyRequestId, context.AppointmentId, origin.OriginAssetId,
            origin.OriginalSerialNumber, original.Reasons.Count == 0 && own?.Status != OnSiteSurveyStatuses.Completed, original.Reasons, origin.OriginalSurveyRequestId,
            original.Report?.Id, original.Report?.Version, original.Report?.CompletedAt, data,
            original.Obstacles.Select(o => new ObstacleView(o.Kind, o.Description, o.HeightM, o.AreaM2)).ToList(), own?.Status, confirmed));
    }

    /// <summary>
    /// Completes an older replacement purchase's survey from the original installation's survey, in one transaction: report COMPLETED (version 1, no
    /// appointment, reused from the original), obstacles copied, survey request Completed, appointment CANCELLED (<see cref="ReuseCancellationReason"/>), the
    /// reuse audited on the report, the original device and the originating after-sales request. Repeating it (by the same technician) returns the completed
    /// report.
    /// </summary>
    public async Task<OperationResult<OnSiteSurveyView>> ConfirmReplacementCompatibilityAsync(Guid technicianUserId, Guid appointmentId, ReplacementCompatibilityInput input,
        CancellationToken cancellationToken)
    {
        var category = string.IsNullOrWhiteSpace(input.EvidenceCategory) ? "SITE" : input.EvidenceCategory.Trim().ToUpperInvariant();
        if (ValidateCompatibility(input, category) is { } invalid)
            return OperationResult<OnSiteSurveyView>.Fail(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.", invalid);
        var (context, error) = await AuthorizeAsync(technicianUserId, appointmentId, requireConfirmed: true, cancellationToken);
        if (error is not null)
        {
            // Repeated after the reuse cancelled this appointment: the completed report is returned.
            if (await unitOfWork.FindCancelledAppointmentSurveyRequestAsync(appointmentId, technicianUserId, ReuseCancellationReason, cancellationToken) is { } reusedRequest
                && await unitOfWork.FindReportBySurveyRequestAsync(reusedRequest, false, cancellationToken) is { Status: OnSiteSurveyStatuses.Completed, ReusedFromReportId: not null } reused)
                return OperationResult<OnSiteSurveyView>.Ok(await ViewAsync(reused, cancellationToken));
            return error.As<OnSiteSurveyView>();
        }
        if (await unitOfWork.GetReplacementOriginAsync(context!.SurveyRequestId, cancellationToken) is not { } origin) return NotReplacementPurchase<OnSiteSurveyView>();

        var existing = await unitOfWork.FindReportBySurveyRequestAsync(context.SurveyRequestId, false, cancellationToken);
        if (existing is { Status: OnSiteSurveyStatuses.Completed })
            return await IsReusedAsync(existing, cancellationToken)
                ? OperationResult<OnSiteSurveyView>.Ok(await ViewAsync(existing, cancellationToken))
                : OperationResult<OnSiteSurveyView>.Fail(OnSiteSurveyErrorCodes.AlreadyCompleted, "The purchase survey was completed by the full on-site survey; amend it instead.");

        var original = await OriginalSurveyAsync(origin, cancellationToken);
        var reasons = original.Reasons.Concat(ReplacementSurveyReuse.ChangeReasons(input.ChangesRequired!)).ToList();
        if (new[] { input.FireSafetySuitability, input.StructuralSuitability, input.ElectricalSuitability }
            .Any(c => c is not null && c.Trim().ToUpperInvariant() != "SUITABLE"))
            reasons.Add(ReplacementSurveyReasons.CriterionNotSuitable);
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
        return await MutateAsync(context, input.ExpectedRevision, allowCreate: true, async (report, now, token) =>
        {
            if (report.Status == OnSiteSurveyStatuses.Completed)
                return OperationResult<bool>.Fail(OnSiteSurveyErrorCodes.AlreadyCompleted, "The survey is completed; submit an amendment instead.");
            if (input.EvidenceFileId is { } file)
            {
                if (await unitOfWork.IsFileAttachedAsync(file, token)) return OperationResult<bool>.Fail(FileErrorCodes.AlreadyLinked, "This file is already attached.");
                unitOfWork.AddAttachment(new OnSiteSurveyAttachment
                {
                    Id = Guid.NewGuid(), ReportId = report.Id, FileId = file, Category = category, Caption = "Vị trí lắp thiết bị thay thế",
                    AddedByUserId = technicianUserId, AddedAt = now,
                });
            }
            var obstacles = ReplacementSurveyReuse.Apply(source, original.Obstacles, report, origin.OriginalSerialNumber, input.Notes, now);
            await unitOfWork.ReplaceObstaclesAsync(report.Id, obstacles, token);
            if (!await unitOfWork.TryCancelAppointmentAsync(context.AppointmentId, technicianUserId, ReuseCancellationReason, now, token))
                return OperationResult<bool>.Fail(CommonErrorCodes.InvalidState, "The appointment is no longer accepted or assigned to you.");
            if (!await unitOfWork.TryCompleteSurveyRequestAsync(report.SurveyRequestId, token))
                return OperationResult<bool>.Fail(CommonErrorCodes.InvalidState, "The survey request is not in the Scheduled state.");
            unitOfWork.RecordReplacementCompatibility(report.Id, origin, technicianUserId, ReplacementSurveyReuse.ReusedEvent,
                ReplacementSurveyReuse.AuditDetail(report, source, origin.OriginalSurveyRequestId, origin.OriginalSerialNumber,
                    $"older purchase completed on appointment {context.AppointmentId}, which is cancelled"), now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>Completed from the original survey: since 2026-12-21 by reuse, before by the on-site compatibility confirmation (2026-12-19 marker event).</summary>
    private async Task<bool> IsReusedAsync(OnSiteSurveyReport report, CancellationToken cancellationToken)
        => report.ReusedFromReportId is not null || await unitOfWork.IsReplacementCompatibilityConfirmedAsync(report.Id, cancellationToken);

    /// <summary>The original installation's completed survey and why it cannot be reused (empty = reusable): <see cref="ReplacementSurveyReuse.Evaluate"/>.</summary>
    private async Task<(OnSiteSurveyReport? Report, IReadOnlyList<OnSiteSurveyObstacle> Obstacles, IReadOnlyList<string> Reasons, Dictionary<string, string[]>? Missing)>
        OriginalSurveyAsync(ReplacementSurveyOrigin origin, CancellationToken cancellationToken)
    {
        var report = origin.OriginalSurveyRequestId is { } original ? await unitOfWork.FindReportBySurveyRequestAsync(original, false, cancellationToken) : null;
        var obstacles = report is null ? [] : await unitOfWork.GetObstaclesAsync(report.Id, cancellationToken);
        var (reasons, missing) = ReplacementSurveyReuse.Evaluate(report, obstacles);
        return (report, obstacles, reasons, missing);
    }

    private static Dictionary<string, string[]>? ValidateCompatibility(ReplacementCompatibilityInput input, string category)
    {
        var errors = new Dictionary<string, string[]>();
        if (ReplacementSurveyReuse.ChangesProblem(input.ChangesRequired) is { } changes) errors["changesRequired"] = [changes];
        foreach (var (value, field) in new[] { (input.FireSafetySuitability, "fireSafetySuitability"), (input.StructuralSuitability, "structuralSuitability"),
                     (input.ElectricalSuitability, "electricalSuitability") })
            if (value is not null && !OnSiteSurveyVocabulary.Assessment.Contains(value.Trim().ToUpperInvariant()))
                errors[field] = [$"Optional: one of {string.Join(", ", OnSiteSurveyVocabulary.Assessment)}."];
        if (input.FeasibilityReasons is { Length: > 2000 }) errors["feasibilityReasons"] = ["At most 2000 characters."];
        if (input.Notes is { Length: > 1000 }) errors["notes"] = ["At most 1000 characters."];
        if (!OnSiteSurveyVocabulary.AttachmentCategories.Contains(category))
            errors["evidenceCategory"] = [$"Must be one of {string.Join(", ", OnSiteSurveyVocabulary.AttachmentCategories)}."];
        return errors.Count == 0 ? null : errors;
    }

    private static OperationResult<T> NotReplacementPurchase<T>()
        => OperationResult<T>.Fail(OnSiteSurveyErrorCodes.NotReplacementPurchase,
            "This appointment is not a replacement purchase: complete the on-site survey (the survey reuse applies only to REPLACEMENT_PURCHASE).");
}
