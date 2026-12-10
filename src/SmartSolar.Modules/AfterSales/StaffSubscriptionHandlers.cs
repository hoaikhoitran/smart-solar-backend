using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Payments;

namespace SmartSolar.Modules.AfterSales;

/// <summary>Where the money of a term came from: its own package checkout, or the installation contract it was bundled into (30/70 or full payment).</summary>
public static class SubscriptionPaymentSources
{
    public const string PackageCheckout = "PACKAGE_CHECKOUT";
    public const string ContractBundle = "CONTRACT_BUNDLE";
}

/// <summary>
/// The checkout line that pays one subscription. <see cref="ItemAmount"/> is this package's share of the checkout; <see cref="AttemptAmount"/> is the whole
/// checkout (it may also carry a contract or other packages). <see cref="AmountPaid"/> is the package share once settled, never the checkout total.
/// </summary>
public sealed record StaffSubscriptionPaymentView(Guid PaymentAttemptId, string PaymentStatus, string PaymentMethod, string ItemStatus, decimal ItemAmount,
    decimal AttemptAmount, decimal? AmountPaid, DateTimeOffset? PaidAt, DateTimeOffset ExpiresAt);

/// <summary>A panel row a PANEL term protects. Original warranty dates are the manufacturer warranty of the asset (never the extension term).</summary>
public sealed record StaffCoveredPanelView(Guid AllocationId, Guid AssetId, int UnitCount, string? Manufacturer, string? Model, string? SerialNumber, bool IsLot,
    string AssetStatus, DateTimeOffset? OriginalWarrantyStartsAt, DateTimeOffset? OriginalWarrantyEndsAt);

/// <summary>
/// Manager/Admin read view of one customer subscription. <see cref="PaymentVerified"/> comes only from settlement data: a settled checkout line of a PAID
/// attempt, or (bundled term) a PAID installation contract. PAID status means paid but not necessarily started; ACTIVE is the coverage in force.
/// </summary>
public sealed record StaffSubscriptionView(
    Guid SubscriptionId, string Kind, string PackageName, string Status, decimal Price, int DurationMonths, string CoverageScope, decimal? UnitPrice,
    int? CoveredUnits, DateTimeOffset? PaidAt, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, DateTimeOffset? CoverageStartsAt, DateTimeOffset? ActivatedAt,
    DateTimeOffset? CheckoutExpiresAt, DateTimeOffset? CancellationRequestedAt, DateTimeOffset? CancelledAt, DateTimeOffset CreatedAt,
    Guid? CurrentPaymentAttemptId, Guid? ContractServicePackageId, Guid? RenewsSubscriptionId,
    Guid CustomerUserId, string? CustomerName, string? CustomerEmail, Guid ContractId, string? ContractNumber, Guid? ProjectId,
    string PaymentSource, bool PaymentVerified, StaffSubscriptionPaymentView? Payment,
    IReadOnlyList<int> VisitMonths, IReadOnlyList<string> CoveredDisasterTypes, decimal? CoveragePercent, decimal? PerIncidentLimit, decimal? TermLimit,
    decimal SupportReserved, decimal SupportConsumed, decimal? SupportAvailable,
    IReadOnlyList<StaffCoveredPanelView> CoveredPanels, IReadOnlyList<EntitlementView>? Entitlements);

/// <summary>
/// Read-only customer subscription visibility for Manager/Admin (2026-12-10). Separate from the customer-scoped handlers (no ownership shortcut) and it
/// changes nothing: no payment confirmation, activation or coverage change happens here.
/// </summary>
public sealed class StaffSubscriptionHandlers(IAfterSalesUnitOfWork data, Scheduling.Domain.WorkingCalendar calendar)
{
    public async Task<OperationResult<PagedResult<StaffSubscriptionView>>> PageAsync(Guid? customerUserId, Guid? contractId, Guid? projectId, Guid? assetId,
        string? kind, string? status, PageRequest page, CancellationToken cancellationToken)
    {
        var k = string.IsNullOrWhiteSpace(kind) ? null : kind.Trim().ToUpperInvariant();
        if (k is not null && !ServicePackageKinds.All.Contains(k)) return Invalid("kind", $"One of {string.Join(", ", ServicePackageKinds.All)}.");
        var st = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToUpperInvariant();
        if (st is not null && !SubscriptionStatuses.All.Contains(st)) return Invalid("status", $"One of {string.Join(", ", SubscriptionStatuses.All)}.");

        var (rows, total) = await data.PageStaffSubscriptionsAsync(new SubscriptionFilter(customerUserId, contractId, projectId, assetId, k, st),
            page.Skip, page.PageSize, cancellationToken);
        var panels = await PanelsAsync(rows.Select(r => r.Subscription).ToList(), cancellationToken);
        var views = rows.Select(r => View(r, panels[r.Subscription.Id].ToList(), null)).ToList();
        return OperationResult<PagedResult<StaffSubscriptionView>>.Ok(page.Result(views, total));
    }

