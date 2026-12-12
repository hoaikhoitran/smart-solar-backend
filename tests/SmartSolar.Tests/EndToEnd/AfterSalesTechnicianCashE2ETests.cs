using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Catalog.Constants;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;
using static SmartSolar.Tests.Unit.AfterSales.TechnicianPricedQuotationTests;

namespace SmartSolar.Tests.EndToEnd;

/// <summary>
/// E2E after-sales journeys paid in cash, Business V4 (2026-12-12): quotation on site → AGREED → CASH → the visiting technician confirms the cash →
/// existing after-sales settlement → work → completion. Money applied once; who confirmed it and when; no receipt, no staff review.
/// </summary>
public sealed class AfterSalesTechnicianCashE2ETests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task E2E_paid_repair_cash_confirmed_by_the_technician_then_repaired_and_completed()
    {
        await using var ctx = Create();
        var t = await AfterSalesTechnicianCashTests.TechnicianQuotedAsync(ctx);
        var attemptId = await AfterSalesTechnicianCashTests.CashOpenedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId);
        await AfterSalesTechnicianCashTests.ConfirmedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId, attemptId, 450_000m, "PT-E2E-R");
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, (await ctx.Manager().GetAsync(t.RequestId, None)).Value!.Status);

        var repair = await ctx.VisitStartedAsync(t.H, t.RequestId, ctx.Clock.GetUtcNow().AddDays(2));
        Assert.True((await ctx.Technician().ReportWorkAsync(t.H.TechnicianId, repair, "Repaired", [new ItemResultInput(t.Items[0], "repaired", null)], [], null, None)).Succeeded);
        var closed = await ctx.Customer().ConfirmCompletionOnSiteAsync(t.H.TechnicianId, t.RequestId, "Customer checked the output", null, None);
        Assert.True(closed.Succeeded, closed.Message);
        Assert.Equal(ServiceRequestStatuses.Completed, closed.Value!.Status);

        var paid = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        Assert.Equal((PaymentStatuses.Paid, 450_000m, "PT-E2E-R", (Guid?)t.H.TechnicianId), (paid.Status, paid.AmountPaid!.Value, paid.ProviderReference, paid.ConfirmedByUserId));
        Assert.Equal(1, await ctx.Db.PaymentAttempts.CountAsync(a => a.ContractId == null && a.Status == PaymentStatuses.Paid && a.CreatedAt >= t.Quotation.IssuedAt));
        Assert.Equal(450_000m, await ctx.Db.PaymentAttemptItems.Where(i => i.PaymentAttemptId == attemptId && i.Status == PaymentItemStatuses.Settled).SumAsync(i => i.Amount));
        Assert.Equal(0, await ctx.Db.CashReceiptSubmissions.CountAsync());
    }

    [Fact]
    public async Task E2E_one_time_maintenance_cash_confirmed_then_maintenance_visit_and_customer_acceptance()
    {
        await using var ctx = Create();
        var m = await OneTimeMaintenanceTests.InspectedAsync(ctx);
        var q = await OneTimeMaintenanceTests.PricedAsync(ctx, m);
        var attemptId = await AfterSalesTechnicianCashTests.CashOpenedAsync(ctx, m.H.TechnicianId, q.QuotationId);
        await AfterSalesTechnicianCashTests.ConfirmedAsync(ctx, m.H.TechnicianId, q.QuotationId, attemptId, q.CustomerAmount);
        var visit = await ctx.VisitStartedAsync(m.H, m.RequestId, ctx.Clock.GetUtcNow().AddDays(2));
        Assert.True((await ctx.Technician().ReportWorkAsync(m.H.TechnicianId, visit, "Cleaned and fixed", m.Items.Select(i => new ItemResultInput(i, "done", null)).ToList(), [], null, None)).Succeeded);
        Assert.Equal(ServiceRequestStatuses.Completed, (await ctx.Customer().DecideCompletionAsync(m.H.CustomerId, m.RequestId, true, null, null, None)).Value!.Status);
        Assert.Equal(QuotationStatuses.Paid, (await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync(x => x.Id == q.QuotationId)).Status);
    }

    [Fact]
    public async Task E2E_partial_disaster_coverage_customer_part_in_cash_then_repair_consumes_the_reserved_support()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.DisasterProtection));
        ctx.Clock.Now = term.CoverageStartsAt!.Value.AddDays(1).ToUniversalTime();
        var fault = await ctx.FaultAsync(h, "Storm broke panels", disasterType: DisasterTypes.Storm, incidentAt: ctx.Clock.GetUtcNow().AddHours(-2));
        Assert.True((await ctx.Manager().DecideClaimAsync(h.ManagerId, fault.RequestId, true, "confirmed", None)).Succeeded);
        var items = await ctx.InspectedAsync(h, fault.RequestId, ctx.Clock.GetUtcNow().AddDays(2), new DiagnosedItemInput(null, "Panels", "cracked", null));
        await ctx.DecideAsync(h, fault.RequestId, (items[0], ItemCoverages.DisasterProtection));
        var panel = await CatalogAsync(ctx, "PNL-E2E", ProductTypes.SolarPanel, 2_000_000m);
        var q = Assert.Single((await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, fault.RequestId,
            new TechnicianQuotationInput([Line(items[0], (panel.Id, 2))], null, null), None)).Value!.Quotations);
        var attemptId = await AfterSalesTechnicianCashTests.CashOpenedAsync(ctx, h.TechnicianId, q.QuotationId);
        await AfterSalesTechnicianCashTests.ConfirmedAsync(ctx, h.TechnicianId, q.QuotationId, attemptId, 1_200_000m);

        var repair = await ctx.VisitStartedAsync(h, fault.RequestId, ctx.Clock.GetUtcNow().AddDays(3));
        Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, repair, "Panels replaced", [new ItemResultInput(items[0], "ok", null)], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(h.CustomerId, fault.RequestId, true, null, null, None)).Succeeded);
        var consumed = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(s => s.Id == term.Id);
        Assert.Equal((0m, 2_800_000m), (consumed.SupportReserved, consumed.SupportConsumed));   // coverage ledger unchanged by the cash path
        Assert.Empty(await ctx.Db.AfterSalesEvents.Where(e => e.EventType == AfterSalesWorkflow.SupportLedgerMismatch).ToListAsync());
    }

    /// <summary>
    /// Standalone disaster protection paid in CASH (Business V4): bought after handover for every panel of the contract (full-contract cover, 2026-12-10),
    /// the installation's technician confirms the cash, the term is active once paid (waiting period), and a storm claim on a covered panel is assessed under it.
    /// </summary>
    [Fact]
    public async Task E2E_standalone_disaster_protection_paid_in_cash_confirmed_by_the_technician_then_a_panel_claim_is_covered()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var shield = await SmartSolar.Tests.Unit.InstallationWorkflow.PerPanelServicePackageTests.PerPanelPackageAsync(ctx, h.AdminId, ServicePackageKinds.DisasterProtection, 700_000m);
        var panels = await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == h.ProjectId && a.AssetType == SmartSolar.Modules.Installations.AssetTypes.Panel).ToListAsync();
        var units = panels.Sum(p => p.Quantity);

        var bought = await ctx.Packages().PurchaseAsync(h.CustomerId, new PurchaseInput(h.ContractId, null, shield.Id, false, PaymentMethods.Cash), None);
        Assert.True(bought.Succeeded, bought.ErrorCode + " " + bought.Message);
        var checkout = bought.Value!.Checkout;
        Assert.Equal((PaymentMethods.Cash, PaymentStatuses.Pending, 700_000m * units), (checkout.Method, checkout.Status, checkout.Amount));
        Assert.Equal(units, await ctx.Db.ServiceCoverageAllocations.Where(a => a.SubscriptionId == bought.Value.SubscriptionIds[0]).SumAsync(a => a.UnitCount));

        var confirmed = await ctx.Packages().ConfirmPackageCashAsync(h.TechnicianId, h.ProjectId, checkout.PaymentAttemptId,
            new TechnicianCashConfirmation(checkout.Amount, "PT-SHIELD-1", "Khách trả tiền mặt"), None);
        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        Assert.Equal(PaymentStatuses.Paid, confirmed.Value!.Payment.Status);
        var term = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync(x => x.Id == bought.Value.SubscriptionIds[0]);
        Assert.Equal((SubscriptionStatuses.Active, CoverageScopes.Panel, units), (term.Status, term.CoverageScope, term.CoveredUnits!.Value));
        var attempt = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == checkout.PaymentAttemptId);
        Assert.Equal(((Guid?)h.TechnicianId, "PT-SHIELD-1"), (attempt.ConfirmedByUserId, attempt.ProviderReference));
        Assert.Equal(0, await ctx.Db.CashReceiptSubmissions.CountAsync());

        ctx.Clock.Now = term.CoverageStartsAt!.Value.AddDays(1).ToUniversalTime();
        var fault = await ctx.FaultAsync(h, "Storm broke a panel", panels[0].Id, DisasterTypes.Storm, ctx.Clock.GetUtcNow().AddHours(-2));
        Assert.Equal((ClaimStatuses.Submitted, (Guid?)term.Id), (fault.Claim!.Status, fault.Claim.SubscriptionId));
    }
}
