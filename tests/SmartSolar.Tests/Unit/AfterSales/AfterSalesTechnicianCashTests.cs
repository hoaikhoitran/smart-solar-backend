using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Catalog.Constants;
using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;
using static SmartSolar.Tests.Unit.AfterSales.TechnicianPricedQuotationTests;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Business V4 (2026-12-12) — chargeable after-sales quotations paid in CASH are confirmed directly by the technician who has a live visit on the request
/// (replaces the unified technician receipts + Sales/Manager review of 2026-11-27): repairs, warranty / disaster remainders, one-time maintenance, fault
/// work found during package maintenance. The existing after-sales settlement applies the cash (100 % of the customer amount) in the same transaction.
/// Nothing due → no payment, nothing to confirm. Production handlers on SQLite.
/// </summary>
public sealed class AfterSalesTechnicianCashTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    // ------------------------------------------------------------------ helpers

    internal sealed record Quoted(HandedOver H, Guid RequestId, IReadOnlyList<Guid> Items, ServiceQuotationView Quotation);

    /// <summary>A FAULT with the given coverages; the technician prices every chargeable item (breaker 150,000 + labour 300,000 per item).</summary>
    internal static async Task<Quoted> TechnicianQuotedAsync(AfterSalesTestContext ctx, params string[] coverages)
    {
        var (h, requestId, items) = await DecidedAsync(ctx, coverages.Length == 0 ? [ItemCoverages.Chargeable] : coverages);
        var breaker = await CatalogAsync(ctx, $"BRK-{Guid.NewGuid():N}"[..12], "BREAKER", 150_000m);
        var labor = await CatalogAsync(ctx, $"SVC-{Guid.NewGuid():N}"[..12], ProductTypes.OtherService, 300_000m, "JOB");
        var priced = items.Where((_, i) => (coverages.Length == 0 ? ItemCoverages.Chargeable : coverages[i]) == ItemCoverages.Chargeable).ToList();
        var issued = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId,
            new TechnicianQuotationInput(priced.Select(id => Line(id, (breaker.Id, 1), (labor.Id, 1))).ToList(), null, null), None);
        Assert.True(issued.Succeeded, issued.Message);
        return new Quoted(h, requestId, items, issued.Value!.Quotations.Single(q => QuotationStatuses.IsOpen(q.Status)));
    }

    /// <summary>The technician records AGREED and opens CASH: the pending attempt id.</summary>
    internal static async Task<Guid> CashOpenedAsync(AfterSalesTestContext ctx, Guid technicianId, Guid quotationId)
    {
        var agreed = await ctx.Quotations().RecordOnSiteDecisionAsync(technicianId, quotationId, ServiceOnSiteDecisions.Agreed, null, None);
        Assert.True(agreed.Succeeded, agreed.Message);
        var cash = await ctx.Quotations().StartPaymentOnSiteAsync(technicianId, quotationId, "CASH", None);
        Assert.True(cash.Succeeded, cash.Message);
        Assert.Equal((PaymentMethods.Cash, PaymentStatuses.Pending), (cash.Value!.Method, cash.Value.Status));
        return cash.Value.PaymentAttemptId;
    }

    internal static Task<OperationResult<ServiceQuotationPaymentView>> ConfirmAsync(AfterSalesTestContext ctx, Guid technicianId, Guid quotationId, Guid attemptId,
        decimal amount, string? reference = null)
        => ctx.Quotations().ConfirmCashOnSiteAsync(technicianId, quotationId, attemptId, new TechnicianCashConfirmation(amount, reference, "Khách trả tiền mặt"), None);

    internal static async Task ConfirmedAsync(AfterSalesTestContext ctx, Guid technicianId, Guid quotationId, Guid attemptId, decimal amount, string? reference = null)
    {
        var confirmed = await ConfirmAsync(ctx, technicianId, quotationId, attemptId, amount, reference);
        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        Assert.Equal(PaymentStatuses.Paid, confirmed.Value!.Current!.Status);
    }

    /// <summary>Legacy data from before Business V4: an after-sales receipt SUBMITTED for a Sales review (written directly).</summary>
    internal static async Task<CashReceiptSubmission> LegacyReceiptAsync(AfterSalesTestContext ctx, Quoted t, Guid attemptId, string number)
    {
        var receipt = new CashReceiptSubmission
        {
            Id = Guid.NewGuid(), PaymentAttemptId = attemptId, Kind = CashReceiptKinds.ServiceQuotation, ServiceQuotationId = t.Quotation.QuotationId,
            ServiceRequestId = t.RequestId, Amount = t.Quotation.CustomerAmount, ReceiptNumber = number, CollectedByUserId = t.H.TechnicianId,
            CollectedAt = ctx.Clock.GetUtcNow(), EvidenceFileId = await ctx.Installation.VerifiedFileAsync(t.H.TechnicianId, FilePurposes.PaymentEvidence),
            Status = CashReceiptStatuses.Submitted, SubmittedAt = ctx.Clock.GetUtcNow(), Revision = 1,
        };
        ctx.Db.CashReceiptSubmissions.Add(receipt);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        return receipt;
    }

    private static DiagnosedItemInput Item(string description) => new(null, description, $"{description}: needs work", null);

    private static async Task<string> RequestStatusAsync(AfterSalesTestContext ctx, Guid requestId) => (await ctx.Manager().GetAsync(requestId, None)).Value!.Status;

    // ------------------------------------------------------------------ 1. paid repair, CASH

    [Fact]
    public async Task AS_CASH_01_paid_repair_in_cash_is_confirmed_by_the_visiting_technician_and_authorizes_the_work_at_once()
    {
        await using var ctx = Create();
        var t = await TechnicianQuotedAsync(ctx);
        var attemptId = await CashOpenedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId);
        Assert.NotEqual(ServiceRequestStatuses.ReadyForWork, await RequestStatusAsync(ctx, t.RequestId));   // choosing cash is not paying
        await ConfirmedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, attemptId, 450_000m, "PT-REPAIR-01");

        var quotation = await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync(q => q.Id == t.Quotation.QuotationId);
        Assert.Equal(QuotationStatuses.Paid, quotation.Status);
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, await RequestStatusAsync(ctx, t.RequestId));
        var attempt = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        Assert.Equal(("PT-REPAIR-01", (Guid?)null, (Guid?)t.H.TechnicianId, (decimal?)450_000m), (attempt.ProviderReference, attempt.EvidenceFileId, attempt.ConfirmedByUserId, attempt.AmountPaid));
        Assert.Equal(quotation.PaidAt, attempt.PaidAt);
        Assert.All(await ctx.Db.PaymentAttemptItems.AsNoTracking().Where(i => i.PaymentAttemptId == attemptId).ToListAsync(), i => Assert.Equal(PaymentItemStatuses.Settled, i.Status));
        Assert.Equal(PaymentSources.Technician,
            (await ctx.Db.PaymentEvents.AsNoTracking().SingleAsync(e => e.PaymentAttemptId == attemptId && e.EventType == "CASH_CONFIRMED")).Source);
        Assert.Equal(0, await ctx.Db.CashReceiptSubmissions.CountAsync());
        // Retry: same payment, nothing written twice; another payment's attempt cannot be confirmed through this quotation.
        await ConfirmedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, attemptId, 450_000m, "PT-REPAIR-01");
        Assert.Equal(CashReceiptErrorCodes.ContextMismatch, (await ctx.Payments().ConfirmCashByTechnicianAsync(t.H.TechnicianId,
            CashReceiptContext.ForInstallment(t.H.ContractId, Guid.NewGuid()), attemptId, new TechnicianCashConfirmation(450_000m, null, null), None)).ErrorCode);
    }

    // ------------------------------------------------------------------ 2. PayOS unchanged

    [Fact]
    public async Task AS_CASH_02_paid_repair_through_payos_is_never_confirmed_as_cash_and_the_webhook_still_settles_once()
    {
        await using var ctx = Create();
        var t = await TechnicianQuotedAsync(ctx);
        Assert.True((await ctx.Quotations().RecordOnSiteDecisionAsync(t.H.TechnicianId, t.Quotation.QuotationId, ServiceOnSiteDecisions.Agreed, null, None)).Succeeded);
        var link = (await ctx.Quotations().StartPaymentOnSiteAsync(t.H.TechnicianId, t.Quotation.QuotationId, "ONLINE", None)).Value!;
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, link.PaymentAttemptId, 450_000m)).ErrorCode);
        Assert.Equal(PaymentStatuses.Pending, (await ctx.Payments().ReconcileAsync(link.PaymentAttemptId, force: true, None))!.Status);
        var webhook = ctx.Installation.PayOs.Webhook(link.OrderCode, (long)link.Amount, "FT-ASC02");
        Assert.Equal(WebhookOutcomes.Applied, (await ctx.Payments().HandleWebhookAsync(webhook, None)).Outcome);
        Assert.Equal(WebhookOutcomes.Duplicate, (await ctx.Payments().HandleWebhookAsync(webhook, None)).Outcome);
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, await RequestStatusAsync(ctx, t.RequestId));
    }

    // ------------------------------------------------------------------ 3 + 7. nothing due

    [Fact]
    public async Task AS_CASH_03_fully_covered_warranty_and_disaster_work_creates_no_payment_and_has_nothing_to_confirm()
    {
        // Warranty: free items need no quotation at all.
        await using var ctx = Create();
        var (h, _, _) = await DecidedAsync(ctx, ItemCoverages.InstallationWarranty);
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync());
        Assert.Equal(0, await ctx.Db.PaymentAttempts.CountAsync(a => a.ContractId == null));

        // Disaster package covering 100 %: the agreed quotation is authorized at once (no 0 VND checkout); there is no cash to confirm.
        await using var storm = Create();
        var hs = await storm.HandedOverAsync();
        var term = await storm.ActiveTermAsync(hs, await storm.PackageAsync(hs.AdminId, ServicePackageKinds.DisasterProtection, percent: 100m,
            perIncident: 50_000_000m, termLimit: 80_000_000m));
        storm.Clock.Now = term.CoverageStartsAt!.Value.AddDays(1).ToUniversalTime();
        var fault = await storm.FaultAsync(hs, "Storm broke panels", disasterType: DisasterTypes.Storm, incidentAt: storm.Clock.GetUtcNow().AddHours(-2));
        Assert.True((await storm.Manager().DecideClaimAsync(hs.ManagerId, fault.RequestId, true, "confirmed", None)).Succeeded);
        var items = await storm.InspectedAsync(hs, fault.RequestId, storm.Clock.GetUtcNow().AddDays(2), Item("Panels"));
        await storm.DecideAsync(hs, fault.RequestId, (items[0], ItemCoverages.DisasterProtection));
        var panel = await CatalogAsync(storm, "PNL-FULL", ProductTypes.SolarPanel, 2_000_000m);
        var issued = await storm.Quotations().IssueByTechnicianAsync(hs.TechnicianId, fault.RequestId, new TechnicianQuotationInput([Line(items[0], (panel.Id, 2))], null, null), None);
        var q = Assert.Single(issued.Value!.Quotations);
        Assert.Equal((4_000_000m, 0m), (q.DisasterSupportAmount, q.CustomerAmount));
        Assert.True((await storm.Quotations().RecordOnSiteDecisionAsync(hs.TechnicianId, q.QuotationId, ServiceOnSiteDecisions.Agreed, null, None)).Succeeded);
        Assert.Equal(QuotationStatuses.Paid, (await storm.Db.ServiceQuotations.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(PaymentErrorCodes.AlreadyPaid, (await storm.Quotations().StartPaymentOnSiteAsync(hs.TechnicianId, q.QuotationId, "CASH", None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ConfirmAsync(storm, hs.TechnicianId, q.QuotationId, Guid.NewGuid(), 1m)).ErrorCode);
        Assert.Equal(0, await storm.Db.PaymentAttemptItems.CountAsync(i => i.QuotationId == q.QuotationId));   // no 0 VND checkout
        Assert.Equal(0, await storm.Db.CashReceiptSubmissions.CountAsync());
        Assert.True((await storm.Quotations().GetPaymentOnSiteAsync(hs.TechnicianId, q.QuotationId, None)).Value!.NothingToPay);
    }

    // ------------------------------------------------------------------ 4. partial warranty

    [Fact]
    public async Task AS_CASH_04_a_partly_warranted_repair_charges_only_the_customer_part()
    {
        await using var ctx = Create();
        var t = await TechnicianQuotedAsync(ctx, ItemCoverages.InstallationWarranty, ItemCoverages.Chargeable);
        Assert.Equal(450_000m, t.Quotation.CustomerAmount);   // the warranted item is not priced
        var attemptId = await CashOpenedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId);
        Assert.Equal(PaymentErrorCodes.CashAmountMismatch, (await ConfirmAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, attemptId, 900_000m)).ErrorCode);
        await ConfirmedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, attemptId, 450_000m);
        Assert.Equal(ItemStatuses.Authorized, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == t.Items[0])).Status);
        Assert.Equal(QuotationStatuses.Paid, (await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync()).Status);
    }

    // ------------------------------------------------------------------ 5. one-time maintenance

    [Fact]
    public async Task AS_CASH_05_one_time_maintenance_paid_in_cash_confirmed_by_the_technician()
    {
        await using var ctx = Create();
        var m = await OneTimeMaintenanceTests.InspectedAsync(ctx);
        var q = await OneTimeMaintenanceTests.PricedAsync(ctx, m);
        var attemptId = await CashOpenedAsync(ctx, m.H.TechnicianId, q.QuotationId);
        Assert.Equal(PaymentItemTypes.MaintenanceQuotation, (await ctx.Db.PaymentAttemptItems.AsNoTracking().SingleAsync(i => i.PaymentAttemptId == attemptId)).ItemType);
        await ConfirmedAsync(ctx, m.H.TechnicianId, q.QuotationId, attemptId, q.CustomerAmount);
        Assert.Equal(QuotationStatuses.Paid, (await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync(x => x.Id == q.QuotationId)).Status);
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, await RequestStatusAsync(ctx, m.RequestId));
    }

    // ------------------------------------------------------------------ 6. package maintenance with chargeable work found

    [Fact]
    public async Task AS_CASH_06_fault_work_found_during_a_package_maintenance_visit_is_paid_in_cash_and_the_package_visit_stays_free()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.Maintenance, visitMonths: "1,7"));
        var month1 = await ctx.Db.MaintenanceEntitlements.AsNoTracking().SingleAsync(e => e.SubscriptionId == term.Id && e.PlanMonth == 1);
        var booking = (await ctx.Customer().BookMaintenanceAsync(h.CustomerId, month1.Id, Later(10), null, None)).Value!;
        var visit = await ctx.VisitStartedAsync(h, booking.RequestId, Later(10));
        Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, visit, "Cleaned panels; cracked junction box found", [], [], null, None)).Succeeded);
        var fault = await ctx.Customer().ReportFaultFromMaintenanceAsync(h.CustomerId, booking.RequestId, "Junction box cracked (found during maintenance)", None);
        Assert.True(fault.Succeeded, fault.Message);
        var items = await ctx.InspectedAsync(h, fault.Value!.RequestId, ctx.Clock.GetUtcNow().AddDays(12), Item("Junction box"));
        await ctx.DecideAsync(h, fault.Value.RequestId, (items[0], ItemCoverages.Chargeable));
        var box = await CatalogAsync(ctx, "JB-IP68", "JUNCTION_BOX", 120_000m);
        var issued = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, fault.Value.RequestId, new TechnicianQuotationInput([Line(items[0], (box.Id, 1))], null, null), None);
        Assert.True(issued.Succeeded, issued.Message);
        var q = Assert.Single(issued.Value!.Quotations);
        var attemptId = await CashOpenedAsync(ctx, h.TechnicianId, q.QuotationId);
        await ConfirmedAsync(ctx, h.TechnicianId, q.QuotationId, attemptId, 120_000m);
        Assert.Equal(QuotationStatuses.Paid, (await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync(x => x.Id == q.QuotationId)).Status);
        // The package visit itself never got a quotation or a payment.
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync(x => x.RequestId == booking.RequestId));
    }

    // ------------------------------------------------------------------ 8 + 9. disaster

    [Fact]
    public async Task AS_CASH_08_partial_disaster_coverage_customer_part_in_cash_keeps_the_reserved_support()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection));
        ctx.Clock.Now = term.CoverageStartsAt!.Value.AddDays(1).ToUniversalTime();
        var fault = await ctx.FaultAsync(h, "Storm broke panels", disasterType: DisasterTypes.Storm, incidentAt: ctx.Clock.GetUtcNow().AddHours(-2));
        Assert.True((await ctx.Manager().DecideClaimAsync(h.ManagerId, fault.RequestId, true, "confirmed", None)).Succeeded);
        var items = await ctx.InspectedAsync(h, fault.RequestId, ctx.Clock.GetUtcNow().AddDays(2), Item("Panels"));
        await ctx.DecideAsync(h, fault.RequestId, (items[0], ItemCoverages.DisasterProtection));
        var panel = await CatalogAsync(ctx, "PNL-REPL", ProductTypes.SolarPanel, 2_000_000m);
        var q = Assert.Single((await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, fault.RequestId,
            new TechnicianQuotationInput([Line(items[0], (panel.Id, 2))], null, null), None)).Value!.Quotations);
        Assert.Equal((2_800_000m, 1_200_000m), (q.DisasterSupportAmount, q.CustomerAmount));
        var attemptId = await CashOpenedAsync(ctx, h.TechnicianId, q.QuotationId);
        await ConfirmedAsync(ctx, h.TechnicianId, q.QuotationId, attemptId, 1_200_000m);   // only the customer part
        Assert.Equal(QuotationStatuses.Paid, (await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(2_800_000m, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id)).SupportReserved);   // unchanged by the cash
    }

    [Fact]
    public async Task AS_CASH_09_a_rejected_disaster_claim_followed_by_a_paid_repair_in_cash()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection));
        ctx.Clock.Now = term.CoverageStartsAt!.Value.AddDays(1).ToUniversalTime();
        var fault = await ctx.FaultAsync(h, "Storm?", disasterType: DisasterTypes.Storm, incidentAt: ctx.Clock.GetUtcNow().AddHours(-2));
        Assert.True((await ctx.Manager().DecideClaimAsync(h.ManagerId, fault.RequestId, false, "No storm damage visible", None)).Succeeded);
        var items = await ctx.InspectedAsync(h, fault.RequestId, ctx.Clock.GetUtcNow().AddDays(2), Item("Panel"));
        await ctx.DecideAsync(h, fault.RequestId, (items[0], ItemCoverages.Chargeable));
        var panel = await CatalogAsync(ctx, "PNL-PAID", ProductTypes.SolarPanel, 2_000_000m);
        var q = Assert.Single((await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, fault.RequestId,
            new TechnicianQuotationInput([Line(items[0], (panel.Id, 1))], null, null), None)).Value!.Quotations);
        Assert.Equal((0m, 2_000_000m), (q.DisasterSupportAmount, q.CustomerAmount));
        var attemptId = await CashOpenedAsync(ctx, h.TechnicianId, q.QuotationId);
        await ConfirmedAsync(ctx, h.TechnicianId, q.QuotationId, attemptId, 2_000_000m);
        Assert.Equal(0m, (await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id)).SupportReserved);
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, await RequestStatusAsync(ctx, fault.RequestId));
    }

    // ------------------------------------------------------------------ authorization, references, cancellation

    [Fact]
    public async Task AS_CASH_10_only_a_technician_with_a_live_visit_confirms_and_references_are_never_reused()
    {
        await using var ctx = Create();
        var a = await TechnicianQuotedAsync(ctx);
        var attemptA = await CashOpenedAsync(ctx, a.H.TechnicianId, a.Quotation.QuotationId);
        var stranger = await ctx.Installation.Scheduling.SeedTechnicianAsync("Stranger", SchedulingTestContext.BinhTan);
        Assert.Equal(AfterSalesErrorCodes.QuotationNotFound, (await ConfirmAsync(ctx, stranger.Id, a.Quotation.QuotationId, attemptA, 450_000m)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.QuotationNotFound, (await ConfirmAsync(ctx, a.H.TechnicianId, Guid.NewGuid(), attemptA, 450_000m)).ErrorCode);
        await ConfirmedAsync(ctx, a.H.TechnicianId, a.Quotation.QuotationId, attemptA, 450_000m, "PT-SHARED");

        // A second quotation of the same customer / technician (another fault): the same reference is refused.
        var fault = await ctx.FaultAsync(a.H, "Second fault");
        var items = await ctx.InspectedAsync(a.H, fault.RequestId, ctx.Clock.GetUtcNow().AddDays(3), Item("Cable"));
        await ctx.DecideAsync(a.H, fault.RequestId, (items[0], ItemCoverages.Chargeable));
        var cable = await CatalogAsync(ctx, "CBL-6MM", "CABLE", 30_000m, "m");
        var qb = Assert.Single((await ctx.Quotations().IssueByTechnicianAsync(a.H.TechnicianId, fault.RequestId,
            new TechnicianQuotationInput([Line(items[0], (cable.Id, 10))], null, null), None)).Value!.Quotations);
        var attemptB = await CashOpenedAsync(ctx, a.H.TechnicianId, qb.QuotationId);
        Assert.Equal(PaymentErrorCodes.CashReceiptDuplicate, (await ConfirmAsync(ctx, a.H.TechnicianId, qb.QuotationId, attemptB, 300_000m, "PT-SHARED")).ErrorCode);
        Assert.Equal(PaymentStatuses.Pending, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(x => x.Id == attemptB)).Status);
        // Once the technician's visit is cancelled (reassignment) they can no longer confirm.
        foreach (var v in await ctx.Db.ServiceVisits.Where(v => v.RequestId == fault.RequestId).ToListAsync()) v.Status = VisitStatuses.Cancelled;
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        Assert.Equal(AfterSalesErrorCodes.QuotationNotFound, (await ConfirmAsync(ctx, a.H.TechnicianId, qb.QuotationId, attemptB, 300_000m)).ErrorCode);
    }

    [Fact]
    public async Task AS_CASH_11_a_cancelled_or_switched_cash_choice_can_no_longer_be_confirmed()
    {
        await using var ctx = Create();
        var t = await TechnicianQuotedAsync(ctx);
        var first = await CashOpenedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId);
        Assert.True((await ctx.Quotations().CancelCashAsync(t.H.CustomerId, t.Quotation.QuotationId, None)).Succeeded);
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, first, 450_000m)).ErrorCode);
        var second = (await ctx.Quotations().StartPaymentOnSiteAsync(t.H.TechnicianId, t.Quotation.QuotationId, "CASH", None)).Value!.PaymentAttemptId;
        Assert.NotEqual(first, second);
        await ConfirmedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, second, 450_000m);
        Assert.Equal(1, await ctx.Db.PaymentAttempts.CountAsync(a => a.ContractId == null && a.Status == PaymentStatuses.Paid));
    }

    // ------------------------------------------------------------------ customer isolation and reporting

    [Fact]
    public async Task AS_CASH_23_the_customer_sees_the_payment_status_never_the_technicians_internal_data()
    {
        await using var ctx = Create();
        var t = await TechnicianQuotedAsync(ctx);
        var attemptId = await CashOpenedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId);
        var customerView = await ctx.Payments().GetAttemptForCustomerAsync(t.H.CustomerId, attemptId, reconcile: false, None);
        Assert.Equal(PaymentStatuses.Pending, customerView!.Status);
        Assert.Null(await ctx.Payments().GetAttemptForCustomerAsync(Guid.NewGuid(), attemptId, reconcile: false, None));
        await ConfirmedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, attemptId, 450_000m);
        customerView = await ctx.Payments().GetAttemptForCustomerAsync(t.H.CustomerId, attemptId, reconcile: false, None);
        Assert.Equal(PaymentStatuses.Paid, customerView!.Status);
        Assert.Null(customerView.ConfirmedByUserId);
        Assert.Null(customerView.EvidenceFileId);
    }

    [Fact]
    public async Task AS_CASH_27_cash_confirmed_by_the_technician_is_counted_once_in_the_financial_dashboard()
    {
        await using var ctx = Create();
        var t = await TechnicianQuotedAsync(ctx);
        var attemptId = await CashOpenedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId);
        await ConfirmedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, attemptId, 450_000m, "PT-ASC27");
        await ConfirmedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, attemptId, 450_000m, "PT-ASC27");   // retried
        var period = DateOnly.FromDateTime(ctx.Clock.GetUtcNow().UtcDateTime);
        var view = (await ctx.Dashboard().GetAsync(new DashboardQuery(period.AddDays(-40), period.AddDays(1), null, null, null, null, null), None)).Value!;
        Assert.Equal(450_000m, view.Metrics.Single(m => m.Key == "collected_services").Current);
        Assert.Equal(0m, view.Metrics.Single(m => m.Key == "collected_unapplied").Current);
    }
}
