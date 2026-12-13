using Microsoft.EntityFrameworkCore;
using SmartSolar.Api.Controllers;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Quotations;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.EndToEnd;

/// <summary>
/// Final testing phase (2026-12-14): end-to-end verification, on the production handlers wired as in production (the warranty diagnosis service injected),
/// of owner rules that had no direct automated test — the strictly historical Manager coverage decision, request stages in the list and the detail, the
/// catalog equipment required by the cart and the contract, the corporate particulars removed at finalization (B2C), the blocked free replacement of a device
/// whose catalog product is unknown or deleted, and the evidence a Manager fact correction needs. These are verification tests outside the Unit suite (its
/// count stays 1,680). Data is SYNTHETIC; SQLite in memory.
/// </summary>
public sealed class FinalBusinessRulesVerificationE2ETests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A V4 contract (finalized → signed by both parties → deposit → installation → accepted): its warranty schedule is frozen at signing.</summary>
    private static async Task<HandedOver> HandedOverV4Async(AfterSalesTestContext after)
    {
        var ctx = after.Installation;
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        var projectId = await PaymentPlanFlow.CompletionReportedAsync(ctx, flow);
        var accepted = await PaymentPlanFlow.AcceptAsync(ctx, flow, projectId);
        var admin = await ctx.Scheduling.SeedStaffAsync("Admin of the V4 contract", SmartSolar.Modules.Identity.Constants.RoleCodes.Admin);
        var sales = await ctx.Scheduling.SeedSalesAsync("Sales of the V4 contract");
        var inverter = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ProjectId == projectId && a.AssetType == AssetTypes.Inverter);
        ctx.Db.ChangeTracker.Clear();
        return new HandedOver(flow.CustomerId, flow.ContractId, projectId, flow.TechnicianId, flow.Manager.Id, sales.Id, admin.Id, accepted.HandoverAt!.Value, inverter.Id);
    }

    // ================================================================== scenario 20: Manager coverage decision is strictly historical

    [Fact]
    public async Task A_manager_coverage_decision_is_accepted_only_for_a_historical_contract_without_a_warranty_schedule()
    {
        // Historical (legacy PAID contract, no warranty schedule): the Manager's decision with a reason is the fallback and is accepted.
        await using var legacy = Create();
        var h = await legacy.HandedOverAsync();
        Assert.Equal(0, await legacy.Db.ContractWarrantyItems.CountAsync(i => i.ContractId == h.ContractId));
        var request = await legacy.FaultAsync(h, "Inverter shows error 2001", h.InverterId);
        var items = await legacy.InspectedAsync(h, request.RequestId, Later(3), new DiagnosedItemInput(h.InverterId, "Inverter fault", "Fan failure", null));
        var decided = await legacy.ManagerAsInProduction().DecideCoverageAsync(h.ManagerId, request.RequestId,
            [new CoverageDecision(items[0], ItemCoverages.InstallationWarranty, "historical contract reviewed")], None);
        Assert.True(decided.Succeeded, decided.Message);
        Assert.Equal(ItemCoverages.InstallationWarranty, (await legacy.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == items[0])).Coverage);

        // A V4 contract (warranty schedule frozen at signing): the coverage is the backend's; the Manager's decision is refused (409), nothing changes.
        await using var after = Create();
        var v4 = await HandedOverV4Async(after);
        Assert.True(await after.Db.ContractWarrantyItems.AnyAsync(i => i.ContractId == v4.ContractId));
        after.Clock.Now = Later(30).ToUniversalTime();
        var v4Request = await after.FaultAsync(v4, "Inverter shows error 2001", v4.InverterId);
        var v4Items = await after.InspectedAsync(v4, v4Request.RequestId, Later(33), new DiagnosedItemInput(v4.InverterId, "Inverter fault", "Fan failure", null));
        var refused = await after.ManagerAsInProduction().DecideCoverageAsync(v4.ManagerId, v4Request.RequestId,
            [new CoverageDecision(v4Items[0], ItemCoverages.InstallationWarranty, "manager wants to approve")], None);
        Assert.Equal(AfterSalesErrorCodes.CoverageDecidedAutomatically, refused.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(refused.ErrorCode!));
        Assert.Equal(ItemCoverages.Pending, (await after.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == v4Items[0])).Coverage);
    }

    // ================================================================== scenario 24: list and detail show the same stage

    [Fact]
    public async Task The_request_list_and_the_detail_show_the_same_stage_from_inspection_to_repair()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var request = await ctx.FaultAsync(h, "Inverter shows error 2001", h.InverterId);
        async Task<(string? List, int ListStep, string? Detail, int DetailStep)> StagesAsync()
        {
            var row = (await ctx.Manager().ListAsync(null, null, None)).Single(r => r.RequestId == request.RequestId);
            var detail = (await ctx.Manager().GetAsync(request.RequestId, None)).Value!;
            return (row.Stage, row.StageStep, detail.Stage, detail.StageStep);
        }

        Assert.Equal((ServiceRequestStages.Inspection, 1, ServiceRequestStages.Inspection, 1), await StagesAsync());
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), new DiagnosedItemInput(h.InverterId, "Inverter fault", "Fan failure", null));
        Assert.Equal((ServiceRequestStages.Inspection, 1, ServiceRequestStages.Inspection, 1), await StagesAsync());   // awaiting the decision
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.InstallationWarranty));
        Assert.Equal((ServiceRequestStages.Repair, 2, ServiceRequestStages.Repair, 2), await StagesAsync());

        // The repair visit is SCHEDULED: the list row knows the inspection happened (batched), so it shows REPAIR like the detail — never INSPECTION (N+1 free).
        var ready = (await ctx.Manager().GetAsync(request.RequestId, None)).Value!;
        Assert.True((await ctx.Manager().ScheduleVisitAsync(h.AdminId, request.RequestId, new ScheduleVisitInput(h.TechnicianId, Later(6), null, null, ready.Revision), None)).Succeeded);
        Assert.Equal(ServiceRequestStatuses.Scheduled, (await ctx.Manager().GetAsync(request.RequestId, None)).Value!.Status);
        Assert.Equal((ServiceRequestStages.Repair, 2, ServiceRequestStages.Repair, 2), await StagesAsync());
    }

    // ================================================================== scenarios 41 / 43: catalog equipment is required

    [Fact]
    public async Task A_cart_without_catalog_equipment_cannot_be_issued_and_a_draft_contract_without_it_cannot_be_finalized()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        // Cart: only catalog labor and transport (services) → refused at issue (409), still a draft.
        var cart = await SimplifiedFlowFixture.DraftAsync(ctx);
        var q = ctx.Quotations();
        var view = cart.Quotation;
        foreach (var product in new[] { cart.Catalog.Labor.Id, cart.Catalog.Transport.Id })
            view = (await q.AddCartLineAsync(cart.TechnicianId, view.QuotationId, view.Revision, product, 1m, None)).Value!;
        var issue = await q.IssueCartAsync(cart.TechnicianId, view.QuotationId, view.Revision, None);
        Assert.Equal(QuotationErrorCodes.EquipmentRequired, issue.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(issue.ErrorCode!));
        Assert.Equal(SmartSolar.Modules.Quotations.QuotationStatuses.Draft, (await ctx.Db.Quotations.AsNoTracking().SingleAsync(x => x.Id == view.QuotationId)).Status);
        // With the panel added the same cart is issued.
        view = (await q.AddCartLineAsync(cart.TechnicianId, view.QuotationId, view.Revision, cart.Catalog.Panel.Id, 2m, None)).Value!;
        Assert.True((await q.IssueCartAsync(cart.TechnicianId, view.QuotationId, view.Revision, None)).Succeeded);

        // Contract: an unsigned draft whose quotation lists only custom lines (legacy data) cannot be finalized (409); nothing is finalized.
        await using var ctx2 = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx2);
        await ContractSigningFlow.PrepareAsync(ctx2, flow.ContractId, flow.Manager.Id);
        await HistoricalContract.WithoutCatalogEquipmentAsync(ctx2, flow.ContractId);
        var revision = (await ctx2.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Revision;
        var finalize = await ctx2.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, revision, None);
        Assert.Equal(ContractErrorCodes.EquipmentRequired, finalize.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(finalize.ErrorCode!));
        var contract = await ctx2.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.Equal((ContractStatuses.Draft, revision), (contract.Status, contract.Revision));
    }

    // ================================================================== scenario 29: corporate particulars of an unsigned draft (B2C)

    [Fact]
    public async Task Corporate_particulars_of_an_unsigned_draft_are_removed_before_finalization_and_only_their_names_are_audited()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        // A draft supplemented before 2026-12-14 (written directly: the supplement endpoint now refuses these keys).
        var draft = await ctx.Db.CustomerContracts.SingleAsync(c => c.Id == flow.ContractId);
        var supplement = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(draft.SupplementJson!)!;
        supplement["representativeName"] = "Nguyễn Văn A";
        supplement["companyName"] = "Công ty ABC";
        supplement["contactNote"] = "Gọi trước khi đến";
        draft.SupplementJson = supplement.ToJsonString();
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);

        var finalized = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.DoesNotContain("representativeName", finalized.SupplementJson);
        Assert.DoesNotContain("companyName", finalized.SupplementJson);
        Assert.Contains("contactNote", finalized.SupplementJson);   // individual particulars stay
        Assert.Equal(ContractCustomerIdentity.IdentityNumber(draft.SupplementJson), ContractCustomerIdentity.IdentityNumber(finalized.SupplementJson));
        var audit = Assert.Single(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId && e.EventType == "CORPORATE_PARTICULARS_REMOVED").ToListAsync());
        Assert.Contains("representativeName", audit.Detail);
        Assert.DoesNotContain("Nguyễn Văn A", audit.Detail);   // key names only, never the values
        Assert.DoesNotContain("Công ty ABC", audit.Detail);
    }

    // ================================================================== scenario 13: free replacement blocked when the original product is unknown / deleted

    [Theory]
    [InlineData("ORIGINAL_PRODUCT_UNKNOWN")]
    [InlineData("ORIGINAL_PRODUCT_UNAVAILABLE")]
    public async Task A_free_replacement_is_blocked_when_the_original_devices_catalog_product_is_unknown_or_deleted(string reason)
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);
        var item = receipt.Items.Single().PickupItemId;
        ctx.Clock.Now = Later(15).ToUniversalTime();
        await OffSiteRepairTests.NotRepairedAsync(ctx, o.H.ManagerId, item);
        Assert.Equal("WARRANTY", (await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync()).ReplacementFunding);   // entitled
        var original = await ctx.Db.InstalledAssets.SingleAsync(a => a.Id == o.Devices[0].Id);
        if (reason == "ORIGINAL_PRODUCT_UNKNOWN") original.ProductId = null;   // a legacy registration without a catalog link
        else (await ctx.Db.Products.SingleAsync(p => p.Id == original.ProductId)).DeletedAt = ctx.Clock.GetUtcNow();
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        var blocked = await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item, new ReplacementApprovalInput("Jinko", "Tiger Neo", "JK-BLK-01", "550 W", null,
            await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, SmartSolar.Modules.Files.FilePurposes.ServiceEvidence)), None);

        Assert.Equal(AfterSalesErrorCodes.ReplacementProductBlocked, blocked.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(blocked.ErrorCode!));
        Assert.Contains(reason, System.Text.Json.JsonSerializer.Serialize(blocked.Details));
        var stored = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync();
        Assert.Equal(((string?)null, (Guid?)null), (stored.ReplacementSerialNumber, stored.ReplacementProductId));   // no other product substituted, nothing stored
    }

    // ================================================================== scenario 21: a Manager fact correction names its evidence

    [Fact]
    public async Task A_manager_fact_correction_without_evidence_is_refused_and_only_a_manager_may_correct()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var request = await ctx.FaultAsync(h, "Inverter shows error 2001", h.InverterId);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), new DiagnosedItemInput(h.InverterId, "Inverter fault", "Fan failure", null));
        var revision = (await ctx.Manager().GetAsync(request.RequestId, None)).Value!.Revision;
        var input = new FactConfirmationInput("MANUFACTURER", "CONDITIONS", "SATISFIED", [], "Checked on site", revision);

        var withoutEvidence = await ctx.Diagnosis().ConfirmFactAsync(h.ManagerId, request.RequestId, items[0], input, None);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, withoutEvidence.ErrorCode);
        Assert.Equal(400, OperationResultControllerBase.StatusFor(withoutEvidence.ErrorCode!));
        Assert.Equal(AfterSalesErrorCodes.RoleNotAuthorized, (await ctx.Diagnosis().ConfirmFactAsync(h.TechnicianId, request.RequestId, items[0],
            input with { EvidenceIds = [Guid.NewGuid()] }, None)).ErrorCode);
        Assert.Equal(revision, (await ctx.Manager().GetAsync(request.RequestId, None)).Value!.Revision);   // nothing recorded
        Assert.Empty(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.EventType == "POLICY_FACT_CORRECTED").ToListAsync());
    }

    // ================================================================== scenario 9: a failed repair without free-replacement entitlement

    [Fact]
    public async Task A_failed_repair_of_a_device_not_entitled_to_a_free_replacement_cannot_register_one_and_is_returned_unrepaired()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, ItemCoverages.Chargeable);   // a paid repair: no warranty remedy covers a replacement
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);
        var item = receipt.Items.Single().PickupItemId;
        ctx.Clock.Now = Later(15).ToUniversalTime();
        await OffSiteRepairTests.NotRepairedAsync(ctx, o.H.ManagerId, item);

        Assert.Null((await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync()).ReplacementFunding);
        Assert.Contains(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == o.H.CustomerId).Select(n => n.Type).ToListAsync(),
            t => t == "EQUIPMENT_NOT_REPAIRED");
        Assert.Single(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.EventType == "FREE_REPLACEMENT_NOT_ELIGIBLE").ToListAsync());
        var register = await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item, new ReplacementApprovalInput("Jinko", "Tiger Neo", "JK-NE-01", "550 W", null,
            await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, SmartSolar.Modules.Files.FilePurposes.ServiceEvidence)), None);
        Assert.Equal(SmartSolar.Modules.Warranty.WarrantyErrorCodes.ReplacementNotEligible, register.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(register.ErrorCode!));
        // The backend's decision is final: the device goes back unrepaired (a new device is sold through Flow 2 at the return visit); nothing is charged here.
        var returned = await ctx.Pickups().AuthorizeUnrepairedReturnAsync(o.H.ManagerId, item, "Customer informed: not covered, returned as is", None);
        Assert.True(returned.Succeeded, returned.Message);
        var stored = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync();
        Assert.Equal((OffSiteRepairOutcomes.NotRepaired, (string?)null, (string?)null), (stored.RepairOutcome, stored.ReplacementSerialNumber, stored.ReplacementFunding));
        Assert.NotNull(stored.UnrepairedReturnAuthorizedAt);
    }

    // ================================================================== scenario 39: the Manager's after-sales asset correction keeps the catalog identity

    [Fact]
    public async Task A_manager_cannot_record_another_brand_or_model_on_a_catalog_device_but_its_serial_stays_correctable()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var inverter = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == h.InverterId);
        Assert.NotNull(inverter.ProductId);

        var brand = await ctx.Manager().CorrectAssetAsync(h.ManagerId, h.InverterId, new AssetCorrection("Sungrow", null, null, null, null, "brand typed on site"), None);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, brand.ErrorCode);
        Assert.Equal(400, OperationResultControllerBase.StatusFor(brand.ErrorCode!));
        Assert.Contains("manufacturer", System.Text.Json.JsonSerializer.Serialize(brand.Details));
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed,
            (await ctx.Manager().CorrectAssetAsync(h.ManagerId, h.InverterId, new AssetCorrection(null, "OTHER-MODEL", null, null, null, "model typed on site"), None)).ErrorCode);
        Assert.Equal((inverter.Manufacturer, inverter.Model), await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.Id == h.InverterId)
            .Select(a => ValueTuple.Create(a.Manufacturer, a.Model)).SingleAsync());

        var serial = await ctx.Manager().CorrectAssetAsync(h.ManagerId, h.InverterId, new AssetCorrection(null, null, "INV-CORRECTED-01", "WALL-1", null, "serial typo"), None);
        Assert.True(serial.Succeeded, serial.Message);
        Assert.Equal("INV-CORRECTED-01", (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == h.InverterId)).SerialNumber);
    }

    // ================================================================== package ownership on replacement (owner decision 2026-12-14: contract-scoped)

    /// <summary>A per-panel disaster term bought for every eligible panel of the (legacy PAID) contract, and the term's allocations.</summary>
    private static async Task<(ServiceSubscription Term, List<ServiceCoverageAllocation> Allocations)> CoveredContractAsync(AfterSalesTestContext ctx, HandedOver h)
    {
        var package = await SmartSolar.Tests.Unit.InstallationWorkflow.PerPanelServicePackageTests.PerPanelPackageAsync(ctx, h.AdminId, ServicePackageKinds.DisasterProtection, 100_000m);
        var term = await ctx.ActiveTermAsync(h, package);
        var allocations = await ctx.Db.ServiceCoverageAllocations.AsNoTracking().Where(a => a.SubscriptionId == term.Id).ToListAsync();
        Assert.All(allocations, a => Assert.Equal(h.ContractId, a.ContractId));
        return (term, allocations);
    }

    [Fact]
    public async Task A_free_replacement_takes_over_the_disaster_coverage_of_its_original_within_the_same_contract_without_a_duplicate()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var (term, before) = await CoveredContractAsync(ctx, h);
        var sellableBefore = (await PanelCoverageRules.SellablePanelsAsync(ctx.Data(), h.ProjectId, None)).Count;
        Assert.Equal(before.Count, sellableBefore);

        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, handedOver: h);
        var item = (await OffSiteRepairTests.PickedUpAsync(ctx, o)).Items.Single().PickupItemId;
        ctx.Clock.Now = Later(15).ToUniversalTime();
        await OffSiteRepairTests.NotRepairedAsync(ctx, h.ManagerId, item);
        Assert.True((await ctx.Pickups().ApproveReplacementAsync(h.ManagerId, item, new ReplacementApprovalInput("Jinko", "Tiger Neo", "JK-OWN-01", "550 W", null,
            await ctx.Installation.VerifiedFileAsync(h.ManagerId, SmartSolar.Modules.Files.FilePurposes.ServiceEvidence)), None)).Succeeded);
        if ((await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == item)).ReturnReadyAt is null)
            Assert.True((await ctx.Pickups().MarkReadyForReturnAsync(h.ManagerId, item, None)).Succeeded);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        Assert.True((await ctx.Pickups().VerifyReturnAsync(h.TechnicianId, visit, item, await OffSiteRepairTests.ReturnAsync(ctx, o, "JK-OWN-01"), None)).Succeeded);
        Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, visit, "Replacement installed", [new ItemResultInput(o.ItemIds[0], "replaced", null)], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(h.CustomerId, o.RequestId, true, null, null, None)).Succeeded);

        var replacement = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.SerialNumber == "JK-OWN-01");
        var allocations = await ctx.Db.ServiceCoverageAllocations.AsNoTracking().Where(a => a.SubscriptionId == term.Id).ToListAsync();
        var ended = Assert.Single(allocations, a => a.InstalledAssetId == o.Devices[0].Id);
        var continued = Assert.Single(allocations, a => a.InstalledAssetId == replacement.Id);
        Assert.Equal(continued.Id, ended.TransferredToAllocationId);
        Assert.Null(continued.EndedAt);
        Assert.NotNull(ended.EndedAt);                                                               // history kept on the original
        Assert.All(allocations, a => Assert.Equal(h.ContractId, a.ContractId));                      // same contract, same term
        Assert.Equal(before.Count, allocations.Count(a => a.EndedAt is null));                       // no duplicate, no extra unit
        var sellable = await PanelCoverageRules.SellablePanelsAsync(ctx.Data(), h.ProjectId, None);
        Assert.Equal(sellableBefore, sellable.Count);                                                // the accepted replacement counts, the original does not
        Assert.True(sellable.ContainsKey(replacement.Id) && !sellable.ContainsKey(o.Devices[0].Id));
    }

    [Fact]
    public async Task An_original_returned_unrepaired_keeps_its_paid_coverage_as_history_and_leaves_the_contracts_eligible_panels()
    {
        // The customer will buy new equipment through Flow 2 (a NEW contract): nothing of the original contract's coverage moves anywhere.
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var (term, before) = await CoveredContractAsync(ctx, h);

        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, ItemCoverages.Chargeable, handedOver: h);   // not entitled to a free replacement
        var item = (await OffSiteRepairTests.PickedUpAsync(ctx, o)).Items.Single().PickupItemId;
        ctx.Clock.Now = Later(15).ToUniversalTime();
        await OffSiteRepairTests.NotRepairedAsync(ctx, h.ManagerId, item);
        Assert.True((await ctx.Pickups().AuthorizeUnrepairedReturnAsync(h.ManagerId, item, "Customer buys a new panel (Flow 2)", None)).Succeeded);
        if ((await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == item)).ReturnReadyAt is null)
            Assert.True((await ctx.Pickups().MarkReadyForReturnAsync(h.ManagerId, item, None)).Succeeded);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var returned = await ctx.Pickups().VerifyReturnAsync(h.TechnicianId, visit, item, await OffSiteRepairTests.ReturnAsync(ctx, o, o.Devices[0].SerialNumber!), None);
        Assert.True(returned.Succeeded, returned.Message);

        var original = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == o.Devices[0].Id);
        Assert.NotNull(original.NonOperationalSince);
        var allocations = await ctx.Db.ServiceCoverageAllocations.AsNoTracking().Where(a => a.SubscriptionId == term.Id).ToListAsync();
        var kept = Assert.Single(allocations, a => a.InstalledAssetId == original.Id);
        Assert.Equal(((DateTimeOffset?)null, (Guid?)null), (kept.EndedAt, kept.TransferredToAllocationId));   // historical paid coverage stays recorded on it
        Assert.Equal(before.Count, allocations.Count);                                                       // nothing created or moved
        Assert.Equal(1, await ctx.Db.ServiceCoverageAllocations.Select(a => a.ContractId).Distinct().CountAsync());   // never another contract
        var sellable = await PanelCoverageRules.SellablePanelsAsync(ctx.Data(), h.ProjectId, None);
        Assert.Equal(before.Count - 1, sellable.Count);                                                      // excluded from new purchases of this contract
        Assert.False(sellable.ContainsKey(original.Id));
    }
}
