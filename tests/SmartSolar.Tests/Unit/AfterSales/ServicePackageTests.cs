using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Service packages: periodic maintenance no longer sold (history only), one term per kind with prepaid renewal, cancellation, waiting period,
/// support caps and reservation.
/// </summary>
public sealed class ServicePackageTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Periodic_maintenance_is_no_longer_sold_and_historical_maintenance_terms_stay_readable_without_visits()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var admin = await ctx.Installation.Scheduling.Inner.SeedUserAsync("Admin");
        // The Admin can no longer create a MAINTENANCE package (2026-12-13).
        var refused = await ctx.Packages().CreatePackageAsync(admin.Id,
            new PackageInput(ServicePackageKinds.Maintenance, "Care 12", null, 2_000_000m, 12, null, null, null, null, true), None);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, refused.ErrorCode);
        // A historical MAINTENANCE package, even left active, is never offered to customers nor bought under another kind.
        var care = await ctx.PackageAsync(admin.Id, ServicePackageKinds.Maintenance, price: 2_000_000m);
        await ctx.Db.ServicePackages.Where(p => p.Id == care.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, true));
        Assert.DoesNotContain(await ctx.Packages().ListPackagesAsync(null, true, None), p => p.Kind == ServicePackageKinds.Maintenance);
        Assert.Contains(await ctx.Packages().ListPackagesAsync(null, false, None), p => p.PackageId == care.Id);   // the Admin still sees the history
        Assert.Equal(AfterSalesErrorCodes.PackageNotFound,
            (await ctx.Packages().PurchaseAsync(h.CustomerId, new PurchaseInput(h.ContractId, care.Id, false), None)).ErrorCode);
        var customer = h.CustomerId;

        // A maintenance term bought before keeps its snapshot and stays readable; no visit is generated any more.
        var term = await ctx.ActiveTermAsync(h, care);
        Assert.Equal((SubscriptionStatuses.Active, "6,12"), (term.Status, term.VisitMonths));
        var view = Assert.Single(await ctx.Packages().ListForCustomerAsync(customer, None), s => s.SubscriptionId == term.Id);
        Assert.Equal(ServicePackageKinds.Maintenance, view.Kind);
        Assert.Equal(new[] { 6, 12 }, view.VisitMonths);
        Assert.Equal(0, (await ctx.Sweep().RunOnceAsync(None)).Total);
    }

    [Fact]
    public async Task One_term_per_kind_with_one_prepaid_renewal_that_starts_when_the_current_term_ends()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        // Installation-wide terms are no longer sold (maintenance discontinued 2026-12-13, disaster sold per panel since 2026-12-10): historical terms keep
        // their renewal rule. A historical maintenance term and its prepaid renewal: the renewal starts exactly when the current term ends.
        var care = await ctx.PackageAsync(h.AdminId, ServicePackageKinds.Maintenance);
        var first = await ctx.ActiveTermAsync(h, care);
        Assert.Equal(SubscriptionStatuses.Active, first.Status);
        var renewal = await ctx.ActiveTermAsync(h, care);
        Assert.Equal((SubscriptionStatuses.Paid, first.EndsAt), (renewal.Status, renewal.StartsAt));
        Assert.Equal(first.Id, renewal.RenewsSubscriptionId);

        // Installation-wide disaster terms bought before 2026-12-10 (historical): a prepaid renewal still starts when the current term ends, without a new
        // waiting period; a new installation-wide disaster purchase is refused (disaster cover is sold per panel).
        var shield = await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection);
        var legacy = await ctx.LegacyInstallationTermAsync(h, shield);
        Assert.Equal((SubscriptionStatuses.Active, legacy.StartsAt!.Value.AddDays(7)), (legacy.Status, legacy.CoverageStartsAt!.Value));   // waiting period
        var legacyRenewal = await ctx.LegacyInstallationTermAsync(h, shield);
        Assert.Equal((SubscriptionStatuses.Paid, legacy.EndsAt, legacy.EndsAt), (legacyRenewal.Status, legacyRenewal.StartsAt, legacyRenewal.CoverageStartsAt));
        Assert.Equal(AfterSalesErrorCodes.PricingUnitMismatch, (await ctx.Packages().PurchaseAsync(h.CustomerId, new PurchaseInput(h.ContractId, shield.Id, false), None)).ErrorCode);
    }

    [Fact]
    public async Task Only_unpaid_packages_can_be_cancelled_a_paid_one_is_refused_because_refunds_are_not_handled()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var care = await ctx.PackageAsync(h.AdminId, ServicePackageKinds.Maintenance);
        var active = await ctx.ActiveTermAsync(h, care);
        var renewal = await ctx.ActiveTermAsync(h, care);   // paid, starts later

        // Main flow: an unpaid order is cancelled at once by the customer.
        var unpaid = (await ctx.Packages().PurchaseAsync(h.CustomerId, new PurchaseInput(h.ContractId,
            (await PerPanelServicePackageTests.PerPanelPackageAsync(ctx, h.AdminId, ServicePackageKinds.DisasterProtection, 700_000m)).Id, false), None)).Value!;   // full-contract disaster cover
        Assert.Equal(SubscriptionStatuses.Cancelled, (await ctx.Packages().RequestCancellationAsync(h.CustomerId, unpaid.SubscriptionIds[0], "No need", None)).Value!.Status);

        // Business rule: paid and active packages are not cancelled online (that would owe a refund, which this system does not handle); nothing changes.
        foreach (var subscriptionId in new[] { renewal.Id, active.Id })
        {
            var refused = await ctx.Packages().RequestCancellationAsync(h.CustomerId, subscriptionId, "Moving house", None);
            Assert.Equal(AfterSalesErrorCodes.PaidCancellationUnsupported, refused.ErrorCode);
            Assert.Equal(409, SmartSolar.Api.Controllers.OperationResultControllerBase.StatusFor(refused.ErrorCode!));
        }
        Assert.Equal(SubscriptionStatuses.Paid, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == renewal.Id)).Status);
        Assert.Equal(SubscriptionStatuses.Active, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == active.Id)).Status);

        // A request made before this rule (CANCELLATION_REQUESTED in the database): the Manager can only reject it; approving is refused.
        var tracked = await ctx.Db.ServiceSubscriptions.SingleAsync(s => s.Id == renewal.Id);
        tracked.Status = SubscriptionStatuses.CancellationRequested;
        tracked.CancellationRequestedAt = ctx.Clock.GetUtcNow();
        tracked.CancellationReason = "Moving house";
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        Assert.Equal(AfterSalesErrorCodes.PaidCancellationUnsupported, (await ctx.Packages().DecideCancellationAsync(h.ManagerId, renewal.Id, true, null, None)).ErrorCode);
        Assert.Equal(SubscriptionStatuses.CancellationRequested, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == renewal.Id)).Status);
        var rejected = (await ctx.Packages().DecideCancellationAsync(h.ManagerId, renewal.Id, false, "Keep the package", None)).Value!;
        Assert.Equal((SubscriptionStatuses.Paid, (DateTimeOffset?)null), (rejected.Status, rejected.CancellationRequestedAt));
        // Nothing left to decide: the state machine refuses a second decision.
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Packages().DecideCancellationAsync(h.ManagerId, renewal.Id, false, null, None)).ErrorCode);
    }

    [Fact]
    public async Task The_sweep_cancels_unpaid_orders_of_a_cancelled_installation_but_never_a_paid_package()
    {
        await using var ctx = Create();
        var (paid, project, _, _) = await InstallationTests.ScheduledAsync(ctx.Installation);
        var admin = await ctx.Installation.Scheduling.Inner.SeedUserAsync("Admin");
        var care = await ctx.PackageAsync(admin.Id, ServicePackageKinds.Maintenance);
        var shield = await ctx.PackageAsync(admin.Id, ServicePackageKinds.DisasterProtection);
        // Historical orders (installation-wide packages are no longer sold): a PAID maintenance order and an unpaid disaster order taken before handover.
        var now = ctx.Clock.GetUtcNow();
        var paidSubscription = new ServiceSubscription
        {
            Id = Guid.NewGuid(), CustomerUserId = paid.CustomerId, ContractId = paid.ContractId, ProjectId = project.ProjectId, PackageId = care.Id, Kind = care.Kind,
            Status = SubscriptionStatuses.Paid, PackageName = care.Name, Price = care.Price, DurationMonths = care.DurationMonths, VisitMonths = care.VisitMonths,
            PaidAt = now, CreatedAt = now, UpdatedAt = now,
        };
        ctx.Db.ServiceSubscriptions.Add(paidSubscription);
        var paidOrder = new { SubscriptionIds = new[] { paidSubscription.Id } };
        var unpaidSubscription = new ServiceSubscription
        {
            Id = Guid.NewGuid(), CustomerUserId = paid.CustomerId, ContractId = paid.ContractId, ProjectId = project.ProjectId, PackageId = shield.Id, Kind = shield.Kind,
            Status = SubscriptionStatuses.AwaitingPayment, PackageName = shield.Name, Price = shield.Price, DurationMonths = shield.DurationMonths,
            CoveredDisasterTypes = shield.CoveredDisasterTypes, CoveragePercent = shield.CoveragePercent, PerIncidentLimit = shield.PerIncidentLimit, TermLimit = shield.TermLimit,
            CheckoutExpiresAt = now.AddDays(30), CreatedAt = now, UpdatedAt = now,
        };
        ctx.Db.ServiceSubscriptions.Add(unpaidSubscription);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var unpaidOrder = new { SubscriptionIds = new[] { unpaidSubscription.Id } };
        Assert.Equal(SubscriptionStatuses.Paid, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == paidOrder.SubscriptionIds[0])).Status);

        // The installation is cancelled before handover.
        var staff = (await ctx.Installation.Installations().GetForManagerAsync(project.ProjectId, None)).Value!;
        Assert.True((await ctx.Installation.Installations().CancelAsync(paid.ManagerId, project.ProjectId, staff.Revision, "Customer moved", None)).Succeeded);
        await ctx.Sweep().RunOnceAsync(None);

        // The unpaid order is cancelled; the paid one is untouched (no automatic cancellation of paid orders, no refund record).
        Assert.Equal(SubscriptionStatuses.Cancelled, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == unpaidOrder.SubscriptionIds[0])).Status);
        var stillPaid = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == paidOrder.SubscriptionIds[0]);
        Assert.Equal((SubscriptionStatuses.Paid, (DateTimeOffset?)null, (DateTimeOffset?)null), (stillPaid.Status, stillPaid.StartsAt, stillPaid.CancelledAt));
    }

    [Fact]
    public async Task Disaster_claims_respect_the_waiting_period_are_evaluated_automatically_and_a_historical_rejection_is_reconsidered_once()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection));

        // Inside the term but during the 7-day waiting period: tied to the term, not eligible.
        ctx.Clock.Now = term.StartsAt!.Value.AddDays(3).ToUniversalTime();
        var early = await ctx.FaultAsync(h, "Storm bent the rails", disasterType: DisasterTypes.Storm, incidentAt: term.StartsAt.Value.AddDays(2));
        Assert.Equal((ClaimStatuses.NotEligible, (Guid?)term.Id), (early.Claim!.Status, early.Claim.SubscriptionId));

        ctx.Clock.Now = term.CoverageStartsAt!.Value.AddDays(2).ToUniversalTime();
        var storm = await ctx.FaultAsync(h, "Storm broke two panels", disasterType: DisasterTypes.Storm, incidentAt: ctx.Clock.GetUtcNow().AddDays(-1));
        Assert.Equal(ClaimStatuses.Submitted, storm.Claim!.Status);   // recorded at the report; evaluated once the technician's visit evidence exists

        // 2026-12-14: no Manager approval. A rule-satisfying claim without visit evidence of the damage stays pending (never approved blindly)...
        var request = await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == storm.RequestId);
        var pending = await ctx.Db.DisasterClaims.SingleAsync(c => c.RequestId == storm.RequestId);
        Assert.Equal(((string?)null, "visit evidence (photos) of the damage"), await DisasterClaimEvaluation.ResultAsync(ctx.Data(), request, pending, null, None));
        // ...and is approved by the backend (no decider) when the inspection adds the evidence and the coverage is decided.
        var items = await ctx.InspectedAsync(h, storm.RequestId, ctx.Clock.GetUtcNow().AddDays(2), new DiagnosedItemInput(null, "Panels R1", "cracked", null));
        await ctx.DecideAsync(h, storm.RequestId, (items[0], ItemCoverages.DisasterProtection));
        var decided = await ctx.Db.DisasterClaims.AsNoTracking().SingleAsync(c => c.RequestId == storm.RequestId);
        Assert.Equal((ClaimStatuses.Approved, (Guid?)null), (decided.Status, decided.DecidedByUserId));
        Assert.Single(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectId == decided.Id && e.EventType == "CLAIM_ELIGIBLE").ToListAsync());
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Customer().RequestReconsiderationAsync(h.CustomerId, storm.RequestId, "again", null, None)).ErrorCode);

        // A claim a Manager rejected before the change (historical) may be reconsidered once: re-evaluated at once by the same rules, the first reason kept.
        var historical = await ctx.Db.DisasterClaims.SingleAsync(c => c.RequestId == storm.RequestId);
        (historical.Status, historical.DecisionReason, historical.DecidedByUserId) = (ClaimStatuses.Rejected, "No storm damage visible", h.ManagerId);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var reconsidered = (await ctx.Customer().RequestReconsiderationAsync(h.CustomerId, storm.RequestId, "Photos of the debris", null, None)).Value!;
        Assert.Equal(ClaimStatuses.Approved, reconsidered.Claim!.Status);
        Assert.Equal("No storm damage visible", (await ctx.Db.DisasterClaims.AsNoTracking().SingleAsync(c => c.RequestId == storm.RequestId)).FirstDecisionReason);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Customer().RequestReconsiderationAsync(h.CustomerId, storm.RequestId, "again", null, None)).ErrorCode);
    }

    /// <summary>
    /// Automatic disaster-protection eligibility (2026-12-14, no Manager approval): the paid term in force at the incident, the covered disaster type, the
    /// waiting period and the technician's visit evidence decide. Covered → APPROVED by the backend (no decider) and applied to the item; an uncovered type
    /// or an incident after the term ended → NOT_ELIGIBLE with the rule's reason and the item continues as chargeable; without visit evidence the claim stays
    /// SUBMITTED (genuinely missing data, never approved blindly).
    /// </summary>
    [Theory]
    [InlineData("covered", ClaimStatuses.Approved, ItemCoverages.DisasterProtection)]
    [InlineData("uncovered_type", ClaimStatuses.NotEligible, ItemCoverages.Chargeable)]
    [InlineData("after_term", ClaimStatuses.NotEligible, ItemCoverages.Chargeable)]
    [InlineData("no_visit_evidence", ClaimStatuses.Submitted, null)]
    public async Task Disaster_claims_are_evaluated_automatically_by_the_term_rules_and_the_visit_evidence(string scenario, string expectedStatus, string? coverage)
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection));   // STORM, FLOOD
        ctx.Clock.Now = (scenario == "after_term" ? term.EndsAt!.Value.AddDays(-1) : term.CoverageStartsAt!.Value.AddDays(1)).ToUniversalTime();
        var incident = scenario == "after_term" ? term.EndsAt!.Value.AddHours(-1) : ctx.Clock.GetUtcNow().AddHours(-2);
        if (scenario == "after_term") ctx.Clock.Now = term.EndsAt!.Value.AddDays(1).ToUniversalTime();   // reported after the term ended
        var fault = await ctx.FaultAsync(h, "Storm damage", disasterType: scenario == "uncovered_type" ? DisasterTypes.Lightning : DisasterTypes.Storm, incidentAt: incident);

        if (scenario == "no_visit_evidence")
        {
            var request = await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == fault.RequestId);
            var claim = await ctx.Db.DisasterClaims.SingleAsync(c => c.RequestId == fault.RequestId);
            await DisasterClaimEvaluation.ApplyAsync(ctx.Data(), request, claim, null, ctx.Clock.GetUtcNow(), None);
            await ctx.Db.SaveChangesAsync();
            ctx.Db.ChangeTracker.Clear();
        }
        else
        {
            var items = await ctx.InspectedAsync(h, fault.RequestId, ctx.Clock.GetUtcNow().AddDays(2), new DiagnosedItemInput(null, "Panels R1", "cracked", null));
            var decided = await ctx.Manager().DecideCoverageAsync(h.ManagerId, fault.RequestId,
                [new CoverageDecision(items[0], expectedStatus == ClaimStatuses.Approved ? ItemCoverages.DisasterProtection : ItemCoverages.Chargeable, "historical contract")], None);
            Assert.True(decided.Succeeded, decided.Message);
            Assert.Equal(coverage, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == items[0])).Coverage);
            if (expectedStatus == ClaimStatuses.NotEligible)
                Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Manager().DecideCoverageAsync(h.ManagerId, fault.RequestId,
                    [new CoverageDecision(items[0], ItemCoverages.DisasterProtection, "try")], None)).ErrorCode);   // never decided around the rules
        }
        var stored = await ctx.Db.DisasterClaims.AsNoTracking().SingleAsync(c => c.RequestId == fault.RequestId);
        Assert.Equal((expectedStatus, (Guid?)null), (stored.Status, stored.DecidedByUserId));
        if (expectedStatus == ClaimStatuses.NotEligible) Assert.False(string.IsNullOrWhiteSpace(stored.DecisionReason));
    }

    [Fact]
    public async Task Disaster_support_is_capped_reserved_at_quotation_released_on_rejection_and_consumed_on_acceptance()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        // 70 %, at most 5,000,000 per incident and 8,000,000 per term.
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection));
        ctx.Clock.Now = term.CoverageStartsAt!.Value.AddDays(1).ToUniversalTime();
        var storm = await ctx.FaultAsync(h, "Storm broke panels", disasterType: DisasterTypes.Storm, incidentAt: ctx.Clock.GetUtcNow().AddHours(-2));
        // 2026-12-14: no Manager claim approval — the claim is evaluated automatically when the inspected item's coverage is decided.
        var items = await ctx.InspectedAsync(h, storm.RequestId, ctx.Clock.GetUtcNow().AddDays(2), new DiagnosedItemInput(null, "Panels R1", "cracked", null));
        await ctx.DecideAsync(h, storm.RequestId, (items[0], ItemCoverages.DisasterProtection));
        await ctx.ClaimQuotationTaskAsync(h, storm.RequestId);

        var v1 = await ctx.IssueAsync(h, storm.RequestId, new QuotationLineInput(items[0], null, 9_000_000, 1_000_000));
        Assert.Equal((10_000_000m, 5_000_000m, 5_000_000m), (v1.TotalAmount, v1.DisasterSupportAmount, v1.CustomerAmount));   // per-incident cap beats 70 %
        Assert.Equal(5_000_000m, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id)).SupportReserved);

        // A new version releases the old reservation and reserves its own share.
        var v2 = await ctx.IssueAsync(h, storm.RequestId, new QuotationLineInput(items[0], null, 3_000_000, 1_000_000));
        Assert.Equal((2_800_000m, 1_200_000m), (v2.DisasterSupportAmount, v2.CustomerAmount));
        Assert.Equal(2_800_000m, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id)).SupportReserved);

        Assert.True((await ctx.Quotations().AcceptAsync(h.CustomerId, v2.QuotationId, None)).Succeeded);
        var checkout = (await ctx.Quotations().CheckoutAsync(h.CustomerId, v2.QuotationId, None)).Value!;
        Assert.Equal(1_200_000m, checkout.Amount);   // the customer pays only their part
        await ctx.PayAsync(checkout);
        var repair = await ctx.VisitStartedAsync(h, storm.RequestId, ctx.Clock.GetUtcNow().AddDays(2));
        Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, repair, "Panels replaced", [new ItemResultInput(items[0], "ok", null)], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(h.CustomerId, storm.RequestId, true, null, null, None)).Succeeded);

        var consumed = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id);
        Assert.Equal((0m, 2_800_000m, 5_200_000m), (consumed.SupportReserved, consumed.SupportConsumed, consumed.SupportAvailable));        // BL-12: a consistent ledger records no mismatch.
        Assert.Empty(await ctx.Db.AfterSalesEvents.Where(e => e.EventType == AfterSalesWorkflow.SupportLedgerMismatch).ToListAsync());
    }

    [Fact]
    public async Task Releasing_more_support_than_is_reserved_is_recorded_instead_of_hidden()
    {
        await using var ctx = Create();
        var data = ctx.Data();
        var claim = new DisasterClaim { Id = Guid.NewGuid(), SupportReserved = 1_000_000m };
        var term = new ServiceSubscription { Id = Guid.NewGuid(), SupportReserved = 1_000_000m, TermLimit = 8_000_000m };
        var now = DateTimeOffset.UtcNow;

        AfterSalesWorkflow.Release(data, claim, term, 1_000_000m, now);   // consistent: nothing recorded
        AfterSalesWorkflow.Release(data, claim, term, 1_000_000m, now);   // a second release of the same amount

        Assert.Equal((0m, 0m), (claim.SupportReserved, term.SupportReserved));
        var recorded = ctx.Db.ChangeTracker.Entries<AfterSalesEvent>().Select(e => e.Entity).ToList();
        var mismatch = Assert.Single(recorded);
        Assert.Equal((AfterSalesWorkflow.SupportLedgerMismatch, EventSubjects.Claim, claim.Id), (mismatch.EventType, mismatch.SubjectType, mismatch.SubjectId));
    }
}
