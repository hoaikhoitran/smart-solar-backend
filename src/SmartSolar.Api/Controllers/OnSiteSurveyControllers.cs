using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SmartSolar.Api.Contracts.InstallationWorkflow;
using SmartSolar.Api.Extensions;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.OnSiteSurveys;
using SmartSolar.Modules.Common.Features;

namespace SmartSolar.Api.Controllers;

/// <summary>Technician: on-site survey of an appointment they accepted or were assigned (ACCEPTED/ASSIGNED; COMPLETED for amendments).</summary>
[ApiController]
[Route("api/technicians/me/appointments/{appointmentId:guid}/onsite-survey")]
[Authorize(Roles = RoleCodes.Technician)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class TechnicianOnSiteSurveyController(OnSiteSurveyHandlers handlers, OnSiteSurveyAttachmentUrlHandlers attachmentUrls)
    : OperationResultControllerBase
{
    [HttpGet]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyReadPolicy)]
    public async Task<IActionResult> Get(Guid appointmentId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.GetForTechnicianAsync(user, appointmentId, cancellationToken)) : UnauthorizedFailure();

    /// <summary>The pre-survey simulation estimate (SIMULATION_ESTIMATE, not measured data) to compare with the actual site.</summary>
    [HttpGet("pre-survey-estimate")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyReadPolicy)]
    public async Task<IActionResult> Estimate(Guid appointmentId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.GetEstimateForTechnicianAsync(user, appointmentId, cancellationToken)) : UnauthorizedFailure();

    [HttpPost("start")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyWritePolicy)]
    public async Task<IActionResult> Start(Guid appointmentId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.StartAsync(user, appointmentId, cancellationToken)) : UnauthorizedFailure();

    /// <summary>Creates or updates the draft. Send the current <c>revision</c> (omit only when nothing exists yet).</summary>
    [HttpPut]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyWritePolicy)]
    public async Task<IActionResult> Save(Guid appointmentId, [FromBody] OnSiteSurveyRequest request, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await handlers.SaveAsync(new SaveOnSiteSurveyCommand(user, appointmentId, request.Revision, ToData(request)), cancellationToken))
            : UnauthorizedFailure();

    [HttpPost("attachments")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyWritePolicy)]
    public async Task<IActionResult> AddAttachment(Guid appointmentId, [FromBody] OnSiteSurveyAttachmentRequest request, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await handlers.AddAttachmentAsync(new AddOnSiteSurveyAttachmentCommand(user, appointmentId, request.FileId, request.Category ?? "", request.Caption), cancellationToken))
            : UnauthorizedFailure();

    /// <summary>A short-lived presigned GET URL for one attachment; <c>disposition</c> is <c>inline</c> (default) or <c>attachment</c>.</summary>
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<SmartSolar.Modules.Files.AttachedFileUrlView>), StatusCodes.Status200OK)]
    [HttpGet("attachments/{attachmentId:guid}/url")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyReadPolicy)]
    public async Task<IActionResult> AttachmentUrl(Guid appointmentId, Guid attachmentId, [FromQuery] string? disposition, CancellationToken cancellationToken)
    {
        NoStore();
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (ParseDisposition(disposition) is not { } parsed) return Invalid("disposition", "'disposition' must be inline or attachment.");
        return Respond(await attachmentUrls.ForTechnicianAsync(user, appointmentId, attachmentId, parsed, cancellationToken));
    }

    [HttpDelete("attachments/{attachmentId:guid}")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyWritePolicy)]
    public async Task<IActionResult> RemoveAttachment(Guid appointmentId, Guid attachmentId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.RemoveAttachmentAsync(user, appointmentId, attachmentId, cancellationToken)) : UnauthorizedFailure();

    [HttpPost("complete")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyWritePolicy)]
    public async Task<IActionResult> Complete(Guid appointmentId, [FromBody] RevisionRequest request, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await handlers.CompleteAsync(new CompleteOnSiteSurveyCommand(user, appointmentId, request.Revision), cancellationToken))
            : UnauthorizedFailure();

    /// <summary>Correction of a completed survey. Fields left null are unchanged; history keeps the previous values.</summary>
    [HttpPost("amendments")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyWritePolicy)]
    public async Task<IActionResult> Amend(Guid appointmentId, [FromBody] OnSiteSurveyAmendmentRequest request, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await handlers.AmendAsync(new AmendOnSiteSurveyCommand(user, appointmentId, request.Reason ?? "",
                ToData(request.Changes ?? new OnSiteSurveyRequest(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null)),
                request.AdditionalFileIds, request.Revision), cancellationToken))
            : UnauthorizedFailure();

    /// <summary>
    /// Replacement purchase only: whether the existing installation's verified survey can be reused for this purchase appointment (<c>canConfirm</c>, or the
    /// <c>reassessmentReasons</c>), with the original survey's measurements and obstacles to show before confirming. 409
    /// ONSITE_SURVEY_NOT_REPLACEMENT_PURCHASE for any other appointment.
    /// </summary>
    [HttpGet("replacement-basis")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyReadPolicy)]
    public async Task<IActionResult> ReplacementBasis(Guid appointmentId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.GetReplacementBasisAsync(user, appointmentId, cancellationToken)) : UnauthorizedFailure();

    /// <summary>
    /// Replacement purchase opened before 2026-12-21 that still waits on this appointment: completes the purchase's survey by reusing the existing
    /// installation's survey (<c>changesRequired: []</c> required; criteria and photo optional — the original's criteria are reused), completes the request and
    /// CANCELS this appointment (no survey takes place in it); then build the quotation cart. 409 ONSITE_SURVEY_REASSESSMENT_REQUIRED (nothing written,
    /// <c>details.reasons</c>) when the original survey cannot be reused, a change is stated or a criterion is sent other than SUITABLE: complete the normal
    /// on-site survey on this appointment instead. New purchases never need this call (their survey is reused when they open).
    /// </summary>
    [HttpPost("replacement-compatibility")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyWritePolicy)]
    public async Task<IActionResult> ConfirmReplacementCompatibility(Guid appointmentId, [FromBody] ReplacementCompatibilityRequest request, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await handlers.ConfirmReplacementCompatibilityAsync(user, appointmentId, new ReplacementCompatibilityInput(request.ChangesRequired,
                request.FireSafetySuitability, request.StructuralSuitability, request.ElectricalSuitability, request.FeasibilityReasons, request.EvidenceFileId,
                request.EvidenceCategory, request.Notes, request.Revision), cancellationToken))
            : UnauthorizedFailure();

    internal static OnSiteSurveyData ToData(OnSiteSurveyRequest r) => new(
        r.RoofType, r.RoofMaterial, r.RoofLengthM, r.RoofWidthM, r.UsableAreaM2, r.TiltDegree, r.AzimuthDegree, r.RoofCondition,
        r.ElectricalCabinetNotes, r.ElectricalConnectionNotes, r.InstallationFeasibility, r.ProposedInverterLocation, r.ProposedPanelLayoutNotes,
        r.MeasuredLatitude, r.MeasuredLongitude, r.Notes,
        r.Obstacles?.Select(o => new ObstacleInput(o.Kind ?? "", o.Description, o.HeightM, o.AreaM2)).ToList(),
        r.BillOfMaterials is { } bom
            ? new BillOfMaterialsInput(bom.Materials?.Select(i => new BillOfMaterialsItem(i.ProductId, i.Quantity)).ToList(),
                bom.ServiceItems?.Select(i => new BillOfMaterialsItem(i.ProductId, i.Quantity)).ToList(), bom.InstallationNotes)
            : null,
        r.StructuralSuitability, r.StructuralAssessmentNotes, r.ElectricalSuitability, r.SafetyRequirements, r.FeasibilityReasons,
        r.FireSafetySuitability);
}