    public async Task<OperationResult<StaffSubscriptionView>> GetAsync(Guid subscriptionId, CancellationToken cancellationToken)
    {
        var row = await data.GetStaffSubscriptionAsync(subscriptionId, cancellationToken);
        if (row is null)
            return OperationResult<StaffSubscriptionView>.Fail(AfterSalesErrorCodes.SubscriptionNotFound, "The service subscription was not found.");
        var panels = await PanelsAsync([row.Subscription], cancellationToken);
        var entitlements = row.Subscription.Kind == ServicePackageKinds.Maintenance
            ? (await data.ListEntitlementsAsync(row.Subscription.Id, false, cancellationToken))
                .Select(e => new EntitlementView(e.Id, e.PlanMonth, L(e.PeriodStartsAt), L(e.PeriodEndsAt), e.Status, e.CurrentRequestId, L(e.ExtendedUntil),
                    L(e.ConsumedAt))).ToList()
            : null;
        return OperationResult<StaffSubscriptionView>.Ok(View(row, panels[row.Subscription.Id].ToList(), entitlements));
    }

    /// <summary>Allocations and their assets for every subscription at once (two queries).</summary>
    private async Task<ILookup<Guid, StaffCoveredPanelView>> PanelsAsync(IReadOnlyList<ServiceSubscription> subscriptions, CancellationToken token)
    {
        var allocations = await data.ListCoverageAllocationsAsync(subscriptions.Select(s => s.Id).ToList(), token);
        var assets = (await data.ListAssetsByIdAsync(allocations.Select(a => a.InstalledAssetId).ToList(), token)).ToDictionary(a => a.Id);
        return allocations.OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToLookup(a => a.SubscriptionId, a => assets.TryGetValue(a.InstalledAssetId, out var asset)
            ? new StaffCoveredPanelView(a.Id, a.InstalledAssetId, a.UnitCount, asset.Manufacturer, asset.Model, asset.SerialNumber, asset.SerialNumber is null,
                asset.Status, L(asset.WarrantyStartsAt), L(asset.WarrantyEndsAt))
            : new StaffCoveredPanelView(a.Id, a.InstalledAssetId, a.UnitCount, null, null, null, false, "UNKNOWN", null, null));
    }

    private StaffSubscriptionView View(StaffSubscriptionRow r, IReadOnlyList<StaffCoveredPanelView> panels, IReadOnlyList<EntitlementView>? entitlements)
    {
        var s = r.Subscription;
        var bundled = s.ContractServicePackageId is not null;
        var payment = r is { PaymentItem: { } item, PaymentAttempt: { } attempt }
            ? new StaffSubscriptionPaymentView(attempt.Id, attempt.Status, attempt.Provider == PaymentProviders.Cash ? PaymentMethods.Cash : PaymentMethods.Online,
                item.Status, item.Amount, attempt.Amount, item.Status == PaymentItemStatuses.Settled ? item.Amount : null, L(attempt.PaidAt), L(attempt.ExpiresAt))
            : null;
        var verified = bundled
            ? r.ContractStatus == ContractStatuses.Paid
            : payment is { ItemStatus: PaymentItemStatuses.Settled, PaymentStatus: PaymentStatuses.Paid };
        return new StaffSubscriptionView(s.Id, s.Kind, s.PackageName, s.Status, s.Price, s.DurationMonths, s.CoverageScope, s.UnitPrice, s.CoveredUnits,
            L(s.PaidAt), L(s.StartsAt), L(s.EndsAt), L(s.CoverageStartsAt), L(s.ActivatedAt), L(s.CheckoutExpiresAt), L(s.CancellationRequestedAt), L(s.CancelledAt),
            L(s.CreatedAt), s.CurrentPaymentAttemptId, s.ContractServicePackageId, s.RenewsSubscriptionId,
            s.CustomerUserId, r.CustomerName, r.CustomerEmail, s.ContractId, r.ContractNumber, s.ProjectId,
            bundled ? SubscriptionPaymentSources.ContractBundle : SubscriptionPaymentSources.PackageCheckout, verified, bundled ? null : payment,
            AfterSalesRules.ParseMonths(s.VisitMonths), AfterSalesRules.ParseList(s.CoveredDisasterTypes), s.CoveragePercent, s.PerIncidentLimit, s.TermLimit,
            s.SupportReserved, s.SupportConsumed, s.TermLimit is null ? null : s.SupportAvailable, panels, entitlements);
    }

    private DateTimeOffset L(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, calendar.TimeZone);
    private DateTimeOffset? L(DateTimeOffset? value) => value is { } v ? L(v) : null;

    private static OperationResult<PagedResult<StaffSubscriptionView>> Invalid(string field, string message)
        => OperationResult<PagedResult<StaffSubscriptionView>>.Fail(AfterSalesErrorCodes.ValidationFailed, "One or more fields are invalid.",
            new Dictionary<string, string[]> { [field] = [message] });
}
