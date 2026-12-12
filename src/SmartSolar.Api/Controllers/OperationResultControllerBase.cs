using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using SmartSolar.Api.Contracts;
using SmartSolar.Api.Extensions;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Identity.Constants;

namespace SmartSolar.Api.Controllers;

/// <summary>
/// Envelope, identity and error-code → HTTP mapping for controllers whose use cases return
/// <see cref="OperationResult{T}"/> (Installation Flow, shared files, knowledge base). Each controller
/// declares its own <see cref="RequireFeatureAttribute"/>.
/// </summary>
public abstract class OperationResultControllerBase : ControllerBase
{
    protected Guid? CurrentUserId()
        => Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    protected bool IsInRole(string role) => User.IsInRole(role);

    protected IActionResult UnauthorizedFailure()
        => Unauthorized(ApiResponse<object>.Failure(new ApiError(AuthErrorCodes.Unauthorized, "Authentication is required."), HttpContext.GetTraceId()));

    protected IActionResult Respond<T>(OperationResult<T> result, int successStatus = StatusCodes.Status200OK)
        => result.Succeeded
            ? StatusCode(successStatus, ApiResponse<T>.Success(result.Value!, HttpContext.GetTraceId()))
            : StatusCode(StatusFor(result.ErrorCode!), ApiResponse<object>.Failure(new ApiError(result.ErrorCode!, result.Message!, result.Details), HttpContext.GetTraceId()));

    /// <summary>
    /// For responses that carry presigned URLs (bearer credentials): forbid any cache (browser, proxy, CDN) from keeping them.
    /// Set before the body is written, so failures carry it too.
    /// </summary>
    protected void NoStore()
    {
        Response.Headers.CacheControl = "no-store, max-age=0";
        Response.Headers.Pragma = "no-cache";
    }

    /// <summary>"inline" (default when omitted) or "attachment", case-insensitive; null for anything else.</summary>
    protected static SmartSolar.Modules.Files.StorageUrlDisposition? ParseDisposition(string? value)
        => value?.Trim().ToLowerInvariant() switch
        {
            null or "" or "inline" => SmartSolar.Modules.Files.StorageUrlDisposition.Inline,
            "attachment" => SmartSolar.Modules.Files.StorageUrlDisposition.Attachment,
            _ => null,
        };

    /// <summary>Error code of endpoints retired by the 2026-11-17 simplified quotation / contract / payment flow (HTTP 410).</summary>
    public const string EndpointRetiredCode = "ENDPOINT_RETIRED";

    /// <summary>410 Gone for a retired endpoint, naming its replacement (the legacy data stays readable through the read endpoints).</summary>
    protected IActionResult Retired(string replacement)
        => StatusCode(StatusCodes.Status410Gone, ApiResponse<object>.Failure(new ApiError(EndpointRetiredCode,
            "This endpoint was retired by the simplified quotation, contract and payment flow (2026-11-17).", new { replacement }), HttpContext.GetTraceId()));

    /// <summary>410 for a customer approval / selection step retired by the technician-led on-site flow (2026-11-18): the customer only follows progress.</summary>
    protected IActionResult RetiredOnSite(string replacement)
        => StatusCode(StatusCodes.Status410Gone, ApiResponse<object>.Failure(new ApiError(EndpointRetiredCode,
            "This customer approval step was retired (2026-11-18): the technician presents, records and completes it on site; the customer app only follows progress.",
            new { replacement }), HttpContext.GetTraceId()));

    /// <summary>
    /// 410 for a step retired by the Business V4 contract-signing and cash simplification (2026-12-12): technician cash receipts and their Sales review
    /// (the assigned technician confirms the cash directly) and the separate Manager technical approval (merged into the Manager countersignature).
    /// </summary>
    protected IActionResult RetiredV4(string message, string replacement)
        => StatusCode(StatusCodes.Status410Gone, ApiResponse<object>.Failure(new ApiError(EndpointRetiredCode, message, new { replacement }), HttpContext.GetTraceId()));

    /// <summary>410 for the retired Manager installation readiness decision and its read model (2026-12-12).</summary>
    protected IActionResult RetiredReadiness()
        => RetiredV4("The Manager installation readiness approval was retired (2026-12-12): the technician confirms the site safety and starts when the contract is "
            + "signed, the deposit verified, the survey valid and the required legal documents recorded.",
            "Staff: GET /api/installation-projects/{projectId} (startConditions); technician: POST /api/technicians/me/installation-projects/{projectId}/safety-check and …/start");

    /// <summary>410 for the retired refund routes: SmartSolar does not handle refunds in the application (2026-12-12).</summary>
    protected IActionResult RetiredRefund()
        => RetiredV4("SmartSolar does not support refunds (2026-12-12): no refund is computed, requested, approved or settled in the application. Money received "
            + "but not applied stays visible in the unapplied-payment ledger; any settlement happens outside the system.",
            "Manager/Admin: GET /api/manager/after-sales/unapplied-money (read only)");

    /// <summary>410 for a technician cash receipt submission or its Sales/Admin review (Business V4).</summary>
    protected IActionResult RetiredCashReceipt(string replacement)
        => RetiredV4("Cash receipts and their Sales/Admin review were retired (Business V4, 2026-12-12): the assigned technician confirms the cash directly when "
            + "they receive it. Earlier receipts stay readable.", replacement);

