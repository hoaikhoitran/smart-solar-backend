using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Flow 4 service-package rules that complete the Normal / Abnormal / Boundary coverage (2026-12-14 unit-test expansion): the entitlement state of a
/// purchased term and its waiting period, the panels a per-panel package may cover, the single-panel warranty extension and its renewal, the overlap and
/// conflict rules of per-panel coverage, the automatic disaster-claim evaluation and the coverage application (disaster protection, installation and
/// manufacturer warranty, partial coverage). Test names carry the scenario kind (<c>_N_</c>, <c>_A_</c>, <c>_B_</c>) of the function their prefix names;
/// InlineData rows carry it as a comment. Production code on SQLite with a fixed clock; data is SYNTHETIC.
/// </summary>
public sealed class PackageCoverageRulesTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);

    // ================================================================== PackageEntitlementStates

    private static ServiceSubscription Term(string status, int? paidDays = -30, int? startDays = -20, int? coverageDays = -13, int? endDays = 345,
        string kind = ServicePackageKinds.DisasterProtection)
        => new()
        {
            Id = Guid.NewGuid(), Kind = kind, Status = status, PackageName = "Storm shield", CoveredDisasterTypes = "STORM,FLOOD",
            PaidAt = paidDays is { } p ? Now.AddDays(p) : null, StartsAt = startDays is { } s ? Now.AddDays(s) : null,
            CoverageStartsAt = coverageDays is { } c ? Now.AddDays(c) : null, EndsAt = endDays is { } e ? Now.AddDays(e) : null,
        };

    [Theory]
    [InlineData("ACTIVE", "ACTIVE")]                                     // N: paid, started, past the waiting period
    [InlineData("waiting", "WAITING_PERIOD")]                            // N: started, inside the waiting period
    [InlineData("queued", "NOT_YET_EFFECTIVE")]                          // N: a paid renewal queued after the current term
    [InlineData("AWAITING_PAYMENT", "PENDING_PAYMENT")]                  // A: checkout open, protects nothing
    [InlineData("CANCELLED", "INACTIVE")]                                // A: cancelled, never in force
    [InlineData("CHECKOUT_EXPIRED", "INACTIVE")]                         // A: checkout expired
    [InlineData("unpaid_active", "INACTIVE")]                            // A: an ACTIVE status without a payment is not an entitlement
    [InlineData("ends_now", "EXPIRED")]                                  // B: the term's end is exclusive
    [InlineData("coverage_now", "ACTIVE")]                               // B: coverage starts exactly now
    [InlineData("starts_now", "WAITING_PERIOD")]                         // B: the term starts exactly now, the waiting period follows
    public void PackageEntitlementState_is_derived_from_the_status_and_the_terms_own_dates(string scenario, string expected)
    {
        var term = scenario switch
        {
            "waiting" => Term(SubscriptionStatuses.Active, startDays: -2, coverageDays: 5),
            "queued" => Term(SubscriptionStatuses.Paid, startDays: 30, coverageDays: 30, endDays: 395),
            "unpaid_active" => Term(SubscriptionStatuses.Active, paidDays: null),
            "ends_now" => Term(SubscriptionStatuses.Active, endDays: 0),
            "coverage_now" => Term(SubscriptionStatuses.Active, coverageDays: 0),
            "starts_now" => Term(SubscriptionStatuses.Active, startDays: 0, coverageDays: 7),
            _ => Term(scenario),
        };
        Assert.Equal(expected, PackageEntitlementStates.Of(term, Now));
    }

    [Theory]
    [InlineData(-20, -13, -13)]    // N: coverage starts 7 days after the term start
    [InlineData(null, -13, null)]  // A: a term that never started has no waiting period
    [InlineData(-20, null, null)]  // A: no coverage start recorded (e.g. a warranty extension)
    [InlineData(-20, -20, null)]   // B: coverage from the first day: no waiting period
    [InlineData(-20, -21, null)]   // B: coverage recorded before the start is not a waiting period
    public void WaitingPeriodEnd_is_the_coverage_start_only_when_it_follows_the_term_start(int? startDays, int? coverageDays, int? expectedDays)
        => Assert.Equal(expectedDays is { } d ? Now.AddDays(d) : null,
            PackageEntitlementStates.WaitingPeriodEnd(Term(SubscriptionStatuses.Active, startDays: startDays, coverageDays: coverageDays)));

    // ================================================================== panel eligibility (pure rules)

    private static InstalledAsset Panel(string? serial = "SN-1", int quantity = 1, string status = InstalledAssetStatuses.Active, string? source = EquipmentWarrantySources.CatalogProduct,
        int? warrantyEndDays = 3650, bool started = true, DateTimeOffset? nonOperationalSince = null, string type = AssetTypes.Panel)
        => new()
        {
            Id = Guid.NewGuid(), AssetType = type, SerialNumber = serial, Quantity = quantity, Status = status, WarrantySource = source,
            WarrantyStartsAt = started ? Now.AddDays(-30) : null, WarrantyEndsAt = warrantyEndDays is { } e ? Now.AddDays(e) : null, NonOperationalSince = nonOperationalSince,
        };

    [Theory]
    [InlineData("serialised_running", true)]       // N: a serialised panel with a running catalog warranty
    [InlineData("lot", false)]                     // A: a lot of 12 is not one panel
    [InlineData("no_serial", false)]               // A: a single unit without a serial cannot be identified
    [InlineData("unknown_source", false)]          // A: no verified catalog warranty
    [InlineData("no_start", false)]                // A: the warranty start is not determined
    [InlineData("ends_now", false)]                // B: a warranty ending exactly now cannot be extended
    [InlineData("ends_in_one_minute", true)]       // B: the last minute of the manufacturer warranty
    public void CanExtendWarranty_needs_a_single_serialised_panel_with_a_running_catalog_warranty(string scenario, bool expected)
    {
        var panel = scenario switch
        {
            "lot" => Panel(serial: null, quantity: 12),
            "no_serial" => Panel(serial: null),
            "unknown_source" => Panel(source: null),
            "no_start" => Panel(started: false),
            "ends_now" => Panel(warrantyEndDays: 0),
            "ends_in_one_minute" => Rewarranted(Panel(), Now.AddMinutes(1)),
            _ => Panel(),
        };
        Assert.Equal(expected, PanelCoverageRules.CanExtendWarranty(panel, Now));
    }

    private static InstalledAsset Rewarranted(InstalledAsset panel, DateTimeOffset end)
    {
        panel.WarrantyEndsAt = end;
        return panel;
    }

    [Theory]
    [InlineData("running", true)]                  // N: the same serialised panel, warranty still running
    [InlineData("ended", true)]                    // B: the manufacturer warranty ended: the renewal continues the extension term
    [InlineData("ends_now", true)]                 // B: ending exactly now does not stop a renewal
    [InlineData("lot", false)]                     // A: a lot cannot be renewed per panel
    [InlineData("no_dates", false)]                // A: no recorded warranty dates
    [InlineData("unknown_source", false)]          // A: no verified catalog warranty
    public void CanRenewWarrantyExtension_needs_the_same_serialised_panel_whatever_the_date(string scenario, bool expected)
    {
        var panel = scenario switch
        {
            "ended" => Panel(warrantyEndDays: -400),
            "ends_now" => Panel(warrantyEndDays: 0),
            "lot" => Panel(serial: null, quantity: 4),
            "no_dates" => Panel(warrantyEndDays: null),
            "unknown_source" => Panel(source: "MANUAL"),
            _ => Panel(),
        };
        Assert.Equal(expected, PanelCoverageRules.CanRenewWarrantyExtension(panel));
    }

    [Fact]
    public void SellablePanels_N_active_operational_panels_and_lots_are_sellable()
    {
        var single = Panel("SN-A");
        var lot = Panel(null, 6);

        Assert.Equal([single.Id, lot.Id], PanelCoverageRules.SellablePanels([single, lot]).Select(p => p.Id).ToArray());
    }

    [Fact]
    public void SellablePanels_A_replaced_pending_non_operational_and_non_panel_assets_are_never_sold()
    {
        var assets = new[]
        {
            Panel("SN-R", status: InstalledAssetStatuses.Replaced),
            Panel("SN-P", status: InstalledAssetStatuses.PendingAcceptance),
            Panel("SN-N", nonOperationalSince: Now.AddDays(-1)),
            Panel("INV-1", type: AssetTypes.Inverter),
        };

        Assert.Empty(PanelCoverageRules.SellablePanels(assets));
    }

    [Fact]
    public void SellablePanels_B_an_installation_without_assets_has_nothing_to_sell_and_a_panel_marked_operational_again_is_sellable()
    {
        Assert.Empty(PanelCoverageRules.SellablePanels([]));
        var repaired = Panel("SN-OK", nonOperationalSince: null);
        Assert.Single(PanelCoverageRules.SellablePanels([repaired, Panel("SN-OFF", nonOperationalSince: Now)]));
    }

    private static ServiceCoverageAllocation Allocation(InstalledAsset panel, int units) => new() { Id = Guid.NewGuid(), InstalledAssetId = panel.Id, UnitCount = units };

    [Fact]
    public void CoversEveryEligiblePanel_N_one_allocation_of_every_unit_of_every_eligible_panel_covers_the_contract()
    {
        var (a, lot) = (Panel("SN-A"), Panel(null, 6));
        var eligible = new Dictionary<Guid, InstalledAsset> { [a.Id] = a, [lot.Id] = lot };

        Assert.True(PanelCoverageRules.CoversEveryEligiblePanel([Allocation(a, 1), Allocation(lot, 6)], eligible));
    }

    [Fact]
    public void CoversEveryEligiblePanel_A_a_missing_panel_a_partial_lot_or_a_foreign_panel_does_not_cover_the_contract()
    {
        var (a, lot) = (Panel("SN-A"), Panel(null, 6));
        var eligible = new Dictionary<Guid, InstalledAsset> { [a.Id] = a, [lot.Id] = lot };

        Assert.False(PanelCoverageRules.CoversEveryEligiblePanel([Allocation(a, 1)], eligible));
        Assert.False(PanelCoverageRules.CoversEveryEligiblePanel([Allocation(a, 1), Allocation(lot, 5)], eligible));
        Assert.False(PanelCoverageRules.CoversEveryEligiblePanel([Allocation(a, 1), Allocation(Panel("SN-X"), 6)], eligible));
    }

    [Fact]
    public void CoversEveryEligiblePanel_B_no_eligible_panel_is_never_covered_even_by_no_allocation()
        => Assert.False(PanelCoverageRules.CoversEveryEligiblePanel([], new Dictionary<Guid, InstalledAsset>()));

    // ================================================================== per-panel coverage overlap (database reads)

    [Fact]
    public async Task HoldsAsync_N_a_paid_term_still_running_at_the_new_terms_start_holds_its_panels()
    {
        await using var ctx = Create();
        Assert.True(await PanelCoverageRules.HoldsAsync(ctx.Data(), Term(SubscriptionStatuses.Active), Now.AddDays(10), Now, None));
        Assert.True(await PanelCoverageRules.HoldsAsync(ctx.Data(), Term(SubscriptionStatuses.Paid, startDays: 30, endDays: null), Now.AddDays(10), Now, None));
    }

    [Fact]
    public async Task HoldsAsync_A_cancelled_expired_checkout_or_unpaid_terms_hold_nothing()
    {
        await using var ctx = Create();
        Assert.False(await PanelCoverageRules.HoldsAsync(ctx.Data(), Term(SubscriptionStatuses.Cancelled), Now, Now, None));
        Assert.False(await PanelCoverageRules.HoldsAsync(ctx.Data(), Term(SubscriptionStatuses.CheckoutExpired), Now, Now, None));
        var stale = Term(SubscriptionStatuses.AwaitingPayment);
        stale.CheckoutExpiresAt = Now.AddMinutes(-1);
        Assert.False(await PanelCoverageRules.HoldsAsync(ctx.Data(), stale, Now, Now, None));   // checkout over, no cash payment pending
    }

    [Fact]
    public async Task HoldsAsync_B_a_term_ending_exactly_at_the_new_start_and_a_checkout_expiring_exactly_now_hold_nothing()
    {
        await using var ctx = Create();
        var ending = Term(SubscriptionStatuses.Active, endDays: 10);
        Assert.False(await PanelCoverageRules.HoldsAsync(ctx.Data(), ending, Now.AddDays(10), Now, None));
        Assert.True(await PanelCoverageRules.HoldsAsync(ctx.Data(), ending, Now.AddDays(10).AddSeconds(-1), Now, None));
        var checkout = Term(SubscriptionStatuses.AwaitingPayment);
        checkout.CheckoutExpiresAt = Now;
        Assert.False(await PanelCoverageRules.HoldsAsync(ctx.Data(), checkout, Now, Now, None));
        checkout.CheckoutExpiresAt = Now.AddSeconds(1);
        Assert.True(await PanelCoverageRules.HoldsAsync(ctx.Data(), checkout, Now, Now, None));
    }

    /// <summary>A handed-over installation; its first serialised panel's catalog warranty is set to end at <paramref name="warrantyEnd"/>.</summary>
    private static async Task<(HandedOver H, InstalledAsset Panel)> InstallationAsync(AfterSalesTestContext ctx, DateTimeOffset? warrantyEnd = null)
    {
        var h = await ctx.HandedOverAsync();
        var panel = await ctx.Db.InstalledAssets.FirstAsync(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel && a.SerialNumber != null);
        var end = warrantyEnd ?? ctx.Clock.GetUtcNow().AddYears(5);
        (panel.WarrantySource, panel.WarrantyMonths, panel.WarrantyStartsAt, panel.WarrantyEndsAt)
            = (EquipmentWarrantySources.CatalogProduct, 120, end.AddMonths(-120), end);   // a dated catalog warranty (the check constraints hold)
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        return (h, panel);
    }

    private static ServiceSubscription PanelTerm(HandedOver h, string kind, Guid? renews = null)
        => new()
        {
            Id = Guid.NewGuid(), Kind = kind, Status = SubscriptionStatuses.AwaitingPayment, ContractId = h.ContractId, ProjectId = h.ProjectId,
            CustomerUserId = h.CustomerId, CoverageScope = CoverageScopes.Panel, PackageName = "Per panel", RenewsSubscriptionId = renews,
        };

    [Fact]
    public async Task Conflict_N_a_new_per_panel_term_on_an_active_uncovered_panel_has_no_conflict()
    {
        await using var ctx = Create();
        var (h, panel) = await InstallationAsync(ctx);

        Assert.Null(await PanelCoverageRules.ConflictAsync(ctx.Data(), PanelTerm(h, ServicePackageKinds.DisasterProtection), [Allocation(panel, 1)],
            ctx.Clock.GetUtcNow(), ctx.Clock.GetUtcNow(), None));
        Assert.Null(await PanelCoverageRules.ConflictAsync(ctx.Data(), PanelTerm(h, ServicePackageKinds.WarrantyExtension), [Allocation(panel, 1)],
            ctx.Clock.GetUtcNow(), ctx.Clock.GetUtcNow(), None));
    }

    [Fact]
    public async Task Conflict_A_two_panels_in_one_extension_a_non_panel_asset_or_more_units_than_the_panel_has_are_refused()
    {
        await using var ctx = Create();
        var (h, panel) = await InstallationAsync(ctx);
        var second = await ctx.Db.InstalledAssets.AsNoTracking().FirstAsync(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel && a.Id != panel.Id);
        var inverter = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == h.InverterId);
        var now = ctx.Clock.GetUtcNow();
        var data = ctx.Data();

        Assert.Equal("Warranty extension requires exactly one panel.", await PanelCoverageRules.ConflictAsync(data, PanelTerm(h, ServicePackageKinds.WarrantyExtension),
            [Allocation(panel, 1), Allocation(second, 1)], now, now, None));
        Assert.Contains("is not an active installed panel", await PanelCoverageRules.ConflictAsync(data, PanelTerm(h, ServicePackageKinds.DisasterProtection),
            [Allocation(inverter, 1)], now, now, None));
        Assert.Contains("2 unit(s) requested but only 1 of 1", await PanelCoverageRules.ConflictAsync(data, PanelTerm(h, ServicePackageKinds.DisasterProtection),
            [Allocation(panel, 2)], now, now, None));
    }

    [Fact]
    public async Task Conflict_B_a_warranty_ending_exactly_now_refuses_a_new_extension_but_not_the_renewal_of_the_same_panel()
    {
        await using var ctx = Create();
        var (h, panel) = await InstallationAsync(ctx, warrantyEnd: Now);
        ctx.Clock.Now = Now;

        Assert.Equal("The panel is no longer eligible for warranty extension.", await PanelCoverageRules.ConflictAsync(ctx.Data(),
            PanelTerm(h, ServicePackageKinds.WarrantyExtension), [Allocation(panel, 1)], Now, Now, None));
        Assert.Null(await PanelCoverageRules.ConflictAsync(ctx.Data(), PanelTerm(h, ServicePackageKinds.WarrantyExtension, renews: Guid.NewGuid()),
            [Allocation(panel, 1)], Now, Now, None));
    }

    // ================================================================== ItemCoverages: partial coverage

    [Theory]
    [InlineData("CHARGEABLE", null, true)]                                   // N: chargeable work is quoted
    [InlineData("DISASTER_PROTECTION", null, true)]                          // N: disaster support pays only part: quoted
    [InlineData("INSTALLATION_WARRANTY", null, false)]                       // N: fully covered free
    [InlineData("INSTALLATION_WARRANTY", "TRANSPORT", true)]                 // B: covered, but one remedy outside the policy is payable
    [InlineData("MANUFACTURER_WARRANTY", "", false)]                         // B: an empty payable list is nothing payable
    [InlineData("PENDING", null, false)]                                     // A: an undecided item is never quoted
    public void NeedsQuotation_follows_the_coverage_and_the_payable_remedies(string coverage, string? chargeable, bool expected)
        => Assert.Equal(expected, ItemCoverages.NeedsQuotation(new ServiceItem { Coverage = coverage, ChargeableRemedies = chargeable }));

    [Theory]
    [InlineData("LABOR,TRANSPORT", "LABOR|TRANSPORT")]   // N: the payable remedies in order
    [InlineData("PARTS", "PARTS")]                         // N: one payable remedy
    [InlineData(null, "")]                                 // B: fully covered: nothing payable
    [InlineData("", "")]                                   // B: empty
    [InlineData(",,LABOR,,", "LABOR")]                     // A: malformed separators never create empty remedies
    [InlineData(",", "")]                                  // A: separators only
    public void ChargeableOf_lists_the_payable_remedies_of_a_partly_covered_item(string? chargeable, string expected)
        => Assert.Equal(expected, string.Join('|', ItemCoverages.ChargeableOf(new ServiceItem { Coverage = ItemCoverages.InstallationWarranty, ChargeableRemedies = chargeable })));

    // ================================================================== automatic disaster-claim evaluation

    /// <summary>A handed-over installation with a paid STORM/FLOOD disaster term (7-day waiting period) and the clock inside its coverage.</summary>
    private static async Task<(HandedOver H, ServiceSubscription Term)> DisasterTermAsync(AfterSalesTestContext ctx)
    {
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection));
        ctx.Clock.Now = term.CoverageStartsAt!.Value.AddDays(2).ToUniversalTime();
        return (h, term);
    }

    private static (ServiceRequest Request, DisasterClaim Claim) Claim(AfterSalesTestContext ctx, HandedOver h, ServiceSubscription term, DateTimeOffset incidentAt,
        string type = DisasterTypes.Storm, Guid? customer = null, string status = ClaimStatuses.Submitted)
    {
        var request = new ServiceRequest
        {
            Id = Guid.NewGuid(), RequestNumber = "SR-TEST-0001", CustomerUserId = customer ?? h.CustomerId, ProjectId = h.ProjectId, CreatedAt = ctx.Clock.GetUtcNow(),
        };
        var claim = new DisasterClaim
        {
            Id = Guid.NewGuid(), RequestId = request.Id, SubscriptionId = term.Id, DisasterType = type, IncidentOccurredAt = incidentAt, Status = status, Revision = 1,
        };
        return (request, claim);
    }

    private static List<T> Added<T>(AfterSalesTestContext ctx) where T : class
        => ctx.Db.ChangeTracker.Entries<T>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();

    [Fact]
    public async Task ClaimResult_N_a_covered_storm_in_the_customers_running_term_with_visit_evidence_is_approved()
    {
        await using var ctx = Create();
        var (h, term) = await DisasterTermAsync(ctx);
        var (request, claim) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1));

        var (status, reason) = await DisasterClaimEvaluation.ResultAsync(ctx.Data(), request, claim, true, None);

        Assert.Equal(ClaimStatuses.Approved, status);
        Assert.Contains("STORM covered, waiting period passed", reason);
    }

    [Fact]
    public async Task ClaimResult_B_an_incident_exactly_at_the_coverage_start_is_covered_and_one_second_earlier_is_not()
    {
        await using var ctx = Create();
        var (h, term) = await DisasterTermAsync(ctx);

        var atStart = await DisasterClaimEvaluation.ResultAsync(ctx.Data(), Claim(ctx, h, term, term.CoverageStartsAt!.Value).Request,
            Claim(ctx, h, term, term.CoverageStartsAt.Value).Claim, true, None);
        var (request, early) = Claim(ctx, h, term, term.CoverageStartsAt.Value.AddSeconds(-1));
        var before = await DisasterClaimEvaluation.ResultAsync(ctx.Data(), request, early, true, None);

        Assert.Equal(ClaimStatuses.Approved, atStart.Status);
        Assert.Equal((ClaimStatuses.NotEligible, "The incident happened before coverage started (waiting period or before the term)."), before);
    }

    [Fact]
    public async Task ApplyClaim_N_a_pending_eligible_claim_is_approved_by_the_backend_with_history_and_the_customers_notification()
    {
        await using var ctx = Create();
        var (h, term) = await DisasterTermAsync(ctx);
        var (request, claim) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1));
        var now = ctx.Clock.GetUtcNow();

        await DisasterClaimEvaluation.ApplyAsync(ctx.Data(), request, claim, true, now, None);

        Assert.Equal((ClaimStatuses.Approved, (Guid?)null, (DateTimeOffset?)now, 2), (claim.Status, claim.DecidedByUserId, claim.DecidedAt, claim.Revision));
        Assert.Equal(2, Added<AfterSalesEvent>(ctx).Count(e => e.EventType == "CLAIM_ELIGIBLE"));   // claim + request history
        var notice = Assert.Single(Added<AfterSalesNotification>(ctx));
        Assert.Equal((h.CustomerId, "CLAIM_DECIDED"), (notice.RecipientUserId, notice.Type));
    }

    [Fact]
    public async Task ApplyClaim_A_a_claim_on_another_customers_term_is_stored_not_eligible_with_the_reason()
    {
        await using var ctx = Create();
        var (h, term) = await DisasterTermAsync(ctx);
        var stranger = Guid.NewGuid();
        var (request, claim) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1), customer: stranger);

        await DisasterClaimEvaluation.ApplyAsync(ctx.Data(), request, claim, true, ctx.Clock.GetUtcNow(), None);

        Assert.Equal((ClaimStatuses.NotEligible, "No disaster-protection term of this customer covered the incident."), (claim.Status, claim.DecisionReason));
        Assert.Equal(2, Added<AfterSalesEvent>(ctx).Count(e => e.EventType == "CLAIM_NOT_ELIGIBLE"));
        Assert.Equal(stranger, Assert.Single(Added<AfterSalesNotification>(ctx)).RecipientUserId);
    }

    [Fact]
    public async Task ApplyClaim_B_a_reconsideration_keeps_the_first_reason_and_a_decided_or_unevidenced_claim_is_left_unchanged()
    {
        await using var ctx = Create();
        var (h, term) = await DisasterTermAsync(ctx);
        var (request, reconsidered) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1), status: ClaimStatuses.ReconsiderationRequested);
        reconsidered.DecisionReason = "Historical rejection";
        var (_, decided) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1), status: ClaimStatuses.Rejected);
        var (_, unevidenced) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1));

        await DisasterClaimEvaluation.ApplyAsync(ctx.Data(), request, reconsidered, true, ctx.Clock.GetUtcNow(), None);
        await DisasterClaimEvaluation.ApplyAsync(ctx.Data(), request, decided, true, ctx.Clock.GetUtcNow(), None);
        await DisasterClaimEvaluation.ApplyAsync(ctx.Data(), request, unevidenced, false, ctx.Clock.GetUtcNow(), None);

        Assert.Equal((ClaimStatuses.Approved, "Historical rejection"), (reconsidered.Status, reconsidered.FirstDecisionReason));
        Assert.Equal((ClaimStatuses.Rejected, 1), (decided.Status, decided.Revision));
        Assert.Equal((ClaimStatuses.Submitted, 1), (unevidenced.Status, unevidenced.Revision));
        Assert.Single(Added<AfterSalesNotification>(ctx));                                  // only the reconsidered claim was decided
    }

    // ================================================================== coverage application (CoverageApplication)

    [Fact]
    public async Task DisasterCoverageProblem_N_an_approved_claim_of_the_customers_installation_term_covers_its_equipment()
    {
        await using var ctx = Create();
        var (h, term) = await DisasterTermAsync(ctx);
        var (request, claim) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1), status: ClaimStatuses.Approved);
        var panel = await ctx.Db.InstalledAssets.AsNoTracking().FirstAsync(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel);

        Assert.Null(await CoverageApplication.DisasterCoverageProblemAsync(ctx.Data(), request, claim, panel, None));
        Assert.Null(await CoverageApplication.DisasterCoverageProblemAsync(ctx.Data(), request, claim, null, None));   // installation-wide term: workmanship too
    }

    [Fact]
    public async Task DisasterCoverageProblem_A_another_customers_term_or_equipment_of_another_installation_is_not_covered()
    {
        await using var ctx = Create();
        var (h, term) = await DisasterTermAsync(ctx);
        var (foreignRequest, foreignClaim) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1), customer: Guid.NewGuid(), status: ClaimStatuses.Approved);
        var (request, claim) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1), status: ClaimStatuses.Approved);
        var elsewhere = new InstalledAsset { Id = Guid.NewGuid(), ProjectId = Guid.NewGuid(), AssetType = AssetTypes.Panel, Model = "Tiger Neo", Quantity = 1 };

        Assert.Equal("The approved claim has no disaster-protection term of this customer's installation.",
            await CoverageApplication.DisasterCoverageProblemAsync(ctx.Data(), foreignRequest, foreignClaim, null, None));
        Assert.Equal("The item's equipment does not belong to this installation.",
            await CoverageApplication.DisasterCoverageProblemAsync(ctx.Data(), request, claim, elsewhere, None));
    }

    [Fact]
    public async Task DisasterCoverageProblem_B_an_incident_inside_the_waiting_period_by_one_second_is_not_covered()
    {
        await using var ctx = Create();
        var (h, term) = await DisasterTermAsync(ctx);
        var (atStart, atStartClaim) = Claim(ctx, h, term, term.CoverageStartsAt!.Value, status: ClaimStatuses.Approved);
        var (early, earlyClaim) = Claim(ctx, h, term, term.CoverageStartsAt.Value.AddSeconds(-1), status: ClaimStatuses.Approved);

        Assert.Null(await CoverageApplication.DisasterCoverageProblemAsync(ctx.Data(), atStart, atStartClaim, null, None));
        Assert.Equal("The incident happened before coverage started (waiting period or before the term).",
            await CoverageApplication.DisasterCoverageProblemAsync(ctx.Data(), early, earlyClaim, null, None));
    }

    private static ServiceItem Item(Guid? assetId) => new()
    {
        Id = Guid.NewGuid(), AssetId = assetId, Description = "Panel R1 hot spot", Status = ItemStatuses.Open, Coverage = ItemCoverages.Pending,
    };

    [Fact]
    public async Task ApplyCoverage_N_an_installation_warranty_in_force_authorizes_the_item_free_with_the_automatic_decision_recorded()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var request = new ServiceRequest { Id = Guid.NewGuid(), ProjectId = h.ProjectId, CustomerUserId = h.CustomerId, CreatedAt = ctx.Clock.GetUtcNow(),
            InstallationWarrantyEndsAt = ctx.Clock.GetUtcNow().AddYears(5), WithinInstallationWarranty = true };
        var item = Item(null);
        var now = ctx.Clock.GetUtcNow();

        var problem = await CoverageApplication.ApplyAsync(ctx.Data(), ctx.Diagnosis(), request, item,
            new CoverageDecision(item.Id, ItemCoverages.InstallationWarranty, "workmanship"), null, null, now, None);

        Assert.Null(problem);
        Assert.Equal((ItemCoverages.InstallationWarranty, ItemStatuses.Authorized, (Guid?)null, (DateTimeOffset?)now),
            (item.Coverage, item.Status, item.CoverageDecidedByUserId, item.CoverageDecidedAt));
        Assert.Contains("(automatic entitlement evaluation)", Assert.Single(Added<AfterSalesEvent>(ctx), e => e.EventType == "COVERAGE_DECIDED").Detail);
    }

    [Fact]
    public async Task ApplyCoverage_A_an_ended_installation_warranty_an_unapproved_claim_an_unknown_coverage_or_an_unverified_device_warranty_is_refused()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var now = ctx.Clock.GetUtcNow();
        var ended = new ServiceRequest { Id = Guid.NewGuid(), ProjectId = h.ProjectId, CustomerUserId = h.CustomerId, CreatedAt = now,
            InstallationWarrantyEndsAt = now.AddDays(-1), WithinInstallationWarranty = false };
        var unverified = new InstalledAsset { Id = h.InverterId };
        var inverter = await ctx.Db.InstalledAssets.SingleAsync(a => a.Id == h.InverterId);
        (inverter.WarrantySource, inverter.WarrantyMonths, inverter.WarrantyStartsAt, inverter.WarrantyEndsAt) = (null, null, null, null);   // no verified catalog warranty
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var item = Item(unverified.Id);

        var data = ctx.Data();
        var diagnosis = ctx.Diagnosis();
        CoverageDecision Decide(string coverage) => new(item.Id, coverage, "x");

        var endedWarranty = await CoverageApplication.ApplyAsync(data, diagnosis, ended, item, Decide(ItemCoverages.InstallationWarranty), null, null, now, None);
        var notApproved = await CoverageApplication.ApplyAsync(data, diagnosis, ended, item, Decide(ItemCoverages.DisasterProtection),
            new DisasterClaim { Status = ClaimStatuses.NotEligible }, null, now, None);
        var unknown = await CoverageApplication.ApplyAsync(data, diagnosis, ended, item, Decide("FREE_OF_CHARGE"), null, null, now, None);
        var unverifiedWarranty = await CoverageApplication.ApplyAsync(data, diagnosis, ended, item, Decide(ItemCoverages.ManufacturerWarranty), null, null, now, None);

        Assert.Equal(AfterSalesErrorCodes.InvalidState, endedWarranty!.ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, notApproved!.ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, unknown!.ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.WarrantySourceUnverified, unverifiedWarranty!.ErrorCode);
        Assert.Equal((ItemCoverages.Pending, ItemStatuses.Open), (item.Coverage, item.Status));   // nothing decided
    }

    [Fact]
    public async Task ApplyCoverage_B_the_manufacturer_warranty_covers_a_fault_reported_one_second_before_its_end_and_not_at_its_end()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var inverter = await ctx.Db.InstalledAssets.SingleAsync(a => a.Id == h.InverterId);
        var end = ctx.Clock.GetUtcNow().AddDays(30);
        (inverter.WarrantySource, inverter.WarrantyMonths, inverter.WarrantyStartsAt, inverter.WarrantyEndsAt) = (EquipmentWarrantySources.CatalogProduct, 60, end.AddMonths(-60), end);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        ServiceRequest Reported(DateTimeOffset at) => new() { Id = Guid.NewGuid(), ProjectId = h.ProjectId, CustomerUserId = h.CustomerId, CreatedAt = at };
        var atEnd = Item(h.InverterId);
        var lastSecond = Item(h.InverterId);

        var refused = await CoverageApplication.ApplyAsync(ctx.Data(), ctx.Diagnosis(), Reported(end), atEnd,
            new CoverageDecision(atEnd.Id, ItemCoverages.ManufacturerWarranty, "manufacturer"), null, null, end, None);
        var covered = await CoverageApplication.ApplyAsync(ctx.Data(), ctx.Diagnosis(), Reported(end.AddSeconds(-1)), lastSecond,
            new CoverageDecision(lastSecond.Id, ItemCoverages.ManufacturerWarranty, "manufacturer"), null, null, end, None);

        Assert.Equal(AfterSalesErrorCodes.InvalidState, refused!.ErrorCode);
        Assert.Null(covered);
        Assert.Equal((ItemCoverages.ManufacturerWarranty, ItemStatuses.Authorized, (DateTimeOffset?)end), (lastSecond.Coverage, lastSecond.Status, lastSecond.EquipmentWarrantyEndsAt));
    }

    [Fact]
    public async Task ClaimResult_A_an_uncovered_disaster_type_or_another_customers_term_is_not_eligible_with_the_reason()
    {
        await using var ctx = Create();
        var (h, term) = await DisasterTermAsync(ctx);
        var (request, lightning) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1), type: DisasterTypes.Lightning);
        var (foreignRequest, foreign) = Claim(ctx, h, term, ctx.Clock.GetUtcNow().AddDays(-1), customer: Guid.NewGuid());

        var uncovered = await DisasterClaimEvaluation.ResultAsync(ctx.Data(), request, lightning, true, None);
        var notTheirs = await DisasterClaimEvaluation.ResultAsync(ctx.Data(), foreignRequest, foreign, true, None);

        Assert.Equal((ClaimStatuses.NotEligible, $"LIGHTNING is not covered by the package {term.PackageName}."), uncovered);
        Assert.Equal((ClaimStatuses.NotEligible, "No disaster-protection term of this customer covered the incident."), notTheirs);
    }
}
