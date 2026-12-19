using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Catalog.Constants;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.PreSurvey.Entities;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;
using static SmartSolar.Tests.Unit.AfterSales.OnSiteReplacementPurchaseTests;
using static SmartSolar.Tests.Unit.AfterSales.TechnicianPricedQuotationTests;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Disaster protection replacement exclusion (2026-12-18): the package supports eligible REPAIR costs only and never subsidizes new replacement equipment; a
/// replacement the customer pays for is bought only through the REPLACEMENT_PURCHASE workflow (never quoted in the after-sales request); the customer's device
/// view shows the replacement purchase of either origin; the disclosure is written into package descriptions and new contracts. Handler + SQLite.
/// Data is SYNTHETIC.
/// </summary>
public sealed class DisasterReplacementExclusionTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static DiagnosedItemInput Item(string description) => new(null, description, $"{description}: diagnosis", null);

    /// <summary>A FAULT request reported during an active disaster term (claim approved automatically), inspected with one legacy item decided DISASTER_PROTECTION.</summary>
    private static async Task<(HandedOver H, Guid RequestId, Guid Item, ServiceSubscription Term)> DisasterDecidedAsync(AfterSalesTestContext ctx)
    {
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection));   // 70 %, 5 M / incident, 8 M / term
        ctx.Clock.Now = term.CoverageStartsAt!.Value.AddDays(1).ToUniversalTime();
        var fault = await ctx.FaultAsync(h, "Storm broke panels", disasterType: DisasterTypes.Storm, incidentAt: ctx.Clock.GetUtcNow().AddHours(-2));
        var items = await ctx.InspectedAsync(h, fault.RequestId, ctx.Clock.GetUtcNow().AddDays(2), Item("Panels"));
        await ctx.DecideAsync(h, fault.RequestId, (items[0], ItemCoverages.DisasterProtection));
        return (h, fault.RequestId, items[0], term);
    }

    // ================================================================== entitlement and pricing

    [Fact]
    public async Task A_legacy_item_never_sells_a_whole_device_and_its_repair_keeps_the_disaster_support()
    {
        await using var ctx = Create();
        var (h, requestId, item, term) = await DisasterDecidedAsync(ctx);   // a legacy (undiagnosed) item
        var junctionBox = await CatalogAsync(ctx, "JBX-REPAIR", "JUNCTION_BOX", 1_000_000m);
        var panel = await CatalogAsync(ctx, "PNL-NEW", ProductTypes.SolarPanel, 2_000_000m);

        var device = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId,
            new TechnicianQuotationInput([Line(item, (junctionBox.Id, 1), (panel.Id, 1))], null, null), None);
        Assert.Equal(AfterSalesErrorCodes.ReplacementRequiresPurchase, device.ErrorCode);
        // The Sales free amounts cannot be classified: parts are refused there (a device typed as an amount included).
        await ctx.ClaimQuotationTaskAsync(h, requestId);
        var typed = await ctx.Quotations().IssueAsync(h.SalesId, requestId, new IssueQuotationInput([new QuotationLineInput(item, "New panel", 2_000_000m, 0m)], null, null), None);
        Assert.Equal(AfterSalesErrorCodes.PartsRequireCatalogPricing, typed.ErrorCode);
        Assert.Equal((0, 0m), (await ctx.Db.ServiceQuotations.CountAsync(), (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id)).SupportReserved));

        var repair = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, new TechnicianQuotationInput([Line(item, (junctionBox.Id, 1))], null, null), None);
        Assert.True(repair.Succeeded, repair.Message);
        var q = Assert.Single(repair.Value!.Quotations);
        Assert.Equal((1_000_000m, 700_000m), (q.TotalAmount, q.DisasterSupportAmount));   // the repair benefit is unchanged (70 %)
        Assert.Equal(700_000m, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id)).SupportReserved);
    }

    [Fact]
    public async Task Disaster_protection_is_never_decided_for_a_replacement_and_the_replacement_is_decided_chargeable_instead()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection));
        ctx.Clock.Now = term.CoverageStartsAt!.Value.AddDays(1).ToUniversalTime();
        var fault = await ctx.FaultAsync(h, "Storm broke panels", disasterType: DisasterTypes.Storm, incidentAt: ctx.Clock.GetUtcNow().AddHours(-2));
        var items = await ctx.InspectedAsync(h, fault.RequestId, ctx.Clock.GetUtcNow().AddDays(2), Item("Panels"));

        var refused = await ctx.Manager().DecideCoverageAsync(h.ManagerId, fault.RequestId,
            [new CoverageDecision(items[0], ItemCoverages.DisasterProtection, "storm", RepairMethods.Replacement)], None);
        Assert.Equal(AfterSalesErrorCodes.DisasterReplacementExcluded, refused.ErrorCode);
        Assert.Equal(ItemCoverages.Pending, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == items[0])).Coverage);
        Assert.Equal(0m, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id)).SupportReserved);

        // The repair of the same claim keeps its support (the benefit is not reduced).
        await ctx.DecideAsync(h, fault.RequestId, (items[0], ItemCoverages.DisasterProtection));
        Assert.Equal(ItemCoverages.DisasterProtection, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == items[0])).Coverage);
    }

    [Fact]
    public async Task A_structured_repair_never_sells_a_whole_device_as_a_part()
    {
        await using var ctx = Create();
        var (h, requestId, items) = await DecidedAsync(ctx, ItemCoverages.Chargeable);
        await DiagnoseAsync(ctx, items[0], RepairMethods.OnSite, ItemCoverages.Chargeable);
        var panel = await CatalogAsync(ctx, "PNL-NEW", ProductTypes.SolarPanel, 2_000_000m);
        var junctionBox = await CatalogAsync(ctx, "JBX-REPAIR", "JUNCTION_BOX", 400_000m);

        var device = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, new TechnicianQuotationInput([Line(items[0], (panel.Id, 1))], null, null), None);
        Assert.Equal(AfterSalesErrorCodes.ReplacementRequiresPurchase, device.ErrorCode);
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync());

        var repair = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, new TechnicianQuotationInput([Line(items[0], (junctionBox.Id, 1))], null, null), None);
        Assert.True(repair.Succeeded, repair.Message);   // ordinary repair quotations are unaffected
    }

    // ================================================================== no competing replacement path

    [Fact]
    public async Task A_paid_replacement_is_never_quoted_in_the_after_sales_request_and_the_other_repairs_still_are()
    {
        await using var ctx = Create();
        var (h, requestId, items) = await DecidedAsync(ctx, ItemCoverages.Chargeable, ItemCoverages.Chargeable);
        await DiagnoseAsync(ctx, items[1], RepairMethods.Replacement, ItemCoverages.Chargeable);
        var breaker = await CatalogAsync(ctx, "BRK-C16", "BREAKER", 150_000m);
        var cable = await CatalogAsync(ctx, "CBL-4MM", "CABLE", 25_000m, "m");

        // Technician pricing and the Sales path are both refused for the replacement item, whatever it is priced with.
        var technician = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId,
            new TechnicianQuotationInput([Line(items[0], (breaker.Id, 1)), Line(items[1], (cable.Id, 2))], null, null), None);
        Assert.Equal(AfterSalesErrorCodes.ReplacementRequiresPurchase, technician.ErrorCode);
        await ctx.ClaimQuotationTaskAsync(h, requestId);
        var sales = await ctx.Quotations().IssueAsync(h.SalesId, requestId,
            new IssueQuotationInput([new QuotationLineInput(items[0], "Breaker labor", 0m, 150_000m), new QuotationLineInput(items[1], "Panel swap", 0m, 2_000_000m)], null, null), None);
        Assert.Equal(AfterSalesErrorCodes.ReplacementRequiresPurchase, sales.ErrorCode);
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync());

        // The repair is quoted alone: the replacement is not required in the quotation (it waits for the purchase decision during a visit).
        var repair = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, new TechnicianQuotationInput([Line(items[0], (breaker.Id, 1))], null, null), None);
        Assert.True(repair.Succeeded, repair.Message);
        Assert.Equal(ItemStatuses.Open, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == items[1])).Status);

        // Once nothing else awaits a quotation, the request waits for the work (where the technician offers the purchase), never for a quotation.
        var replacementOnly = new ServiceItem { RepairMethod = RepairMethods.Replacement, Coverage = ItemCoverages.Chargeable, Status = ItemStatuses.Open };
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, AfterSalesWorkflow.NextStatus([replacementOnly]));
        var disasterReplacement = new ServiceItem { RepairMethod = RepairMethods.Replacement, Coverage = ItemCoverages.DisasterProtection, Status = ItemStatuses.Open };
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, AfterSalesWorkflow.NextStatus([disasterReplacement]));
        // A warranty that replaces the device free and leaves only the labor payable keeps its after-sales quotation; one that leaves the device payable is a sale.
        var laborPayable = new ServiceItem { RepairMethod = RepairMethods.Replacement, Coverage = ItemCoverages.InstallationWarranty, ChargeableRemedies = "LABOR", Status = ItemStatuses.Open };
        Assert.Equal(ServiceRequestStatuses.AwaitingQuotation, AfterSalesWorkflow.NextStatus([laborPayable]));
        var devicePayable = new ServiceItem { RepairMethod = RepairMethods.Replacement, Coverage = ItemCoverages.InstallationWarranty, ChargeableRemedies = "REPLACEMENT", Status = ItemStatuses.Open };
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, AfterSalesWorkflow.NextStatus([devicePayable]));
    }

    [Fact]
    public async Task A_historical_open_quotation_of_a_replacement_keeps_its_terms_when_re_priced()
    {
        await using var ctx = Create();
        var (h, requestId, item, term) = await DisasterDecidedAsync(ctx);
        var junctionBox = await CatalogAsync(ctx, "JBX-REPAIR", "JUNCTION_BOX", 1_000_000m);
        var input = new TechnicianQuotationInput([Line(item, (junctionBox.Id, 1))], null, null);
        Assert.True((await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, input, None)).Succeeded);
        // Recorded before this version: the QUOTED item was a replacement decided under disaster protection.
        var stored = await ctx.Db.ServiceItems.SingleAsync(i => i.Id == item);
        Assert.Equal(ItemStatuses.Quoted, stored.Status);
        stored.RepairMethod = RepairMethods.Replacement;
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        var v2 = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, input, None);

        Assert.True(v2.Succeeded, v2.Message);
        var open = Assert.Single(v2.Value!.Quotations, q => QuotationStatuses.IsOpen(q.Status));
        Assert.Equal((1_000_000m, 700_000m), (open.TotalAmount, open.DisasterSupportAmount));   // never reduced retroactively
    }

    [Fact]
    public async Task A_replacement_decided_under_disaster_protection_before_this_version_is_bought_at_full_price_through_the_purchase()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx, coverage: ItemCoverages.DisasterProtection);
        Assert.True((await ctx.OnSite().RecordDamageAsync(v.H.TechnicianId, v.VisitId, Damage(v), None)).Succeeded);

        var device = Assert.Single((await ctx.OnSite().ListAsync(v.H.TechnicianId, v.VisitId, None)).Value!);
        Assert.Equal((DamagedDeviceActions.OfferReplacementPurchase, (string?)null), (device.NextAction, device.PurchaseBlockerCode));
        var started = await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, v.Panels[0].Id, Agreed(v), None);

        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        Assert.Equal(1, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
        Assert.Equal(0m, await ctx.Db.ServiceSubscriptions.SumAsync(s => s.SupportReserved));   // nothing subsidized
    }

    [Fact]
    public async Task A_fault_request_whose_only_replacement_is_declined_is_cancelled_without_any_charge()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var panel = (await OffSiteRepairTests.DevicesAsync(ctx, h)).First(a => a.AssetType == AssetTypes.Panel);
        var request = await ctx.FaultAsync(h, "Panel broken by a branch", panel.Id);
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(3));
        Assert.True((await ctx.Technician().ReportInspectionAsync(h.TechnicianId, visit, "Panel glass shattered", false,
            [new DiagnosedItemInput(panel.Id, "Broken panel", "Glass shattered, cannot be repaired", null)], stayOnSite: true, None)).Succeeded);
        var item = (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.RequestId == request.RequestId)).Id;
        await DiagnoseAsync(ctx, item, RepairMethods.Replacement, ItemCoverages.Chargeable);
        var evidence = await ctx.Db.ServiceEvidence.AsNoTracking().Where(e => e.VisitId == visit).Select(e => e.Id).FirstAsync();
        Assert.True((await ctx.OnSite().RecordDamageAsync(h.TechnicianId, visit, new DamagedDeviceInput(panel.SerialNumber, item, "Shattered glass", "Branch impact", [evidence]), None)).Succeeded);

        var declined = await ctx.OnSite().DeclineAsync(h.TechnicianId, visit, panel.Id, new ReplacementPurchaseDeclineInput(item, "Not this year"), None);

        Assert.True(declined.Succeeded, declined.Message);
        var stored = await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == request.RequestId);
        Assert.Equal((ServiceRequestStatuses.Cancelled, (string?)null), (stored.Status, stored.Outcome));
        Assert.Equal(ItemStatuses.Declined, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == item)).Status);
        Assert.False(VisitStatuses.IsWaitingOnSite(await ctx.Db.ServiceVisits.AsNoTracking().SingleAsync(x => x.Id == visit)));
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync());
    }

    // ================================================================== remaining bypasses (custom lines, re-pricing, partial warranty, device swaps)

    [Fact]
    public async Task A_custom_component_is_a_service_only_so_a_device_can_never_be_typed_as_a_custom_part()
    {
        await using var ctx = Create();
        var (h, requestId, item, term) = await DisasterDecidedAsync(ctx);
        var junctionBox = await CatalogAsync(ctx, "JBX-REPAIR", "JUNCTION_BOX", 1_000_000m);
        TechnicianQuotationLineInput With(string kind, decimal price)
            => new(item, [new QuotationComponentInput(junctionBox.Id, 1)], null, [new CustomComponentInput("Inverter 5 kW", 1, price, kind)]);

        var part = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, new TechnicianQuotationInput([With("PARTS", 20_000_000m)], null, null), None);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, part.ErrorCode);
        Assert.Equal((0, 0m), (await ctx.Db.ServiceQuotations.CountAsync(), (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id)).SupportReserved));

        var labor = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, new TechnicianQuotationInput([With("LABOR", 300_000m)], null, null), None);
        Assert.True(labor.Succeeded, labor.Message);
        var q = Assert.Single(labor.Value!.Quotations);
        Assert.Equal((1_300_000m, 910_000m), (q.TotalAmount, q.DisasterSupportAmount));   // repair material and labor stay supported
    }

    [Fact]
    public async Task Re_pricing_keeps_only_a_device_the_superseded_version_already_carried_and_never_more_support_than_it_had()
    {
        await using var ctx = Create();
        var (h, requestId, item, _) = await DisasterDecidedAsync(ctx);
        var junctionBox = await CatalogAsync(ctx, "JBX-REPAIR", "JUNCTION_BOX", 1_000_000m);
        var panel = await CatalogAsync(ctx, "PNL-NEW", ProductTypes.SolarPanel, 2_000_000m);
        var inverter = await CatalogAsync(ctx, "INV-NEW", ProductTypes.Inverter, 2_000_000m);
        TechnicianQuotationInput Priced(params (Guid, decimal)[] c) => new([Line(item, c)], null, null);
        Assert.True((await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, Priced((junctionBox.Id, 1)), None)).Succeeded);

        // A version issued after this release can never add a device, also once its item is QUOTED.
        Assert.Equal(AfterSalesErrorCodes.ReplacementRequiresPurchase,
            (await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, Priced((junctionBox.Id, 1), (panel.Id, 1)), None)).ErrorCode);

        // Historical: the open version was issued before this release with a panel subsidized like a repair (70 % of 3 M = 2.1 M).
        var open = await ctx.Db.ServiceQuotations.SingleAsync(q => q.Status == QuotationStatuses.Issued);
        open.LinesJson = open.LinesJson.Replace("\"components\":[", $"\"components\":[{{\"productId\":\"{panel.Id}\",\"sku\":\"PNL-NEW\",\"name\":\"Panel\","
            + "\"productType\":\"SOLAR_PANEL\",\"unit\":\"piece\",\"unitPrice\":2000000,\"quantity\":1,\"amount\":2000000,\"kind\":\"PARTS\",\"source\":\"CATALOG\"},");
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        var kept = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, Priced((junctionBox.Id, 1), (panel.Id, 1)), None);
        Assert.True(kept.Succeeded, kept.Message);
        var v = Assert.Single(kept.Value!.Quotations, q => QuotationStatuses.IsOpen(q.Status));
        Assert.Equal((3_000_000m, 2_100_000m), (v.TotalAmount, v.DisasterSupportAmount));   // its historical terms, unchanged
        Assert.Equal(AfterSalesErrorCodes.ReplacementRequiresPurchase,
            (await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, Priced((junctionBox.Id, 1), (panel.Id, 2)), None)).ErrorCode);   // never more units
        Assert.Equal(AfterSalesErrorCodes.ReplacementRequiresPurchase,
            (await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, Priced((junctionBox.Id, 1), (panel.Id, 1), (inverter.Id, 1)), None)).ErrorCode);
    }

    [Fact]
    public async Task A_historical_sales_version_with_parts_is_re_priced_at_most_at_its_parts_amount()
    {
        await using var ctx = Create();
        var (h, requestId, items) = await DecidedAsync(ctx, ItemCoverages.Chargeable);
        await ctx.ClaimQuotationTaskAsync(h, requestId);
        Assert.True((await ctx.Quotations().IssueAsync(h.SalesId, requestId, new IssueQuotationInput([new QuotationLineInput(items[0], null, 0m, 300_000m)], null, null), None)).Succeeded);
        // Issued before this release with 500 000 of parts.
        var open = await ctx.Db.ServiceQuotations.SingleAsync(q => q.Status == QuotationStatuses.Issued);
        open.LinesJson = open.LinesJson.Replace("\"partsAmount\":0", "\"partsAmount\":500000");
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        Task<OperationResult<ServiceRequestView>> Issue(decimal parts)
            => ctx.Quotations().IssueAsync(h.SalesId, requestId, new IssueQuotationInput([new QuotationLineInput(items[0], null, parts, 300_000m)], null, null), None);

        Assert.Equal(AfterSalesErrorCodes.PartsRequireCatalogPricing, (await Issue(600_000m)).ErrorCode);
        Assert.True((await Issue(450_000m)).Succeeded);
    }

    [Fact]
    public async Task A_partial_warranty_that_leaves_the_device_payable_is_bought_through_the_purchase_and_a_free_device_with_payable_labor_stays_quoted()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx, damaged: 2);
        var tech = v.H.TechnicianId;
        await DiagnoseAsync(ctx, v.DamageItems[0], RepairMethods.Replacement, ItemCoverages.InstallationWarranty, remedies: "REPLACEMENT");
        // As the server decided it: the covering installation-workmanship policy lists repair, labor and transport, but not the replacement itself.
        var sold = await ctx.Db.ServiceItems.SingleAsync(i => i.Id == v.DamageItems[0]);
        sold.EligibilityJson = """{"candidates":[{"warrantyType":"INSTALLATION_WORKMANSHIP","result":"ELIGIBLE","remedyScope":["REPAIR","LABOR","TRANSPORT"]}]}""";
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        await DiagnoseAsync(ctx, v.DamageItems[1], RepairMethods.Replacement, ItemCoverages.InstallationWarranty, remedies: "LABOR");
        Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, Damage(v, 0), None)).Succeeded);
        Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, Damage(v, 1), None)).Succeeded);

        var free = await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[1].Id, Agreed(v, 1), None);
        Assert.Equal(AfterSalesErrorCodes.FreeReplacementApplicable, free.ErrorCode);   // the warranty replaces it free: never sold
        var bought = await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[0].Id, Agreed(v, 0), None);
        Assert.True(bought.Succeeded, bought.ErrorCode + " " + bought.Message);
        Assert.Contains(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectId == v.RequestId).Select(e => e.EventType).ToListAsync(),
            e => e == "WARRANTY_LABOR_NOT_APPLIED");
        Assert.Equal(1, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
    }

    [Fact]
    public async Task A_legacy_item_paid_for_labor_cannot_register_a_device_swap_but_a_historical_paid_device_line_still_can()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var request = await ctx.FaultAsync(h, assetId: h.InverterId);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), new DiagnosedItemInput(h.InverterId, "Inverter board", "dead", null));
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.Chargeable));
        await ctx.ClaimQuotationTaskAsync(h, request.RequestId);
        var quotation = await ctx.IssueAsync(h, request.RequestId, new QuotationLineInput(items[0], null, 0, 400_000));
        Assert.True((await ctx.Quotations().AcceptAsync(h.CustomerId, quotation.QuotationId, None)).Succeeded);
        await ctx.PayAsync((await ctx.Quotations().CheckoutAsync(h.CustomerId, quotation.QuotationId, None)).Value!);
        var repair = await ctx.VisitStartedAsync(h, request.RequestId, Later(6));
        Task<OperationResult<TechnicianVisitView>> Report() => ctx.Technician().ReportWorkAsync(h.TechnicianId, repair, "Inverter swapped",
            [new ItemResultInput(items[0], "replaced", null)], [new ReplacementInput(h.InverterId, "Huawei", "SUN2000-5KTL", "HW-INV-NEW", "5 kW")], null, None);

        Assert.Equal(AfterSalesErrorCodes.RepairMethodNotApproved, (await Report()).ErrorCode);
        Assert.Equal(0, await ctx.Db.InstalledAssets.CountAsync(a => a.ReplacesAssetId == h.InverterId));

        // Paid before this release with the device in its parts: the historical sale still completes.
        var paid = await ctx.Db.ServiceQuotations.SingleAsync(q => q.Id == quotation.QuotationId);
        paid.LinesJson = paid.LinesJson.Replace("\"partsAmount\":0", "\"partsAmount\":15000000");
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var reported = await Report();
        Assert.True(reported.Succeeded, reported.Message);
        Assert.Equal(1, await ctx.Db.InstalledAssets.CountAsync(a => a.ReplacesAssetId == h.InverterId));
    }

    // ================================================================== customer device view

    [Fact]
    public async Task The_customer_device_view_shows_an_on_site_replacement_purchase_with_the_device_condition_serial_and_warranty()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx);
        var panel = v.Panels[0];
        Assert.True((await ctx.OnSite().RecordDamageAsync(v.H.TechnicianId, v.VisitId, Damage(v), None)).Succeeded);
        Assert.True((await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, panel.Id, Agreed(v), None)).Succeeded);

        var warranty = await ctx.Customer().GetWarrantyAsync(v.H.CustomerId, v.H.ProjectId, None);

        Assert.True(warranty.Succeeded, warranty.Message);
        var row = Assert.Single(warranty.Value!.Assets, a => a.AssetId == panel.Id);
        var purchase = Assert.IsType<AssetReplacementPurchaseView>(row.ReplacementPurchase);
        Assert.Equal((ReplacementPurchaseOrigins.OnSite, true, v.RequestId, (Guid?)null, (Guid?)v.DamageItems[0]),
            (purchase.Origin, purchase.IsOpen, purchase.OriginServiceRequestId, purchase.OriginPickupItemId, purchase.OriginServiceItemId));
        Assert.Equal((panel.SerialNumber, InstalledAssetStatuses.Active, (Guid?)null), (row.SerialNumber, row.Status, row.ReplacedByAssetId));
        Assert.NotNull(row.NonOperationalSince);
        Assert.Equal(panel.WarrantyEndsAt is null, row.WarrantyEndsAt is null);
        Assert.All(warranty.Value.Assets.Where(a => a.AssetId != panel.Id), a => Assert.Null(a.ReplacementPurchase));
    }

    // ================================================================== disclosures

    [Fact]
    public void New_contracts_with_disaster_protection_state_that_new_replacement_equipment_is_never_subsidized()
    {
        var split = new InstallmentSplit(57_000_000m, 30m, 17_100_000m, 39_900_000m);
        var disaster = new ContractServicePackage
        {
            Id = Guid.NewGuid(), Kind = ServicePackageKindNames.DisasterProtection, PackageName = "Bảo vệ thiên tai", PricingUnit = "PER_PANEL",
            UnitPrice = 700_000m, Quantity = 10, TotalAmount = 7_000_000m, DurationMonths = 12,
        };

        var terms = ContractTemplate.Terms(split, 50_000_000m, [disaster], null);
        Assert.Contains(DisasterProtectionDisclosure.Text, terms);
        Assert.True(ContractTemplate.IsCurrent(terms));
        Assert.DoesNotContain(DisasterProtectionDisclosure.Text, ContractTemplate.Terms(new InstallmentSplit(20_000_000m, 30m, 6_000_000m, 14_000_000m), 20_000_000m, [], null));
        Assert.Contains(DisasterProtectionDisclosure.Text, PaymentPlanCalculator.PackageClauses(50_000_000m, [disaster], split));
        Assert.Equal("Gói bảo vệ thiên tai hỗ trợ chi phí sửa chữa thiết bị bị hư hỏng do thiên tai trong phạm vi quyền lợi đã đăng ký. "
                     + "Gói không hỗ trợ chi phí mua thiết bị mới để thay thế.", DisasterProtectionDisclosure.Text);
    }

    [Fact]
    public void The_disclosure_is_appended_once_to_disaster_descriptions_only_and_is_never_cut()
    {
        const string disaster = ServicePackageKinds.DisasterProtection;
        Assert.Equal(DisasterProtectionDisclosure.Text, DisasterProtectionTerms.WithDisclosure(disaster, null));
        Assert.Equal("Hỗ trợ 50% chi phí sửa chữa. " + DisasterProtectionDisclosure.Text, DisasterProtectionTerms.WithDisclosure(disaster, " Hỗ trợ 50% chi phí sửa chữa. "));
        var once = DisasterProtectionTerms.WithDisclosure(disaster, "Hỗ trợ sửa chữa.");
        Assert.Equal(once, DisasterProtectionTerms.WithDisclosure(disaster, once));
        Assert.Equal("Two visits a year", DisasterProtectionTerms.WithDisclosure(ServicePackageKinds.Maintenance, "Two visits a year"));
        var limited = DisasterProtectionTerms.WithDisclosure(disaster, new string('a', 2000))!;
        Assert.Equal(2000, limited.Length);
        Assert.EndsWith(DisasterProtectionDisclosure.Text, limited);
    }

    [Fact]
    public async Task Disaster_package_descriptions_carry_the_disclosure_when_saved_and_shown()
    {
        await using var ctx = Create();
        var admin = (await ctx.HandedOverAsync()).AdminId;
        var created = await ctx.PackageAsync(admin, ServicePackageKinds.DisasterProtection);
        Assert.Equal("Disaster support " + DisasterProtectionDisclosure.Text, created.Description);

        // A row saved before this version (no disclosure) is shown with it; the stored text itself is untouched.
        var legacy = await ctx.Db.ServicePackages.SingleAsync(p => p.Id == created.Id);
        legacy.Description = "Hỗ trợ 50% chi phí sửa chữa đủ điều kiện";
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var shown = Assert.Single(await ctx.Packages().ListPackagesAsync(ServicePackageKinds.DisasterProtection, false, None), p => p.PackageId == created.Id);
        Assert.Equal("Hỗ trợ 50% chi phí sửa chữa đủ điều kiện " + DisasterProtectionDisclosure.Text, shown.Description);
        Assert.Equal("Hỗ trợ 50% chi phí sửa chữa đủ điều kiện", (await ctx.Db.ServicePackages.AsNoTracking().SingleAsync(p => p.Id == created.Id)).Description);
    }
}
