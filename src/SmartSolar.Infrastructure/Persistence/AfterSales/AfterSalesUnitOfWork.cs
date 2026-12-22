using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Identity.Enums;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Payments;

namespace SmartSolar.Infrastructure.Persistence.AfterSales;

/// <summary>Flow 3 persistence: plain EF queries over the shared <see cref="AppDbContext"/> (one context per request).</summary>
public sealed class AfterSalesUnitOfWork(AppDbContext db) : TransactionalUnitOfWork(db), IAfterSalesUnitOfWork
{
    // ------------------------------------------------------------------ installations and assets

    /// <summary>Projects (filtered on the entity first: a filter on the projected record cannot be translated to SQL) joined to their contract.</summary>
    private IQueryable<InstallationFacts> Installations(System.Linq.Expressions.Expression<Func<InstallationProject, bool>> filter)
        => Db.InstallationProjects.AsNoTracking().Where(filter)
            .Join(Db.CustomerContracts, p => p.ContractId, c => c.Id, (p, c) => new InstallationFacts(
                p.Id, p.ContractId, p.CustomerUserId, p.PropertySiteId, p.Status, p.HandoverAt, p.OperationalZoneId, c.WarrantyMonths));

    public Task<InstallationFacts?> GetInstallationAsync(Guid projectId, CancellationToken cancellationToken)
        => Installations(p => p.Id == projectId).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<InstallationFacts>> ListInstallationsForCustomerAsync(Guid customerUserId, CancellationToken cancellationToken)
        => await Installations(p => p.CustomerUserId == customerUserId).ToListAsync(cancellationToken);

    public async Task<ContractFacts?> GetContractAsync(Guid contractId, CancellationToken cancellationToken)
    {
        var contract = await Db.CustomerContracts.AsNoTracking().Where(c => c.Id == contractId)
            .Select(c => new { c.Id, c.CustomerUserId, c.Status, c.PaymentPlan, c.PaidAt, c.ContractNumber }).FirstOrDefaultAsync(cancellationToken);
        if (contract is null) return null;
        var project = await Db.InstallationProjects.AsNoTracking().Where(p => p.ContractId == contractId)
            .Select(p => new { p.Id, p.Status, p.HandoverAt }).FirstOrDefaultAsync(cancellationToken);
        return new ContractFacts(contract.Id, contract.CustomerUserId, contract.Status, project?.Id, project?.Status, project?.HandoverAt, contract.PaymentPlan,
            contract.PaidAt, contract.ContractNumber);
    }

    public async Task<string?> GetSiteAddressAsync(Guid propertySiteId, CancellationToken cancellationToken)
    {
        var site = await Db.PropertySites.AsNoTracking().Where(p => p.Id == propertySiteId)
            .Select(p => new { p.StreetLine, p.Ward, p.District, p.Province }).FirstOrDefaultAsync(cancellationToken);
        return site is null ? null : string.Join(", ", new[] { site.StreetLine, site.Ward, site.District, site.Province }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }

    public async Task<IReadOnlyList<InstalledAsset>> ListAssetsAsync(Guid projectId, bool track, CancellationToken cancellationToken)
        => await (track ? Db.InstalledAssets : Db.InstalledAssets.AsNoTracking()).Where(a => a.ProjectId == projectId)
            .OrderBy(a => a.AssetType).ThenBy(a => a.SerialNumber).ToListAsync(cancellationToken);

    public Task<InstalledAsset?> FindAssetAsync(Guid assetId, bool track, CancellationToken cancellationToken)
        => (track ? Db.InstalledAssets : Db.InstalledAssets.AsNoTracking()).FirstOrDefaultAsync(a => a.Id == assetId, cancellationToken);

    // Case-insensitive (2026-12-22): the installation registers manufacturer and serial upper-cased, while a replacement takes the catalog brand as written
    // ("Jinko") and the serial as typed, so an exact comparison missed the same physical device. Nothing stored is rewritten.
    public Task<bool> SerialExistsAsync(string manufacturer, string serialNumber, Guid? exceptAssetId, CancellationToken cancellationToken)
    {
        var (m, s) = (manufacturer.Trim().ToUpperInvariant(), serialNumber.Trim().ToUpperInvariant());
        return Db.InstalledAssets.AsNoTracking().AnyAsync(a => a.Manufacturer.ToUpper() == m && a.SerialNumber != null && a.SerialNumber.ToUpper() == s
            && (exceptAssetId == null || a.Id != exceptAssetId), cancellationToken);
    }

    // ------------------------------------------------------------------ off-site warranty and repair (2026-12-08)

    public async Task<IReadOnlyList<EquipmentPickupReceipt>> ListPickupReceiptsAsync(Guid requestId, bool track, CancellationToken cancellationToken)
        => await (track ? Db.EquipmentPickupReceipts : Db.EquipmentPickupReceipts.AsNoTracking()).Where(r => r.RequestId == requestId)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.ReceiptNumber).ToListAsync(cancellationToken);

    public Task<EquipmentPickupReceipt?> FindPickupReceiptAsync(Guid receiptId, bool track, CancellationToken cancellationToken)
        => (track ? Db.EquipmentPickupReceipts : Db.EquipmentPickupReceipts.AsNoTracking()).FirstOrDefaultAsync(r => r.Id == receiptId, cancellationToken);

