using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SmartSolar.Api.Contracts;
using SmartSolar.Api.Extensions;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Common.Features;
using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Api.Controllers;

// Business V3 (2026-12-11): structured warranty, contract technical review, installation readiness and structured diagnosis endpoints.

public sealed record FaultRequest(string? Code, string? Name, string? Description, IReadOnlyList<string>? AppliesTo, string? DiagnosticConditions, bool? IsActive,
    int? ExpectedRevision);
public sealed record PolicyFaultRequest(string? FaultCode, string? Treatment);
public sealed record PolicyRequest(string? Category, Guid? ProductId, string? Provider, string? ProviderName, int? DurationMonths, string? StartRule,
    string? Conditions, string? Exclusions, string? RequiredEvidence, IReadOnlyList<string>? RemedyScope, string? SourceReference,
    IReadOnlyList<PolicyFaultRequest>? Faults, int? ExpectedRevision);
public sealed record ExpectedRevisionRequest(int ExpectedRevision);
public sealed record ReviewDecisionRequest(int ExpectedRevision, string? Reason);
public sealed record SupplementRequest(int ExpectedRevision, JsonElement? Supplement);
public sealed record ReadinessDecisionRequest(int Revision, bool Approve, string? Reason);
public sealed record WarrantyEvaluationRequest(Guid? AssetId, string? FaultCode);
public sealed record DiagnosisCorrectionRequest(string? FaultCode, bool Unresolved, string? ObservedCondition, string? Cause, string? Diagnosis, string? RepairMethod);
public sealed record DiagnosisCorrectionDemand(string? Reason);
public sealed record ReturnAcknowledgementRequest(string? Note);
public sealed record PolicyFactRequest(string? WarrantyType, string? Fact, string? Outcome, IReadOnlyList<Guid>? EvidenceIds, string? Reason, int ExpectedRevision);

internal static class WarrantyMapping
{
    public static FaultInput Fault(FaultRequest r) => new(r.Code, r.Name, r.Description, r.AppliesTo, r.DiagnosticConditions, r.IsActive, r.ExpectedRevision);

    public static PolicyInput Policy(PolicyRequest r) => new(r.Category, r.ProductId, r.Provider, r.ProviderName, r.DurationMonths, r.StartRule, r.Conditions,
        r.Exclusions, r.RequiredEvidence, r.RemedyScope, r.SourceReference, r.Faults?.Select(f => new PolicyFaultInput(f.FaultCode, f.Treatment)).ToList(), r.ExpectedRevision);
}

