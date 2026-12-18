using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Payments;
using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.SystemSettings;

namespace SmartSolar.Modules.AfterSales;

/// <param name="ImageUrl">Cover picture: absolute https URL (the public address of an uploaded PACKAGE_IMAGE file, or a hosted picture); null removes it.</param>
/// <param name="PricingUnit">PER_PANEL or PER_INSTALLATION_LEGACY. Create: omitted = PER_INSTALLATION_LEGACY (the historical meaning). Update: omitted = unchanged;
/// it cannot be changed (create a new package instead), so an existing price is never reinterpreted.</param>
public sealed record PackageInput(string? Kind, string? Name, string? Description, decimal Price, int DurationMonths,
    IReadOnlyList<string>? CoveredDisasterTypes, decimal? CoveragePercent, decimal? PerIncidentLimit, decimal? TermLimit, bool IsActive, string? ImageUrl = null,
    string? PricingUnit = null);

/// <summary>
/// Packages to buy for one installation contract. When <see cref="IncludeContract"/> is true the SIGNED contract is paid in the same
/// PayOS checkout (its amount stays a separate line; the contract total itself never changes).
/// </summary>
/// <param name="PaymentMethod">ONLINE (PayOS, default) or CASH (a pending cash attempt confirmed by a Manager/Admin): with the SIGNED contract
/// (one cash payment for the installation and the packages) or, for a PAID contract, the packages alone.</param>
/// <param name="Quantity">PER_PANEL packages: number of panel units. Omitted with <paramref name="TargetAssets"/> = every eligible panel of the contract (the
/// default); a lower number requires <paramref name="TargetAssets"/> naming the covered panels; when given it must equal Σ units. Never above the contract's
/// panel quantity nor the eligible panels.</param>
/// <param name="TargetAssets">PER_PANEL packages: the covered panel rows and units (eligible = active, operational; warranty extension: serialised with a running
/// manufacturer warranty). A count-based lot is covered whole (identify the panels first to cover part of it). Not allowed for PER_INSTALLATION_LEGACY packages.</param>
/// <param name="OffSiteDisclosureToken">The customer's own purchase only: the token of the off-site disclosure shown for this selection.</param>
/// <param name="OffSiteDisclosureAcknowledged">The customer's own purchase only: the customer ticked the acknowledgement (never preselected). Technician orders
/// use the customer's acknowledgement recorded in the customer app.</param>
/// <param name="RenewsSubscriptionId">PER_PANEL renewal of one of the customer's PANEL-scope terms (one package only): the new term starts when it ends
/// (continuous renewal, no new waiting period); targets default to its still-active panels.</param>

public sealed record PurchaseInput(
    Guid ContractId,
    Guid? DisasterPackageId,
    bool IncludeContract,
    string? PaymentMethod = null,
    int? Quantity = null,
    IReadOnlyList<AssetUnitsInput>? TargetAssets = null,
    Guid? RenewsSubscriptionId = null,
    Guid? WarrantyExtensionPackageId = null,
    string? OffSiteDisclosureToken = null,
    bool OffSiteDisclosureAcknowledged = false);

public sealed record PurchaseView(PaymentAttemptView Checkout, IReadOnlyList<Guid> SubscriptionIds);

public static class PackagePaymentStates
{
    public const string AwaitingCashConfirmation = "AWAITING_CASH_CONFIRMATION";
    public const string Paid = "PAID";
}

/// <summary>One package line of a package-only CASH order, as the collecting technician sees it.</summary>
public sealed record PackagePaymentLineView(Guid SubscriptionId, string Kind, string PackageName, decimal Price, int? CoveredUnits);

/// <summary>
/// A package-only CASH order (same shape as the installment payment view). <see cref="PaymentState"/>: AWAITING_CASH_CONFIRMATION (the assigned technician
/// confirms the cash), PAID, or the attempt status when it ended otherwise.
/// </summary>
public sealed record PackagePaymentView(Guid PaymentAttemptId, Guid ContractId, decimal Amount, string PaymentState, PaymentAttemptView Payment,
    IReadOnlyList<PackagePaymentLineView> Packages);

/// <summary>
/// When a purchased term starts and ends. A term starts once its payment is verified AND the installation is handed over: at the later
/// of the two, or — for a renewal bought before the current term ends — exactly when the current term ends (continuous renewal, no new
/// disaster waiting period). A disaster-protection term starts covering incidents after the waiting period (inside the term).
/// </summary>
public sealed class SubscriptionTerms(IAfterSalesUnitOfWork data, ISchedulingPolicyProvider policies, WorkingCalendar calendar)
{
    /// <summary>Fixes the term of a PAID subscription when the installation is handed over (no-op otherwise). Call inside a transaction.</summary>
    public async Task StartTermIfPossibleAsync(ServiceSubscription subscription, DateTimeOffset now, CancellationToken token)
    {
        if (subscription.StartsAt is not null || subscription.PaidAt is not { } paidAt) return;
        var contract = await data.GetContractAsync(subscription.ContractId, token);
        if (contract?.ProjectId is not { } projectId || contract.HandoverAt is not { } handoverAt) return;

        await data.LockContractAsync(subscription.ContractId, token);
        // Installation-wide terms renew the previous installation-wide term of the kind; a PANEL-scope term renews only the term named at purchase
        // (the same panels), never another scope's term.
        var previous = subscription.CoverageScope == CoverageScopes.Panel
            ? subscription.RenewsSubscriptionId is { } renewedId && await data.FindSubscriptionAsync(renewedId, false, token) is { EndsAt: not null } renewed
              && (SubscriptionStatuses.HoldsTerm(renewed.Status) || renewed.Status == SubscriptionStatuses.Expired) ? renewed : null
            : (await data.ListSubscriptionsForContractAsync(subscription.ContractId, true, token))
                .Where(s => s.Id != subscription.Id && s.Kind == subscription.Kind && s.CoverageScope == CoverageScopes.Installation && s.EndsAt is not null
                            && (SubscriptionStatuses.HoldsTerm(s.Status) || s.Status == SubscriptionStatuses.Expired))
                .MaxBy(s => s.EndsAt);

    var earliest = paidAt > handoverAt ? paidAt : handoverAt;
    var continuous = previous is not null && previous.EndsAt >= earliest;
    var start = continuous ? previous!.EndsAt!.Value : earliest;

    // Warranty extension continues the manufacturer warranty of its panel (one panel per order, checked at purchase and checkout): it starts when the original
    // warranty ends; a renewal continues the renewed term instead. It never covers time before it was paid and the installation handed over.
    if (subscription.Kind == ServicePackageKinds.WarrantyExtension && !continuous)
    {
        var allocations = await data.ListCoverageAllocationsAsync([subscription.Id], token);
        if (allocations.Count == 0)
            throw new InvalidOperationException("Warranty extension covers at least one panel.");
        var ends = new HashSet<DateTimeOffset>();
        foreach (var allocation in allocations)
        {
            var asset = await data.FindAssetAsync(allocation.InstalledAssetId, false, token);
            if (asset is null || asset.ProjectId != projectId || asset.WarrantyEndsAt is not { } panelEnd)
                throw new InvalidOperationException("Invalid manufacturer warranty period.");
            ends.Add(panelEnd);
        }
        if (ends.Count != 1)
            throw new InvalidOperationException("The covered panels' manufacturer warranties end on different dates.");
        var warrantyEnd = ends.Single();
        start = warrantyEnd > earliest ? warrantyEnd : earliest;
    }

    subscription.ProjectId = projectId;
    subscription.StartsAt = start;

        subscription.EndsAt = AfterSalesRules.AddMonths(start, subscription.DurationMonths, calendar.TimeZone);
        // A warranty-extension renewal keeps its link to the renewed term even when it starts later (paid after that term ended: no retroactive cover,
        // the term starts when it is paid); other kinds keep the previous behaviour (linked only when continuous).
        subscription.RenewsSubscriptionId = continuous ? previous!.Id
            : subscription.Kind == ServicePackageKinds.WarrantyExtension ? subscription.RenewsSubscriptionId : null;
        if (subscription.Kind == ServicePackageKinds.DisasterProtection)
        {
            var waitingDays = (await policies.GetAsync(token)).Get(AfterSalesSettingKeys.DisasterWaitingDays);
            subscription.CoverageStartsAt = continuous ? start : start.AddDays(waitingDays);
        }
        subscription.UpdatedAt = now;
        subscription.Revision++;
        AfterSalesHistory.Record(data, EventSubjects.Subscription, subscription.Id, "TERM_FIXED", null,
            $"{start:O} – {subscription.EndsAt:O}{(continuous ? " (continuous renewal)" : "")}", now);
        ActivateIfDue(subscription, now);
    }

