using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Catalog.Constants;
using SmartSolar.Modules.Catalog.Enums;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Warranty;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Flow 3 rules that complete the Normal / Abnormal / Boundary coverage (2026-12-14 unit-test expansion): the disaster-support balance (reserve, release,
/// consume — never negative, a mismatch recorded), the free-replacement entitlement of a failed off-site repair (decision, finality, resolution) and the
/// replacement equipment validated against the catalog. Test names carry the scenario kind (<c>_N_</c>, <c>_A_</c>, <c>_B_</c>) of the function their
/// prefix names; InlineData rows carry it as a comment. Production code on SQLite with a fixed clock; data is SYNTHETIC.
/// </summary>
public sealed class ReplacementAndSupportRulesTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);

    // ================================================================== disaster support balance (AfterSalesWorkflow)

    private static (DisasterClaim Claim, ServiceSubscription Term) Balance(decimal reserved = 0, decimal consumed = 0, decimal termLimit = 8_000_000m)
        => (new DisasterClaim { Id = Guid.NewGuid(), SupportReserved = reserved, SupportConsumed = consumed, Revision = 3 },
            new ServiceSubscription { Id = Guid.NewGuid(), TermLimit = termLimit, SupportReserved = reserved, SupportConsumed = consumed, Revision = 5 });

    private static List<T> Added<T>(AfterSalesTestContext ctx) where T : class
        => ctx.Db.ChangeTracker.Entries<T>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();

    private static int Mismatches(AfterSalesTestContext ctx)
        => ctx.Db.ChangeTracker.Entries<AfterSalesEvent>().Count(e => e.Entity.EventType == AfterSalesWorkflow.SupportLedgerMismatch);

    [Fact]
    public void Reserve_N_support_is_reserved_on_both_the_claim_and_the_term()
    {
        var (claim, term) = Balance(reserved: 1_000_000m);

        AfterSalesWorkflow.Reserve(claim, term, 2_500_000m, Now);

        Assert.Equal((3_500_000m, 3_500_000m, 4_500_000m), (claim.SupportReserved, term.SupportReserved, term.SupportAvailable));
        Assert.Equal((4, 6, Now, Now), (claim.Revision, term.Revision, claim.UpdatedAt, term.UpdatedAt));
    }

    [Theory]
    [InlineData(0)]           // A: nothing to reserve
    [InlineData(-500_000)]    // A: a negative amount never reduces the reservation
    public void Reserve_A_a_zero_or_negative_amount_changes_nothing(int amount)
    {
        var (claim, term) = Balance(reserved: 1_000_000m);

        AfterSalesWorkflow.Reserve(claim, term, amount, Now);

        Assert.Equal((1_000_000m, 1_000_000m, 3, 5), (claim.SupportReserved, term.SupportReserved, claim.Revision, term.Revision));
    }

    [Fact]
    public void Reserve_B_reserving_exactly_the_remaining_term_limit_leaves_no_support_available()
    {
        var (claim, term) = Balance(reserved: 3_000_000m, consumed: 2_000_000m);

        AfterSalesWorkflow.Reserve(claim, term, term.SupportAvailable, Now);

        Assert.Equal((0m, 6_000_000m), (term.SupportAvailable, term.SupportReserved));
    }

    [Fact]
    public async Task Release_N_support_of_a_declined_quotation_is_given_back_without_a_mismatch()
    {
        await using var ctx = Create();
        var (claim, term) = Balance(reserved: 3_000_000m);

        AfterSalesWorkflow.Release(ctx.Data(), claim, term, 1_000_000m, Now);

        Assert.Equal((2_000_000m, 2_000_000m, 4), (claim.SupportReserved, term.SupportReserved, claim.Revision));
        Assert.Equal(0, Mismatches(ctx));
    }

    [Fact]
    public async Task Release_A_releasing_more_than_reserved_is_clamped_to_zero_and_recorded_as_a_ledger_mismatch()
    {
        await using var ctx = Create();
        var (claim, term) = Balance(reserved: 1_000_000m);

        AfterSalesWorkflow.Release(ctx.Data(), claim, term, 1_500_000m, Now);

        Assert.Equal((0m, 0m), (claim.SupportReserved, term.SupportReserved));
        var mismatch = Assert.Single(ctx.Db.ChangeTracker.Entries<AfterSalesEvent>()).Entity;
        Assert.Equal((AfterSalesWorkflow.SupportLedgerMismatch, claim.Id), (mismatch.EventType, mismatch.SubjectId));
        Assert.Contains("release of 1500000 exceeds the reserved support", mismatch.Detail);
    }

    [Fact]
    public async Task Release_B_releasing_exactly_the_reserved_support_reaches_zero_without_a_mismatch()
    {
        await using var ctx = Create();
        var (claim, term) = Balance(reserved: 1_000_000m);

        AfterSalesWorkflow.Release(ctx.Data(), claim, term, 1_000_000m, Now);

        Assert.Equal((0m, 0m, 0), (claim.SupportReserved, term.SupportReserved, Mismatches(ctx)));
    }

    [Fact]
    public async Task Consume_N_part_of_the_reserved_support_is_consumed_at_acceptance()
    {
        await using var ctx = Create();
        var (claim, term) = Balance(reserved: 3_000_000m, consumed: 500_000m);

        AfterSalesWorkflow.Consume(ctx.Data(), claim, term, 2_000_000m, Now);

        Assert.Equal((1_000_000m, 2_500_000m), (claim.SupportReserved, claim.SupportConsumed));
        Assert.Equal((1_000_000m, 2_500_000m, 4_500_000m), (term.SupportReserved, term.SupportConsumed, term.SupportAvailable));
        Assert.Equal(0, Mismatches(ctx));
    }

    [Fact]
    public async Task Consume_A_consuming_more_than_reserved_clamps_the_reservation_and_records_the_mismatch_and_zero_changes_nothing()
    {
        await using var ctx = Create();
        var (claim, term) = Balance(reserved: 1_000_000m);

        AfterSalesWorkflow.Consume(ctx.Data(), claim, term, 0m, Now);
        Assert.Equal((1_000_000m, 0m, 3), (claim.SupportReserved, claim.SupportConsumed, claim.Revision));
        AfterSalesWorkflow.Consume(ctx.Data(), claim, term, 1_200_000m, Now);

        Assert.Equal((0m, 1_200_000m, 0m, 1_200_000m), (claim.SupportReserved, claim.SupportConsumed, term.SupportReserved, term.SupportConsumed));
        Assert.Equal(1, Mismatches(ctx));
    }

    [Fact]
    public async Task Consume_B_consuming_exactly_the_reserved_support_leaves_nothing_reserved_and_no_mismatch()
    {
        await using var ctx = Create();
        var (claim, term) = Balance(reserved: 2_000_000m);

        AfterSalesWorkflow.Consume(ctx.Data(), claim, term, 2_000_000m, Now);

        Assert.Equal((0m, 2_000_000m, 0m, 2_000_000m), (claim.SupportReserved, claim.SupportConsumed, term.SupportReserved, term.SupportConsumed));
        Assert.Equal(0, Mismatches(ctx));
    }

    // ================================================================== OffSiteEntitlement.IsFinal

    [Theory]
    [InlineData("NOT_REPAIRED", "WARRANTY", null, true)]                        // N: funding set by the entitlement
    [InlineData("NOT_REPAIRED", null, "NOT_ELIGIBLE", true)]                    // N: not entitled, final
    [InlineData("REPLACED_BY_MANUFACTURER", null, "ELIGIBLE", true)]            // B: the manufacturer's replacement keeps the eligible result
    [InlineData("NOT_REPAIRED", null, null, false)]                             // B: the failure without any stored decision is not final yet
    [InlineData("NOT_REPAIRED", null, "REQUIRES_REVIEW", false)]                // A: missing facts keep the entitlement open
    [InlineData("REPAIRED", "WARRANTY", "ELIGIBLE", false)]                     // A: a repaired device has no replacement entitlement to finalize
    [InlineData(null, null, null, false)]                                       // A: still under repair
    public void IsFinal_only_a_failed_or_replaced_device_with_a_stored_decision_is_final(string? outcome, string? funding, string? result, bool expected)
        => Assert.Equal(expected, OffSiteEntitlement.IsFinal(new EquipmentPickupItem { RepairOutcome = outcome, ReplacementFunding = funding },
            new ServiceItem { ReplacementEligibilityResult = result }));

    // ================================================================== free replacement of a failed off-site repair

    /// <summary>A device taken off site for an item decided with <paramref name="coverage"/>; the tracked request, item and pickup row.</summary>
    private static async Task<(OffSiteRepairTests.OffSite O, ServiceRequest Request, ServiceItem Item, EquipmentPickupItem Pickup)> OffSiteAsync(AfterSalesTestContext ctx,
        string coverage = ItemCoverages.InstallationWarranty)
    {
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, coverage);
        var pickupId = (await OffSiteRepairTests.PickedUpAsync(ctx, o)).Items.Single().PickupItemId;
        ctx.Db.ChangeTracker.Clear();
        var data = ctx.Data();
        var request = (await data.FindRequestAsync(o.RequestId, true, None))!;
        var item = (await data.ListItemsAsync(o.RequestId, true, None)).Single(i => i.Id == o.ItemIds[0]);
        var pickup = (await data.FindPickupItemAsync(pickupId, true, None))!;
        return (o, request, item, pickup);
    }

    [Fact]
    public async Task FreeReplacement_N_a_device_covered_by_a_warranty_whose_remedy_includes_replacement_is_entitled()
    {
        await using var ctx = Create();
        var (_, request, item, _) = await OffSiteAsync(ctx);

        var decision = await ctx.Diagnosis().FreeReplacementAsync(request, item, None);

        Assert.True(decision.Entitled);
        Assert.Equal(ReplacementBases.LegacyRemedyScope, decision.Basis);
        Assert.Equal(EligibilityResults.Eligible, item.ReplacementEligibilityResult);       // stored on the item
    }

    [Fact]
    public async Task FreeReplacement_A_a_chargeable_repair_is_never_entitled_to_a_free_replacement()
    {
        await using var ctx = Create();
        var (_, request, item, _) = await OffSiteAsync(ctx, ItemCoverages.Chargeable);

        var decision = await ctx.Diagnosis().FreeReplacementAsync(request, item, None);

        Assert.False(decision.Entitled);
        Assert.Equal(EligibilityResults.NotEligible, item.ReplacementEligibilityResult);
    }

    [Fact]
    public async Task FreeReplacement_B_an_item_whose_coverage_is_not_decided_yet_is_not_entitled_and_says_why()
    {
        await using var ctx = Create();
        var (_, request, item, _) = await OffSiteAsync(ctx);
        item.Coverage = ItemCoverages.Pending;                                            // the edge before the entitlement decision

        var decision = await ctx.Diagnosis().FreeReplacementAsync(request, item, None);

        Assert.False(decision.Entitled);
        Assert.Contains(ReplacementReasons.CoverageUndecided, decision.Evaluation!.ReasonCodes);
    }

    [Fact]
    public async Task ResolveFailedRepair_N_an_entitled_failed_device_gets_warranty_funding_and_the_customer_and_managers_are_told()
    {
        await using var ctx = Create();
        var (o, request, item, pickup) = await OffSiteAsync(ctx);
        pickup.RepairOutcome = OffSiteRepairOutcomes.NotRepaired;                        // the Manager's recorded failure, inside the caller's transaction

        var path = await OffSiteEntitlement.ResolveFailedRepairAsync(ctx.Data(), ctx.Diagnosis(), request, item, pickup, o.H.ManagerId, Now, None);

        // Runs inside the caller's transaction and never commits: the changes it made are the tracked ones.
        Assert.Equal(ReplacementPaths.FreeReplacement, path);
        Assert.Equal((ReplacementFundings.Warranty, Now), (pickup.ReplacementFunding, pickup.UpdatedAt));
        var notices = Added<AfterSalesNotification>(ctx).Select(n => (n.RecipientUserId, n.Type)).ToList();
        Assert.Contains((o.H.CustomerId, "FREE_REPLACEMENT_ENTITLED"), notices);
        Assert.Contains((o.H.ManagerId, "FREE_REPLACEMENT_DEVICE_REQUIRED"), notices);
        Assert.Equal(2, Added<AfterSalesEvent>(ctx).Count(e => e.EventType == "FREE_REPLACEMENT_ENTITLED"));   // request + asset history
    }

    [Fact]
    public async Task ResolveFailedRepair_A_a_failed_chargeable_repair_is_not_entitled_and_the_device_goes_back_unrepaired()
    {
        await using var ctx = Create();
        var (o, request, item, pickup) = await OffSiteAsync(ctx, ItemCoverages.Chargeable);
        pickup.RepairOutcome = OffSiteRepairOutcomes.NotRepaired;

        var path = await OffSiteEntitlement.ResolveFailedRepairAsync(ctx.Data(), ctx.Diagnosis(), request, item, pickup, o.H.ManagerId, Now, None);

        Assert.Equal(ReplacementPaths.NotEligible, path);
        Assert.Null(pickup.ReplacementFunding);
        Assert.Single(Added<AfterSalesEvent>(ctx), e => e.EventType == "FREE_REPLACEMENT_NOT_ELIGIBLE");
        Assert.Contains(Added<AfterSalesNotification>(ctx), n => n.RecipientUserId == o.H.CustomerId && n.Type == "EQUIPMENT_NOT_REPAIRED");
        Assert.Contains(Added<AfterSalesNotification>(ctx), n => n.RecipientUserId == o.H.ManagerId && n.Type == "EQUIPMENT_NOT_REPAIRED");
    }

    [Fact]
    public async Task ResolveFailedRepair_B_a_device_already_resolved_or_not_failed_is_left_unchanged()
    {
        await using var ctx = Create();
        var (o, request, item, pickup) = await OffSiteAsync(ctx);

        Assert.Equal(ReplacementPaths.AlreadyResolved,                                    // still under repair: nothing to resolve
            await OffSiteEntitlement.ResolveFailedRepairAsync(ctx.Data(), ctx.Diagnosis(), request, item, pickup, o.H.ManagerId, Now, None));
        pickup.RepairOutcome = OffSiteRepairOutcomes.NotRepaired;
        pickup.ReplacementFunding = ReplacementFundings.Warranty;                         // resolved earlier
        Assert.Equal(ReplacementPaths.AlreadyResolved,
            await OffSiteEntitlement.ResolveFailedRepairAsync(ctx.Data(), ctx.Diagnosis(), request, item, pickup, o.H.ManagerId, Now, None));

        Assert.Empty(Added<AfterSalesEvent>(ctx));
        Assert.Empty(Added<AfterSalesNotification>(ctx));
        Assert.Equal(ReplacementFundings.Warranty, pickup.ReplacementFunding);
    }

    // ================================================================== ApproveReplacementAsync

    [Fact]
    public async Task ApproveReplacement_B_a_replacement_serial_typed_in_lower_case_with_spaces_is_registered_trimmed_and_upper_cased()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var item = (await OffSiteRepairTests.PickedUpAsync(ctx, o)).Items.Single().PickupItemId;
        ctx.Clock.Now = Later(15).ToUniversalTime();
        await OffSiteRepairTests.NotRepairedAsync(ctx, o.H.ManagerId, item);

        var approved = await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item, new ReplacementApprovalInput("  jinko ", "Tiger Neo", "  jk-rpl-b01  ", "550 W", null,
            await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence)), None);

        Assert.True(approved.Succeeded, approved.Message);
        var stored = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == item);
        Assert.Equal(("JK-RPL-B01", OffSiteRepairOutcomes.ReplacedByManufacturer), (stored.ReplacementSerialNumber, stored.RepairOutcome));
    }

    // ================================================================== ReplacementEquipment.ValidateAsync

    private static async Task<(HandedOver H, InstalledAsset Panel)> PanelAsync(AfterSalesTestContext ctx)
    {
        var h = await ctx.HandedOverAsync();
        var panel = await ctx.Db.InstalledAssets.AsNoTracking().FirstAsync(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel);
        Assert.NotNull(panel.ProductId);
        return (h, panel);
    }

    [Fact]
    public async Task ReplacementEquipment_N_a_free_replacement_is_the_originals_catalog_product_and_a_paid_one_any_panel_product()
    {
        await using var ctx = Create();
        var (_, panel) = await PanelAsync(ctx);
        var otherPanel = await TechnicianPricedQuotationTests.CatalogAsync(ctx, "PANEL-ALT-1", ProductTypes.SolarPanel, 3_000_000m);

        var (free, freeError) = await ReplacementEquipment.ValidateAsync(ctx.Data(), panel, null, null, null, freeReplacement: true, None);
        var (paid, paidError) = await ReplacementEquipment.ValidateAsync(ctx.Data(), panel, otherPanel.Id, null, null, freeReplacement: false, None);

        Assert.Null(freeError);
        Assert.Equal((panel.ProductId!.Value, true), (free!.ProductId, free.SameProductAsOriginal));
        Assert.Null(paidError);
        Assert.Equal((otherPanel.Id, false), (paid!.ProductId, paid.SameProductAsOriginal));
    }

    [Fact]
    public async Task ReplacementEquipment_A_another_product_unknown_originals_other_types_and_wrong_brands_are_refused()
    {
        await using var ctx = Create();
        var (h, panel) = await PanelAsync(ctx);
        var otherPanel = await TechnicianPricedQuotationTests.CatalogAsync(ctx, "PANEL-ALT-2", ProductTypes.SolarPanel, 3_000_000m);
        var inverter = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == h.InverterId);
        var data = ctx.Data();

        Assert.Equal(AfterSalesErrorCodes.ReplacementProductIncompatible,
            (await ReplacementEquipment.ValidateAsync(data, panel, otherPanel.Id, null, null, true, None)).Error!.ErrorCode);    // free: the same product only
        Assert.Equal(AfterSalesErrorCodes.ReplacementProductBlocked,
            (await ReplacementEquipment.ValidateAsync(data, new InstalledAsset { Id = panel.Id, AssetType = AssetTypes.Panel, ProductId = null }, null, null, null, true, None))
            .Error!.ErrorCode);                                                                                                  // original product unknown
        Assert.Equal(AfterSalesErrorCodes.ReplacementProductIncompatible,
            (await ReplacementEquipment.ValidateAsync(data, inverter, otherPanel.Id, null, null, false, None)).Error!.ErrorCode);  // a panel cannot replace an inverter
        Assert.Equal(AfterSalesErrorCodes.ReplacementProductIncompatible,
            (await ReplacementEquipment.ValidateAsync(data, panel, null, "Longi", null, true, None)).Error!.ErrorCode);          // typed brand is not the catalog's
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed,
            (await ReplacementEquipment.ValidateAsync(data, panel, null, null, null, false, None)).Error!.ErrorCode);            // paid: a product must be chosen
    }

    [Fact]
    public async Task ReplacementEquipment_B_typed_names_in_another_case_match_and_a_discontinued_original_product_is_still_used_for_warranty()
    {
        await using var ctx = Create();
        var (_, panel) = await PanelAsync(ctx);
        var product = await ctx.Db.Products.SingleAsync(p => p.Id == panel.ProductId);
        product.Status = ProductStatus.Inactive;                                          // discontinued, not deleted
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        var (free, error) = await ReplacementEquipment.ValidateAsync(ctx.Data(), panel, null, $"  {product.Brand.ToUpperInvariant()} ", $" {product.Model!.ToLowerInvariant()}  ", true, None);

        Assert.Null(error);
        Assert.Equal((product.Id, product.Brand, true), (free!.ProductId, free.Manufacturer, free.SameProductAsOriginal));
    }
}