    protected IActionResult Invalid(string field, string message)
        => BadRequest(ApiResponse<object>.Failure(new ApiError(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.",
            new Dictionary<string, string[]> { [field] = [message] }), HttpContext.GetTraceId()));

    /// <summary>
    /// Mapping rules: *_NOT_FOUND → 404; validation, type and key errors → 400; ownership → 403; site location / zone coverage missing → 422;
    /// payment provider and storage outages → 502/503; a stored object deleted from storage → 410; everything else (state, staleness, duplicates, conflicts) → 409.
    /// </summary>
    public static int StatusFor(string code)
    {
        if (code.EndsWith("NOT_FOUND", StringComparison.Ordinal)) return StatusCodes.Status404NotFound;
        if (code is CommonErrorCodes.ValidationFailed || code.Contains("VALIDATION", StringComparison.Ordinal) || code.StartsWith("FILE_INVALID", StringComparison.Ordinal)
            || code is "FILE_TYPE_NOT_ALLOWED" or "FILE_TOO_LARGE" or "FILE_BUCKET_NOT_ALLOWED" or "FILE_WRONG_PURPOSE" or "QUOTATION_INVALID_LINE"
                or "RAG_MESSAGE_TOO_LONG" or "PAYMENT_AMOUNT_NOT_SUPPORTED" or "AFTER_SALES_REASON_REQUIRED" or "CONTRACT_WARRANTY_REQUIRED"
                or "CONTRACT_TERMS_REQUIRED" or "INSTALLATION_CHECKLIST_WAIVER_REASON_REQUIRED" or "QUOTATION_PRICE_MISSING"
                or "INSTALLATION_EXEMPTION_EVIDENCE_REQUIRED" or "CONTRACT_DISCARD_REASON_REQUIRED"
                or "INSTALLATION_SCHEDULE_AGREEMENT_REQUIRED" or "INSTALLATION_SCHEDULE_REASON_REQUIRED" or "INSTALLATION_SCHEDULE_INVALID"
                or "CONTRACT_SIGNED_PAGE_OUT_OF_RANGE" or "CONTRACT_PAYMENT_PLAN_AMOUNT_NOT_SUPPORTED" or "RAG_PUBLISH_CONFIRMATION_REQUIRED"
            || code.StartsWith("SYSTEM_SETTING_", StringComparison.Ordinal))
            return StatusCodes.Status400BadRequest;
        if (code is CommonErrorCodes.Forbidden or "FILE_NOT_OWNED" or "FILE_UPLOAD_NOT_ALLOWED" or "IOT_DEVICE_DISABLED") return StatusCodes.Status403Forbidden;
        // A device presenting no, an unknown or a wrong credential (device endpoints carry no user JWT).
        if (code is "IOT_DEVICE_UNAUTHORIZED") return StatusCodes.Status401Unauthorized;
        // Same codes and status as survey booking: the site cannot be served until its location / zone data is fixed.
        if (code is "SITE_LOCATION_REQUIRED" or "NO_ZONE_COVERAGE" or "ZONE_NOT_SERVICEABLE"
            or "ADMINISTRATIVE_LOCATION_UNKNOWN" or "ADMINISTRATIVE_LOCATION_SUPERSEDED" or "ADMINISTRATIVE_LOCATION_OUT_OF_SERVICE_AREA")
            return StatusCodes.Status422UnprocessableEntity;
        // The assistant took longer than the API waits (no answer was stored).
        if (code is "RAG_TIMEOUT") return StatusCodes.Status504GatewayTimeout;
        if (code is CommonErrorCodes.FeaturePendingMigration or "PAYMENT_PROVIDER_NOT_CONFIGURED" or "RAG_SERVICE_UNAVAILABLE" or "RAG_ADVISOR_UNAVAILABLE" or "RAG_BUSY" or "FILE_STORAGE_UNAVAILABLE"
            or "STORAGE_NOT_CONFIGURED" or "STORAGE_UNAVAILABLE" or "STORAGE_PUBLIC_URL_NOT_CONFIGURED" or "IOT_STORAGE_UNAVAILABLE")
            return StatusCodes.Status503ServiceUnavailable;
        // The stored object of a verified file was deleted from storage: gone for good.
        if (code is "FILE_OBJECT_MISSING" or "INSTALLATION_EVIDENCE_OBJECT_MISSING") return StatusCodes.Status410Gone;
        if (code is "PAYMENT_PROVIDER_ERROR") return StatusCodes.Status502BadGateway;
        if (code is "RAG_QUOTA_EXCEEDED" or "RAG_TOO_MANY_CONCURRENT_REQUESTS" or "PAYMENT_TOO_MANY_ATTEMPTS") return StatusCodes.Status429TooManyRequests;
        // AI cost control: budget, global concurrency and an in-flight duplicate are "try again later" (details.retryAfterSeconds); the admin
        // switch is a temporary unavailability of paid generation.
        if (code is "AI_BUDGET_EXCEEDED" or "AI_GLOBAL_CONCURRENCY_LIMIT" or "AI_REQUEST_IN_PROGRESS" or "AI_CONCURRENCY_LIMIT" or "AI_USER_QUOTA_EXCEEDED")
            return StatusCodes.Status429TooManyRequests;
        if (code is "AI_GENERATION_DISABLED") return StatusCodes.Status503ServiceUnavailable;
        return StatusCodes.Status409Conflict;
    }
}