    public async Task<IReadOnlyList<EquipmentPickupItem>> ListPickupItemsAsync(IReadOnlyCollection<Guid> receiptIds, bool track, CancellationToken cancellationToken)
    {
        var ids = receiptIds.Distinct().ToList();
        return await (track ? Db.EquipmentPickupItems : Db.EquipmentPickupItems.AsNoTracking()).Where(i => ids.Contains(i.ReceiptId))
            .OrderBy(i => i.OriginalSerialNumber).ThenBy(i => i.Id).ToListAsync(cancellationToken);
    }

    public Task<EquipmentPickupItem?> FindPickupItemAsync(Guid itemId, bool track, CancellationToken cancellationToken)
        => (track ? Db.EquipmentPickupItems : Db.EquipmentPickupItems.AsNoTracking()).FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken);

    public async Task<IReadOnlyList<EquipmentPickupItem>> ListActivePickupItemsForAssetsAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken)
    {
        var ids = assetIds.Distinct().ToList();
        return await Db.EquipmentPickupItems.AsNoTracking().Where(i => ids.Contains(i.AssetId) && i.Status == PickupItemStatuses.UnderRepair)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<EquipmentPickupReceipt>> ListPickupReceiptsByIdsAsync(IReadOnlyCollection<Guid> receiptIds, CancellationToken cancellationToken)
    {
        var ids = receiptIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await Db.EquipmentPickupReceipts.AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PackageDisclosureAcknowledgement>> ListDisclosureAcknowledgementsAsync(Guid contractId, bool track,
        CancellationToken cancellationToken)
    {
        var query = Db.Set<PackageDisclosureAcknowledgement>().Where(a => a.ContractId == contractId);
        return await (track ? query : query.AsNoTracking()).OrderByDescending(a => a.AcknowledgedAt).ToListAsync(cancellationToken);
    }

    public Task<bool> HasEquipmentOffSiteAsync(Guid requestId, CancellationToken cancellationToken)
        => Db.EquipmentPickupItems.AsNoTracking().Join(Db.EquipmentPickupReceipts.AsNoTracking().Where(r => r.RequestId == requestId), i => i.ReceiptId, r => r.Id, (i, _) => i)
            .AnyAsync(i => i.Status == PickupItemStatuses.UnderRepair, cancellationToken);

    public Task<IReadOnlyList<ReplacementPurchaseFact>> ListReplacementPurchasesAsync(IReadOnlyCollection<Guid> pickupItemIds, CancellationToken cancellationToken)
    {
        var ids = pickupItemIds.Distinct().ToList();
        return ids.Count == 0 ? Task.FromResult<IReadOnlyList<ReplacementPurchaseFact>>([])
            : ReplacementPurchasesAsync(s => s.OriginPickupItemId != null && ids.Contains(s.OriginPickupItemId.Value), cancellationToken);
    }

    public Task<IReadOnlyList<ReplacementPurchaseFact>> ListReplacementPurchasesForAssetsAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken)
    {
        var ids = assetIds.Distinct().ToList();
        return ids.Count == 0 ? Task.FromResult<IReadOnlyList<ReplacementPurchaseFact>>([])
            : ReplacementPurchasesAsync(s => s.OriginAssetId != null && ids.Contains(s.OriginAssetId.Value), cancellationToken);
    }

    public Task<IReadOnlyList<ReplacementPurchaseFact>> ListReplacementPurchasesForItemsAsync(IReadOnlyCollection<Guid> serviceItemIds, CancellationToken cancellationToken)
    {
        var ids = serviceItemIds.Distinct().ToList();
        return ids.Count == 0 ? Task.FromResult<IReadOnlyList<ReplacementPurchaseFact>>([])
            : ReplacementPurchasesAsync(s => s.OriginServiceItemId != null && ids.Contains(s.OriginServiceItemId.Value), cancellationToken);
    }

    public async Task<OriginalSurveyFact> GetOriginalSurveyAsync(Guid assetId, CancellationToken cancellationToken)
    {
        var surveyRequestId = await Db.InstalledAssets.AsNoTracking().Where(a => a.Id == assetId)
            .Select(a => Db.InstallationProjects.Where(p => p.Id == a.ProjectId).Select(p => (Guid?)p.SurveyRequestId).FirstOrDefault())
            .FirstOrDefaultAsync(cancellationToken);
        if (surveyRequestId is null) return new OriginalSurveyFact(null, null, []);
        var report = await Db.OnSiteSurveyReports.AsNoTracking().FirstOrDefaultAsync(r => r.SurveyRequestId == surveyRequestId, cancellationToken);
        var obstacles = report is null ? []
            : await Db.OnSiteSurveyObstacles.AsNoTracking().Where(o => o.ReportId == report.Id).OrderBy(o => o.SortOrder).ToListAsync(cancellationToken);
        return new OriginalSurveyFact(surveyRequestId, report, obstacles);
    }

    private async Task<IReadOnlyList<ReplacementPurchaseFact>> ReplacementPurchasesAsync(
        System.Linq.Expressions.Expression<Func<SmartSolar.Modules.PreSurvey.Entities.SurveyRequest, bool>> origin, CancellationToken cancellationToken)
    {
        var requests = await Db.SurveyRequests.AsNoTracking()
            .Where(s => s.Source == SmartSolar.Modules.PreSurvey.Entities.SurveyRequestSources.ReplacementPurchase).Where(origin)
            .Select(s => new { s.Id, PickupItemId = s.OriginPickupItemId, ServiceRequestId = s.OriginServiceRequestId!.Value, s.Status, s.SubmittedAt,
                AssetId = s.OriginAssetId, ServiceItemId = s.OriginServiceItemId })
            .ToListAsync(cancellationToken);
        if (requests.Count == 0) return [];
        var requestIds = requests.Select(r => r.Id).ToList();
        var appointments = await Db.TechnicianAppointments.AsNoTracking()
            .Where(a => a.SurveyRequestId != null && requestIds.Contains(a.SurveyRequestId.Value))
            .Select(a => new { SurveyRequestId = a.SurveyRequestId!.Value, a.Id, a.AssignedTechnicianUserId, a.Status, a.CreatedAt })
            .ToListAsync(cancellationToken);
        var reports = await Db.OnSiteSurveyReports.AsNoTracking().Where(o => requestIds.Contains(o.SurveyRequestId))
            .Select(o => new { o.SurveyRequestId, o.Id, o.Status }).ToListAsync(cancellationToken);
        var quotations = await Db.Quotations.AsNoTracking().Where(q => requestIds.Contains(q.SurveyRequestId))
            .Select(q => new { q.Id, q.SurveyRequestId, q.Status, q.Version }).ToListAsync(cancellationToken);
        var quotationIds = quotations.Select(q => q.Id).ToList();
        var contracts = await Db.CustomerContracts.AsNoTracking().Where(c => quotationIds.Contains(c.QuotationId))
            .Select(c => new { c.Id, c.QuotationId, c.ContractNumber, c.Status, c.CreatedAt }).ToListAsync(cancellationToken);
        return requests.OrderByDescending(r => r.SubmittedAt).Select(r =>
        {
            var appointment = appointments.Where(a => a.SurveyRequestId == r.Id).OrderByDescending(a => a.CreatedAt).FirstOrDefault();
            var quotation = quotations.Where(q => q.SurveyRequestId == r.Id).OrderByDescending(q => q.Version).FirstOrDefault();
            var contract = quotation is null ? null
                : contracts.Where(c => quotations.Any(q => q.SurveyRequestId == r.Id && q.Id == c.QuotationId)).OrderByDescending(c => c.CreatedAt).FirstOrDefault();
            var report = reports.FirstOrDefault(o => o.SurveyRequestId == r.Id);
            return new ReplacementPurchaseFact(r.Id, r.PickupItemId, r.ServiceRequestId, r.Status.ToString(), appointment?.Id, appointment?.AssignedTechnicianUserId,
                appointment?.Status, quotation?.Id, quotation?.Status, contract?.Id, contract?.ContractNumber, contract?.Status, r.SubmittedAt, r.AssetId, r.ServiceItemId,
                report?.Id, report?.Status);
        }).ToList();
    }

    public Task<int> TakeUnitFromLotAsync(Guid lotAssetId, int expectedQuantity, CancellationToken cancellationToken)
        => Db.InstalledAssets.Where(a => a.Id == lotAssetId && a.SerialNumber == null && a.Quantity == expectedQuantity && expectedQuantity > 1)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Quantity, a => a.Quantity - 1), cancellationToken);

    public Task<int> IdentifySingleUnitLotAsync(Guid lotAssetId, string serialNumber, CancellationToken cancellationToken)
        => Db.InstalledAssets.Where(a => a.Id == lotAssetId && a.SerialNumber == null && a.Quantity == 1)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.SerialNumber, serialNumber), cancellationToken);

    public async Task<IReadOnlyList<ServiceCoverageAllocation>> ListCoverageAllocationsForAssetAsync(Guid assetId, bool track, CancellationToken cancellationToken)
        => await (track ? Db.ServiceCoverageAllocations : Db.ServiceCoverageAllocations.AsNoTracking()).Where(a => a.InstalledAssetId == assetId && a.EndedAt == null)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<InstalledAsset>> FindAssetsBySerialAsync(string serialNumber, string? manufacturer, CancellationToken cancellationToken)
    {
        var serial = serialNumber.Trim().ToUpper();
        var maker = manufacturer?.Trim().ToUpper();
        return await Db.InstalledAssets.AsNoTracking()
            .Where(a => a.SerialNumber != null && a.SerialNumber.ToUpper() == serial && (maker == null || a.Manufacturer.ToUpper() == maker))
            .ToListAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<EquipmentRow> Rows, int Total)> PageEquipmentAsync(EquipmentFilter filter, int skip, int take, CancellationToken cancellationToken)
    {
        Guid? requestProject = filter.RequestId is { } requestId
            ? await Db.ServiceRequests.AsNoTracking().Where(r => r.Id == requestId).Select(r => (Guid?)r.ProjectId).FirstOrDefaultAsync(cancellationToken) ?? Guid.Empty
            : null;
        var serial = filter.Serial?.Trim().ToUpper();
        var type = filter.AssetType?.Trim().ToUpper();
        var query =
            from a in Db.InstalledAssets.AsNoTracking()
            join p in Db.InstallationProjects.AsNoTracking() on a.ProjectId equals p.Id
            join c in Db.CustomerContracts.AsNoTracking() on p.ContractId equals c.Id
            where (filter.ProjectId == null || a.ProjectId == filter.ProjectId)
                  && (requestProject == null || a.ProjectId == requestProject)
                  && (filter.ContractId == null || p.ContractId == filter.ContractId)
                  && (filter.CustomerUserId == null || p.CustomerUserId == filter.CustomerUserId)
                  && (filter.PropertySiteId == null || p.PropertySiteId == filter.PropertySiteId)
                  && (type == null || a.AssetType == type)
                  && (serial == null || (a.SerialNumber != null && a.SerialNumber.ToUpper().Contains(serial)))
            select new { Asset = a, p.ContractId, c.ContractNumber, p.CustomerUserId, p.PropertySiteId, p.HandoverAt };
        var total = await query.CountAsync(cancellationToken);
        var page = await query.OrderBy(x => x.Asset.ProjectId).ThenBy(x => x.Asset.AssetType).ThenBy(x => x.Asset.SerialNumber).ThenBy(x => x.Asset.Id)
            .Skip(skip).Take(take).ToListAsync(cancellationToken);
        var productIds = page.Where(x => x.Asset.ProductId != null).Select(x => x.Asset.ProductId!.Value).Distinct().ToList();
        var products = await Db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);
        var customerIds = page.Select(x => x.CustomerUserId).Distinct().ToList();
        var customers = await Db.UserAccounts.AsNoTracking().Where(u => customerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
        return (page.Select(x => new EquipmentRow(x.Asset, x.ContractId, x.ContractNumber, x.CustomerUserId, customers.GetValueOrDefault(x.CustomerUserId),
            x.PropertySiteId, x.HandoverAt, x.Asset.ProductId is { } id ? products.GetValueOrDefault(id) : null)).ToList(), total);
    }

    // ------------------------------------------------------------------ staff subscription visibility (read-only)

    public async Task<(IReadOnlyList<StaffSubscriptionRow> Rows, int Total)> PageStaffSubscriptionsAsync(SubscriptionFilter filter, int skip, int take,
        CancellationToken cancellationToken)
    {
        // An asset is covered by a PANEL term through an allocation row, and by a legacy INSTALLATION term through its installation.
        Guid? assetProject = filter.AssetId is { } assetId
            ? await Db.InstalledAssets.AsNoTracking().Where(a => a.Id == assetId).Select(a => (Guid?)a.ProjectId).FirstOrDefaultAsync(cancellationToken) ?? Guid.Empty
            : null;
        var query = Db.ServiceSubscriptions.AsNoTracking()
            .Where(s => (filter.CustomerUserId == null || s.CustomerUserId == filter.CustomerUserId)
                        && (filter.ContractId == null || s.ContractId == filter.ContractId)
                        && (filter.ProjectId == null || s.ProjectId == filter.ProjectId)
                        && (filter.Kind == null || s.Kind == filter.Kind)
                        && (filter.Status == null || s.Status == filter.Status)
                        && (filter.AssetId == null
                            || Db.ServiceCoverageAllocations.Any(a => a.SubscriptionId == s.Id && a.InstalledAssetId == filter.AssetId)
                            || (s.CoverageScope == CoverageScopes.Installation && s.ProjectId == assetProject)));
        var total = await query.CountAsync(cancellationToken);
        var page = await query.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id).Skip(skip).Take(take).ToListAsync(cancellationToken);
        return (await StaffRowsAsync(page, cancellationToken), total);
    }

    public async Task<StaffSubscriptionRow?> GetStaffSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken)
    {
        var s = await Db.ServiceSubscriptions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == subscriptionId, cancellationToken);
        return s is null ? null : (await StaffRowsAsync([s], cancellationToken))[0];
    }

    public async Task<int?> GetContractedPanelUnitsAsync(Guid contractId, CancellationToken cancellationToken)
    {
        var quotationId = await Db.CustomerContracts.AsNoTracking().Where(c => c.Id == contractId).Select(c => (Guid?)c.QuotationId).FirstOrDefaultAsync(cancellationToken);
        if (quotationId is null) return null;
        var stored = await Db.Quotations.AsNoTracking().Where(q => q.Id == quotationId).Select(q => q.PanelQuantity).FirstOrDefaultAsync(cancellationToken);
        if (stored is > 0) return stored;
        var lines = await Db.QuotationLines.AsNoTracking().Where(l => l.QuotationId == quotationId).ToListAsync(cancellationToken);
        // Cart lines carry their catalog product type (normalized) in Description; lines of the earlier manual quotations do not: their type is read from
        // the catalog product (deleted products included), as the rule states ("lines whose catalog product type is SOLAR_PANEL").
        var untyped = lines.Where(l => l.ProductId is not null && string.IsNullOrEmpty(l.Description)).Select(l => l.ProductId!.Value).Distinct().ToList();
        if (untyped.Count > 0)
        {
            var types = await Db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => untyped.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.ProductType, cancellationToken);
            foreach (var line in lines.Where(l => l.ProductId is { } id && string.IsNullOrEmpty(l.Description) && types.ContainsKey(id)))
                line.Description = SmartSolar.Modules.Catalog.Constants.ProductTypes.Normalize(types[line.ProductId!.Value]);   // untracked copy, never saved
        }
        var (count, problem) = SmartSolar.Modules.Quotations.QuotationPackageRules.PanelCount(lines);
        return problem is null && count > 0 ? count : null;
    }

    public async Task<bool> IsTechnicianOfProjectAsync(Guid technicianUserId, Guid projectId, CancellationToken cancellationToken)
        => await Db.InstallationProjects.AsNoTracking().AnyAsync(p => p.Id == projectId && p.ResponsibleTechnicianUserId == technicianUserId, cancellationToken)
           || await (from v in Db.ServiceVisits.AsNoTracking()
                     join r in Db.ServiceRequests.AsNoTracking() on v.RequestId equals r.Id
                     where r.ProjectId == projectId && v.TechnicianUserId == technicianUserId
                     select v.Id).AnyAsync(cancellationToken);

    public async Task<IReadOnlyList<InstalledAsset>> ListAssetsByIdAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken)
    {
        var ids = assetIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await Db.InstalledAssets.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(cancellationToken);
    }

    /// <summary>Contract, customer and payment context of a page: one query per kind of data, never per subscription.</summary>
    private async Task<IReadOnlyList<StaffSubscriptionRow>> StaffRowsAsync(IReadOnlyList<ServiceSubscription> page, CancellationToken cancellationToken)
    {
        if (page.Count == 0) return [];
        var subscriptionIds = page.Select(s => s.Id).ToList();
        var contractIds = page.Select(s => s.ContractId).Distinct().ToList();
        var customerIds = page.Select(s => s.CustomerUserId).Distinct().ToList();
        var contracts = await Db.CustomerContracts.AsNoTracking().Where(c => contractIds.Contains(c.Id))
            .Select(c => new { c.Id, c.ContractNumber, c.Status }).ToDictionaryAsync(c => c.Id, cancellationToken);
        var customers = await Db.UserAccounts.AsNoTracking().Where(u => customerIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Email }).ToDictionaryAsync(u => u.Id, cancellationToken);
        var lines = await (
                from i in Db.PaymentAttemptItems.AsNoTracking()
                join a in Db.PaymentAttempts.AsNoTracking() on i.PaymentAttemptId equals a.Id
                where i.SubscriptionId != null && subscriptionIds.Contains(i.SubscriptionId.Value)
                select new { Item = i, Attempt = a })
            .ToListAsync(cancellationToken);
        var bySubscription = lines.ToLookup(l => l.Item.SubscriptionId!.Value);
        return page.Select(s =>
        {
            var candidates = bySubscription[s.Id].ToList();
            var line = candidates.FirstOrDefault(l => l.Item.Status == PaymentItemStatuses.Settled)
                       ?? candidates.FirstOrDefault(l => l.Attempt.Id == s.CurrentPaymentAttemptId)
                       ?? candidates.OrderByDescending(l => l.Attempt.CreatedAt).FirstOrDefault();
            var contract = contracts.GetValueOrDefault(s.ContractId);
            var customer = customers.GetValueOrDefault(s.CustomerUserId);
            return new StaffSubscriptionRow(s, contract?.ContractNumber, contract?.Status, customer?.FullName, customer?.Email, line?.Item, line?.Attempt);
        }).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, Guid>> GetReplacedByAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken cancellationToken)
    {
        var ids = assetIds.Distinct().ToList();
        return (await Db.InstalledAssets.AsNoTracking().Where(a => a.ReplacesAssetId != null && ids.Contains(a.ReplacesAssetId.Value))
                .Select(a => new { Original = a.ReplacesAssetId!.Value, a.Id, a.RegisteredAt }).ToListAsync(cancellationToken))
            .GroupBy(a => a.Original).ToDictionary(g => g.Key, g => g.OrderBy(a => a.RegisteredAt).Last().Id);
    }

    public Task<bool> IsReplacementSerialApprovedAsync(string manufacturer, string serialNumber, CancellationToken cancellationToken)
    {
        var (m, s) = (manufacturer.Trim().ToUpperInvariant(), serialNumber.Trim().ToUpperInvariant());
        return Db.EquipmentPickupItems.AsNoTracking().AnyAsync(i => i.ReplacementManufacturer != null && i.ReplacementManufacturer.ToUpper() == m
            && i.ReplacementSerialNumber != null && i.ReplacementSerialNumber.ToUpper() == s, cancellationToken);
    }

    // ------------------------------------------------------------------ requests, items, visits, evidence

    public Task<ServiceRequest?> FindRequestAsync(Guid requestId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ServiceRequests : Db.ServiceRequests.AsNoTracking()).FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);

    public async Task<IReadOnlyList<ServiceRequest>> ListRequestsAsync(RequestFilter filter, CancellationToken cancellationToken)
        => (await Requests(filter).ToListAsync(cancellationToken)).OrderByDescending(r => r.CreatedAt).ToList();

    public async Task<(IReadOnlyList<ServiceRequest> Rows, int Total)> PageRequestsAsync(RequestFilter filter, int skip, int take, CancellationToken cancellationToken)
    {
        var query = Requests(filter);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Skip(skip).Take(take).ToListAsync(cancellationToken);
        return (rows, total);
    }

    private IQueryable<ServiceRequest> Requests(RequestFilter filter)
    {
        var query = Db.ServiceRequests.AsNoTracking().AsQueryable();
        if (filter.CustomerUserId is { } customer) query = query.Where(r => r.CustomerUserId == customer);
        if (filter.ProjectId is { } project) query = query.Where(r => r.ProjectId == project);
        if (filter.Status is { } status) query = query.Where(r => r.Status == status);
        if (filter.Kind is { } kind) query = query.Where(r => r.Kind == kind);
        return query;
    }


    public async Task<IReadOnlyList<ServiceItemFactConfirmation>> ListFactConfirmationsAsync(Guid itemId, bool track, CancellationToken cancellationToken)
        => (await (track ? Db.ServiceItemFactConfirmations : Db.ServiceItemFactConfirmations.AsNoTracking()).Where(f => f.ItemId == itemId).ToListAsync(cancellationToken))
            .OrderBy(f => f.ConfirmedAt).ToList();

    public async Task<IReadOnlyList<ServiceItem>> ListRepairWarrantyItemsAsync(Guid projectId, CancellationToken cancellationToken)
        => await Db.ServiceItems.AsNoTracking()
            .Where(i => i.RepairWarrantyEndsAt != null && Db.ServiceRequests.Any(r => r.Id == i.RequestId && r.ProjectId == projectId))
            .OrderBy(i => i.RepairWarrantyStartsAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ServiceItem>> ListItemsAsync(Guid requestId, bool track, CancellationToken cancellationToken)
        => (await (track ? Db.ServiceItems : Db.ServiceItems.AsNoTracking()).Where(i => i.RequestId == requestId).ToListAsync(cancellationToken))
            .OrderBy(i => i.CreatedAt).ToList();

    public async Task<IReadOnlySet<Guid>> ListInspectedRequestIdsAsync(IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken)
    {
        if (requestIds.Count == 0) return new HashSet<Guid>();
        var diagnosed = await Db.ServiceItems.AsNoTracking().Where(i => requestIds.Contains(i.RequestId)).Select(i => i.RequestId).Distinct().ToListAsync(cancellationToken);
        var worked = await Db.ServiceVisits.AsNoTracking().Where(v => requestIds.Contains(v.RequestId) && v.Purpose != VisitPurposes.Inspection)
            .Select(v => v.RequestId).Distinct().ToListAsync(cancellationToken);
        return diagnosed.Concat(worked).ToHashSet();
    }

    public async Task<IReadOnlyList<ServiceVisit>> ListVisitsAsync(Guid requestId, bool track, CancellationToken cancellationToken)
        => (await (track ? Db.ServiceVisits : Db.ServiceVisits.AsNoTracking()).Where(v => v.RequestId == requestId).ToListAsync(cancellationToken))
            .OrderBy(v => v.CreatedAt).ToList();

    public Task<ServiceVisit?> FindVisitAsync(Guid visitId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ServiceVisits : Db.ServiceVisits.AsNoTracking()).FirstOrDefaultAsync(v => v.Id == visitId, cancellationToken);

    public async Task<IReadOnlyList<ServiceVisit>> ListVisitsForTechnicianAsync(Guid technicianUserId, CancellationToken cancellationToken)
        => (await Db.ServiceVisits.AsNoTracking().Where(v => v.TechnicianUserId == technicianUserId).ToListAsync(cancellationToken))
            .OrderBy(v => v.StartsAt).ToList();

    public async Task<IReadOnlyList<ServiceVisit>> ListOnSiteWaitsEndedAsync(DateTimeOffset now, CancellationToken cancellationToken)
        => await Db.ServiceVisits.AsNoTracking()
            .Where(v => v.Purpose == VisitPurposes.Inspection && v.Status == VisitStatuses.InProgress && v.Report != null && v.EndsAt <= now)
            .ToListAsync(cancellationToken);

    public Task<InstallationAssignment?> FindCurrentAssignmentAsync(Guid visitId, bool track, CancellationToken cancellationToken)
        => (track ? Db.InstallationAssignments : Db.InstallationAssignments.AsNoTracking())
            .FirstOrDefaultAsync(a => a.ServiceVisitId == visitId && (a.Status == AssignmentStatuses.Pending || a.Status == AssignmentStatuses.Accepted), cancellationToken);

    public async Task<IReadOnlyList<ServiceEvidence>> ListEvidenceAsync(Guid requestId, CancellationToken cancellationToken)
        => (await Db.ServiceEvidence.AsNoTracking().Where(e => e.RequestId == requestId).ToListAsync(cancellationToken)).OrderBy(e => e.AddedAt).ToList();

    public Task<bool> IsEvidenceFileUsedAsync(Guid fileId, CancellationToken cancellationToken)
        => Db.ServiceEvidence.AsNoTracking().AnyAsync(e => e.FileId == fileId, cancellationToken);

    // ------------------------------------------------------------------ quotations and claims

    public async Task<IReadOnlyList<ServiceQuotation>> ListQuotationsAsync(Guid requestId, bool track, CancellationToken cancellationToken)
        => (await (track ? Db.ServiceQuotations : Db.ServiceQuotations.AsNoTracking()).Where(q => q.RequestId == requestId).ToListAsync(cancellationToken))
            .OrderBy(q => q.Version).ToList();

    public async Task<IReadOnlyDictionary<Guid, SmartSolar.Modules.Quotations.CatalogProductSnapshot>> GetCatalogProductsAsync(IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken)
        => (await Db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id) && p.DeletedAt == null)
                .Select(p => new { p.Id, p.Sku, p.Name, p.Brand, p.Model, p.Unit, p.UnitPrice, p.Currency, p.Status, p.ProductType, p.RatedPowerW })
                .ToListAsync(cancellationToken))
            .ToDictionary(p => p.Id, p => new SmartSolar.Modules.Quotations.CatalogProductSnapshot(p.Id, p.Sku, p.Name, p.Brand, p.Model, p.Unit, p.UnitPrice, p.Currency,
                p.Status == SmartSolar.Modules.Catalog.Enums.ProductStatus.Active, p.ProductType, p.RatedPowerW));

    public Task<ServiceQuotation?> FindQuotationAsync(Guid quotationId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ServiceQuotations : Db.ServiceQuotations.AsNoTracking()).FirstOrDefaultAsync(q => q.Id == quotationId, cancellationToken);

    public async Task<IReadOnlyList<ServiceQuotation>> ListExpiredOpenQuotationsAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
        => (await Db.ServiceQuotations.AsNoTracking().Where(q => q.Status == QuotationStatuses.Issued || q.Status == QuotationStatuses.Accepted).ToListAsync(cancellationToken))
            .Where(q => q.ExpiresAt <= nowUtc).ToList();   // timestamp comparison in memory (SQLite cannot compare DateTimeOffset)

    public Task<DisasterClaim?> FindClaimForRequestAsync(Guid requestId, bool track, CancellationToken cancellationToken)
        => (track ? Db.DisasterClaims : Db.DisasterClaims.AsNoTracking()).FirstOrDefaultAsync(c => c.RequestId == requestId, cancellationToken);

    // ------------------------------------------------------------------ catalog and purchases

    public async Task<IReadOnlyList<WarrantyOption>> ListWarrantyOptionsAsync(string? kind, bool track, CancellationToken cancellationToken)
        => (await (track ? Db.WarrantyOptions : Db.WarrantyOptions.AsNoTracking()).Where(o => kind == null || o.Kind == kind).ToListAsync(cancellationToken))
            .OrderBy(o => o.Kind).ThenBy(o => o.Months).ToList();

    public async Task<IReadOnlyList<ServicePackage>> ListPackagesAsync(string? kind, bool activeOnly, CancellationToken cancellationToken)
        => (await Db.ServicePackages.AsNoTracking().Where(p => (kind == null || p.Kind == kind) && (!activeOnly || p.IsActive)).ToListAsync(cancellationToken))
            .OrderBy(p => p.Kind).ThenBy(p => p.Price).ToList();

    public Task<ServicePackage?> FindPackageAsync(Guid packageId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ServicePackages : Db.ServicePackages.AsNoTracking()).FirstOrDefaultAsync(p => p.Id == packageId, cancellationToken);

    public Task<ServiceSubscription?> FindSubscriptionAsync(Guid subscriptionId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ServiceSubscriptions : Db.ServiceSubscriptions.AsNoTracking()).FirstOrDefaultAsync(s => s.Id == subscriptionId, cancellationToken);

    public async Task<IReadOnlyList<ServiceCoverageAllocation>> ListCoverageAllocationsForContractAsync(Guid contractId, CancellationToken cancellationToken)
        => await Db.ServiceCoverageAllocations.AsNoTracking().Where(a => a.ContractId == contractId && a.EndedAt == null).OrderBy(a => a.CreatedAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ServiceCoverageAllocation>> ListCoverageAllocationsAsync(IReadOnlyCollection<Guid> subscriptionIds, CancellationToken cancellationToken)
        => subscriptionIds.Count == 0 ? []
            : await Db.ServiceCoverageAllocations.AsNoTracking().Where(a => subscriptionIds.Contains(a.SubscriptionId) && a.EndedAt == null).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SmartSolar.Modules.CustomerContracts.ContractServicePackage>> ListContractServicePackagesAsync(Guid contractId, bool track,
        CancellationToken cancellationToken)
        => (await (track ? Db.ContractServicePackages : Db.ContractServicePackages.AsNoTracking()).Where(p => p.ContractId == contractId).ToListAsync(cancellationToken))
            .OrderBy(p => p.Kind, StringComparer.Ordinal).ToList();

    public Task<SmartSolar.Modules.CustomerContracts.ContractServicePackage?> FindContractServicePackageAsync(Guid commitmentId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ContractServicePackages : Db.ContractServicePackages.AsNoTracking()).FirstOrDefaultAsync(p => p.Id == commitmentId, cancellationToken);

    public async Task<(IReadOnlyList<SmartSolar.Modules.CustomerContracts.ContractServicePackage> Rows, int Total)> PageContractServicePackagesAsync(string? status,
        int skip, int take, CancellationToken cancellationToken)
    {
        var query = Db.ContractServicePackages.AsNoTracking().Where(p => status == null || p.Status == status);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(p => p.UpdatedAt).ThenBy(p => p.Id).Skip(skip).Take(take).ToListAsync(cancellationToken);
        return (rows, total);
    }

    public async Task<IReadOnlyList<ServiceSubscription>> ListSubscriptionsForContractAsync(Guid contractId, bool track, CancellationToken cancellationToken)
        => (await (track ? Db.ServiceSubscriptions : Db.ServiceSubscriptions.AsNoTracking()).Where(s => s.ContractId == contractId).ToListAsync(cancellationToken))
            .OrderBy(s => s.CreatedAt).ToList();

    public async Task<IReadOnlyList<ServiceSubscription>> ListSubscriptionsForCustomerAsync(Guid customerUserId, CancellationToken cancellationToken)
        => (await Db.ServiceSubscriptions.AsNoTracking().Where(s => s.CustomerUserId == customerUserId).ToListAsync(cancellationToken))
            .OrderByDescending(s => s.CreatedAt).ToList();

    public async Task<IReadOnlyList<ServiceSubscription>> ListSubscriptionsByStatusAsync(IReadOnlyCollection<string> statuses, CancellationToken cancellationToken)
    {
        var list = statuses.ToList();
        return await Db.ServiceSubscriptions.AsNoTracking().Where(s => list.Contains(s.Status)).ToListAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ sales queue, unapplied money, history

    public async Task<IReadOnlyList<SalesTask>> ListTasksAsync(string? status, Guid? assignedSalesUserId, CancellationToken cancellationToken)
        => (await Db.SalesTasks.AsNoTracking()
                .Where(t => (status == null || t.Status == status) && (assignedSalesUserId == null || t.AssignedSalesUserId == assignedSalesUserId))
                .ToListAsync(cancellationToken))
            .OrderBy(t => t.CreatedAt).ToList();

    public async Task<(IReadOnlyList<UnappliedPayment> Rows, int Total)> PageUnappliedPaymentsAsync(int skip, int take, CancellationToken cancellationToken)
    {
        var query = Db.UnappliedPayments.AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        return (await query.OrderByDescending(r => r.RecordedAt).ThenByDescending(r => r.Id).Skip(skip).Take(take).ToListAsync(cancellationToken), total);
    }

    public async Task<(IReadOnlyList<SalesTask> Rows, int Total)> PageTasksAsync(IReadOnlyCollection<string>? statuses, Guid? assignedSalesUserId, int skip, int take,
        CancellationToken cancellationToken)
    {
        var query = Db.SalesTasks.AsNoTracking().Where(t => (statuses == null || statuses.Contains(t.Status)) && (assignedSalesUserId == null || t.AssignedSalesUserId == assignedSalesUserId));
        var total = await query.CountAsync(cancellationToken);
        return (await query.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).Skip(skip).Take(take).ToListAsync(cancellationToken), total);
    }

    public async Task<(IReadOnlyList<ServiceVisit> Rows, int Total)> PageVisitsForTechnicianAsync(Guid technicianUserId, int skip, int take, CancellationToken cancellationToken)
    {
        var query = Db.ServiceVisits.AsNoTracking().Where(v => v.TechnicianUserId == technicianUserId && v.Status != VisitStatuses.Cancelled);
        var total = await query.CountAsync(cancellationToken);
        return (await query.OrderBy(v => v.StartsAt).ThenBy(v => v.Id).Skip(skip).Take(take).ToListAsync(cancellationToken), total);
    }

    public Task<SalesTask?> FindTaskAsync(Guid taskId, bool track, CancellationToken cancellationToken)
        => (track ? Db.SalesTasks : Db.SalesTasks.AsNoTracking()).FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken);

    public Task<SalesTask?> FindOpenTaskAsync(Guid? requestId, string taskType, bool track, CancellationToken cancellationToken)
        => (track ? Db.SalesTasks : Db.SalesTasks.AsNoTracking()).FirstOrDefaultAsync(t => t.TaskType == taskType
            && (requestId == null || t.RequestId == requestId)
            && (t.Status == SalesTaskStatuses.Open || t.Status == SalesTaskStatuses.Claimed || t.Status == SalesTaskStatuses.InProgress), cancellationToken);

    public async Task<IReadOnlyList<AfterSalesEvent>> ListEventsAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken)
        => (await Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectType == subjectType && e.SubjectId == subjectId).ToListAsync(cancellationToken))
            .OrderBy(e => e.CreatedAt).ToList();

    public async Task<IReadOnlyList<AfterSalesNotification>> ListNotificationsAsync(Guid recipientUserId, CancellationToken cancellationToken)
        => (await Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == recipientUserId).ToListAsync(cancellationToken))
            .OrderByDescending(n => n.CreatedAt).Take(100).ToList();

    public async Task<(IReadOnlyList<AfterSalesNotification> Rows, int Total)> PageNotificationsAsync(Guid recipientUserId, int skip, int take,
        CancellationToken cancellationToken)
    {
        var query = Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == recipientUserId);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Skip(skip).Take(take).ToListAsync(cancellationToken);
        return (rows, total);
    }

    public Task<AfterSalesNotification?> FindNotificationAsync(Guid notificationId, Guid recipientUserId, bool track, CancellationToken cancellationToken)
        => (track ? Db.AfterSalesNotifications : Db.AfterSalesNotifications.AsNoTracking())
            .FirstOrDefaultAsync(n => n.Id == notificationId && n.RecipientUserId == recipientUserId, cancellationToken);

    public Task<PaymentAttempt?> FindPaymentAttemptAsync(Guid attemptId, CancellationToken cancellationToken)
        => Db.PaymentAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == attemptId, cancellationToken);

    // ------------------------------------------------------------------ users and locks

    public Task<bool> IsActiveUserWithRoleAsync(Guid userId, string roleCode, CancellationToken cancellationToken)
        => Db.UserAccounts.AsNoTracking().AnyAsync(u => u.Id == userId && u.DeletedAt == null && u.Status == UserStatus.Active
            && u.UserRoles.Any(r => r.Role.Code == roleCode), cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListActiveUserIdsWithRoleAsync(string roleCode, CancellationToken cancellationToken)
        => await Db.UserAccounts.AsNoTracking()
            .Where(u => u.DeletedAt == null && u.Status == UserStatus.Active && u.UserRoles.Any(r => r.Role.Code == roleCode))
            .OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> GetUserNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await Db.UserAccounts.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
    }

    public Task LockTechniciansAsync(IEnumerable<Guid> technicianUserIds, CancellationToken cancellationToken) => LockTechnicianProfilesAsync(technicianUserIds, cancellationToken);

    public async Task LockContractAsync(Guid contractId, CancellationToken cancellationToken)
    {
        if (!Db.Database.IsNpgsql()) return;   // SQLite serialises writers
        await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM customer_contract WHERE id = {contractId} FOR UPDATE", cancellationToken);
    }

    public void Add<TEntity>(TEntity entity) where TEntity : class => Db.Set<TEntity>().Add(entity);
}