/// <summary>Admin: diagnostic fault catalog and warranty policy drafts (from product documentation or company policy; nothing is seeded).</summary>
[ApiController]
[Route("api/admin/warranty")]
[Authorize(Roles = RoleCodes.Admin)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class AdminWarrantyController(WarrantyCatalogHandlers catalog) : OperationResultControllerBase
{
    [HttpGet("diagnostic-faults")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Faults([FromQuery] string? scope, [FromQuery] bool? active, [FromQuery] string? search, [FromQuery] int? page,
        [FromQuery] int? pageSize, CancellationToken cancellationToken)
    {
        var paging = PageRequest.Parse(page ?? 1, pageSize);
        if (!paging.Succeeded) return Respond(paging);
        return Ok(ApiResponse<object>.Success(await catalog.PageFaultsAsync(new FaultFilter(scope, active, search), paging.Value!, cancellationToken), HttpContext.GetTraceId()));
    }

    [HttpGet("diagnostic-faults/{faultId:guid}")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Fault(Guid faultId, CancellationToken cancellationToken) => Respond(await catalog.GetFaultAsync(faultId, cancellationToken));

    [HttpPost("diagnostic-faults")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> CreateFault([FromBody] FaultRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await catalog.CreateFaultAsync(user, WarrantyMapping.Fault(body), cancellationToken), StatusCodes.Status201Created) : UnauthorizedFailure();

    /// <summary>Name, description, diagnostic conditions and active flag (code and scope are fixed). Faults are never deleted.</summary>
    [HttpPut("diagnostic-faults/{faultId:guid}")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> UpdateFault(Guid faultId, [FromBody] FaultRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await catalog.UpdateFaultAsync(user, faultId, WarrantyMapping.Fault(body), cancellationToken)) : UnauthorizedFailure();

    [HttpGet("policies")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Policies([FromQuery] string? category, [FromQuery] Guid? productId, [FromQuery] string? status, [FromQuery] int? page,
        [FromQuery] int? pageSize, CancellationToken cancellationToken)
    {
        var paging = PageRequest.Parse(page ?? 1, pageSize);
        if (!paging.Succeeded) return Respond(paging);
        return Ok(ApiResponse<object>.Success(await catalog.PagePoliciesAsync(new PolicyFilter(category, productId, status), paging.Value!, cancellationToken), HttpContext.GetTraceId()));
    }

    [HttpGet("policies/{policyId:guid}")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Policy(Guid policyId, CancellationToken cancellationToken) => Respond(await catalog.GetPolicyAsync(policyId, cancellationToken));

    /// <summary>A new DRAFT version of the policy family; a Manager validates and activates it.</summary>
    [HttpPost("policies")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> CreatePolicy([FromBody] PolicyRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await catalog.CreatePolicyAsync(user, WarrantyMapping.Policy(body), cancellationToken), StatusCodes.Status201Created) : UnauthorizedFailure();

    [HttpPut("policies/{policyId:guid}")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> UpdatePolicy(Guid policyId, [FromBody] PolicyRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await catalog.UpdatePolicyAsync(user, policyId, WarrantyMapping.Policy(body), cancellationToken)) : UnauthorizedFailure();

    [HttpPost("policies/{policyId:guid}/retire")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Retire(Guid policyId, [FromBody] ExpectedRevisionRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await catalog.RetirePolicyAsync(user, policyId, body.ExpectedRevision, cancellationToken)) : UnauthorizedFailure();
}

/// <summary>Manager: technical validation of warranty policies, contract technical review, installation readiness and diagnosis review.</summary>
[ApiController]
[Route("api/manager")]
[Authorize(Roles = RoleCodes.Manager)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class ManagerTechnicalController(WarrantyCatalogHandlers catalog, ContractTechnicalReviewHandlers reviews, InstallationHandlers installations,
    WarrantyDiagnosisService diagnosis, EquipmentPickupHandlers pickups) : OperationResultControllerBase
{
    /// <summary>Failed off-site repair without a contractual replacement: proposes a chargeable replacement item (quoted, agreed and paid before approval).</summary>
    [HttpPost("after-sales/pickup-items/{pickupItemId:guid}/chargeable-replacement")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> ProposeReplacement(Guid pickupItemId, [FromBody] DiagnosisCorrectionDemand body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await pickups.ProposeChargeableReplacementAsync(user, pickupItemId, body.Reason, cancellationToken)) : UnauthorizedFailure();

    /// <summary>The customer refused the replacement: authorizes returning the original device unrepaired (reason mandatory).</summary>
    [HttpPost("after-sales/pickup-items/{pickupItemId:guid}/unrepaired-return")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> UnrepairedReturn(Guid pickupItemId, [FromBody] DiagnosisCorrectionDemand body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await pickups.AuthorizeUnrepairedReturnAsync(user, pickupItemId, body.Reason, cancellationToken)) : UnauthorizedFailure();

    [HttpGet("warranty/diagnostic-faults")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Faults([FromQuery] string? scope, [FromQuery] bool? active, [FromQuery] string? search, [FromQuery] int? page,
        [FromQuery] int? pageSize, CancellationToken cancellationToken)
    {
        var paging = PageRequest.Parse(page ?? 1, pageSize);
        if (!paging.Succeeded) return Respond(paging);
        return Ok(ApiResponse<object>.Success(await catalog.PageFaultsAsync(new FaultFilter(scope, active, search), paging.Value!, cancellationToken), HttpContext.GetTraceId()));
    }

    [HttpGet("warranty/policies")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Policies([FromQuery] string? category, [FromQuery] Guid? productId, [FromQuery] string? status, [FromQuery] int? page,
        [FromQuery] int? pageSize, CancellationToken cancellationToken)
    {
        var paging = PageRequest.Parse(page ?? 1, pageSize);
        if (!paging.Succeeded) return Respond(paging);
        return Ok(ApiResponse<object>.Success(await catalog.PagePoliciesAsync(new PolicyFilter(category, productId, status), paging.Value!, cancellationToken), HttpContext.GetTraceId()));
    }

    [HttpGet("warranty/policies/{policyId:guid}")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Policy(Guid policyId, CancellationToken cancellationToken) => Respond(await catalog.GetPolicyAsync(policyId, cancellationToken));

    /// <summary>Validates a DRAFT policy and activates it (the previous active version of the family is retired).</summary>
    [HttpPost("warranty/policies/{policyId:guid}/activate")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Activate(Guid policyId, [FromBody] ExpectedRevisionRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await catalog.ActivatePolicyAsync(user, policyId, body.ExpectedRevision, cancellationToken)) : UnauthorizedFailure();

    /// <summary>
    /// Manager queue. Default <c>status=AWAITING_COUNTERSIGNATURE</c> (Business V4): contracts the customer signed, waiting for your review / countersignature or
    /// rejection; also PENDING_REVIEW (finalized, waiting for signatures), RETURNED, DRAFT, APPROVED (countersigned).
    /// </summary>
    [HttpGet("contracts/technical-reviews")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Reviews([FromQuery] string? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken cancellationToken)
    {
        var paging = PageRequest.Parse(page ?? 1, pageSize);
        if (!paging.Succeeded) return Respond(paging);
        return Ok(ApiResponse<object>.Success(await reviews.PageAsync(status, paging.Value!, cancellationToken), HttpContext.GetTraceId()));
    }

    [HttpGet("contracts/{contractId:guid}/technical-review")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Review(Guid contractId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await reviews.GetAsync(ContractReviewer.Manager, user, contractId, cancellationToken)) : UnauthorizedFailure();

    /// <summary>
    /// Retired (Business V4, 2026-12-12): there is no separate technical approval. The customer signs the finalized contract, then the Manager reviews and
    /// countersigns it (<c>POST /api/contracts/{contractId}/signing/company-sign</c>) or rejects it (<c>…/signing/reject</c>).
    /// </summary>
    [HttpPost("contracts/{contractId:guid}/technical-review/approve")]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    [EnableRateLimiting(RateLimitingExtensions.RetiredEndpointPolicy)]
    public IActionResult Approve(Guid contractId)
        => RetiredV4("The separate Manager technical approval was retired (Business V4, 2026-12-12): the Manager reviews and countersigns after the customer's signature.",
            "Manager: POST /api/contracts/{contractId}/signing/company-sign");

    /// <summary>Retired (Business V4): the Manager rejects the finalized contract with a reason (<c>POST /api/contracts/{contractId}/signing/reject</c>).</summary>
    [HttpPost("contracts/{contractId:guid}/technical-review/return")]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    [EnableRateLimiting(RateLimitingExtensions.RetiredEndpointPolicy)]
    public IActionResult Return(Guid contractId)
        => RetiredV4("The separate Manager technical review was retired (Business V4, 2026-12-12): the Manager rejects the finalized contract with a reason.",
            "Manager: POST /api/contracts/{contractId}/signing/reject");

    [HttpGet("installation-projects/{projectId:guid}/readiness")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Readiness(Guid projectId, CancellationToken cancellationToken) => Respond(await installations.GetReadinessAsync(projectId, cancellationToken));

    /// <summary>Approves (no blocking item, contract approved / deposit-verified / signed) or rejects (reason) the technical readiness.</summary>
    [HttpPost("installation-projects/{projectId:guid}/readiness")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> DecideReadiness(Guid projectId, [FromBody] ReadinessDecisionRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await installations.DecideReadinessAsync(user, projectId, body.Revision, body.Approve, body.Reason, cancellationToken))
            : UnauthorizedFailure();

    /// <summary>
    /// Confirms one policy fact (CONDITIONS: SATISFIED|NOT_SATISFIED, EXCLUSIONS: NOT_APPLICABLE|APPLIES, EVIDENCE: SUFFICIENT|INSUFFICIENT) of the item's evaluated
    /// warranty type, with evidence rows and a reason; the item is re-evaluated (returns the request's structured diagnosis).
    /// </summary>
    [HttpPost("after-sales/requests/{requestId:guid}/items/{itemId:guid}/policy-facts")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> ConfirmPolicyFact(Guid requestId, Guid itemId, [FromBody] PolicyFactRequest body, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        var result = await diagnosis.ConfirmFactAsync(user, requestId, itemId,
            new FactConfirmationInput(body.WarrantyType, body.Fact, body.Outcome, body.EvidenceIds, body.Reason, body.ExpectedRevision), cancellationToken);
        return result.Succeeded ? Ok(ApiResponse<object>.Success(await diagnosis.ItemsAsync(requestId, cancellationToken), HttpContext.GetTraceId())) : Respond(result);
    }

    /// <summary>Asks the technician to correct the fault code / add evidence of an open, undecided item (reason mandatory).</summary>
    [HttpPost("after-sales/requests/{requestId:guid}/items/{itemId:guid}/diagnosis-correction")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> RequestCorrection(Guid requestId, Guid itemId, [FromBody] DiagnosisCorrectionDemand body, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        var result = await diagnosis.RequestCorrectionAsync(user, requestId, itemId, body.Reason, cancellationToken);
        return result.Succeeded
            ? Ok(ApiResponse<object>.Success(await diagnosis.ItemsAsync(requestId, cancellationToken), HttpContext.GetTraceId()))
            : Respond(result);
    }
}

/// <summary>Staff reads (Manager and Admin): structured diagnosis of a request and the readiness of a project.</summary>
[ApiController]
[Route("api/staff")]
[Authorize(Roles = $"{RoleCodes.Manager},{RoleCodes.Admin}")]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class StaffTechnicalReadController(WarrantyDiagnosisService diagnosis, InstallationHandlers installations) : OperationResultControllerBase
{
    [HttpGet("after-sales/requests/{requestId:guid}/diagnosis")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Diagnosis(Guid requestId, CancellationToken cancellationToken)
        => Ok(ApiResponse<object>.Success(await diagnosis.ItemsAsync(requestId, cancellationToken), HttpContext.GetTraceId()));

    [HttpGet("after-sales/requests/{requestId:guid}/repair-warranties")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> RepairWarranties(Guid requestId, CancellationToken cancellationToken)
        => Ok(ApiResponse<object>.Success(await diagnosis.RepairWarrantiesAsync(requestId, cancellationToken), HttpContext.GetTraceId()));

    [HttpGet("installation-projects/{projectId:guid}/readiness")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Readiness(Guid projectId, CancellationToken cancellationToken) => Respond(await installations.GetReadinessAsync(projectId, cancellationToken));
}

/// <summary>Customer: repair warranties of a request and acknowledgment of a returned device.</summary>
[ApiController]
[Route("api/customers/me/after-sales")]
[Authorize(Roles = RoleCodes.Customer)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class CustomerWarrantyAfterSalesController(WarrantyDiagnosisService diagnosis, EquipmentPickupHandlers pickups) : OperationResultControllerBase
{
    [HttpGet("requests/{requestId:guid}/repair-warranties")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> RepairWarranties(Guid requestId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await diagnosis.CustomerRepairWarrantiesAsync(user, requestId, cancellationToken)) : UnauthorizedFailure();

    [HttpPost("pickup-items/{pickupItemId:guid}/return-acknowledgement")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> AcknowledgeReturn(Guid pickupItemId, [FromBody] ReturnAcknowledgementRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await pickups.AcknowledgeReturnAsync(user, pickupItemId, body.Note, cancellationToken)) : UnauthorizedFailure();
}

/// <summary>Every staff role: the warranty schedule of a contract.</summary>
[ApiController]
[Route("api/contracts/{contractId:guid}/warranty-schedule")]
[Authorize(Roles = $"{RoleCodes.Sales},{RoleCodes.Technician},{RoleCodes.Manager},{RoleCodes.Admin}")]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class StaffContractWarrantyController(ContractTechnicalReviewHandlers reviews) : OperationResultControllerBase
{
    [HttpGet]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Get(Guid contractId, CancellationToken cancellationToken) => Respond(await reviews.StaffScheduleAsync(contractId, cancellationToken));
}

/// <summary>Customer: the detailed warranty commitments of their contract.</summary>
[ApiController]
[Route("api/customers/me/contracts/{contractId:guid}/warranty-schedule")]
[Authorize(Roles = RoleCodes.Customer)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class CustomerContractWarrantyController(ContractTechnicalReviewHandlers reviews) : OperationResultControllerBase
{
    [HttpGet]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Get(Guid contractId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await reviews.CustomerScheduleAsync(user, contractId, cancellationToken)) : UnauthorizedFailure();
}

/// <summary>Technician: contract review and supplementation of the on-site sale's contract.</summary>
[ApiController]
[Route("api/technician/contracts/{contractId:guid}/technical-review")]
[Authorize(Roles = RoleCodes.Technician)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class TechnicianContractReviewController(ContractTechnicalReviewHandlers reviews) : OperationResultControllerBase
{
    [HttpGet]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Get(Guid contractId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await reviews.GetAsync(ContractReviewer.Technician, user, contractId, cancellationToken)) : UnauthorizedFailure();

    [HttpPut("supplement")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Supplement(Guid contractId, [FromBody] SupplementRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await reviews.SupplementAsync(user, contractId, body.ExpectedRevision, body.Supplement, cancellationToken)) : UnauthorizedFailure();

    [HttpPost("submit")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Submit(Guid contractId, [FromBody] ExpectedRevisionRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await reviews.SubmitAsync(user, contractId, body.ExpectedRevision, cancellationToken)) : UnauthorizedFailure();
}

/// <summary>Technician: registered faults, warranty context of a visit, immediate evaluation and diagnosis correction.</summary>
[ApiController]
[Route("api/technicians/me/after-sales")]
[Authorize(Roles = RoleCodes.Technician)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class TechnicianWarrantyController(WarrantyCatalogHandlers catalog, WarrantyDiagnosisService diagnosis) : OperationResultControllerBase
{
    /// <summary>Active registered faults (filter by scope PANEL, INVERTER, BATTERY, METER or INSTALLATION). There is no catch-all option.</summary>
    [HttpGet("diagnostic-faults")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Faults([FromQuery] string? scope, [FromQuery] string? search, [FromQuery] int? page, [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        var paging = PageRequest.Parse(page ?? 1, pageSize ?? PageRequest.MaxPageSize);
        if (!paging.Succeeded) return Respond(paging);
        return Ok(ApiResponse<object>.Success(await catalog.PageFaultsAsync(new FaultFilter(scope, true, search), paging.Value!, cancellationToken), HttpContext.GetTraceId()));
    }

    [HttpGet("visits/{visitId:guid}/warranty-context")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Context(Guid visitId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await diagnosis.GetContextAsync(user, visitId, cancellationToken)) : UnauthorizedFailure();

    /// <summary>Preview of the warranty evaluation for the selected asset and fault code (nothing stored; re-evaluated at submission).</summary>
    [HttpPost("visits/{visitId:guid}/warranty-evaluation")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Evaluate(Guid visitId, [FromBody] WarrantyEvaluationRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await diagnosis.PreviewAsync(user, visitId, body.AssetId, body.FaultCode, cancellationToken)) : UnauthorizedFailure();

    /// <summary>Completes or corrects the diagnosis of an open, undecided item (unresolved fault now registered, or the Manager's correction request).</summary>
    [HttpPut("visits/{visitId:guid}/items/{itemId:guid}/diagnosis")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Correct(Guid visitId, Guid itemId, [FromBody] DiagnosisCorrectionRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await diagnosis.CorrectAsync(user, visitId, itemId,
                new DiagnosisCorrectionInput(body.FaultCode, body.Unresolved, body.ObservedCondition, body.Cause, body.Diagnosis, body.RepairMethod), cancellationToken))
            : UnauthorizedFailure();
}

public sealed record SettleRefundRequest(string? RefundReference, DateTimeOffset? RefundedAt, Guid? EvidenceFileId, string? Note, int ExpectedRevision);
public sealed record FinancialReviewRequest(decimal? RefundAmount, string? Reason);

/// <summary>
/// Sales (Admin fallback): refunds of failed paid repairs. Records only actual settlements (reference + verified PAYMENT_EVIDENCE); decides the refund of a
/// disaster-supported failed repair within the paid amount. The handler re-checks the role.
/// </summary>
[ApiController]
[Route("api/sales/after-sales")]
[Authorize(Roles = $"{RoleCodes.Sales},{RoleCodes.Admin}")]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class AfterSalesRefundsController(FailedRepairRefunds refunds) : OperationResultControllerBase
{
    [HttpGet("refunds")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] int? page, [FromQuery] int? pageSize, CancellationToken cancellationToken)
    {
        var paging = PageRequest.Parse(page ?? 1, pageSize);
        if (!paging.Succeeded) return Respond(paging);
        return Ok(ApiResponse<object>.Success(await refunds.PageAsync(status, paging.Value!, cancellationToken), HttpContext.GetTraceId()));
    }

    [HttpPost("refunds/{refundId:guid}/settle")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Settle(Guid refundId, [FromBody] SettleRefundRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await refunds.SettleAsync(user, refundId, new SettleRefundInput(body.RefundReference, body.RefundedAt, body.EvidenceFileId, body.Note, body.ExpectedRevision),
                cancellationToken))
            : UnauthorizedFailure();

    [HttpPost("pickup-items/{pickupItemId:guid}/financial-review")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> FinancialReview(Guid pickupItemId, [FromBody] FinancialReviewRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await refunds.ResolveReviewAsync(user, pickupItemId, body.RefundAmount, body.Reason, cancellationToken)) : UnauthorizedFailure();
}
