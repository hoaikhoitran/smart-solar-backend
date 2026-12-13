using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SmartSolar.Api.Contracts.InstallationWorkflow;
using SmartSolar.Api.Extensions;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Quotations;
using SmartSolar.Modules.Common.Features;

namespace SmartSolar.Api.Controllers;

/// <summary>
/// Technician: the quotation of a survey the caller completed, built like a cart of catalog items (2026-11-17 simplified flow). Prices,
/// tax and totals always come from the backend; there is no price, discount or tax input. Requests of other technicians answer 404.
/// </summary>
[ApiController]
[Route("api/technician")]
[Authorize(Roles = RoleCodes.Technician)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class TechnicianQuotationsController(QuotationHandlers handlers) : OperationResultControllerBase
{
    /// <summary>Creates the DRAFT cart for the completed survey (or returns the technician's existing draft).</summary>
    [HttpPost("survey-requests/{surveyRequestId:guid}/quotation")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status201Created)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationWritePolicy)]
    public async Task<IActionResult> Create(Guid surveyRequestId, [FromBody] TechnicianCartCreateRequest? request, CancellationToken cancellationToken)
        => CurrentUserId() is { } user
            ? Respond(await handlers.CreateCartAsync(user, surveyRequestId, request?.Notes, cancellationToken), StatusCodes.Status201Created)
            : UnauthorizedFailure();

    [HttpGet("survey-requests/{surveyRequestId:guid}/quotations")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<IReadOnlyList<QuotationView>>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationReadPolicy)]
    public async Task<IActionResult> List(Guid surveyRequestId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.ListForTechnicianAsync(user, surveyRequestId, cancellationToken)) : UnauthorizedFailure();

    [HttpGet("quotations/{quotationId:guid}")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationReadPolicy)]
    public async Task<IActionResult> Get(Guid quotationId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.GetForTechnicianAsync(user, quotationId, cancellationToken)) : UnauthorizedFailure();

    /// <summary>Adds a catalog product (its catalog price is used); the same product again increases its quantity.</summary>
    [HttpPost("quotations/{quotationId:guid}/lines")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationWritePolicy)]
    public async Task<IActionResult> AddLine(Guid quotationId, [FromBody] CartLineRequest request, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (request.ProductId is not { } productId || productId == Guid.Empty) return Invalid("productId", "'productId' is required.");
        if (request.Revision is not { } revision) return Invalid("revision", "'revision' is required.");
        return Respond(await handlers.AddCartLineAsync(user, quotationId, revision, productId, request.Quantity, cancellationToken));
    }

    [HttpPut("quotations/{quotationId:guid}/lines/{lineId:guid}")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationWritePolicy)]
    public async Task<IActionResult> UpdateLine(Guid quotationId, Guid lineId, [FromBody] CartLineQuantityRequest request, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (request.Revision is not { } revision) return Invalid("revision", "'revision' is required.");
        return Respond(await handlers.UpdateCartLineAsync(user, quotationId, lineId, revision, request.Quantity, cancellationToken));
    }

    [HttpDelete("quotations/{quotationId:guid}/lines/{lineId:guid}")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationWritePolicy)]
    public async Task<IActionResult> RemoveLine(Guid quotationId, Guid lineId, [FromQuery] int? revision, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (revision is not { } expected) return Invalid("revision", "'revision' is required.");
        return Respond(await handlers.RemoveCartLineAsync(user, quotationId, lineId, expected, cancellationToken));
    }

    /// <summary>
    /// Chooses or atomically replaces the bundled per-panel service package of <paramref name="kind"/> (MAINTENANCE | DISASTER_PROTECTION) on the DRAFT.
    /// The server derives the quantity (whole SOLAR_PANEL units of the lines) and the price (Admin catalog, PER_PANEL, active).
    /// </summary>
    [HttpPut("quotations/{quotationId:guid}/service-packages/{kind}")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationWritePolicy)]
    public async Task<IActionResult> SetServicePackage(Guid quotationId, string kind, [FromBody] CartServicePackageRequest request, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (request.PackageId is not { } packageId || packageId == Guid.Empty) return Invalid("packageId", "'packageId' is required.");
        if (request.Revision is not { } revision) return Invalid("revision", "'revision' is required.");
        return Respond(await handlers.SetCartServicePackageAsync(user, quotationId, kind.Trim().ToUpperInvariant(), packageId, revision, cancellationToken));
    }

    /// <summary>Removes the bundled package of <paramref name="kind"/> from the DRAFT.</summary>
    [HttpDelete("quotations/{quotationId:guid}/service-packages/{kind}")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationWritePolicy)]
    public async Task<IActionResult> RemoveServicePackage(Guid quotationId, string kind, [FromQuery] int? revision, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (revision is not { } expected) return Invalid("revision", "'revision' is required.");
        return Respond(await handlers.RemoveCartServicePackageAsync(user, quotationId, kind.Trim().ToUpperInvariant(), expected, cancellationToken));
    }

    /// <summary>
    /// Finalizes the cart: re-prices every line from the catalog (snapshot), computes the totals and freezes them for presentation on the
    /// technician's device. Nothing is sent to the customer's app.
    /// </summary>
    [HttpPost("quotations/{quotationId:guid}/issue")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationWritePolicy)]
    public async Task<IActionResult> Issue(Guid quotationId, [FromBody] RevisionRequest request, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.IssueCartAsync(user, quotationId, request.Revision, cancellationToken)) : UnauthorizedFailure();

    /// <summary>New draft version after the customer asked for changes on site (or declined) an issued quotation.</summary>
    [HttpPost("quotations/{quotationId:guid}/revisions")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status201Created)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationWritePolicy)]
    public async Task<IActionResult> CreateRevision(Guid quotationId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.CreateCartRevisionAsync(user, quotationId, cancellationToken), StatusCodes.Status201Created) : UnauthorizedFailure();

    /// <summary>
    /// Records the customer's decision taken on site in front of the technician: AGREED (prices frozen; the payment can be opened), DECLINED or
    /// REVISION_NEEDED (note required). The actor recorded is the technician; the customer never approves in the app.
    /// </summary>
    [HttpPost("quotations/{quotationId:guid}/on-site-decision")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationWritePolicy)]
    public async Task<IActionResult> OnSiteDecision(Guid quotationId, [FromBody] OnSiteDecisionRequest request, CancellationToken cancellationToken)
    {
        if (CurrentUserId() is not { } user) return UnauthorizedFailure();
        if (request.Revision is not { } revision) return Invalid("revision", "'revision' is required.");
        return Respond(await handlers.RecordOnSiteDecisionAsync(user, quotationId, new OnSiteDecisionInput(request.Decision, revision, request.Note), cancellationToken));
    }

    /// <summary>Payment state of the quotation (an open online link is checked server-to-server with PayOS; a browser return URL never marks it paid).</summary>
    [HttpGet("quotations/{quotationId:guid}/payment")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationPaymentView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.PaymentStatusPolicy)]
    public async Task<IActionResult> GetPayment(Guid quotationId, [FromServices] OnSiteQuotationPaymentHandlers payments, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await payments.GetAsync(user, quotationId, cancellationToken)) : UnauthorizedFailure();

    /// <summary>Cancels the open payment (switch method, or the customer stopped). A payment PayOS already reports paid is confirmed instead.</summary>
    [HttpPost("quotations/{quotationId:guid}/payment/cancel")]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<QuotationPaymentView>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.PaymentCreatePolicy)]
    public async Task<IActionResult> CancelPayment(Guid quotationId, [FromServices] OnSiteQuotationPaymentHandlers payments, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await payments.CancelAsync(user, quotationId, cancellationToken)) : UnauthorizedFailure();
}

