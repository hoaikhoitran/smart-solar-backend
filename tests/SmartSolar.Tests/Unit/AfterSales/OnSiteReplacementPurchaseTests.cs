using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.OnSiteSurveys;
using SmartSolar.Modules.Payments;
using SmartSolar.Modules.PreSurvey.Entities;
using SmartSolar.Modules.Quotations;
using SmartSolar.Modules.Scheduling.Constants;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// On-site damaged device and replacement purchase (2026-12-18): during the technician's own started visit — or after the inspection was reported and closed
/// (2026-12-21, stayOnSite = false) — a damaged serialised device is recorded (condition, cause, visit photos; it stays ACTIVE), and — only when replacement is
/// necessary and no warranty or partial warranty applies (disaster protection never subsidizes it) — the customer may buy a new device: a REPLACEMENT_PURCHASE
/// survey request (Flow 2, new contract) without any pickup, COMPLETED at once with the original installation's survey reused (2026-12-21: no survey appointment).
/// The original becomes REPLACED only when the new installation is accepted. Handler + SQLite (the PostgreSQL guarantees are in PostgresOnSiteReplacementPurchaseTests).
/// Data is SYNTHETIC.
/// </summary>
public sealed class OnSiteReplacementPurchaseTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    internal sealed record Visit(HandedOver H, Guid RequestId, Guid VisitId, IReadOnlyList<Guid> WorkItems, IReadOnlyList<InstalledAsset> Panels,
        IReadOnlyList<Guid> DamageItems, Guid EvidenceId);

    /// <summary>
    /// A paid one-time maintenance whose visit is started (day 12); the technician finds <paramref name="damaged"/> panels damaged and adds a supplementary item
    /// for each (the existing endpoint). The structured diagnosis is then set as the item diagnosis records it: classified, REPLACEMENT, decided CHARGEABLE
    /// (e.g. impact damage outside every warranty) unless <paramref name="coverage"/> says otherwise.
    /// </summary>
    internal static async Task<Visit> MaintenanceVisitAsync(AfterSalesTestContext ctx, int damaged = 1, string coverage = ItemCoverages.Chargeable)
    {
        var m = await OneTimeMaintenanceTests.InspectedAsync(ctx);
        var q = await OneTimeMaintenanceTests.PricedAsync(ctx, m);
        Assert.True((await ctx.Quotations().RecordOnSiteDecisionAsync(m.H.TechnicianId, q.QuotationId, ServiceOnSiteDecisions.Agreed, null, None)).Succeeded);
        await ctx.PayAsync((await ctx.Quotations().CheckoutAsync(m.H.CustomerId, q.QuotationId, None)).Value!);
        var visit = await ctx.VisitStartedAsync(m.H, m.RequestId, ctx.Clock.GetUtcNow().AddDays(2));
        var panels = (await OffSiteRepairTests.DevicesAsync(ctx, m.H)).Where(a => a.AssetType == AssetTypes.Panel).Take(damaged).ToList();
        var items = new List<Guid>();
        foreach (var panel in panels)
        {
            var added = await ctx.Technician().AddSupplementaryItemAsync(m.H.TechnicianId, visit,
                new DiagnosedItemInput(panel.Id, $"Broken panel {panel.SerialNumber}", "Front glass shattered, cells cracked", null), None);
            Assert.True(added.Succeeded, added.Message);
            var item = await ctx.Db.ServiceItems.AsNoTracking().Where(i => i.AssetId == panel.Id && i.IsSupplementary).SingleAsync();
            await DiagnoseAsync(ctx, item.Id, RepairMethods.Replacement, coverage);
            items.Add(item.Id);
        }
        var evidence = await ctx.Db.ServiceEvidence.AsNoTracking().Where(e => e.VisitId == visit).Select(e => e.Id).FirstAsync();
        return new Visit(m.H, m.RequestId, visit, m.Items, panels, items, evidence);
    }

    internal static async Task DiagnoseAsync(AfterSalesTestContext ctx, Guid itemId, string? method, string coverage,
        string state = DiagnosisStates.Classified, string? remedies = null)
    {
        var fault = await ctx.Db.DiagnosticFaults.SingleOrDefaultAsync(f => f.Code == "PNL-GLASS");
        if (fault is null)
        {
            fault = new SmartSolar.Modules.Warranty.DiagnosticFault
            {
                Id = Guid.NewGuid(), Code = "PNL-GLASS", Name = "Broken front glass", AppliesTo = AssetTypes.Panel, IsActive = true,
                CreatedByUserId = (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == itemId)).ReportedByUserId,
                CreatedAt = ctx.Clock.GetUtcNow(), UpdatedAt = ctx.Clock.GetUtcNow(),
            };
            ctx.Db.DiagnosticFaults.Add(fault);
        }
        var item = await ctx.Db.ServiceItems.SingleAsync(i => i.Id == itemId);
        var classified = state == DiagnosisStates.Classified;
        (item.DiagnosisState, item.FaultId, item.FaultCode, item.ObservedCondition, item.RepairMethod, item.Coverage, item.ChargeableRemedies) =
            (state, classified ? fault.Id : null, classified ? fault.Code : null, "Front glass shattered", method, coverage, remedies);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
    }

    internal static DamagedDeviceInput Damage(Visit v, int index = 0, string? serial = null, Guid? evidence = null)
        => new(serial ?? v.Panels[index].SerialNumber, v.DamageItems[index], "Front glass shattered across the whole panel",
            "Hit by a falling branch during cleaning access", [evidence ?? v.EvidenceId]);

    /// <summary>The customer agreed; from the diagnosis the replacement needs no structural, electrical or configuration change (<c>changesRequired: []</c>).</summary>
    internal static OnSiteReplacementPurchaseInput Agreed(Visit v, int index = 0) => new(v.DamageItems[index], true, "Customer agreed to buy a new panel", []);

    /// <summary>The completed survey report of the original installation (the one a purchase reuses).</summary>
    internal static async Task<OnSiteSurveyReport> OriginalReportAsync(AfterSalesTestContext ctx, Guid projectId)
    {
        var request = await ctx.Db.InstallationProjects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.SurveyRequestId).SingleAsync();
        return await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == request);
    }

    private static async Task<InstalledAsset> AssetAsync(AfterSalesTestContext ctx, Guid id) => await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == id);

    // ================================================================== normal flow

    [Fact]
    public async Task A_damaged_panel_found_during_maintenance_opens_a_replacement_purchase_without_any_pickup()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx);
        var panel = v.Panels[0];
        var contractBefore = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == v.H.ContractId);
        var handlers = ctx.OnSite();

        // Recorded by its serial (case-insensitive) with condition, cause and a photo of this visit: non-operational, still ACTIVE.
        var recorded = await handlers.RecordDamageAsync(v.H.TechnicianId, v.VisitId, Damage(v, serial: panel.SerialNumber!.ToLowerInvariant()), None);
        Assert.True(recorded.Succeeded, recorded.ErrorCode + " " + recorded.Message);
        Assert.Equal((InstalledAssetStatuses.Active, DamagedDeviceActions.OfferReplacementPurchase, (string?)null),
            (recorded.Value!.Status, recorded.Value.NextAction, recorded.Value.PurchaseBlockerCode));
        var stored = await AssetAsync(ctx, panel.Id);
        Assert.NotNull(stored.NonOperationalSince);
        Assert.Contains("Front glass shattered", stored.NonOperationalReason);
        Assert.Contains("falling branch", stored.NonOperationalReason);
        Assert.Contains(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectId == panel.Id).Select(e => e.EventType).ToListAsync(), t => t == "ASSET_DAMAGE_RECORDED");

        // The customer agrees: Flow 2 starts at once — the purchase's survey request is COMPLETED with the original installation's survey reused; no survey
        // booking, no appointment, no new site survey (2026-12-21).
        var started = await handlers.StartAsync(v.H.TechnicianId, v.VisitId, panel.Id, Agreed(v), None);
        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        var view = started.Value!;
        Assert.True(view.Created);
        Assert.Equal((v.RequestId, v.DamageItems[0], panel.Id, panel.SerialNumber, v.H.ContractId),
            (view.OriginServiceRequestId, view.OriginServiceItemId, view.OriginalAssetId, view.OriginalSerialNumber, view.OriginalContractId));
        var survey = await ctx.Db.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == view.SurveyRequestId);
        Assert.Equal((SurveyRequestSources.ReplacementPurchase, v.RequestId, (Guid?)panel.Id, (Guid?)v.DamageItems[0], (Guid?)null),
            (survey.Source, survey.OriginServiceRequestId, survey.OriginAssetId, survey.OriginServiceItemId, survey.OriginPickupItemId));
        Assert.Equal((SmartSolar.Modules.PreSurvey.Enums.SurveyRequestStatus.Completed, (DateTimeOffset?)null, (DateTimeOffset?)null),
            (survey.Status, survey.AssignedAt, survey.ScheduledAt));
        Assert.Null(view.AppointmentId);
        Assert.Equal("Completed", view.SurveyRequestStatus);
        Assert.False(await ctx.Db.TechnicianAppointments.AnyAsync(a => a.SurveyRequestId == survey.Id));
        var reused = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == survey.Id);
        var original = await OriginalReportAsync(ctx, v.H.ProjectId);
        Assert.Equal((view.SurveyReportId, (Guid?)null, (Guid?)original.Id, (int?)original.Version, OnSiteSurveyStatuses.Completed),
            (reused.Id, reused.AppointmentId, reused.ReusedFromReportId, reused.ReusedFromVersion, reused.Status));

        // No pickup, no new fault request; the item leaves the after-sales flow (never repaired, never sold twice); the original stays ACTIVE and its contract unchanged.
        Assert.Equal(0, await ctx.Db.EquipmentPickupReceipts.CountAsync());
        Assert.Equal(1, await ctx.Db.ServiceRequests.CountAsync());
        Assert.Equal(ItemStatuses.Declined, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == v.DamageItems[0])).Status);
        stored = await AssetAsync(ctx, panel.Id);
        Assert.Equal((InstalledAssetStatuses.Active, panel.WarrantyMonths, panel.WarrantyStartsAt), (stored.Status, stored.WarrantyMonths, stored.WarrantyStartsAt));
        Assert.NotNull(stored.NonOperationalSince);
        var contractAfter = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == v.H.ContractId);
        Assert.Equal((contractBefore.Status, contractBefore.TotalAmount), (contractAfter.Status, contractAfter.TotalAmount));
        Assert.Contains(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == v.H.CustomerId).Select(n => n.Type).ToListAsync(),
            t => t == "REPLACEMENT_PURCHASE_OPENED");
        Assert.Contains(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectId == v.RequestId).Select(e => e.EventType).ToListAsync(),
            t => t == "REPLACEMENT_PURCHASE_STARTED");

        // Idempotent: the same open purchase is returned; the device view points to it.
        var again = await handlers.StartAsync(v.H.TechnicianId, v.VisitId, panel.Id, Agreed(v), None);
        Assert.True(again.Succeeded, again.Message);
        Assert.Equal((false, view.SurveyRequestId), (again.Value!.Created, again.Value.SurveyRequestId));
        Assert.Equal(1, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
        var device = Assert.Single((await handlers.ListAsync(v.H.TechnicianId, v.VisitId, None)).Value!);
        Assert.Equal((DamagedDeviceActions.ContinuePurchase, (Guid?)view.SurveyRequestId, (Guid?)null),
            (device.NextAction, device.ReplacementPurchase?.SurveyRequestId, device.ReplacementPurchase?.PickupItemId));

        // Truthful maintenance completion: the maintenance work is reported done; the device bought separately does not block nor count as repaired.
        Assert.True((await ctx.Technician().ReportWorkAsync(v.H.TechnicianId, v.VisitId, "Cleaned and checked; broken panel to be replaced by a purchase",
            v.WorkItems.Select(i => new ItemResultInput(i, "done", null)).ToList(), [], null, None)).Succeeded);
        Assert.Equal(ServiceRequestStatuses.PendingCustomerAcceptance, (await ctx.Manager().GetAsync(v.RequestId, None)).Value!.Status);
        Assert.NotNull((await AssetAsync(ctx, panel.Id)).NonOperationalSince);   // still damaged: nothing repaired it
    }

    [Fact]
    public async Task The_purchase_continues_through_flow_2_and_the_original_is_replaced_only_when_the_new_installation_is_accepted()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx);
        var panel = v.Panels[0];
        var tech = v.H.TechnicianId;
        var contractBefore = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == v.H.ContractId);
        Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, Damage(v), None)).Succeeded);
        var purchase = (await ctx.OnSite().StartAsync(tech, v.VisitId, panel.Id, Agreed(v), None)).Value!;
        Assert.True((await ctx.Technician().ReportWorkAsync(tech, v.VisitId, "Maintenance done",
            v.WorkItems.Select(i => new ItemResultInput(i, "done", null)).ToList(), [], null, None)).Succeeded);
        var flow = ctx.Installation;

        // Flow 2 on the purchase: its survey was reused when it opened (2026-12-21), so the technician cart opens at once, then AGREED (new 30/70
        // contract), signatures, deposit.
        Assert.Null(purchase.AppointmentId);
        var catalog = await AutomaticQuotationFixture.SeedCatalogAsync(flow);
        var cart = (await flow.Quotations().CreateCartAsync(tech, purchase.SurveyRequestId, "Replacement panel", None)).Value!;
        foreach (var (product, quantity) in new[] { (catalog.Panel.Id, 1m), (catalog.Labor.Id, 1m) })
        {
            var added = await flow.Quotations().AddCartLineAsync(tech, cart.QuotationId, cart.Revision, product, quantity, None);
            Assert.True(added.Succeeded, added.Message);
            cart = added.Value!;
        }
        // Only the new device and its installation: no service package is bundled with a replacement purchase (nothing of the original contract either).
        Assert.Equal(QuotationErrorCodes.ServicePackageIncompatible, (await flow.Quotations().SetCartServicePackageAsync(tech, cart.QuotationId,
            QuotationPackageRules.DisasterProtection, Guid.NewGuid(), cart.Revision, None)).ErrorCode);
        Assert.Equal(new Guid?[] { catalog.Panel.Id, catalog.Labor.Id }, cart.Lines.Select(l => l.ProductId));
        var issued = await flow.Quotations().IssueCartAsync(tech, cart.QuotationId, cart.Revision, None);
        Assert.True(issued.Succeeded, issued.Message);
        var agreed = await flow.QuotationsWithPaymentPlan().RecordOnSiteDecisionAsync(tech, cart.QuotationId,
            new OnSiteDecisionInput(OnSiteDecisions.Agreed, issued.Value!.Revision, "Agreed to buy the replacement"), None);
        Assert.True(agreed.Succeeded, agreed.Message);
        var contractId = agreed.Value!.ContractId!.Value;
        Assert.NotEqual(v.H.ContractId, contractId);   // a new, independent contract
        await ContractSigningFlow.SignedAsync(flow, tech, v.H.CustomerId, v.H.ManagerId, contractId);
        // Its signed text and PDF state one contract total (2026-12-19), split 30/70; no separate supply-and-installation row, no package clause.
        var purchaseContract = await flow.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        var signed = await ContractRefinementTests.FinalModelAsync(flow, contractId);
        Assert.Equal(purchaseContract.Terms, signed.Content.Terms);
        Assert.True(ContractTemplate.HasConsolidatedPricing(signed.Content.Terms));
        Assert.DoesNotContain("3.3.", signed.Content.Terms);
        Assert.Equal(purchaseContract.TotalAmount, signed.Content.PaymentObligations.Sum(o => o.Amount));
        Assert.Equal(PaymentPlanCalculator.Split(purchaseContract.TotalAmount)!.Deposit, signed.Content.PaymentObligations[0].Amount);
        // The signed survey facts say they were reused from the original survey, never a new measurement (article 2 of the PDF states it).
        Assert.Equal(SmartSolar.Modules.OnSiteSurveys.TechnicalDataSources.ReusedOriginalSurvey, signed.Content.TechnicalSurvey!.Source);
        var pdf = ContractRefinementTests.PdfText(signed);
        Assert.Contains("Cơ sở số liệu khảo sát", pdf);
        Assert.Contains("không khảo sát", pdf);
        Assert.DoesNotContain("xác nhận tại chỗ", pdf);
        var totals = ContractRefinementTests.TotalRows(signed);
        Assert.Equal(("TỔNG GIÁ TRỊ HỢP ĐỒNG", $"{ContractTemplate.Money(purchaseContract.TotalAmount)}"), totals[^1]);
        Assert.DoesNotContain(totals, r => r.Label == "Giá trị cung cấp và lắp đặt");
        var deposit = await flow.InstallmentPayments().StartAsync(InstallmentPayer.Technician, tech, contractId, 1, "CASH", None);
        Assert.True(deposit.Succeeded, deposit.ErrorCode + " " + deposit.Message);
        Assert.True((await flow.InstallmentPayments().ConfirmCashAsync(tech, contractId, 1, deposit.Value!.Current!.PaymentAttemptId,
            new TechnicianCashConfirmation(deposit.Value.Amount, $"PT-RP-{Guid.NewGuid():N}"[..30], null), None)).Succeeded);

        // Installation of the new panel under the new contract.
        var local = ctx.Clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7));
        var day = DateOnly.FromDateTime(local.Date).AddDays(3);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) day = day.AddDays(1);
        var start = SchedulingTestContext.At(8, 0, day);
        var planned = await flow.Schedules().ProposeAsync(tech, false, contractId, InstallationScheduleTests.Plan(start, SchedulingTestContext.At(12, 0, day), "Agreed on site"), None);
        Assert.True(planned.Succeeded, planned.ErrorCode + " " + planned.Message);
        var projectId = (await flow.Schedules().GetForCustomerAsync(v.H.CustomerId, contractId, None)).Value!.Single().ProjectId!.Value;
        Assert.Equal(purchase.SurveyRequestId, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).SurveyRequestId);
        await InstallationTests.SatisfyPrerequisitesAsync(flow, projectId, v.H.ManagerId);
        ctx.Clock.Now = start.AddMinutes(30).ToUniversalTime();
        Assert.True((await flow.Installations().StartProjectAsync(tech, projectId, None)).Succeeded);
        await InstallationTests.AddCompletionEvidenceAsync(flow, projectId, tech);
        Assert.True((await InstallationTests.RegisterPanelAndInverterAsync(flow, projectId, tech, "R")).Succeeded);
        Assert.True((await flow.Installations().ReportCompletionAsync(tech, projectId, "Replacement panel installed", null, None)).Succeeded);
        Assert.Equal(InstalledAssetStatuses.Active, (await AssetAsync(ctx, panel.Id)).Status);   // not replaced before the acceptance

        var revision = (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Revision;
        var accepted = await flow.Installations().DecideAcceptanceAsync(v.H.CustomerId, projectId,
            new CustomerAcceptanceInput(CustomerAcceptanceDecisions.Accept, null, null, revision), None);
        Assert.True(accepted.Succeeded, accepted.Message);

        // The original is REPLACED (history kept: serial, warranty, damaged condition); the new panel belongs to the new contract with its own warranty.
        var original = await AssetAsync(ctx, panel.Id);
        Assert.Equal((InstalledAssetStatuses.Replaced, panel.SerialNumber, panel.WarrantyMonths, panel.WarrantyStartsAt),
            (original.Status, original.SerialNumber, original.WarrantyMonths, original.WarrantyStartsAt));
        Assert.NotNull(original.NonOperationalSince);
        var replaced = await ctx.Db.AfterSalesEvents.AsNoTracking().SingleAsync(e => e.SubjectId == panel.Id && e.EventType == "REPLACED_BY_PURCHASE");
        Assert.Contains(contractId.ToString(), replaced.Detail);
        var newPanel = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ProjectId == projectId && a.AssetType == AssetTypes.Panel);
        Assert.Equal(InstalledAssetStatuses.Active, newPanel.Status);
        Assert.Null(newPanel.ReplacesAssetId);   // a sale, not a warranty swap: nothing is transferred from the original
        Assert.Contains(newPanel.SerialNumber!, replaced.Detail);
        Assert.Equal(v.H.ProjectId, original.ProjectId);   // the original contract's installation keeps it as history

        // 70% balance of the new contract after the acceptance, through the existing installment payment.
        var balance = await flow.InstallmentPayments().StartAsync(InstallmentPayer.Technician, tech, contractId, 2, "CASH", None);
        Assert.True(balance.Succeeded, balance.ErrorCode + " " + balance.Message);
        Assert.Equal(PaymentPlanCalculator.Split(purchaseContract.TotalAmount)!.Balance, balance.Value!.Amount);
        Assert.True((await flow.InstallmentPayments().ConfirmCashAsync(tech, contractId, 2, balance.Value.Current!.PaymentAttemptId,
            new TechnicianCashConfirmation(balance.Value.Amount, $"PT-RB-{Guid.NewGuid():N}"[..30], null), None)).Succeeded);
        Assert.Equal(ContractStatuses.Paid, (await flow.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).Status);
        var originalContract = await flow.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == v.H.ContractId);
        Assert.Equal((contractBefore.Status, contractBefore.TotalAmount), (originalContract.Status, originalContract.TotalAmount));   // never touched by the purchase
    }

    // ================================================================== decline / guards

    [Fact]
    public async Task A_declined_offer_is_audited_keeps_the_device_damaged_and_closes_the_item_unrepaired()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx);
        var panel = v.Panels[0];
        Assert.True((await ctx.OnSite().RecordDamageAsync(v.H.TechnicianId, v.VisitId, Damage(v), None)).Succeeded);

        Assert.Equal(AfterSalesErrorCodes.ReasonRequired, (await ctx.OnSite().DeclineAsync(v.H.TechnicianId, v.VisitId, panel.Id,
            new ReplacementPurchaseDeclineInput(v.DamageItems[0], " "), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, panel.Id,
            new OnSiteReplacementPurchaseInput(v.DamageItems[0], false, null), None)).ErrorCode);   // never opened without the customer's agreement
        var declined = await ctx.OnSite().DeclineAsync(v.H.TechnicianId, v.VisitId, panel.Id, new ReplacementPurchaseDeclineInput(v.DamageItems[0], "Too expensive this month"), None);
        Assert.True(declined.Succeeded, declined.Message);

        Assert.Equal((InstalledAssetStatuses.Active, DamagedDeviceActions.OfferReplacementPurchase), (declined.Value!.Status, declined.Value.NextAction));
        Assert.NotNull((await AssetAsync(ctx, panel.Id)).NonOperationalSince);   // a refusal never restores the working condition
        // 2026-12-18: a paid replacement is never quoted in the after-sales request, so the refused item is closed DECLINED (nothing charged, not repaired).
        var refused = await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == v.DamageItems[0]);
        Assert.Equal(ItemStatuses.Declined, refused.Status);
        Assert.Contains("Too expensive this month", refused.WorkResult);
        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
        Assert.Contains(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectId == panel.Id).Select(e => e.Detail).ToListAsync(),
            d => d != null && d.Contains("Too expensive this month"));
        // The offer can still be accepted later.
        Assert.True((await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, panel.Id, Agreed(v), None)).Succeeded);
    }

    [Fact]
    public async Task Repairable_warranty_covered_or_undecided_devices_are_never_sold()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx);
        var (panel, item, tech) = (v.Panels[0], v.DamageItems[0], v.H.TechnicianId);
        async Task<string?> StartCode() => (await ctx.OnSite().StartAsync(tech, v.VisitId, panel.Id, Agreed(v), None)).ErrorCode;

        Assert.Equal(AfterSalesErrorCodes.DamageNotRecorded, await StartCode());
        Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, Damage(v), None)).Succeeded);

        await DiagnoseAsync(ctx, item, RepairMethods.OnSite, ItemCoverages.Chargeable);
        Assert.Equal(AfterSalesErrorCodes.RepairPossible, await StartCode());
        await DiagnoseAsync(ctx, item, RepairMethods.Replacement, ItemCoverages.Chargeable, DiagnosisStates.Unresolved);
        Assert.Equal(AfterSalesErrorCodes.DiagnosisUnresolved, await StartCode());
        await DiagnoseAsync(ctx, item, RepairMethods.Replacement, ItemCoverages.Pending);
        Assert.Equal(AfterSalesErrorCodes.EntitlementUnresolved, await StartCode());
        await DiagnoseAsync(ctx, item, RepairMethods.Replacement, ItemCoverages.InstallationWarranty);
        Assert.Equal(AfterSalesErrorCodes.FreeReplacementApplicable, await StartCode());
        await DiagnoseAsync(ctx, item, RepairMethods.Replacement, ItemCoverages.WarrantyExtension);
        Assert.Equal(AfterSalesErrorCodes.FreeReplacementApplicable, await StartCode());
        await DiagnoseAsync(ctx, item, RepairMethods.Replacement, ItemCoverages.InstallationWarranty, remedies: "LABOR");   // partial warranty: free device, labor payable
        Assert.Equal(AfterSalesErrorCodes.FreeReplacementApplicable, await StartCode());

        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
        Assert.Equal(ItemStatuses.Open, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == item)).Status);
        var device = Assert.Single((await ctx.OnSite().ListAsync(tech, v.VisitId, None)).Value!);
        Assert.Equal((DamagedDeviceActions.FreeReplacement, AfterSalesErrorCodes.FreeReplacementApplicable), (device.NextAction, device.PurchaseBlockerCode));
    }

    [Fact]
    public async Task A_device_diagnosed_through_the_real_entitlement_inside_its_warranty_period_is_not_sold_while_its_entitlement_is_undecided()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx);
        var panel = (await OffSiteRepairTests.DevicesAsync(ctx, v.H)).Where(a => a.AssetType == AssetTypes.Panel).Skip(1).First();
        // The registered fault code and REPLACEMENT method through the existing supplementary-item endpoint: the automatic entitlement runs (day 12 of the
        // installation warranty) and nothing is set by hand.
        var technician = new TechnicianServiceHandlers(ctx.Data(), ctx.Installation.Files(), ctx.Installation.Scheduling.Calendar, ctx.Clock, ctx.Diagnosis());   // as production wires it
        var added = await technician.AddSupplementaryItemAsync(v.H.TechnicianId, v.VisitId, new DiagnosedItemInput(panel.Id, "Broken panel", "Glass shattered",
            null, FaultCode: "pnl-glass", ObservedCondition: "Front glass shattered", Cause: "Unknown", RepairMethod: RepairMethods.Replacement), None);
        Assert.True(added.Succeeded, added.ErrorCode + " " + added.Message);
        var item = await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.AssetId == panel.Id);
        Assert.Equal((DiagnosisStates.Classified, RepairMethods.Replacement), (item.DiagnosisState, item.RepairMethod));
        Assert.Equal(ItemCoverages.Pending, item.Coverage);   // the code is not in the contract's warranty snapshot: the entitlement waits for review
        Assert.True((await ctx.OnSite().RecordDamageAsync(v.H.TechnicianId, v.VisitId,
            new DamagedDeviceInput(panel.SerialNumber, item.Id, "Front glass shattered", "Unknown", [v.EvidenceId]), None)).Succeeded);

        var refused = await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, panel.Id, new OnSiteReplacementPurchaseInput(item.Id, true, null, []), None);

        Assert.False(refused.Succeeded);
        Assert.Equal(AfterSalesErrorCodes.EntitlementUnresolved, refused.ErrorCode);
        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
        Assert.Equal(ItemStatuses.Open, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == item.Id)).Status);
    }

    [Fact]
    public async Task Recording_validates_the_serial_the_item_and_the_visit_photos_and_only_the_assigned_technician_acts()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx);
        var tech = v.H.TechnicianId;
        var handlers = ctx.OnSite();
        var inverter = (await OffSiteRepairTests.DevicesAsync(ctx, v.H)).Single(a => a.AssetType == AssetTypes.Inverter);

        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await handlers.RecordDamageAsync(tech, v.VisitId, new DamagedDeviceInput(null, null, null, null, []), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.AssetNotFound, (await handlers.RecordDamageAsync(tech, v.VisitId, Damage(v, serial: "UNKNOWN-SERIAL-1"), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ItemNotFound, (await handlers.RecordDamageAsync(tech, v.VisitId, Damage(v, serial: inverter.SerialNumber), None)).ErrorCode);
        var foreignPhoto = await ctx.Installation.VerifiedFileAsync(tech, FilePurposes.ServiceEvidence);   // a file, not a photo of this visit
        Assert.Equal(AfterSalesErrorCodes.EvidenceNotFound, (await handlers.RecordDamageAsync(tech, v.VisitId, Damage(v, evidence: foreignPhoto), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.AssetNotFound, (await handlers.StartAsync(tech, v.VisitId, Guid.NewGuid(), Agreed(v), None)).ErrorCode);

        var other = await ctx.Installation.Scheduling.SeedTechnicianAsync("Other technician", SchedulingTestContext.BinhTan);
        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await handlers.ListAsync(other.Id, v.VisitId, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await handlers.RecordDamageAsync(other.Id, v.VisitId, Damage(v), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await handlers.StartAsync(other.Id, v.VisitId, v.Panels[0].Id, Agreed(v), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await handlers.DeclineAsync(other.Id, v.VisitId, v.Panels[0].Id,
            new ReplacementPurchaseDeclineInput(v.DamageItems[0], "no"), None)).ErrorCode);

        Assert.Null((await AssetAsync(ctx, v.Panels[0].Id)).NonOperationalSince);   // nothing was recorded by a refused call
        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
    }

    [Fact]
    public async Task Several_damaged_devices_get_their_own_purchases_each_reusing_the_original_survey_without_any_appointment()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx, damaged: 2);
        var tech = v.H.TechnicianId;
        var views = new List<OnSiteReplacementPurchaseView>();
        for (var i = 0; i < 2; i++)
        {
            Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, Damage(v, i), None)).Succeeded);
            var started = await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[i].Id, Agreed(v, i), None);
            Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
            views.Add(started.Value!);
        }

        Assert.NotEqual(views[0].SurveyRequestId, views[1].SurveyRequestId);
        var surveys = await ctx.Db.SurveyRequests.AsNoTracking().Where(s => s.Source == SurveyRequestSources.ReplacementPurchase).ToListAsync();
        Assert.Equal(v.Panels.Select(p => (Guid?)p.Id).Order(), surveys.Select(s => s.OriginAssetId).Order());
        // No calendar hold: neither purchase books the technician; each has its own report reusing the same original survey (provenance kept).
        Assert.All(views, x => Assert.Null(x.AppointmentId));
        Assert.False(await ctx.Db.TechnicianAppointments.AnyAsync(a => surveys.Select(s => (Guid?)s.Id).Contains(a.SurveyRequestId)));
        var original = await OriginalReportAsync(ctx, v.H.ProjectId);
        var reports = await ctx.Db.OnSiteSurveyReports.AsNoTracking().Where(r => views.Select(x => x.SurveyRequestId).Contains(r.SurveyRequestId)).ToListAsync();
        Assert.Equal(2, reports.Count);
        Assert.All(reports, r => Assert.Equal(((Guid?)original.Id, (Guid?)null, OnSiteSurveyStatuses.Completed), (r.ReusedFromReportId, r.AppointmentId, r.Status)));
        Assert.Equal(2, (await ctx.OnSite().ListAsync(tech, v.VisitId, None)).Value!.Count(d => d.NextAction == DamagedDeviceActions.ContinuePurchase));
    }

    [Fact]
    public async Task One_open_purchase_per_device_is_enforced_by_the_database_whatever_its_origin()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx);
        Assert.True((await ctx.OnSite().RecordDamageAsync(v.H.TechnicianId, v.VisitId, Damage(v), None)).Succeeded);
        var opened = (await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, v.Panels[0].Id, Agreed(v), None)).Value!;
        var existing = await ctx.Db.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == opened.SurveyRequestId);

        // A second open purchase of the same device (as the off-site flow would write it) is refused by the unique index.
        ctx.Db.SurveyRequests.Add(new SurveyRequest
        {
            Id = Guid.NewGuid(), PropertySiteId = existing.PropertySiteId, Source = SurveyRequestSources.ReplacementPurchase, Status = existing.Status,
            SubmittedAt = existing.SubmittedAt, OriginServiceRequestId = v.RequestId, OriginAssetId = v.Panels[0].Id,
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => ctx.Db.SaveChangesAsync());
        ctx.Db.ChangeTracker.Clear();

        // Once the first is closed (withdrawn), a new one may be opened.
        var closed = await ctx.Db.SurveyRequests.SingleAsync(s => s.Id == opened.SurveyRequestId);
        closed.Status = SmartSolar.Modules.PreSurvey.Enums.SurveyRequestStatus.Cancelled;
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var item = await ctx.Db.ServiceItems.SingleAsync(i => i.Id == v.DamageItems[0]);
        item.Status = ItemStatuses.Open;   // offered again on a later diagnosis
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var reopened = await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, v.Panels[0].Id, Agreed(v), None);
        Assert.True(reopened.Succeeded, reopened.ErrorCode + " " + reopened.Message);
        Assert.True(reopened.Value!.Created);
        Assert.NotEqual(opened.SurveyRequestId, reopened.Value.SurveyRequestId);
        Assert.NotNull((await AssetAsync(ctx, v.Panels[0].Id)).NonOperationalSince);   // the withdrawal did not restore the device
    }

    [Fact]
    public async Task A_fault_request_whose_only_item_is_bought_closes_not_completed_with_the_replacement_purchase_outcome()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var panel = (await OffSiteRepairTests.DevicesAsync(ctx, h)).First(a => a.AssetType == AssetTypes.Panel);
        var request = await ctx.FaultAsync(h, "Panel broken by a storm branch", panel.Id);
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(3));
        var reported = await ctx.Technician().ReportInspectionAsync(h.TechnicianId, visit, "Panel glass shattered", false,
            [new DiagnosedItemInput(panel.Id, "Broken panel", "Glass shattered, cannot be repaired", null)], stayOnSite: true, None);
        Assert.True(reported.Succeeded, reported.Message);
        var item = (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.RequestId == request.RequestId)).Id;
        await DiagnoseAsync(ctx, item, RepairMethods.Replacement, ItemCoverages.Chargeable);
        var evidence = await ctx.Db.ServiceEvidence.AsNoTracking().Where(e => e.VisitId == visit).Select(e => e.Id).FirstAsync();

        Assert.True((await ctx.OnSite().RecordDamageAsync(h.TechnicianId, visit, new DamagedDeviceInput(panel.SerialNumber, item, "Shattered glass", "Branch impact", [evidence]), None)).Succeeded);
        var started = await ctx.OnSite().StartAsync(h.TechnicianId, visit, panel.Id, new OnSiteReplacementPurchaseInput(item, true, null, []), None);
        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);

        var stored = await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == request.RequestId);
        Assert.Equal((ServiceRequestStatuses.NotCompleted, ServiceOutcomes.ReplacementPurchase), (stored.Status, stored.Outcome));
        Assert.NotNull(stored.CompletedAt);
        Assert.False(VisitStatuses.IsWaitingOnSite(await ctx.Db.ServiceVisits.AsNoTracking().SingleAsync(x => x.Id == visit)));
        Assert.Equal(InstalledAssetStatuses.Active, (await AssetAsync(ctx, panel.Id)).Status);
        Assert.Equal(ServiceRequestStatuses.NotCompleted, started.Value!.RequestStatus);
    }

    // ================================================================== after the inspection was reported (stayOnSite = false), 2026-12-21

    /// <summary>A fault request whose inspection diagnosed a broken panel (REPLACEMENT, CHARGEABLE) and was reported with the visit closed.</summary>
    private static async Task<(HandedOver H, Guid RequestId, Guid VisitId, InstalledAsset Panel, Guid Item, Guid Evidence)> ReportedInspectionAsync(AfterSalesTestContext ctx)
    {
        var h = await ctx.HandedOverAsync();
        var panel = (await OffSiteRepairTests.DevicesAsync(ctx, h)).First(a => a.AssetType == AssetTypes.Panel);
        var request = await ctx.FaultAsync(h, "Panel broken by a storm branch", panel.Id);
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(3));
        var reported = await ctx.Technician().ReportInspectionAsync(h.TechnicianId, visit, "Panel glass shattered", false,
            [new DiagnosedItemInput(panel.Id, "Broken panel", "Glass shattered, cannot be repaired", null)], stayOnSite: false, None);
        Assert.True(reported.Succeeded, reported.Message);
        var item = (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.RequestId == request.RequestId)).Id;
        await DiagnoseAsync(ctx, item, RepairMethods.Replacement, ItemCoverages.Chargeable);
        var evidence = await ctx.Db.ServiceEvidence.AsNoTracking().Where(e => e.VisitId == visit).Select(e => e.Id).FirstAsync();
        return (h, request.RequestId, visit, panel, item, evidence);
    }

    [Fact]
    public async Task After_an_inspection_reported_without_staying_on_site_the_purchase_opens_and_the_completed_visit_is_never_changed()
    {
        await using var ctx = Create();
        var (h, requestId, visitId, panel, item, evidence) = await ReportedInspectionAsync(ctx);
        var visitBefore = await ctx.Db.ServiceVisits.AsNoTracking().SingleAsync(x => x.Id == visitId);
        Assert.Equal(VisitStatuses.Reported, visitBefore.Status);   // closed: the technician left (no repair or installation during this visit)
        var requestBefore = await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == requestId);
        Assert.False(ServiceRequestStatuses.IsFinal(requestBefore.Status));

        // Recorded with the photos of the reported inspection (no new photo), then the purchase opens with the reused survey.
        Assert.True((await ctx.OnSite().RecordDamageAsync(h.TechnicianId, visitId,
            new DamagedDeviceInput(panel.SerialNumber, item, "Shattered glass", "Branch impact", [evidence]), None)).Succeeded);
        var started = await ctx.OnSite().StartAsync(h.TechnicianId, visitId, panel.Id, new OnSiteReplacementPurchaseInput(item, true, "Agreed by phone", []), None);

        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        Assert.Null(started.Value!.AppointmentId);
        Assert.NotNull(started.Value.SurveyReportId);
        // The request reaches its outcome; the reported visit (status, report, times) is never reopened or rewritten.
        var stored = await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == requestId);
        Assert.Equal((ServiceRequestStatuses.NotCompleted, ServiceOutcomes.ReplacementPurchase), (stored.Status, stored.Outcome));
        var visitAfter = await ctx.Db.ServiceVisits.AsNoTracking().SingleAsync(x => x.Id == visitId);
        Assert.Equal((visitBefore.Status, visitBefore.Report, visitBefore.ReportedAt, visitBefore.UpdatedAt),
            (visitAfter.Status, visitAfter.Report, visitAfter.ReportedAt, visitAfter.UpdatedAt));
        Assert.Equal(ItemStatuses.Declined, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == item)).Status);
        var asset = await AssetAsync(ctx, panel.Id);
        Assert.Equal(InstalledAssetStatuses.Active, asset.Status);   // REPLACED only when the new installation is accepted
        Assert.NotNull(asset.NonOperationalSince);

        // Idempotent; a second purchase of the device is never opened; after the request is final nothing more is opened through this visit.
        var again = await ctx.OnSite().StartAsync(h.TechnicianId, visitId, panel.Id, new OnSiteReplacementPurchaseInput(item, true, null, []), None);
        Assert.True(again.Succeeded, again.Message);
        Assert.Equal((false, started.Value.SurveyRequestId), (again.Value!.Created, again.Value.SurveyRequestId));
        Assert.Equal(1, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
    }

    [Fact]
    public async Task After_a_reported_inspection_only_its_technician_acts_and_a_decline_or_a_stated_change_opens_nothing()
    {
        await using var ctx = Create();
        var (h, requestId, visitId, panel, item, evidence) = await ReportedInspectionAsync(ctx);
        Assert.True((await ctx.OnSite().RecordDamageAsync(h.TechnicianId, visitId,
            new DamagedDeviceInput(panel.SerialNumber, item, "Shattered glass", "Branch impact", [evidence]), None)).Succeeded);
        var other = await ctx.Installation.Scheduling.SeedTechnicianAsync("Other technician", SchedulingTestContext.BinhTan);

        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await ctx.OnSite().StartAsync(other.Id, visitId, panel.Id,
            new OnSiteReplacementPurchaseInput(item, true, null, []), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await ctx.OnSite().StartAsync(h.TechnicianId, visitId, panel.Id,
            new OnSiteReplacementPurchaseInput(item, true, null), None)).ErrorCode);   // changesRequired is mandatory
        var changed = await ctx.OnSite().StartAsync(h.TechnicianId, visitId, panel.Id, new OnSiteReplacementPurchaseInput(item, true, null, ["electrical"]), None);
        Assert.Equal(AfterSalesErrorCodes.ReplacementSurveyRequired, changed.ErrorCode);
        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
        Assert.Equal(ItemStatuses.Open, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == item)).Status);

        var declined = await ctx.OnSite().DeclineAsync(h.TechnicianId, visitId, panel.Id, new ReplacementPurchaseDeclineInput(item, "Will think about it"), None);
        Assert.True(declined.Succeeded, declined.ErrorCode + " " + declined.Message);
        Assert.Equal(ItemStatuses.Declined, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == item)).Status);
        Assert.NotNull((await AssetAsync(ctx, panel.Id)).NonOperationalSince);
        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
    }
}