    /// <summary>PAID → ACTIVE once the term has started.</summary>
    public void ActivateIfDue(ServiceSubscription subscription, DateTimeOffset now)
    {
        if (subscription.Status != SubscriptionStatuses.Paid || subscription.StartsAt is not { } start || start > now) return;
        subscription.Status = SubscriptionStatuses.Active;
        subscription.ActivatedAt = now;
        subscription.UpdatedAt = now;
        subscription.Revision++;
        AfterSalesHistory.Record(data, EventSubjects.Subscription, subscription.Id, "ACTIVATED", null, null, now);
        AfterSalesHistory.Notify(data, subscription.CustomerUserId, "PACKAGE_ACTIVE", $"Your {subscription.PackageName} is now active.", now, subscriptionId: subscription.Id);
    }
}

/// <summary>
/// Service packages: Admin catalog and warranty duration options (changes affect future purchases only), customer purchases (standalone
/// or combined with the contract payment), and cancellation of UNPAID orders. A paid package is not cancelled online or by a Manager: that
/// would owe the customer money and refunds are not handled in this system.
/// </summary>
public sealed class ServicePackageHandlers(
    IAfterSalesUnitOfWork data,
    PaymentService payments,
    ISchedulingPolicyProvider policies,
    AfterSalesViews views,
    TimeProvider time,
    Catalog.ProductImages.CatalogOptions? catalog = null,
    Scheduling.Domain.WorkingCalendar? calendar = null)
{
    /// <summary>Package covers follow the product image URL rules (https, no credentials, optional host allow-list).</summary>
    private readonly Catalog.ProductImages.CatalogOptions _catalog = catalog ?? new Catalog.ProductImages.CatalogOptions();

    // ================================================================== Admin: catalog

    /// <summary>
    /// The catalog. <paramref name="activeOnly"/> (what customers see): sellable kinds only, so a historical periodic MAINTENANCE package is never offered
    /// even if it was left active. The Admin list (all) keeps the historical packages.
    /// </summary>
    public async Task<IReadOnlyList<PackageView>> ListPackagesAsync(string? kind, bool activeOnly, CancellationToken cancellationToken)
        => (await data.ListPackagesAsync(kind, activeOnly, cancellationToken)).Where(p => !activeOnly || ServicePackageKinds.Sellable.Contains(p.Kind))
            .Select(AfterSalesViews.Package).ToList();

    /// <summary>
    /// Technician (on-site sale): the packages that can be bundled with an installation quotation — active and priced PER_PANEL only (legacy
    /// per-installation packages are never offered per panel). Read-only; the price is the Admin catalog's.
    /// </summary>

    public async Task<OperationResult<IReadOnlyList<PackageView>>>
        ListSellablePerPanelAsync(
            string? kind,
            CancellationToken cancellationToken)
    {
        var normalized = string.IsNullOrWhiteSpace(kind)
            ? null
            : kind.Trim().ToUpperInvariant();

        if (normalized is not null &&
            !ServicePackageKinds.Sellable.Contains(normalized))
        {
            return OperationResult<IReadOnlyList<PackageView>>.Fail(
                AfterSalesErrorCodes.ValidationFailed,
                $"kind must be one of {string.Join(", ", ServicePackageKinds.Sellable)}.");
        }

        var packages = await data.ListPackagesAsync(
            normalized, true, cancellationToken);

        return OperationResult<IReadOnlyList<PackageView>>.Ok(
            packages
                .Where(p =>
                    p.PricingUnit == PackagePricingUnits.PerPanel &&
                    p.Kind == ServicePackageKinds.DisasterProtection)
                .Select(AfterSalesViews.Package)
                .ToList());
    }


    public async Task<OperationResult<PackageView>> CreatePackageAsync(Guid adminUserId, PackageInput input, CancellationToken cancellationToken)
    {
        if (ValidatePackage(input, _catalog) is { } error) return OperationResult<PackageView>.Fail(AfterSalesErrorCodes.ValidationFailed, error);
        var now = time.GetUtcNow();
        var package = new ServicePackage
        {
            Id = Guid.NewGuid(), Kind = input.Kind!, CreatedAt = now,
            PricingUnit = string.IsNullOrWhiteSpace(input.PricingUnit) ? PackagePricingUnits.PerInstallationLegacy : input.PricingUnit.Trim().ToUpperInvariant(),
        };
        Apply(package, input, now);
        await data.ExecuteInTransactionAsync<bool>(async token =>
        {
            data.Add(package);
            AfterSalesHistory.Record(data, EventSubjects.Package, package.Id, "PACKAGE_CREATED", adminUserId, Describe(package), now);
            await data.SaveChangesAsync(token);
            return (true, true);
        }, cancellationToken);
        return OperationResult<PackageView>.Ok(AfterSalesViews.Package(package));
    }

    /// <summary>Edits a package (kind is fixed). Existing purchases keep their own snapshot; only future purchases see the change.</summary>
    public async Task<OperationResult<PackageView>> UpdatePackageAsync(Guid adminUserId, Guid packageId, PackageInput input, int expectedRevision, CancellationToken cancellationToken)
    {
        if (ValidatePackage(input, _catalog) is { } error) return OperationResult<PackageView>.Fail(AfterSalesErrorCodes.ValidationFailed, error);
        try
        {
            var result = await data.ExecuteInTransactionAsync<OperationResult<PackageView>>(async token =>
            {
                var package = await data.FindPackageAsync(packageId, true, token);
                if (package is null) return (OperationResult<PackageView>.Fail(AfterSalesErrorCodes.PackageNotFound, "Package was not found."), false);
                if (package.Revision != expectedRevision) return (OperationResult<PackageView>.Fail(AfterSalesErrorCodes.StaleRevision, "The package changed meanwhile."), false);
                if (package.Kind != input.Kind) return (OperationResult<PackageView>.Fail(AfterSalesErrorCodes.ValidationFailed, "The package kind cannot change."), false);
                if (!string.IsNullOrWhiteSpace(input.PricingUnit) && input.PricingUnit.Trim().ToUpperInvariant() != package.PricingUnit)
                    return (OperationResult<PackageView>.Fail(AfterSalesErrorCodes.ValidationFailed,
                        "The pricing unit of a package cannot change (its price would be reinterpreted); create a new package instead."), false);
                var now = time.GetUtcNow();
                var before = Describe(package);
                Apply(package, input, now);
                package.Revision++;
                AfterSalesHistory.Record(data, EventSubjects.Package, package.Id, "PACKAGE_UPDATED", adminUserId, $"before: {before}; after: {Describe(package)}", now);
                await data.SaveChangesAsync(token);
                return (OperationResult<PackageView>.Ok(AfterSalesViews.Package(package)), true);
            }, cancellationToken);
            return result;
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<PackageView>.Fail(AfterSalesErrorCodes.StaleRevision, "The package changed meanwhile.");
        }
    }


    private static string? ValidatePackage(
        PackageInput input,
        Catalog.ProductImages.CatalogOptions catalog)
    {
        // Periodic maintenance was discontinued (2026-12-13): no MAINTENANCE package is created or edited any more (stored ones stay as history).
        if (!ServicePackageKinds.Sellable.Contains(input.Kind ?? ""))
            return $"Kind must be one of {string.Join(", ", ServicePackageKinds.Sellable)}.";

        if (!string.IsNullOrWhiteSpace(input.PricingUnit) &&
            !PackagePricingUnits.All.Contains(input.PricingUnit.Trim().ToUpperInvariant()))
            return $"pricingUnit must be one of {string.Join(", ", PackagePricingUnits.All)}.";

        if (Text.Trim(input.Name, 150) is null)
            return "A name is required.";

        if (!string.IsNullOrWhiteSpace(input.ImageUrl) &&
            Catalog.ProductImages.ProductImageRules.UrlError(input.ImageUrl, catalog) is { } imageError)
            return $"Cover image: {imageError}";

        if (input.Price <= 0 || decimal.Truncate(input.Price) != input.Price)
            return "The price is a whole VND amount above 0.";

        if (input.DurationMonths is < 1 or > 120)
            return "The duration is between 1 and 120 months.";

        // Disaster protection
        if (input.Kind == ServicePackageKinds.DisasterProtection)
        {
            var types = input.CoveredDisasterTypes ?? [];

            if (types.Count == 0 ||
                types.Any(t => !DisasterTypes.All.Contains(t)))
                return $"Cover at least one of {string.Join(", ", DisasterTypes.All)}.";

            if (input.CoveragePercent is not (> 0 and <= 100))
                return "The coverage percentage is above 0 and at most 100.";

            if (input.PerIncidentLimit is not (> 0) ||
                input.TermLimit is not { } termLimit ||
                termLimit < input.PerIncidentLimit)
                return "Limits: per incident > 0 and term limit ≥ per incident.";

            if (decimal.Truncate(input.PerIncidentLimit.Value) != input.PerIncidentLimit.Value ||
                decimal.Truncate(termLimit) != termLimit)
                return "Limits are whole VND amounts.";
        }

        // Warranty extension
        else if (input.Kind == ServicePackageKinds.WarrantyExtension)
        {
            if (input.PricingUnit?.Trim().ToUpperInvariant()
                != PackagePricingUnits.PerPanel)
                return "Warranty extension must be priced per panel.";

            if (input.DurationMonths is not (6 or 12 or 24))
                return "Choose 6, 12 or 24 months.";
        }

        return null;
    }



    private static void Apply(
        ServicePackage package,
        PackageInput input,
        DateTimeOffset now)
    {
        var disaster =
            input.Kind == ServicePackageKinds.DisasterProtection;

        package.Name = Text.Trim(input.Name, 150)!;
        // 2026-12-18: a disaster package always states that it supports repair costs only (never new replacement equipment).
        package.Description = DisasterProtectionTerms.WithDisclosure(input.Kind ?? package.Kind, Text.Trim(input.Description, 2000));
        package.Price = input.Price;
        package.DurationMonths = input.DurationMonths;

        package.VisitMonths = null;

        package.CoveredDisasterTypes = disaster
            ? string.Join(",", input.CoveredDisasterTypes!.Distinct().Order())
            : null;

        package.CoveragePercent = disaster
            ? input.CoveragePercent
            : null;

        package.PerIncidentLimit = disaster
            ? input.PerIncidentLimit
            : null;

        package.TermLimit = disaster
            ? input.TermLimit
            : null;

        package.ImageUrl = string.IsNullOrWhiteSpace(input.ImageUrl)
            ? null
            : Catalog.ProductImages.ProductImageRules.NormalizeUrl(input.ImageUrl);

        package.IsActive = input.IsActive;
        package.UpdatedAt = now;
    }


    private static string Describe(ServicePackage p)
        => $"{p.Name}; {p.Price:0} VND {p.PricingUnit}; {p.DurationMonths} months; visits {p.VisitMonths}; types {p.CoveredDisasterTypes}; {p.CoveragePercent}% ; "
           + $"per incident {p.PerIncidentLimit:0}; term {p.TermLimit:0}; image {(p.ImageUrl is null ? "none" : "set")}; active {p.IsActive}";

    // ================================================================== Admin: warranty durations

    public async Task<IReadOnlyList<WarrantyOptionView>> ListWarrantyOptionsAsync(string? kind, CancellationToken cancellationToken)
        => (await data.ListWarrantyOptionsAsync(kind, false, cancellationToken)).Select(AfterSalesViews.Option).ToList();

    /// <summary>Adds or updates the duration option <paramref name="months"/> of a kind; at most one default per kind.</summary>
    public async Task<OperationResult<WarrantyOptionView>> SaveWarrantyOptionAsync(Guid adminUserId, string? kind, int months, bool isActive, bool isDefault,
        CancellationToken cancellationToken)
    {
        if (!WarrantyOptionKinds.All.Contains(kind ?? "")) return OperationResult<WarrantyOptionView>.Fail(AfterSalesErrorCodes.ValidationFailed, "Unknown warranty kind.");
        if (months is < 1 or > 240) return OperationResult<WarrantyOptionView>.Fail(AfterSalesErrorCodes.ValidationFailed, "Months are between 1 and 240.");
        if (isDefault && !isActive) return OperationResult<WarrantyOptionView>.Fail(AfterSalesErrorCodes.ValidationFailed, "The default option must be active.");
        var result = await data.ExecuteInTransactionAsync<WarrantyOption>(async token =>
        {
            var now = time.GetUtcNow();
            var options = await data.ListWarrantyOptionsAsync(kind, true, token);
            if (isDefault)
            {
                foreach (var other in options.Where(o => o.IsDefault && o.Months != months)) other.IsDefault = false;
                await data.SaveChangesAsync(token);   // one default per kind (partial unique index)
            }
            var option = options.FirstOrDefault(o => o.Months == months);
            if (option is null)
            {
                option = new WarrantyOption { Id = Guid.NewGuid(), Kind = kind!, Months = months, CreatedAt = now };
                data.Add(option);
            }
            option.IsActive = isActive;
            option.IsDefault = isDefault;
            option.UpdatedAt = now;
            AfterSalesHistory.Record(data, EventSubjects.WarrantyOption, option.Id, "WARRANTY_OPTION_SAVED", adminUserId,
                $"{kind} {months} months; active {isActive}; default {isDefault}", now);
            await data.SaveChangesAsync(token);
            return (option, true);
        }, cancellationToken);
        return OperationResult<WarrantyOptionView>.Ok(AfterSalesViews.Option(result));
    }

    // ================================================================== Customer: purchase

    /// <summary>
    /// Buys packages for an installation contract and returns the PayOS checkout. The price and benefits are frozen now; nothing is granted
    /// until the payment is verified. A second term of a kind may be bought only as the next (non-overlapping) renewal, one at a time.
    /// </summary>
    /// <summary>
    /// Technician (2026-12-12): orders per-panel disaster protection (the contract's panels, as for the customer) or warranty extension (exactly ONE panel
    /// per order, a new term or a renewal of an extension term) for the customer of an installation the technician serves. Same rules, server-side pricing
    /// and payment as the customer's purchase (PayOS link for the customer, or CASH confirmed by the technician on
    /// <c>…/package-payments/{attemptId}/cash/confirm</c>).
    /// </summary>
    public async Task<OperationResult<PurchaseView>> PurchaseForCustomerAsync(Guid technicianUserId, Guid projectId, PurchaseInput input, CancellationToken cancellationToken)
    {
        var installation = await TechnicianInstallationAsync(technicianUserId, projectId, cancellationToken);
        if (installation is null) return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.ProjectNotFound, "Installation was not found.");
        if (input.IncludeContract || (input.DisasterPackageId is null) == (input.WarrantyExtensionPackageId is null))
            return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.ValidationFailed,
                "Order exactly one per-panel package: disasterPackageId or warrantyExtensionPackageId (no contract payment).");
        return await PurchaseAsync(installation.CustomerUserId, input with { ContractId = installation.ContractId }, cancellationToken, technicianUserId);
    }

    public async Task<OperationResult<PurchaseView>> PurchaseAsync(Guid customerUserId, PurchaseInput input, CancellationToken cancellationToken,
        Guid? orderedByUserId = null)
    {
        var method = string.IsNullOrWhiteSpace(input.PaymentMethod) ? PaymentMethods.Online : input.PaymentMethod.Trim().ToUpperInvariant();
        if (method is not (PaymentMethods.Online or PaymentMethods.Cash))
            return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.ValidationFailed, "'paymentMethod' must be ONLINE or CASH.");
        var contract = await data.GetContractAsync(input.ContractId, cancellationToken);
        if (contract is null || contract.CustomerUserId != customerUserId)
            return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.ProjectNotFound, "Contract was not found.");
        // A 30/70 contract is paid per installment (CONTRACT_INSTALLMENT); its balance is never bundled with packages. After-sales stays 100% upfront.
        if (input.IncludeContract && contract.PaymentPlan is not null)
            return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.InvalidState,
                "This contract is paid in two installments; pay its installment first, then buy the packages separately once it is fully paid.");
        if (input.IncludeContract && contract.Status != ContractStatuses.Signed)
            return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.InvalidState, "The contract can be paid together only while it is signed and unpaid.");
        if (!input.IncludeContract && contract.Status != ContractStatuses.Paid)
            return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.InvalidState, "Pay the installation contract first, or buy the packages together with it.");
        if (contract.ProjectStatus == InstallationStatuses.Cancelled)
            return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.InvalidState, "The installation was cancelled.");


    // Warranty extension (2026-12-12): one panel per order, bought on its own (no contract line, no other package). A renewal of an extension term
    // (renewsSubscriptionId) is the same purchase continuing that term for the same panel (2026-12-13).
    if (input.WarrantyExtensionPackageId is not null &&
        (input.IncludeContract ||
        input.DisasterPackageId is not null))
    {
        return OperationResult<PurchaseView>.Fail(
            AfterSalesErrorCodes.ValidationFailed,
            "Buy warranty extension separately (no contract payment or other package in the same purchase).");
    }