/// <summary>
/// Technician (on-site sale): read-only catalog of the service packages that can be bundled with an installation quotation — active, PER_PANEL.
/// Catalog edits stay Admin-only (<c>/api/admin/after-sales/packages</c>).
/// </summary>
[ApiController]
[Route("api/technician/service-packages")]
[Authorize(Roles = RoleCodes.Technician)]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class TechnicianServicePackagesController(SmartSolar.Modules.AfterSales.ServicePackageHandlers packages) : OperationResultControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<IReadOnlyList<SmartSolar.Modules.AfterSales.PackageView>>), StatusCodes.Status200OK)]
    [EnableRateLimiting(RateLimitingExtensions.QuotationReadPolicy)]
    public async Task<IActionResult> List([FromQuery] string? kind, CancellationToken cancellationToken)
        => Respond(await packages.ListSellablePerPanelAsync(kind, cancellationToken));
}

/// <summary>
/// Staff read access to quotations: Manager/Admin read every quotation; Sales (consult-only since 2026-11-17) reads the quotations of the
/// requests it owns. Quotations are built by the surveying technician (the legacy Sales write endpoints were removed on 2026-12-13).
/// </summary>
[ApiController]
[Route("api")]
[Authorize(Roles = $"{RoleCodes.Sales},{RoleCodes.Manager},{RoleCodes.Admin}")]
[RequireFeature(FeatureOptions.InstallationWorkflow)]
public sealed class SalesQuotationsController(QuotationHandlers handlers) : OperationResultControllerBase
{

    [HttpGet("survey-requests/{surveyRequestId:guid}/quotations")]
    [EnableRateLimiting(RateLimitingExtensions.QuotationReadPolicy)]
    public async Task<IActionResult> List(Guid surveyRequestId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.ListForSurveyRequestAsync(user, IsManager(), surveyRequestId, cancellationToken)) : UnauthorizedFailure();

    [HttpGet("quotations/{quotationId:guid}")]
    [EnableRateLimiting(RateLimitingExtensions.QuotationReadPolicy)]
    public async Task<IActionResult> Get(Guid quotationId, CancellationToken cancellationToken)
        => CurrentUserId() is { } user ? Respond(await handlers.GetForSalesAsync(user, IsManager(), quotationId, cancellationToken)) : UnauthorizedFailure();

    private bool IsManager() => IsInRole(RoleCodes.Manager) || IsInRole(RoleCodes.Admin);
}