/// <summary>Sales (owner of the request) and Managers/Admins: read the completed on-site survey.</summary>
[ApiController]
[Route("api/survey-requests/{surveyRequestId:guid}/onsite-survey")]
[Authorize(Roles = $"{RoleCodes.Sales},{RoleCodes.Manager},{RoleCodes.Admin}")]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class StaffOnSiteSurveyController(OnSiteSurveyHandlers handlers, OnSiteSurveyAttachmentUrlHandlers attachmentUrls)
    : OperationResultControllerBase
{
    [HttpGet]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyReadPolicy)]
    public async Task<IActionResult> Get(Guid surveyRequestId, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        var manager = IsInRole(RoleCodes.Manager) || IsInRole(RoleCodes.Admin);
        return Respond(await handlers.GetForStaffAsync(surveyRequestId, user, manager, owner => owner == user, cancellationToken));
    }

    /// <summary>A short-lived presigned GET URL for one attachment (same access as reading the survey).</summary>
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<SmartSolar.Modules.Files.AttachedFileUrlView>), StatusCodes.Status200OK)]
    [HttpGet("attachments/{attachmentId:guid}/url")]
    [EnableRateLimiting(RateLimitingExtensions.OnSiteSurveyReadPolicy)]
    public async Task<IActionResult> AttachmentUrl(Guid surveyRequestId, Guid attachmentId, [FromQuery] string? disposition, CancellationToken cancellationToken)
    {
        NoStore();
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (ParseDisposition(disposition) is not { } parsed) return Invalid("disposition", "'disposition' must be inline or attachment.");
        var manager = IsInRole(RoleCodes.Manager) || IsInRole(RoleCodes.Admin);
        return Respond(await attachmentUrls.ForStaffAsync(surveyRequestId, user, manager, owner => owner == user, attachmentId, parsed, cancellationToken));
    }
}