var packages = new List<ServicePackage>();

foreach (var (id, kind) in new[]
{
    (input.DisasterPackageId,
        ServicePackageKinds.DisasterProtection),

    (input.WarrantyExtensionPackageId,
        ServicePackageKinds.WarrantyExtension)
})
{
    if (id is null)
        continue;

    var package = await data.FindPackageAsync(
        id.Value, false, cancellationToken);

    if (package is null || package.Kind != kind)
    {
        return OperationResult<PurchaseView>.Fail(
            AfterSalesErrorCodes.PackageNotFound,
            "Package was not found.");
    }

    if (!package.IsActive)
    {
        return OperationResult<PurchaseView>.Fail(
            AfterSalesErrorCodes.PackageInactive,
            $"{package.Name} is not sold any more.");
    }

    packages.Add(package);
}

if (packages.Count == 0)
{
    return OperationResult<PurchaseView>.Fail(
        AfterSalesErrorCodes.ValidationFailed,
        "Choose at least one package.");
}


        var now = time.GetUtcNow();
        // Full-contract disaster protection (2026-12-10): sold only PER_PANEL; installation-wide (flat-price) disaster packages are no longer sold.
        // Terms already bought keep their coverage and claims unchanged.
        if (packages.FirstOrDefault(p => p.Kind == ServicePackageKinds.DisasterProtection && p.PricingUnit != PackagePricingUnits.PerPanel) is { } legacyDisaster)
            return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.PricingUnitMismatch,
                $"{legacyDisaster.Name} is an installation-wide disaster package; disaster protection is now sold per panel for the whole contract.");
        var perPanel = packages.Where(p => p.PricingUnit == PackagePricingUnits.PerPanel).ToList();
        var panelPlan = new Dictionary<Guid, (List<ServiceCoverageAllocation> Allocations, int Units, Guid? Renews)>();
        if (perPanel.Count == 0 && (input.Quantity is not null || input.TargetAssets is not null || input.RenewsSubscriptionId is not null))
            return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.PricingUnitMismatch,
                "quantity, targetAssets and renewsSubscriptionId apply only to PER_PANEL packages; this package covers the whole installation.");
        if (perPanel.Count > 0)
        {
            if (perPanel.Count != packages.Count)
                return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.PricingUnitMismatch,
                    "Buy per-panel and installation-wide packages in separate purchases.");
            var plan = await PlanPanelPurchaseAsync(contract, perPanel, input, now, cancellationToken);
            if (!plan.Succeeded) return plan.As<PurchaseView>();
            panelPlan = plan.Value!;
        }

        // Panels temporarily off site (2026-12-13): selectable only with the CUSTOMER's acknowledgement of the disclosure of exactly these devices in their
        // current state (excluded devices need none). The customer acknowledges inline in their own purchase, or in their app for a technician-assisted order.
        PackageDisclosureAcknowledgement? acknowledgement = null;
        var newAcknowledgement = false;
        if (panelPlan.Count > 0)
        {
            var selectedIds = panelPlan.Values.SelectMany(p => p.Allocations).Select(a => a.InstalledAssetId).Distinct().ToList();
            var disclosure = await DisclosureAsync(contract, selectedIds, cancellationToken);
            if (disclosure.AcknowledgementRequired)
            {
                var key = PackageDisclosures.AssetKey(disclosure.Devices.Select(d => d.AssetId));
                if (orderedByUserId is null && input.OffSiteDisclosureAcknowledged)
                {
                    if (input.OffSiteDisclosureToken != disclosure.DisclosureToken)
                        return OperationResult<PurchaseView>.Fail(PackageDisclosureErrorCodes.DisclosureChanged,
                            "The device state changed since the disclosure was shown (or the selection changed): read it again and acknowledge.", disclosure);
                    acknowledgement = NewAcknowledgement(contract, disclosure, key, DisclosureChannels.CustomerPurchase, now);
                    newAcknowledgement = true;
                }
                else
                {
                    acknowledgement = (await data.ListDisclosureAcknowledgementsAsync(contract.ContractId, false, cancellationToken))
                        .FirstOrDefault(a => a.ConsumedAt is null && a.ExpiresAt > now && a.CustomerUserId == contract.CustomerUserId
                                             && a.DisclosureHash == disclosure.DisclosureToken && a.AssetIds == key);
                    if (acknowledgement is null)
                        return OperationResult<PurchaseView>.Fail(
                            input.OffSiteDisclosureToken is { } shown && shown != disclosure.DisclosureToken
                                ? PackageDisclosureErrorCodes.DisclosureChanged : PackageDisclosureErrorCodes.AcknowledgementRequired,
                            orderedByUserId is null
                                ? "Some selected devices are off site: read the disclosure and acknowledge it (offSiteDisclosureAcknowledged = true with its token)."
                                : "Some selected devices are off site: the customer must read the disclosure and acknowledge it in the customer app before this order.",
                            disclosure);
                }
            }
        }

        var existing = await data.ListSubscriptionsForContractAsync(input.ContractId, false, cancellationToken);
        foreach (var package in packages.Where(p => p.PricingUnit != PackagePricingUnits.PerPanel))
        {
            // Installation-wide (legacy) term vs per-panel coverage of the same kind: one would overlap the other on the same panels.
            if (await PanelCoverageRules.AnyPanelHoldingAsync(data, input.ContractId, package.Kind, now, cancellationToken))
                return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.TermOverlap,
                    $"Per-panel {package.Kind} coverage of this installation is in force or pending; an installation-wide {package.Kind} package would overlap it.");
            existing = existing.Where(s => s.CoverageScope == CoverageScopes.Installation).ToList();
            // No mid-term upgrade and no second queued renewal: one future term per kind may wait for its turn.
            if (existing.Any(s => s.Kind == package.Kind && s.Status is SubscriptionStatuses.Paid or SubscriptionStatuses.CancellationRequested
                                   && (s.StartsAt is null || s.StartsAt > now)))
                return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.TermOverlap, "A renewal of this kind is already purchased.");
            if (existing.Any(s => s.Kind == package.Kind && s.Status == SubscriptionStatuses.AwaitingPayment && s.CheckoutExpiresAt > now))
                return OperationResult<PurchaseView>.Fail(PaymentErrorCodes.CheckoutInProgress, "A payment for this kind of package is already in progress.");
            // A pending cash choice has no online deadline: it blocks a second order of the same kind until it is confirmed or withdrawn.
            foreach (var waiting in existing.Where(s => s.Kind == package.Kind && s.Status == SubscriptionStatuses.AwaitingPayment && s.CurrentPaymentAttemptId is not null))
                if (await data.FindPaymentAttemptAsync(waiting.CurrentPaymentAttemptId!.Value, cancellationToken) is { Provider: PaymentProviders.Cash } cash
                    && PaymentStatuses.Payable.Contains(cash.Status))
                    return OperationResult<PurchaseView>.Fail(PaymentErrorCodes.CashSelected, "Cash payment was already chosen for this kind of package.");
        }

        var expiresAt = now.AddMinutes((await policies.GetAsync(cancellationToken)).Get(AfterSalesSettingKeys.CheckoutExpiryMinutes));
        var subscriptions = packages.Select(p =>
        {
            var panel = panelPlan.TryGetValue(p.Id, out var planned);
            return new ServiceSubscription
            {
                Id = Guid.NewGuid(), CustomerUserId = customerUserId, ContractId = input.ContractId, ProjectId = contract.ProjectId, PackageId = p.Id, Kind = p.Kind,
                Status = SubscriptionStatuses.AwaitingPayment, PackageName = p.Name,
                // Retail per-panel amount = catalog unit price × panel units (100 % upfront); legacy = the installation-wide price.
                Price = panel ? p.Price * planned.Units : p.Price, DurationMonths = p.DurationMonths,
                CoveredDisasterTypes = p.CoveredDisasterTypes, CoveragePercent = p.CoveragePercent, PerIncidentLimit = p.PerIncidentLimit, TermLimit = p.TermLimit,
                CoverageScope = panel ? CoverageScopes.Panel : CoverageScopes.Installation, UnitPrice = panel ? p.Price : null, CoveredUnits = panel ? planned.Units : null,
                RenewsSubscriptionId = panel ? planned.Renews : null, CheckoutExpiresAt = expiresAt, CreatedAt = now, UpdatedAt = now,
            };
        }).ToList();
        foreach (var subscription in subscriptions.Where(s => s.CoverageScope == CoverageScopes.Panel))
            foreach (var allocation in panelPlan[subscription.PackageId].Allocations)
                allocation.SubscriptionId = subscription.Id;
        var panelRefused = false;
        PackageDisclosureView? disclosureChanged = null;

        var items = subscriptions.Select(s => new CheckoutItem(
            s.Kind switch
            {
                ServicePackageKinds.DisasterProtection =>
                    PaymentItemTypes.DisasterPackage,

                ServicePackageKinds.WarrantyExtension =>
                    PaymentItemTypes.WarrantyExtensionPackage,

                _ => throw new InvalidOperationException(
                    "Unsupported package kind.")
            },
            s.Id,
            null,
            s.Price
        )).ToList();


        Func<Guid, CancellationToken, Task<string?>> reserve = async (attemptId, token) =>
        {
            // Per-panel units are re-checked under the contract lock in the checkout transaction: two concurrent purchases cannot both take the
            // same panel units (the second sees the first one's reservation).
            if (panelPlan.Count > 0)
            {
                await data.LockContractAsync(input.ContractId, token);
                // Eligibility is revalidated under the lock before the payment attempt exists: a panel replaced, pending acceptance or confirmed broken
                // meanwhile is never charged.
                var sellable = await SellablePanelsAsync(contract.ProjectId!.Value, token);
                foreach (var (allocation, renewal) in panelPlan.Values.SelectMany(p => p.Allocations.Select(a => (a, p.Renews is not null))))
                    if (!sellable.TryGetValue(allocation.InstalledAssetId, out var still) || still.Quantity < allocation.UnitCount
                        || allocation.Kind == ServicePackageKinds.WarrantyExtension
                        && !(renewal ? PanelCoverageRules.CanRenewWarrantyExtension(still) : PanelCoverageRules.CanExtendWarranty(still, now)))
                    {
                        panelRefused = true;
                        return $"Panel {allocation.InstalledAssetId} is no longer eligible for {allocation.Kind}; reload the eligible panels and try again.";
                    }
                // Full-contract disaster protection, re-checked under the lock: the order still covers exactly every eligible panel (one added, replaced or
                // confirmed broken since the plan refuses the order — reload and order again).
                foreach (var disasterPlan in panelPlan.Values.Where(p => p.Allocations.FirstOrDefault()?.Kind == ServicePackageKinds.DisasterProtection))
                    if (!PanelCoverageRules.CoversEveryEligiblePanel(disasterPlan.Allocations, sellable))
                    {
                        panelRefused = true;
                        return "The eligible panels of the contract changed; disaster protection covers every eligible panel — reload and order again.";
                    }
                // The disclosure is re-derived under the lock: a device state that changed since the acknowledgement refuses the order (acknowledge again).
                var current = await DisclosureAsync(contract, panelPlan.Values.SelectMany(p => p.Allocations).Select(a => a.InstalledAssetId).Distinct().ToList(), token);
                if (current.AcknowledgementRequired != (acknowledgement is not null)
                    || acknowledgement is not null && acknowledgement.DisclosureHash != current.DisclosureToken)
                {
                    disclosureChanged = current;
                    return "The disclosed device state changed: acknowledge the new disclosure.";
                }
                if (acknowledgement is not null)
                {
                    var used = newAcknowledgement ? acknowledgement
                        : (await data.ListDisclosureAcknowledgementsAsync(contract.ContractId, true, token)).First(a => a.Id == acknowledgement.Id);
                    // Single use and validity are re-checked under the contract lock: a concurrent order with the same acknowledgement waits for this one
                    // and then sees it consumed.
                    if (used.ConsumedAt is not null || used.ExpiresAt <= now || used.CustomerUserId != contract.CustomerUserId)
                    {
                        disclosureChanged = current;
                        return "This acknowledgement was already used by another order (or expired): acknowledge again.";
                    }
                    used.ConsumedAt = now;
                    used.PaymentAttemptId = attemptId;
                    used.ConsumedByUserId = orderedByUserId ?? customerUserId;
                    if (newAcknowledgement) data.Add(used);
                    AfterSalesHistory.Record(data, EventSubjects.Subscription, subscriptions.First(s => s.CoverageScope == CoverageScopes.Panel).Id,
                        "OFF_SITE_DISCLOSURE_ACKNOWLEDGED", used.AcknowledgedByUserId,
                        $"acknowledgement {used.Id} ({used.Channel}, {used.DisclosureVersion}, token {used.DisclosureHash}) for {used.AssetIds}; payment attempt {attemptId}", now);
                }
                foreach (var subscription in subscriptions.Where(s => s.CoverageScope == CoverageScopes.Panel))
                {
                    var from = await PanelTermStartAsync(subscription, now, token);
                    if (await PanelCoverageRules.ConflictAsync(data, subscription, panelPlan[subscription.PackageId].Allocations, from, now, token) is { } conflict)
                    {
                        panelRefused = true;
                        return conflict;
                    }
                }
            }
            else
            {
                // Installation-wide terms: the cross-scope check is repeated under the same contract lock the per-panel path takes, so a concurrent
                // per-panel purchase of the same kind cannot slip between the pre-check and this insert (the database exclusion covers INSTALLATION scope only).
                await data.LockContractAsync(input.ContractId, token);
                foreach (var subscription in subscriptions)
                    if (await PanelCoverageRules.AnyPanelHoldingAsync(data, input.ContractId, subscription.Kind, now, token))
                    {
                        panelRefused = true;
                        return $"Per-panel {subscription.Kind} coverage of this installation is in force or pending; an installation-wide {subscription.Kind} package would overlap it.";
                    }
            }
            // Created in the same transaction as the checkout: no unpaid order exists without its payment, and vice versa.
            foreach (var subscription in subscriptions)
            {
                subscription.CurrentPaymentAttemptId = attemptId;
                data.Add(subscription);
                AfterSalesHistory.Record(data, EventSubjects.Subscription, subscription.Id, "PURCHASED", orderedByUserId ?? customerUserId,
                    subscription.CoverageScope == CoverageScopes.Panel
                        ? $"{subscription.PackageName}: {subscription.UnitPrice:0} VND × {subscription.CoveredUnits} panels = {subscription.Price:0} VND, {subscription.DurationMonths} months"
                          + (subscription.RenewsSubscriptionId is { } renews ? $", renews {renews}" : "")
                        : $"{subscription.PackageName}: {subscription.Price:0} VND, {subscription.DurationMonths} months", now);
                if (subscription.CoverageScope == CoverageScopes.Panel)
                    foreach (var allocation in panelPlan[subscription.PackageId].Allocations) data.Add(allocation);
            }
            return null;
        };
        var checkout = method == PaymentMethods.Cash
            ? await payments.CreateCashCheckoutAsync(customerUserId, input.IncludeContract ? input.ContractId : null, items, reserve, cancellationToken)
            : await payments.CreateCheckoutAsync(customerUserId, input.IncludeContract ? input.ContractId : null, items, expiresAt, reserve, cancellationToken);
        if (!checkout.Succeeded && disclosureChanged is not null)
            return OperationResult<PurchaseView>.Fail(PackageDisclosureErrorCodes.DisclosureChanged, checkout.Message!, disclosureChanged);
        if (!checkout.Succeeded && panelRefused) return OperationResult<PurchaseView>.Fail(AfterSalesErrorCodes.TermOverlap, checkout.Message!);
        return checkout.Succeeded
            ? OperationResult<PurchaseView>.Ok(new PurchaseView(checkout.Value!, subscriptions.Select(s => s.Id).ToList()))
            : checkout.As<PurchaseView>();
    }

    /// <summary>
    /// Panels a per-panel package can be sold for: active and operational (<see cref="PanelCoverageRules.SellablePanels"/>), minus panels whose off-site repair
    /// reached a final unsuccessful outcome or an approved replacement. A panel temporarily off site stays sellable (with the customer's acknowledgement).
    /// </summary>
    private Task<Dictionary<Guid, InstalledAsset>> SellablePanelsAsync(Guid projectId, CancellationToken token)
        => PanelCoverageRules.SellablePanelsAsync(data, projectId, token);

    /// <summary>The off-site disclosure of a selection of panels of the contract (empty when none is off site).</summary>
    private async Task<PackageDisclosureView> DisclosureAsync(ContractFacts contract, IReadOnlyCollection<Guid> assetIds, CancellationToken token)
    {
        var assets = (await data.ListAssetsAsync(contract.ProjectId!.Value, false, token)).Where(a => assetIds.Contains(a.Id)).ToList();
        return (await PackageDisclosures.ForSelectionAsync(data, contract, assets, calendar?.TimeZone ?? TimeZoneInfo.Utc, token)).View;
    }

    private static PackageDisclosureAcknowledgement NewAcknowledgement(ContractFacts contract, PackageDisclosureView disclosure, string assetKey, string channel,
        DateTimeOffset now)
        => new()
        {
            Id = Guid.NewGuid(), ContractId = contract.ContractId, CustomerUserId = contract.CustomerUserId, AcknowledgedByUserId = contract.CustomerUserId,
            AcknowledgedAt = now, DisclosureVersion = PackageDisclosures.Version, DisclosureHash = disclosure.DisclosureToken!,
            DisclosureJson = PackageDisclosures.Snapshot(disclosure.Devices), AssetIds = assetKey, Statement = PackageDisclosures.Statement, Channel = channel,
            ExpiresAt = now.AddHours(PackageDisclosures.ValidHours),
        };

    /// <summary>The earliest instant a per-panel term bought now can start: the renewed term's end, otherwise now.</summary>
    /// <summary>
    /// Full-contract disaster protection: null when the eligible set can be covered as a whole and the client's selection (if any) states exactly that set;
    /// otherwise the refusal. Never narrows the set to what the client sent.
    /// </summary>
    private static OperationResult<Dictionary<Guid, (List<ServiceCoverageAllocation>, int, Guid?)>>? FullContractProblem(IReadOnlyDictionary<Guid, InstalledAsset> eligible,
        IReadOnlyList<AssetUnitsInput>? targets, int? quantity, int? contracted)
    {
        static OperationResult<Dictionary<Guid, (List<ServiceCoverageAllocation>, int, Guid?)>> Refuse(string code, string message, object details)
            => OperationResult<Dictionary<Guid, (List<ServiceCoverageAllocation>, int, Guid?)>>.Fail(code, message, details);
        var eligibleUnits = eligible.Values.Sum(a => a.Quantity);
        if (eligibleUnits == 0)
            return Refuse(AfterSalesErrorCodes.PanelSelectionInvalid, "The installation has no eligible panel to protect.", new { eligibleUnits });
        if (contracted is { } c && eligibleUnits > c)
            return Refuse(AfterSalesErrorCodes.InvalidState,
                $"{eligibleUnits} eligible panel unit(s) are registered but the contract states {c}; staff must reconcile the installed equipment first.",
                new { contractedUnits = c, eligibleUnits });
        if (quantity is { } q && q != eligibleUnits)
            return Refuse(AfterSalesErrorCodes.PanelSelectionInvalid, $"Disaster protection covers all {eligibleUnits} eligible panel unit(s) of the contract.",
                new { requiredUnits = eligibleUnits, quantity = q });
        if (targets is { Count: > 0 })
        {
            var duplicated = targets.GroupBy(t => t.AssetId).Any(g => g.Count() > 1);
            var exact = !duplicated && targets.Count == eligible.Count
                        && targets.All(t => eligible.TryGetValue(t.AssetId, out var a) && t.Units == a.Quantity);
            if (!exact)
                return Refuse(AfterSalesErrorCodes.PanelSelectionInvalid,
                    "Disaster protection covers every eligible panel of the contract; do not select panels or a partial quantity (omit targetAssets).",
                    new { requiredUnits = eligibleUnits, requiredPanels = eligible.Count });
        }
        return null;
    }

    private async Task<DateTimeOffset> PanelTermStartAsync(ServiceSubscription subscription, DateTimeOffset now, CancellationToken token)
        => subscription.RenewsSubscriptionId is { } id && await data.FindSubscriptionAsync(id, false, token) is { EndsAt: { } end } && end > now ? end : now;

    /// <summary>
    /// Validates a per-panel (retail) purchase and plans its allocations: contract fully paid and handed over, real ACTIVE panel rows of this installation,
    /// whole units within each row, no bundled package of the kind still pending, and (renewal) a PANEL-scope term of the same kind that is in force.
    /// The overlap itself is decided again under the contract lock when the checkout is created.
    /// </summary>
    private async Task<OperationResult<Dictionary<Guid, (List<ServiceCoverageAllocation> Allocations, int Units, Guid? Renews)>>> PlanPanelPurchaseAsync(
        ContractFacts contract, IReadOnlyList<ServicePackage> packages, PurchaseInput input, DateTimeOffset now, CancellationToken cancellationToken)
    {
        OperationResult<Dictionary<Guid, (List<ServiceCoverageAllocation>, int, Guid?)>> Fail(string code, string message, object? details = null)
            => OperationResult<Dictionary<Guid, (List<ServiceCoverageAllocation>, int, Guid?)>>.Fail(code, message, details);
        if (input.IncludeContract)
            return Fail(AfterSalesErrorCodes.PricingUnitMismatch, "Per-panel packages are bought after the installation; they cannot be paid together with the contract.");
        if (contract.ProjectId is not { } projectId || contract.HandoverAt is null)
            return Fail(AfterSalesErrorCodes.NotHandedOver, "Per-panel packages are bought for the panels of a handed-over installation.");
        if (input.RenewsSubscriptionId is not null && packages.Count != 1)
            return Fail(AfterSalesErrorCodes.ValidationFailed, "A renewal names exactly one package.");

        var commitments = await data.ListContractServicePackagesAsync(contract.ContractId, false, cancellationToken);
        // 2026-12-12: only sellable panels (active, not confirmed non-operational) can be covered; the contract quantity is the upper bound and the default.
        var panels = await SellablePanelsAsync(projectId, cancellationToken);
        var contracted = await data.GetContractedPanelUnitsAsync(contract.ContractId, cancellationToken);
        var plan = new Dictionary<Guid, (List<ServiceCoverageAllocation>, int, Guid?)>();
        foreach (var package in packages)
        {
            if (commitments.Any(c => c.Kind == package.Kind && c.Status is ContractServicePackageStatuses.Committed or ContractServicePackageStatuses.ReconciliationRequired))
                return Fail(AfterSalesErrorCodes.TermOverlap,
                    $"The {package.Kind} package included in the installation contract is not provisioned yet (reconciliation pending); it is not sold again.");
            if (package.Kind == ServicePackageKinds.DisasterProtection && contracted is null)
                return Fail(AfterSalesErrorCodes.InvalidState,
                    "The contracted panel quantity cannot be determined for this contract; staff must record it before disaster protection can be sold.",
                    new { contractedUnits = (int?)null });
            // Panels this kind can cover: warranty extension also needs a serialised panel with a running catalog manufacturer warranty; its renewal continues
            // the renewed term on the same panel, whose manufacturer warranty has usually ended by then (the extension is what is in force).
            var extensionRenewal = package.Kind == ServicePackageKinds.WarrantyExtension && input.RenewsSubscriptionId is not null;
            var eligible = package.Kind == ServicePackageKinds.WarrantyExtension
                ? panels.Values.Where(a => extensionRenewal ? PanelCoverageRules.CanRenewWarrantyExtension(a) : PanelCoverageRules.CanExtendWarranty(a, now))
                    .ToDictionary(a => a.Id)
                : panels;
            var eligibleUnits = eligible.Values.Sum(a => a.Quantity);
            var targets = input.TargetAssets?.ToList();
            Guid? renews = null;
            DateTimeOffset? renewedEndsAt = null;
            if (input.RenewsSubscriptionId is { } renewedId)
            {
                var renewed = await data.FindSubscriptionAsync(renewedId, false, cancellationToken);
                if (renewed is null || renewed.ContractId != contract.ContractId || renewed.CustomerUserId != contract.CustomerUserId)
                    return Fail(AfterSalesErrorCodes.SubscriptionNotFound, "The term to renew was not found.");
                if (renewed.CoverageScope != CoverageScopes.Panel || renewed.Kind != package.Kind || !SubscriptionStatuses.HoldsTerm(renewed.Status)
                    || renewed.EndsAt is not { } end || end <= now)
                    return Fail(AfterSalesErrorCodes.InvalidState, "Only a per-panel term of the same kind that is in force can be renewed; otherwise buy new coverage.");
                renews = renewed.Id;
                renewedEndsAt = end;
                if (package.Kind != ServicePackageKinds.DisasterProtection)
                {
                    var renewedAllocations = await data.ListCoverageAllocationsAsync([renewed.Id], cancellationToken);
                    targets ??= renewedAllocations.Where(a => a.EndedAt is null && eligible.ContainsKey(a.InstalledAssetId))
                        .Select(a => new AssetUnitsInput(a.InstalledAssetId, a.UnitCount)).ToList();
                    foreach (var t in targets)
                        if (renewedAllocations.Where(a => a.InstalledAssetId == t.AssetId).Sum(a => a.UnitCount) < t.Units)
                            return Fail(AfterSalesErrorCodes.PanelSelectionInvalid, "A renewal covers only panels of the renewed term.", new { assetId = t.AssetId });
                }
            }
            if (package.Kind == ServicePackageKinds.DisasterProtection)
            {
                // Full-contract disaster protection (owner decision, confirmed 2026-12-13; first enforced in 1cc8805, lost in 45e0452): the backend covers
                // EVERY eligible panel unit of the contract — new purchase or renewal, customer or technician. The client never picks panels or a partial
                // quantity; targetAssets / quantity, when sent, must state exactly that set.
                if (FullContractProblem(eligible, targets, input.Quantity, contracted) is { } fullProblem) return fullProblem;
                var full = eligible.Values.Select(a => new AssetUnitsInput(a.Id, a.Quantity)).ToList();
                // No other disaster term may hold any of these panels for the new period: from now for a new order, from the renewed term's end for a
                // renewal (which continues that term and covers the COMPLETE current eligible set, e.g. a replacement panel the old term never covered).
                // A contract partly covered by another term is never topped up by a partial order: it is covered as a whole when that term ends, or by
                // renewing that term.
                var heldByOthers = await PanelCoverageRules.HeldUnitsAsync(data, contract.ContractId, package.Kind, renewedEndsAt ?? now,
                    renews is { } renewing ? [renewing] : [], now, cancellationToken);
                var heldUnits = full.Sum(t => Math.Min(t.Units, heldByOthers.GetValueOrDefault(t.AssetId)));
                if (heldUnits > 0 && renews is not null)
                    return Fail(AfterSalesErrorCodes.TermOverlap, "This disaster term is already renewed (or another term covers these panels after it ends).",
                        new { eligibleUnits, heldUnits });
                if (heldUnits == eligibleUnits)
                    return Fail(AfterSalesErrorCodes.PanelSelectionInvalid, $"Every eligible panel of this contract is already covered by {package.Name} or another disaster term.",
                        new { contractedUnits = contracted, eligibleUnits, availableUnits = 0 });
                if (heldUnits > 0)
                    return Fail(AfterSalesErrorCodes.TermOverlap,
                        $"{heldUnits} of the {eligibleUnits} eligible panel unit(s) are already covered by another disaster term; disaster protection covers the whole "
                        + "contract, so it is bought when that term ends, or that term is renewed for the whole contract.",
                        new { contractedUnits = contracted, eligibleUnits, heldUnits });
                targets = full;
            }
            if (targets is not { Count: > 0 })
            {
                // Default: every eligible panel unit of the contract not already covered by a term of this kind (the contract's panel quantity minus broken,
                // replaced, ineligible or already-covered panels). A lower quantity names the covered panels (targetAssets) — the backend never picks which
                // panels are left out.
                var held = await PanelCoverageRules.HeldUnitsAsync(data, contract.ContractId, package.Kind, now, [], now, cancellationToken);
                var available = eligible.Values.Select(a => (Asset: a, Units: a.Quantity - Math.Min(a.Quantity, held.GetValueOrDefault(a.Id)))).Where(x => x.Units > 0).ToList();
                var availableUnits = available.Sum(x => x.Units);
                if (availableUnits == 0)
                    return Fail(AfterSalesErrorCodes.PanelSelectionInvalid, $"No eligible, uncovered panel of this installation remains for {package.Name}.",
                        new { contractedUnits = contracted, eligibleUnits, availableUnits });
                if (contracted is { } c0 && availableUnits > c0)
                    return Fail(AfterSalesErrorCodes.PanelSelectionInvalid,
                        $"{availableUnits} eligible panel unit(s) are registered but the contract states {c0}: select the covered panels (targetAssets).",
                        new { contractedUnits = contracted, eligibleUnits, availableUnits });
                if (input.Quantity is { } wantedUnits && wantedUnits != availableUnits)
                    return Fail(AfterSalesErrorCodes.PanelSelectionInvalid,
                        $"To cover {wantedUnits} of the {availableUnits} available panel unit(s), select the covered panels (targetAssets).",
                        new { contractedUnits = contracted, eligibleUnits, availableUnits });
                targets = available.Select(x => new AssetUnitsInput(x.Asset.Id, x.Units)).ToList();
            }
            if (targets.GroupBy(t => t.AssetId).Any(g => g.Count() > 1))
                return Fail(AfterSalesErrorCodes.PanelSelectionInvalid, "Name each panel row once.");
            var allocations = new List<ServiceCoverageAllocation>();
            foreach (var t in targets)
            {
                if (!panels.TryGetValue(t.AssetId, out var asset))
                    return Fail(AfterSalesErrorCodes.PanelSelectionInvalid,
                        "Only active, operational installed panels of this installation can be covered (not replaced, pending acceptance or confirmed broken).",
                        new { assetId = t.AssetId });
                if (!eligible.ContainsKey(asset.Id))
                    return Fail(AfterSalesErrorCodes.InvalidState, "The panel must have a valid manufacturer warranty.", new { assetId = t.AssetId });
                if (t.Units < 1 || t.Units > asset.Quantity)
                    return Fail(AfterSalesErrorCodes.PanelSelectionInvalid, $"Units of {PanelCoverageRules.Describe(asset)} must be between 1 and {asset.Quantity}.",
                        new { assetId = t.AssetId });
                // A count-based lot is covered whole or not at all: covering part of it would not say which panels are covered. Identify the actual devices
                // first (existing device identification on a visit), then select them.
                // A renewal continues the renewed term's allocation as it is (an older partial-lot allocation included).
                if (asset.SerialNumber is null && t.Units != asset.Quantity && renews is null)
                    return Fail(AfterSalesErrorCodes.PanelSelectionInvalid,
                        $"{PanelCoverageRules.Describe(asset)} has no serial numbers: cover the whole lot, or identify the panels to cover first (device identification).",
                        new { assetId = t.AssetId, lotQuantity = asset.Quantity });
                allocations.Add(new ServiceCoverageAllocation
                {
                    Id = Guid.NewGuid(), ContractId = contract.ContractId, InstalledAssetId = asset.Id, Kind = package.Kind, UnitCount = t.Units, CreatedAt = now,
                    CoveredSerialNumber = asset.SerialNumber,
                });
            }
            var units = allocations.Sum(a => a.UnitCount);
            // One warranty-extension order covers one panel (its term starts when that panel's manufacturer warranty ends; the checkout and the cash
            // confirmation re-check the same rule, PanelCoverageRules.ConflictAsync). Refused here, before any checkout, instead of failing at payment.
            // One physical panel: one allocation of exactly one unit (a lot row or several units never qualify, new purchase or renewal).
            if (package.Kind == ServicePackageKinds.WarrantyExtension && (allocations.Count != 1 || units != 1))
                return Fail(AfterSalesErrorCodes.PanelSelectionInvalid,
                    "Warranty extension is bought for one panel per order: name the panel (targetAssets).",
                    new { eligibleUnits, requestedPanels = allocations.Count, requestedUnits = units });
            if (input.Quantity is { } quantity && quantity != units)
                return Fail(AfterSalesErrorCodes.PanelSelectionInvalid, $"quantity ({quantity}) must equal the units of targetAssets ({units}).");
            if (contracted is { } c && units > c)
                return Fail(AfterSalesErrorCodes.PanelSelectionInvalid, $"The contract states {c} panel(s): at most {c} panel unit(s) can be covered.",
                    new { contractedUnits = c, requestedUnits = units });
            plan[package.Id] = (allocations, units, renews);
        }
        return OperationResult<Dictionary<Guid, (List<ServiceCoverageAllocation>, int, Guid?)>>.Ok(plan);
    }

    // ================================================================== Technician: cash collection of a package order (2026-12-10)

    /// <summary>
    /// Open package-only CASH orders of an installation the technician serves (responsible technician, or a service visit on it). Contract + package
    /// cash orders are not listed: they follow the contract's cash confirmation.
    /// </summary>
    public async Task<OperationResult<IReadOnlyList<PackagePaymentView>>> ListCashPackagePaymentsAsync(Guid technicianUserId, Guid projectId,
        CancellationToken cancellationToken)
    {
        var installation = await TechnicianInstallationAsync(technicianUserId, projectId, cancellationToken);
        if (installation is null)
            return OperationResult<IReadOnlyList<PackagePaymentView>>.Fail(AfterSalesErrorCodes.ProjectNotFound, "Installation was not found.");
        var list = new List<PackagePaymentView>();
        foreach (var group in (await data.ListSubscriptionsForContractAsync(installation.ContractId, false, cancellationToken))
                     .Where(s => s.Status == SubscriptionStatuses.AwaitingPayment && s.CurrentPaymentAttemptId is not null).GroupBy(s => s.CurrentPaymentAttemptId!.Value))
            if (await PackagePaymentAsync(installation.CustomerUserId, installation.ContractId, group.Key, group.ToList(), cancellationToken) is { } view
                && view.PaymentState == PackagePaymentStates.AwaitingCashConfirmation)
                list.Add(view);
        return OperationResult<IReadOnlyList<PackagePaymentView>>.Ok(list);
    }

    /// <summary>One package-only CASH order of the installation (any state, e.g. after acceptance) with its full receipt history.</summary>
    public async Task<OperationResult<PackagePaymentView>> GetPackagePaymentForTechnicianAsync(Guid technicianUserId, Guid projectId, Guid attemptId,
        CancellationToken cancellationToken)
    {
        var installation = await TechnicianInstallationAsync(technicianUserId, projectId, cancellationToken);
        var view = installation is null ? null : await PackagePaymentAsync(installation.CustomerUserId, installation.ContractId, attemptId, null, cancellationToken);
        return view is null ? PackagePaymentNotFound<PackagePaymentView>() : OperationResult<PackagePaymentView>.Ok(view);
    }

    /// <summary>The customer's own package-only CASH order and its payment state.</summary>
    public async Task<OperationResult<PackagePaymentView>> GetPackagePaymentForCustomerAsync(Guid customerUserId, Guid attemptId, CancellationToken cancellationToken)
    {
        var lines = (await data.ListSubscriptionsForCustomerAsync(customerUserId, cancellationToken)).Where(s => s.CurrentPaymentAttemptId == attemptId).ToList();
        var view = lines.Count == 0 ? null : await PackagePaymentAsync(customerUserId, lines[0].ContractId, attemptId, lines, cancellationToken);
        return view is null ? PackagePaymentNotFound<PackagePaymentView>() : OperationResult<PackagePaymentView>.Ok(view);
    }

    /// <summary>
    /// Business V4: the technician serving the installation (its assigned technician — the explicit association of a standalone package order) confirms
    /// the cash received for a package-only CASH order (amount = the order's amount). The subscriptions are paid and provisioned by the existing settlement in
    /// the same transaction (no receipt, no Sales review); a retry returns the same paid order (no second activation).
    /// </summary>
    public async Task<OperationResult<PackagePaymentView>> ConfirmPackageCashAsync(Guid technicianUserId, Guid projectId, Guid attemptId, TechnicianCashConfirmation input,
        CancellationToken cancellationToken)
    {
        var installation = await TechnicianInstallationAsync(technicianUserId, projectId, cancellationToken);
        if (installation is null) return OperationResult<PackagePaymentView>.Fail(AfterSalesErrorCodes.ProjectNotFound, "Installation was not found.");
        var ordered = (await data.ListSubscriptionsForContractAsync(installation.ContractId, false, cancellationToken))
            .Where(s => s.CurrentPaymentAttemptId == attemptId).ToList();
        if (ordered.Count == 0) return PackagePaymentNotFound<PackagePaymentView>();
        var confirmed = await payments.ConfirmCashByTechnicianAsync(technicianUserId, CashPaymentContext.ForServicePackage(installation.ContractId), attemptId, input,
            cancellationToken);
        if (!confirmed.Succeeded) return confirmed.As<PackagePaymentView>();
        var current = (await data.ListSubscriptionsForContractAsync(installation.ContractId, false, cancellationToken)).Where(s => s.CurrentPaymentAttemptId == attemptId).ToList();
        return OperationResult<PackagePaymentView>.Ok((await PackagePaymentAsync(installation.CustomerUserId, installation.ContractId, attemptId, current,
            cancellationToken))!);
    }

    /// <summary>The order view of a package-only CASH attempt of the contract; null when it is not one (online, contract line, other contract).</summary>
    private async Task<PackagePaymentView?> PackagePaymentAsync(Guid customerUserId, Guid contractId, Guid attemptId, IReadOnlyList<ServiceSubscription>? lines,
        CancellationToken cancellationToken)
    {
        lines ??= (await data.ListSubscriptionsForContractAsync(contractId, false, cancellationToken)).Where(s => s.CurrentPaymentAttemptId == attemptId).ToList();
        if (lines.Count == 0 || lines.Any(s => s.ContractId != contractId)) return null;
        var attempt = await payments.GetAttemptForCustomerAsync(customerUserId, attemptId, reconcile: false, cancellationToken);
        if (attempt is null || attempt.Method != PaymentMethods.Cash || attempt.ContractId is not null) return null;
        var state = attempt.Status == PaymentStatuses.Paid ? PackagePaymentStates.Paid
            : PaymentStatuses.Payable.Contains(attempt.Status) ? PackagePaymentStates.AwaitingCashConfirmation : attempt.Status;
        return new PackagePaymentView(attemptId, contractId, attempt.Amount, state, attempt,
            lines.Select(s => new PackagePaymentLineView(s.Id, s.Kind, s.PackageName, s.Price, s.CoveredUnits)).ToList());
    }

    private static OperationResult<T> PackagePaymentNotFound<T>()
        => OperationResult<T>.Fail(PaymentErrorCodes.AttemptNotFound, "There is no package cash payment with this id.");

    private async Task<InstallationFacts?> TechnicianInstallationAsync(Guid technicianUserId, Guid projectId, CancellationToken cancellationToken)
        => await data.GetInstallationAsync(projectId, cancellationToken) is { } installation
           && await data.IsTechnicianOfProjectAsync(technicianUserId, projectId, cancellationToken)
            ? installation
            : null;

    public async Task<IReadOnlyList<SubscriptionView>> ListForCustomerAsync(Guid customerUserId, CancellationToken cancellationToken)
    {
        var list = new List<SubscriptionView>();
        foreach (var s in await data.ListSubscriptionsForCustomerAsync(customerUserId, cancellationToken)) list.Add(await views.SubscriptionAsync(s, cancellationToken));
        return list;
    }

    // ================================================================== cancellation before activation

    /// <summary>
    /// Before payment the customer may cancel one purchased package. An unpaid order is cancelled at once; its PayOS checkout is one
    /// link for every line, so the other unpaid packages of that checkout become CHECKOUT_EXPIRED (buy them again) and a contract line is
    /// simply paid again. A paid or active package cannot be cancelled online (cancelling paid money needs a refund decision that this
    /// system does not handle): 409 AFTER_SALES_PAID_CANCELLATION_UNSUPPORTED.
    /// </summary>
    public async Task<OperationResult<SubscriptionView>> RequestCancellationAsync(Guid customerUserId, Guid subscriptionId, string? reason, CancellationToken cancellationToken)
    {
        var why = Text.Trim(reason, 500);
        if (why is null) return OperationResult<SubscriptionView>.Fail(AfterSalesErrorCodes.ReasonRequired, "A reason is required.");
        var subscription = await data.FindSubscriptionAsync(subscriptionId, false, cancellationToken);
        if (subscription is null || subscription.CustomerUserId != customerUserId)
            return OperationResult<SubscriptionView>.Fail(AfterSalesErrorCodes.SubscriptionNotFound, "Package was not found.");
        if (subscription.Status == SubscriptionStatuses.AwaitingPayment && subscription.CurrentPaymentAttemptId is { } attemptId)
        {
            // Stop the payment first; if it was paid meanwhile the package continues as a paid one.
            var attempt = await payments.CancelAttemptAsync(attemptId, "Package cancelled by customer", cancellationToken);
            if (attempt?.Status == PaymentStatuses.Paid) subscription = await data.FindSubscriptionAsync(subscriptionId, false, cancellationToken);
        }
        return await SubscriptionMutateAsync(subscriptionId, async (s, now, token) =>
        {
            switch (s.Status)
            {
                case SubscriptionStatuses.AwaitingPayment or SubscriptionStatuses.CheckoutExpired:
                    s.Status = SubscriptionStatuses.Cancelled;
                    s.CancelledAt = now;
                    s.CancellationReason = why;
                    AfterSalesHistory.Record(data, EventSubjects.Subscription, s.Id, "CANCELLED_UNPAID", customerUserId, why, now);
                    await ReleaseSiblingsOfCancelledCheckoutAsync(s, now, token);
                    return OperationResult<bool>.Ok(true);
                case SubscriptionStatuses.Paid or SubscriptionStatuses.CancellationRequested or SubscriptionStatuses.Active:
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.PaidCancellationUnsupported,
                        "A paid package cannot be cancelled online: refunds are not handled in this system. Contact SmartSolar.");
                default:
                    return OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, $"A {s.Status} package cannot be cancelled online.");
            }
        }, cancellationToken);
    }

    /// <summary>The other unpaid packages that shared the cancelled checkout link can no longer be paid with it.</summary>
    private async Task ReleaseSiblingsOfCancelledCheckoutAsync(ServiceSubscription cancelled, DateTimeOffset now, CancellationToken token)
    {
        if (cancelled.CurrentPaymentAttemptId is not { } attemptId) return;
        foreach (var sibling in (await data.ListSubscriptionsForContractAsync(cancelled.ContractId, true, token))
                     .Where(x => x.Id != cancelled.Id && x.CurrentPaymentAttemptId == attemptId && x.Status == SubscriptionStatuses.AwaitingPayment))
        {
            sibling.Status = SubscriptionStatuses.CheckoutExpired;
            sibling.UpdatedAt = now;
            sibling.Revision++;
            AfterSalesHistory.Record(data, EventSubjects.Subscription, sibling.Id, "CHECKOUT_CANCELLED", cancelled.CustomerUserId,
                $"the shared checkout was cancelled with {cancelled.PackageName}", now);
        }
    }

    /// <summary>
    /// Manager decision on a cancellation request that a customer made before this system stopped handling refunds (status
    /// CANCELLATION_REQUESTED). Rejecting puts the package back to PAID. Approving is refused: it would cancel a paid package and owe the
    /// customer money, which needs a business decision outside this system.
    /// </summary>
    public async Task<OperationResult<SubscriptionView>> DecideCancellationAsync(Guid managerUserId, Guid subscriptionId, bool approve, string? note,
        CancellationToken cancellationToken)
        => await SubscriptionMutateAsync(subscriptionId, (s, now, _) =>
        {
            if (s.Status != SubscriptionStatuses.CancellationRequested) return Task.FromResult(OperationResult<bool>.Fail(AfterSalesErrorCodes.InvalidState, "No cancellation is waiting."));
            if (approve)
                return Task.FromResult(OperationResult<bool>.Fail(AfterSalesErrorCodes.PaidCancellationUnsupported,
                    "A paid package cannot be cancelled: refunds are not handled in this system. Reject the request or settle the money outside the system first."));
            s.Status = SubscriptionStatuses.Paid;
            s.CancellationRequestedAt = null;
            AfterSalesHistory.Record(data, EventSubjects.Subscription, s.Id, "CANCELLATION_REJECTED", managerUserId, Text.Trim(note, 500), now);
            return Task.FromResult(OperationResult<bool>.Ok(true));
        }, cancellationToken);

    private async Task<OperationResult<SubscriptionView>> SubscriptionMutateAsync(Guid subscriptionId,
        Func<ServiceSubscription, DateTimeOffset, CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        try
        {
            var result = await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var s = await data.FindSubscriptionAsync(subscriptionId, true, token);
                if (s is null) return (OperationResult<bool>.Fail(AfterSalesErrorCodes.SubscriptionNotFound, "Package was not found."), false);
                var now = time.GetUtcNow();
                var outcome = await change(s, now, token);
                if (!outcome.Succeeded) return (outcome, false);
                s.UpdatedAt = now;
                s.Revision++;
                await data.SaveChangesAsync(token);
                return (outcome, true);
            }, cancellationToken);
            return result.Succeeded
                ? OperationResult<SubscriptionView>.Ok(await views.SubscriptionAsync((await data.FindSubscriptionAsync(subscriptionId, false, cancellationToken))!, cancellationToken))
                : result.As<SubscriptionView>();
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<SubscriptionView>.Fail(AfterSalesErrorCodes.StaleRevision, "The package changed meanwhile. Reload and try again.");
        }
    }
}
