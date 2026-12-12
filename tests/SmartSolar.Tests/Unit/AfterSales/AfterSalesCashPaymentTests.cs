using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;
using static SmartSolar.Tests.Unit.AfterSales.TechnicianPricedQuotationTests;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// AFTER-PAYMENT cash: an ACCEPTED quotation can be paid in cash. The choice is a pending CASH attempt (not a payment). Business V4 (2026-12-12): the
/// technician with a live visit on the request confirms the exact amount when they receive it (no receipt, no staff review), before the quotation expires;
/// the confirmation settles the quotation once and the request moves on exactly as after a verified PayOS payment. A cash choice never extends the
/// quotation: at expiry it is withdrawn and the quotation expires as before. PayOS stays unchanged; the two never run together. Standalone package orders
/// paid in cash are confirmed by the installation's technician.
/// </summary>
public sealed class AfterSalesCashPaymentTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(HandedOver H, Guid RequestId, ServiceQuotationView Quotation)> AcceptedAsync(AfterSalesTestContext ctx)
    {
        var (h, requestId, items) = await DecidedAsync(ctx, ItemCoverages.Chargeable);
        var breaker = await CatalogAsync(ctx, "BRK-C16", "BREAKER", 150_000m);
        var issued = await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId, new TechnicianQuotationInput([Line(items[0], (breaker.Id, 2))], null, null), None);
        var q = Assert.Single(issued.Value!.Quotations);
        Assert.True((await ctx.Quotations().RecordOnSiteDecisionAsync(h.TechnicianId, q.QuotationId, ServiceOnSiteDecisions.Agreed, null, None)).Succeeded);
        return (h, requestId, q);
    }

    private static TechnicianCashConfirmation Cash(decimal amount, string? reference = "PT-AS-1") => new(amount, reference, "Thu tại nhà khách");

    private static Task<OperationResult<ServiceQuotationPaymentView>> ConfirmAsync(AfterSalesTestContext ctx, Guid technicianId, Guid quotationId, Guid attemptId,
        TechnicianCashConfirmation input) => ctx.Quotations().ConfirmCashOnSiteAsync(technicianId, quotationId, attemptId, input, None);

    [Fact]
    public async Task AFTER_CASH_001_A_cash_choice_is_pending_until_the_technician_confirms_the_exact_amount_then_the_request_is_ready_for_work()
    {
        await using var ctx = Create();
        var (h, requestId, q) = await AcceptedAsync(ctx);

        var pending = await ctx.Quotations().SelectCashAsync(h.CustomerId, q.QuotationId, None);
        Assert.True(pending.Succeeded, pending.Message);
        Assert.Equal((PaymentMethods.Cash, PaymentStatuses.Pending, 300_000m, (Guid?)null), (pending.Value!.Method, pending.Value.Status, pending.Value.Amount, pending.Value.ContractId));
        Assert.Equal(pending.Value.PaymentAttemptId, (await ctx.Quotations().SelectCashAsync(h.CustomerId, q.QuotationId, None)).Value!.PaymentAttemptId);   // idempotent
        // Pending is not paid: the request still waits, no work can be scheduled.
        Assert.Equal(ServiceRequestStatuses.AwaitingCustomer, (await ctx.Manager().GetAsync(requestId, None)).Value!.Status);
        Assert.Equal(QuotationStatuses.Accepted, (await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync()).Status);
        // Staff never confirm this cash (no Sales / Manager approval path).
        var evidence = await ctx.Installation.VerifiedFileAsync(h.ManagerId, FilePurposes.PaymentEvidence);
        Assert.Equal(PaymentErrorCodes.CashConfirmedByTechnician, (await ctx.Payments().ConfirmCashAttemptAsync(h.ManagerId, pending.Value.PaymentAttemptId,
            new CashConfirmation(300_000m, "PT-STAFF", evidence, null), None)).ErrorCode);

        var paid = await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, pending.Value.PaymentAttemptId, Cash(300_000m));
        Assert.True(paid.Succeeded, paid.ErrorCode + " " + paid.Message);
        Assert.Equal((QuotationStatuses.Paid, PaymentStatuses.Paid), (paid.Value!.QuotationStatus, paid.Value.Current!.Status));
        Assert.Equal(QuotationStatuses.Paid, (await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, (await ctx.Manager().GetAsync(requestId, None)).Value!.Status);
        Assert.Equal(PaymentItemStatuses.Settled, (await ctx.Db.PaymentAttemptItems.AsNoTracking().SingleAsync(i => i.QuotationId != null)).Status);
        // Audit: who, when, how much, which reference.
        var stored = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.ContractId == null);
        Assert.Equal(("PT-AS-1", PaymentProviders.Cash, (Guid?)h.TechnicianId, 300_000m, (Guid?)null),
            (stored.ProviderReference, stored.Provider, stored.ConfirmedByUserId, stored.AmountPaid!.Value, stored.EvidenceFileId));
        Assert.Contains(await ctx.Db.PaymentEvents.AsNoTracking().Where(e => e.PaymentAttemptId == stored.Id).Select(e => e.EventType).ToListAsync(), t => t == "CASH_CONFIRMED");
        Assert.Contains(await ctx.Db.AfterSalesEvents.AsNoTracking().Select(e => e.EventType).ToListAsync(), t => t == "CASH_SELECTED");
        Assert.Equal(0, await ctx.Db.CashReceiptSubmissions.CountAsync());
    }

    [Fact]
    public async Task AFTER_CASH_002_Wrong_amount_duplicate_confirmation_other_technicians_and_reused_references_are_refused()
    {
        await using var ctx = Create();
        var (h, _, q) = await AcceptedAsync(ctx);
        var attempt = (await ctx.Quotations().SelectCashAsync(h.CustomerId, q.QuotationId, None)).Value!.PaymentAttemptId;

        Assert.Equal(PaymentErrorCodes.CashAmountMismatch, (await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, attempt, Cash(299_000m))).ErrorCode);
        Assert.Equal("VALIDATION_FAILED", (await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, attempt, Cash(0m))).ErrorCode);
        Assert.Equal("VALIDATION_FAILED", (await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, Guid.Empty, Cash(300_000m))).ErrorCode);
        var stranger = await ctx.Installation.Scheduling.SeedTechnicianAsync("Stranger", SchedulingTestContext.BinhTan);
        Assert.Equal(AfterSalesErrorCodes.QuotationNotFound, (await ConfirmAsync(ctx, stranger.Id, q.QuotationId, attempt, Cash(300_000m))).ErrorCode);
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, Guid.NewGuid(), Cash(300_000m))).ErrorCode);
        Assert.True((await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, attempt, Cash(300_000m))).Succeeded);
        // Retry → same paid payment; a different amount afterwards → conflict.
        Assert.True((await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, attempt, Cash(300_000m))).Succeeded);
        Assert.Equal(PaymentErrorCodes.AlreadyPaid, (await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, attempt, Cash(301_000m))).ErrorCode);
        Assert.Equal(1, await ctx.Db.PaymentAttempts.CountAsync(a => a.ContractId == null && a.Status == PaymentStatuses.Paid));
        Assert.Single(await ctx.Db.PaymentEvents.AsNoTracking().Where(e => e.PaymentAttemptId == attempt && e.EventType == "CASH_CONFIRMED").ToListAsync());
    }

    [Fact]
    public async Task AFTER_CASH_003_A_cash_choice_does_not_extend_the_quotation_late_cash_is_unapplied_and_the_sweep_expires_an_unconfirmed_choice()
    {
        // Confirmed after the expiry (before the sweep): the money the technician holds is recorded, never applied, and goes to the unapplied-money review.
        await using var ctx = Create();
        var (h, requestId, q) = await AcceptedAsync(ctx);
        var attempt = (await ctx.Quotations().SelectCashAsync(h.CustomerId, q.QuotationId, None)).Value!.PaymentAttemptId;
        ctx.Clock.Now = q.ExpiresAt.AddMinutes(1).ToUniversalTime();
        var late = await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, attempt, Cash(300_000m));
        Assert.True(late.Succeeded, late.ErrorCode + " " + late.Message);
        Assert.Equal(QuotationStatuses.Accepted, (await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(PaymentItemStatuses.ReviewRequired, (await ctx.Db.PaymentAttemptItems.AsNoTracking().SingleAsync(i => i.PaymentAttemptId == attempt)).Status);
        Assert.Contains(await ctx.Db.PaymentEvents.AsNoTracking().Where(e => e.PaymentAttemptId == attempt).Select(e => e.EventType).ToListAsync(), e => e == "CASH_UNAPPLIED");
        Assert.Equal(300_000m, (await ctx.Db.UnappliedPayments.AsNoTracking().SingleAsync(r => r.PaymentAttemptId == attempt)).Amount);   // recorded, never refunded
        Assert.Equal(0, await ctx.Db.RefundRecords.CountAsync());
        Assert.NotEqual(ServiceRequestStatuses.ReadyForWork, (await ctx.Manager().GetAsync(requestId, None)).Value!.Status);

        // Never confirmed: the sweep withdraws the cash choice and expires the quotation; a later confirmation is refused.
        await using var other = Create();
        var (h2, request2, q2) = await AcceptedAsync(other);
        var attempt2 = (await other.Quotations().SelectCashAsync(h2.CustomerId, q2.QuotationId, None)).Value!.PaymentAttemptId;
        other.Clock.Now = q2.ExpiresAt.AddMinutes(1).ToUniversalTime();
        Assert.Equal(1, (await other.Sweep().RunOnceAsync(None)).ExpiredQuotations);
        Assert.Equal(PaymentStatuses.Cancelled, (await other.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.ContractId == null)).Status);
        Assert.Equal(QuotationStatuses.Expired, (await other.Db.ServiceQuotations.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(other, h2.TechnicianId, q2.QuotationId, attempt2, Cash(300_000m))).ErrorCode);
        Assert.NotEqual(ServiceRequestStatuses.ReadyForWork, (await other.Manager().GetAsync(request2, None)).Value!.Status);
    }

    [Fact]
    public async Task AFTER_CASH_004_Cash_and_PayOS_never_both_collect_and_PayOS_still_works()
    {
        await using var ctx = Create();
        var (h, _, q) = await AcceptedAsync(ctx);
        var quotations = ctx.Quotations();

        // Online link first: cash is refused while it is open; paid online → cash refused as already paid.
        var link = (await quotations.CheckoutAsync(h.CustomerId, q.QuotationId, None)).Value!;
        Assert.Equal(PaymentErrorCodes.CheckoutInProgress, (await quotations.SelectCashAsync(h.CustomerId, q.QuotationId, None)).ErrorCode);
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, link.PaymentAttemptId, Cash(300_000m))).ErrorCode);
        Assert.Equal(PaymentStatuses.Paid, (await ctx.PayAsync(link))!.Status);
        Assert.Equal(PaymentErrorCodes.AlreadyPaid, (await quotations.SelectCashAsync(h.CustomerId, q.QuotationId, None)).ErrorCode);

        // Cash first: the online checkout is refused until the cash choice is withdrawn.
        await using var other = Create();
        var (h2, _, q2) = await AcceptedAsync(other);
        Assert.True((await other.Quotations().SelectCashAsync(h2.CustomerId, q2.QuotationId, None)).Succeeded);
        Assert.Equal(PaymentErrorCodes.CashSelected, (await other.Quotations().CheckoutAsync(h2.CustomerId, q2.QuotationId, None)).ErrorCode);
        Assert.Equal(PaymentStatuses.Cancelled, (await other.Quotations().CancelCashAsync(h2.CustomerId, q2.QuotationId, None)).Value!.Status);
        var online = await other.Quotations().CheckoutAsync(h2.CustomerId, q2.QuotationId, None);
        Assert.True(online.Succeeded, online.Message);
        Assert.Equal(PaymentStatuses.Paid, (await other.PayAsync(online.Value!))!.Status);
        Assert.Equal(1, await other.Db.PaymentAttempts.CountAsync(a => a.ContractId == null && a.Status == PaymentStatuses.Paid));
    }

    [Fact]
    public async Task AFTER_CASH_005_Not_accepted_declined_or_another_customers_quotation_cannot_be_paid_in_cash()
    {
        await using var ctx = Create();
        var (h, requestId, items) = await DecidedAsync(ctx, ItemCoverages.Chargeable);
        var breaker = await CatalogAsync(ctx, "BRK-C16", "BREAKER", 150_000m);
        var q = Assert.Single((await ctx.Quotations().IssueByTechnicianAsync(h.TechnicianId, requestId,
            new TechnicianQuotationInput([Line(items[0], (breaker.Id, 1))], null, null), None)).Value!.Quotations);

        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Quotations().SelectCashAsync(h.CustomerId, q.QuotationId, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.QuotationNotFound, (await ctx.Quotations().SelectCashAsync(Guid.NewGuid(), q.QuotationId, None)).ErrorCode);
        Assert.True((await ctx.Quotations().RecordOnSiteDecisionAsync(h.TechnicianId, q.QuotationId, ServiceOnSiteDecisions.Agreed, null, None)).Succeeded);
        Assert.True((await ctx.Quotations().SelectCashAsync(h.CustomerId, q.QuotationId, None)).Succeeded);
        // Declining withdraws the pending cash choice; nothing is collected afterwards.
        Assert.True((await ctx.Quotations().RecordOnSiteDecisionAsync(h.TechnicianId, q.QuotationId, ServiceOnSiteDecisions.Declined, "changed my mind", None)).Succeeded);
        var attempt = await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.ContractId == null);
        Assert.Equal(PaymentStatuses.Cancelled, attempt.Status);
        Assert.Equal(PaymentErrorCodes.CashNotSelected, (await ConfirmAsync(ctx, h.TechnicianId, q.QuotationId, attempt.Id, Cash(150_000m))).ErrorCode);
    }

    [Fact]
    public async Task AFTER_CASH_006_Packages_of_a_paid_contract_paid_in_cash_are_confirmed_once_by_the_installation_technician()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var care = await ctx.PackageAsync(h.AdminId, ServicePackageKinds.Maintenance, price: 2_000_000m);
        var bought = await ctx.Packages().PurchaseAsync(h.CustomerId, new PurchaseInput(h.ContractId, care.Id, null, false, PaymentMethods.Cash), None);
        Assert.True(bought.Succeeded, bought.Message);
        Assert.Equal((PaymentMethods.Cash, (Guid?)null, 2_000_000m), (bought.Value!.Checkout.Method, bought.Value.Checkout.ContractId, bought.Value.Checkout.Amount));
        // A second order of the same kind while the cash choice is pending is refused (also after the online checkout window).
        ctx.Clock.Now = ctx.Clock.Now.AddHours(2);
        Assert.Equal(PaymentErrorCodes.CashSelected,
            (await ctx.Packages().PurchaseAsync(h.CustomerId, new PurchaseInput(h.ContractId, care.Id, null, false, PaymentMethods.Cash), None)).ErrorCode);
        var attemptId = bought.Value.Checkout.PaymentAttemptId;

        // Sales / Manager have no confirmation path; a technician who does not serve this installation gets 404.
        var evidence = await ctx.Installation.VerifiedFileAsync(h.ManagerId, FilePurposes.PaymentEvidence);
        Assert.Equal(PaymentErrorCodes.CashConfirmedByTechnician, (await ctx.Payments().ConfirmCashAttemptAsync(h.ManagerId, attemptId,
            new CashConfirmation(2_000_000m, "PT-PKG-STAFF", evidence, null), None)).ErrorCode);
        var stranger = await ctx.Installation.Scheduling.SeedTechnicianAsync("Stranger", SchedulingTestContext.BinhTan);
        Assert.Equal(AfterSalesErrorCodes.ProjectNotFound, (await ctx.Packages().ConfirmPackageCashAsync(stranger.Id, h.ProjectId, attemptId, Cash(2_000_000m), None)).ErrorCode);
        Assert.Equal(PaymentErrorCodes.CashAmountMismatch,
            (await ctx.Packages().ConfirmPackageCashAsync(h.TechnicianId, h.ProjectId, attemptId, Cash(1_000_000m), None)).ErrorCode);

        var paid = await ctx.Packages().ConfirmPackageCashAsync(h.TechnicianId, h.ProjectId, attemptId, Cash(2_000_000m, "PT-PKG-1"), None);
        Assert.True(paid.Succeeded, paid.ErrorCode + " " + paid.Message);
        Assert.Equal(PaymentStatuses.Paid, paid.Value!.Payment.Status);
        var order = await ctx.Db.ServiceSubscriptions.AsNoTracking().SingleAsync();
        Assert.True(order.Status is SubscriptionStatuses.Paid or SubscriptionStatuses.Active, order.Status);
        // A retry returns the same paid order: no second activation.
        var retry = await ctx.Packages().ConfirmPackageCashAsync(h.TechnicianId, h.ProjectId, attemptId, Cash(2_000_000m, "PT-PKG-1"), None);
        Assert.True(retry.Succeeded, retry.ErrorCode + " " + retry.Message);
        Assert.Equal(1, await ctx.Db.ServiceSubscriptions.CountAsync());
        Assert.Equal(1, await ctx.Db.PaymentAttempts.CountAsync(a => a.Id == attemptId && a.Status == PaymentStatuses.Paid));
        Assert.Equal(h.TechnicianId, (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).ConfirmedByUserId);
    }
}
