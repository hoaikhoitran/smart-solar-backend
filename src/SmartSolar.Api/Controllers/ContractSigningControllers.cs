using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SmartSolar.Api.Contracts;
using SmartSolar.Api.Extensions;
using SmartSolar.Modules.Common.Features;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Identity.Constants;

namespace SmartSolar.Api.Controllers;

// Business V3 (2026-12-11): in-app handwritten contract signing, alongside the paper-page flow.

/// <param name="ReviewNote">Manager countersignature only (optional, at most 1000 characters): recorded with the approval in the contract events.</param>
public sealed record SignContractRequest(string? DocumentHash, int? ApprovedRevision, bool AcceptTerms, string? AcceptanceStatementVersion, Guid? SignatureFileId,
    string? ReviewNote = null);
public sealed record SignatoryRequest(Guid UserId, string? Title, string? MandateReference);
public sealed record SignatoryRevokeRequest(string? Reason);
public sealed record SigningReasonRequest(string? Reason, int? SigningSession = null);

/// <summary>Manager rejection of a finalized contract (Business V4): mandatory reason; optional contract revision you reviewed.</summary>
public sealed record SigningRejectRequest(string? Reason, int? ExpectedRevision = null);
/// <param name="SigningSession">The session shown with the reset request; <paramref name="ResetRequestId"/> its id (both from the signing package).</param>
public sealed record SigningResetAnswerRequest(bool Confirm, int? SigningSession, Guid? ResetRequestId);

internal static class SigningMapping
{
    public static SignContractInput Input(SignContractRequest r) => new(r.DocumentHash, r.ApprovedRevision, r.AcceptTerms, r.AcceptanceStatementVersion, r.SignatureFileId,
        r.ReviewNote);
}

/// <summary>Customer: read the approved contract (with its warranty schedule) and sign it in the app after the verified deposit.</summary>
[ApiController]
[Route("api/customers/me/contracts/{contractId:guid}/signing")]
[Authorize(Roles = RoleCodes.Customer)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class CustomerContractSigningController(ContractSigningHandlers signing, ContractDocumentHandlers documents, ContractFinalDocumentService finals)
    : OperationResultControllerBase
{
    /// <summary>Withdraws the customer's own signature before the company counter-signed (reason required; new signing session, paper method reopened).</summary>
    [HttpPost("withdraw")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Withdraw(Guid contractId, [FromBody] SigningReasonRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await signing.WithdrawAsCustomerAsync(user, contractId, body.Reason, body.SigningSession, cancellationToken)) : UnauthorizedFailure();

    /// <summary>Confirms (true) or declines (false) a company-requested reset of the one-sided signing.</summary>
    [HttpPost("reset-answer")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> AnswerReset(Guid contractId, [FromBody] SigningResetAnswerRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await signing.AnswerResetAsync(user, contractId, body.Confirm, body.SigningSession, body.ResetRequestId, cancellationToken)) : UnauthorizedFailure();

    [HttpGet("final-document")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> FinalDocument(Guid contractId, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        var package = await signing.CustomerPackageAsync(user, contractId, cancellationToken);
        return package.Succeeded ? Respond(await finals.StatusAsync(contractId, cancellationToken)) : Respond(package);
    }

    [HttpGet("final-document/url")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> FinalDocumentUrl(Guid contractId, [FromQuery] string? disposition, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (ParseDisposition(disposition) is not { } d) return Invalid("disposition", "Use inline or attachment.");
        NoStore();
        return Respond(await documents.FinalDocumentUrlAsync(ContractViewer.Customer, user, RoleCodes.Customer, contractId, d, cancellationToken));
    }

    [HttpGet]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Package(Guid contractId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await signing.CustomerPackageAsync(user, contractId, cancellationToken)) : UnauthorizedFailure();

    /// <summary>Signs with the customer's own verified CONTRACT_SIGNATURE image, bound to the package's documentHash and approvedRevision.</summary>
    [HttpPost("sign")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Sign(Guid contractId, [FromBody] SignContractRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await signing.SignAsCustomerAsync(user, contractId, SigningMapping.Input(body), cancellationToken)) : UnauthorizedFailure();

    [HttpGet("signatures/{signatureId:guid}/url")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> SignatureUrl(Guid contractId, Guid signatureId, [FromQuery] string? disposition, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (ParseDisposition(disposition) is not { } d) return Invalid("disposition", "Use inline or attachment.");
        NoStore();
        return Respond(await documents.InAppSignatureUrlAsync(ContractViewer.Customer, user, RoleCodes.Customer, contractId, signatureId, d, cancellationToken));
    }
}

/// <summary>Staff: the signing package / finalized signed contract and its signature images (read-all staff, audited URLs).</summary>
[ApiController]
[Route("api/contracts/{contractId:guid}/signing")]
[Authorize(Roles = $"{RoleCodes.Sales},{RoleCodes.Technician},{RoleCodes.Manager},{RoleCodes.Admin}")]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class StaffContractSigningController(ContractSigningHandlers signing, ContractDocumentHandlers documents, ContractFinalDocumentService finals)
    : OperationResultControllerBase
{
    /// <summary>Asks the customer to reset a one-sided in-app signing (Admin, or an authorized signatory; reason required; the customer must confirm).</summary>
    [HttpPost("reset-request")]
    [Authorize(Roles = $"{RoleCodes.Manager},{RoleCodes.Admin}")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> ResetRequest(Guid contractId, [FromBody] SigningReasonRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await signing.RequestResetAsync(user, contractId, body.Reason, cancellationToken)) : UnauthorizedFailure();

    /// <summary>
    /// Business V4: the Manager rejects the finalized contract instead of countersigning (reason required, ≤ 1000; optional <c>expectedRevision</c>). The
    /// contract returns to the technician (review RETURNED); the customer's signature is invalidated (kept as WITHDRAWN evidence); both parties sign the
    /// corrected version again. 409 CONTRACT_INVALID_STATE once countersigned / not finalized.
    /// </summary>
    [HttpPost("reject")]
    [Authorize(Roles = RoleCodes.Manager)]
    [ProducesResponseType(typeof(ApiResponse<SigningPackageView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Reject(Guid contractId, [FromBody] SigningRejectRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await signing.RejectAsync(user, contractId, body.Reason, body.ExpectedRevision, cancellationToken)) : UnauthorizedFailure();

    [HttpGet("final-document")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> FinalDocument(Guid contractId, CancellationToken cancellationToken) => Respond(await finals.StatusAsync(contractId, cancellationToken));

    [HttpGet("final-document/url")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> FinalDocumentUrl(Guid contractId, [FromQuery] string? disposition, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (ParseDisposition(disposition) is not { } d) return Invalid("disposition", "Use inline or attachment.");
        var role = new[] { RoleCodes.Admin, RoleCodes.Manager, RoleCodes.Sales, RoleCodes.Technician }.First(IsInRole);
        NoStore();
        return Respond(await documents.FinalDocumentUrlAsync(ContractViewer.Staff, user, role, contractId, d, cancellationToken));
    }

    /// <summary>Retries the PDF generation of a PENDING / FAILED finalized document (Manager / Admin). Never touches the signatures.</summary>
    [HttpPost("final-document/retry")]
    [Authorize(Roles = $"{RoleCodes.Manager},{RoleCodes.Admin}")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> RetryFinalDocument(Guid contractId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await finals.RetryAsync(user, contractId, cancellationToken)) : UnauthorizedFailure();

    [HttpGet]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Package(Guid contractId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await signing.StaffPackageAsync(user, contractId, cancellationToken)) : UnauthorizedFailure();

    [HttpGet("signatures/{signatureId:guid}/url")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> SignatureUrl(Guid contractId, Guid signatureId, [FromQuery] string? disposition, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (ParseDisposition(disposition) is not { } d) return Invalid("disposition", "Use inline or attachment.");
        var role = new[] { RoleCodes.Admin, RoleCodes.Manager, RoleCodes.Sales, RoleCodes.Technician }.First(IsInRole);
        NoStore();
        return Respond(await documents.InAppSignatureUrlAsync(ContractViewer.Staff, user, role, contractId, signatureId, d, cancellationToken));
    }

    /// <summary>
    /// Business V4: the Manager's review and countersignature (Manager account with an active signatory authorization from an Admin), after the customer signed.
    /// Every signing check is re-run (finalized content current, survey, warranty policies, company identity, integrity of the customer-signed snapshot). The
    /// contract becomes SIGNED; the 30 % deposit becomes payable. 409 CONTRACT_SIGNING_NOT_READY (details.blockers), CONTRACT_CUSTOMER_SIGNATURE_REQUIRED,
    /// CONTRACT_SIGNING_DOCUMENT_CHANGED; 403 CONTRACT_SIGNATORY_NOT_AUTHORIZED.
    /// </summary>
    [HttpPost("company-sign")]
    [Authorize(Roles = RoleCodes.Manager)]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> CompanySign(Guid contractId, [FromBody] SignContractRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await signing.SignAsCompanyAsync(user, contractId, SigningMapping.Input(body), cancellationToken)) : UnauthorizedFailure();
}

/// <summary>Admin: explicit company signatory authorizations.</summary>
[ApiController]
[Route("api/admin/contract-signatories")]
[Authorize(Roles = RoleCodes.Admin)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class AdminContractSignatoriesController(ContractSigningHandlers signing) : OperationResultControllerBase
{
    [HttpGet]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> List([FromQuery] bool includeRevoked, CancellationToken cancellationToken)
        => Ok(ApiResponse<object>.Success(await signing.ListSignatoriesAsync(includeRevoked, cancellationToken), HttpContext.GetTraceId()));

    [HttpPost]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Authorize(SignatoryRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await signing.AuthorizeSignatoryAsync(user, new SignatoryInput(body.UserId, body.Title, body.MandateReference), cancellationToken), StatusCodes.Status201Created)
            : UnauthorizedFailure();

    [HttpPost("{signatoryId:guid}/revoke")]
    [EnableRateLimiting(RateLimitingExtensions.InstallationWritePolicy)]
    public async Task<IActionResult> Revoke(Guid signatoryId, [FromBody] SignatoryRevokeRequest body, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await signing.RevokeSignatoryAsync(user, signatoryId, body.Reason, cancellationToken)) : UnauthorizedFailure();
}

/// <summary>Admin / Manager: Business V3 go-live configuration readiness (read only; nothing is seeded).</summary>
[ApiController]
[Route("api/admin/business-v3/readiness")]
[Authorize(Roles = $"{RoleCodes.Admin},{RoleCodes.Manager}")]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class BusinessV3ReadinessController(SmartSolar.Modules.Warranty.BusinessV3ReadinessQuery readiness) : OperationResultControllerBase
{
    [HttpGet]
    [EnableRateLimiting(RateLimitingExtensions.InstallationReadPolicy)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
        => Ok(ApiResponse<object>.Success(await readiness.GetAsync(cancellationToken), HttpContext.GetTraceId()));
}
