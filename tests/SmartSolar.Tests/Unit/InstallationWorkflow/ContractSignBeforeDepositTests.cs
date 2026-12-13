using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Business V4 (2026-12-12) — contract signing before the deposit, no separate Manager technical approval: the technician finalizes the draft, the customer
/// signs it in the app, the Manager reviews, revalidates and countersigns it (or rejects it with a reason: back to the technician, both sign again). Only
/// then is the 30 % deposit payable; installation needs both signatures AND the deposit. Production handlers on SQLite.
/// </summary>
public sealed class ContractSignBeforeDepositTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<CustomerContract> ContractAsync(InstallationWorkflowTestContext ctx, Guid contractId)
        => await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);

    private static Task<OperationResult<InstallmentPaymentView>> OpenDepositAsync(InstallationWorkflowTestContext ctx, PaymentPlanFlow.Agreed flow, string method = "CASH")
        => ctx.InstallmentPayments().StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, method, None);

    private static async Task<PaymentPlanFlow.Agreed> PreparedAsync(InstallationWorkflowTestContext ctx, string customer = "Customer")
    {
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, customer);
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        return flow;
    }

    [Fact]
    public async Task SIGN01_finalize_customer_signature_manager_countersignature_then_deposit_then_installation()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PreparedAsync(ctx);
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable, (await OpenDepositAsync(ctx, flow)).ErrorCode);   // draft: no deposit

        var finalized = await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.Equal(ContractTechnicalReviewStatuses.PendingReview, finalized.Review.Status);
        Assert.True(finalized.Review.ApprovalCurrent);
        Assert.Equal("COMPLETE", finalized.WarrantySchedule.State);
        var package = (await ctx.ContractSigning().CustomerPackageAsync(flow.CustomerId, flow.ContractId, None)).Value!;
        Assert.Equal((SigningStates.AwaitingCustomer, false), (package.State, package.SigningContentFrozen));
        Assert.Empty(package.Blockers);
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable, (await OpenDepositAsync(ctx, flow)).ErrorCode);   // finalized: still no deposit

        var customer = await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId);
        Assert.True(customer.Succeeded, customer.ErrorCode + " " + customer.Message);
        Assert.Equal((SigningStates.AwaitingCompany, true), (customer.Value!.State, customer.Value.SigningContentFrozen));
        Assert.Equal(ContractStatuses.Draft, (await ContractAsync(ctx, flow.ContractId)).Status);
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable, (await OpenDepositAsync(ctx, flow)).ErrorCode);   // one signature: still no deposit
        var queue = await ctx.ContractReviews().PageAsync(null, new SmartSolar.Modules.Common.Paging.PageRequest(1, 20), None);   // Manager queue (default)
        Assert.Equal(flow.ContractId, Assert.Single(queue.Items).ContractId);
        var managerView = (await ctx.ContractReviews().GetAsync(ContractReviewer.Manager, flow.Manager.Id, flow.ContractId, None)).Value!;
        Assert.Equal((false, true, true), (managerView.AllowedActions.CanApprove, managerView.AllowedActions.CanReject, managerView.AllowedActions.CanCountersign));

        var company = await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId);
        Assert.True(company.Succeeded, company.ErrorCode + " " + company.Message);
        Assert.Equal(SigningStates.SignedInApp, company.Value!.State);
        var contract = await ContractAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Signed, ContractTechnicalReviewStatuses.Approved, (Guid?)flow.Manager.Id, (DateTimeOffset?)null),
            (contract.Status, contract.TechnicalReviewStatus, contract.TechnicalReviewedByUserId, contract.DepositPaidAt));
        Assert.NotNull(contract.SignedAt);
        // The finalized document is created from the frozen snapshot with both signatures (rendered after the commit).
        var final = await ctx.Db.ContractFinalDocuments.AsNoTracking().SingleAsync(d => d.ContractId == flow.ContractId);
        var snapshot = await ctx.Db.ContractSigningSnapshots.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId);
        Assert.Equal(snapshot.ContentSha256, final.DocumentHash);
        Assert.Equal(2, (await ctx.Db.ContractInAppSignatures.AsNoTracking().Where(s => s.ContractId == flow.ContractId).ToListAsync())
            .Count(s => s.Status == InAppSignatureStatuses.Valid && s.DocumentHash == snapshot.ContentSha256));
        // Fully signed ≠ paid: the deposit is payable now, installation is not possible yet.
        var plan = (await PaymentPlanFlow.StaffViewAsync(ctx, flow.ContractId)).PaymentPlan!;
        Assert.Equal((PaymentPlanStages.SignedAwaitingDeposit, false, false), (plan.Stage, plan.DepositPaid, plan.ReadyForInstallation));
        Assert.Equal(InstallationScheduleErrorCodes.ContractNotSigned,
            (await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "too early"), None)).ErrorCode);
        Assert.Contains(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == flow.CustomerId).Select(n => n.Message).ToListAsync(),
            m => m.Contains("đặt cọc 30%"));

        await PaymentPlanFlow.PayCashAsync(ctx, flow, 1, InstallmentPayer.Customer);
        contract = await ContractAsync(ctx, flow.ContractId);
        Assert.Equal(ContractStatuses.Signed, contract.Status);
        Assert.NotNull(contract.DepositPaidAt);
        Assert.True(ContractStatuses.IsReadyForInstallation(contract));
        var planned = await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None);
        Assert.True(planned.Succeeded, planned.ErrorCode + " " + planned.Message);
        Assert.Equal(InstallationScheduleStatuses.Confirmed, planned.Value!.Status);   // ready: confirmed at once
    }

    [Fact]
    public async Task SIGN02_the_manager_cannot_countersign_before_the_customer_and_neither_a_technician_nor_an_admin_can_countersign()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PreparedAsync(ctx);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.Equal(ContractSigningErrorCodes.CustomerSignatureRequired, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).ErrorCode);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);

        // The technician (no Manager role, no authorization) is never a company signatory.
        var technicianImage = await ctx.VerifiedFileAsync(flow.TechnicianId, FilePurposes.ServiceEvidence);
        var package = (await ctx.ContractSigning().StaffPackageAsync(flow.TechnicianId, flow.ContractId, None)).Value!;
        Assert.Equal(ContractSigningErrorCodes.SignatoryNotAuthorized, (await ctx.ContractSigning().SignAsCompanyAsync(flow.TechnicianId, flow.ContractId,
            new SignContractInput(package.DocumentHash, package.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, technicianImage), None)).ErrorCode);
        // Admin: no signing bypass — cannot be authorized as signatory, cannot countersign.
        var admin = await ctx.Scheduling.SeedStaffAsync("Admin", RoleCodes.Admin);
        Assert.Equal(ContractSigningErrorCodes.SignatoryNotAuthorized,
            (await ctx.ContractSigning().AuthorizeSignatoryAsync(admin.Id, new SignatoryInput(admin.Id, "Admin", null), None)).ErrorCode);
        Assert.Equal(ContractSigningErrorCodes.SignatoryNotAuthorized, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, admin.Id, flow.ContractId)).ErrorCode);
        // A Manager without an active signatory authorization cannot countersign either.
        var otherManager = await ctx.Scheduling.SeedStaffAsync("Unauthorized manager", RoleCodes.Manager);
        Assert.Equal(ContractSigningErrorCodes.SignatoryNotAuthorized, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, otherManager.Id, flow.ContractId)).ErrorCode);
        Assert.Equal(ContractStatuses.Draft, (await ContractAsync(ctx, flow.ContractId)).Status);
        // N: the authorized Manager countersigns; the decision (who, revision, optional review note) is recorded once. B: a review note above 1000 is refused.
        var reviewed = (await ctx.ContractSigning().StaffPackageAsync(flow.Manager.Id, flow.ContractId, None)).Value!;
        var image = await ctx.VerifiedFileAsync(flow.Manager.Id, FilePurposes.ContractSignature, "png");
        Assert.Equal(CommonErrorCodes.ValidationFailed, (await ctx.ContractSigning().SignAsCompanyAsync(flow.Manager.Id, flow.ContractId,
            new SignContractInput(reviewed.DocumentHash, reviewed.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image, new string('n', 1001)), None)).ErrorCode);
        Assert.True((await ctx.ContractSigning().SignAsCompanyAsync(flow.Manager.Id, flow.ContractId,
            new SignContractInput(reviewed.DocumentHash, reviewed.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image, "  Đã kiểm tra cấu hình.  "), None)).Succeeded);
        var approval = await ctx.Db.ContractEvents.AsNoTracking().SingleAsync(e => e.ContractId == flow.ContractId && e.EventType == "CONTRACT_APPROVED_BY_MANAGER");
        Assert.Equal(flow.Manager.Id, approval.ActorUserId);
        Assert.Contains($"approved revision {reviewed.ApprovedRevision}; review round 1; note: Đã kiểm tra cấu hình.", approval.Detail);
        // A second countersignature or a late customer signature is refused.
        Assert.Equal(ContractSigningErrorCodes.AlreadySigned, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).ErrorCode);
    }

    [Fact]
    public async Task SIGN03_manager_rejection_needs_a_reason_returns_the_contract_to_the_technician_and_both_parties_sign_again()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PreparedAsync(ctx);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var signing = ctx.ContractSigning();

        // A: no reason, empty, whitespace only, or above the 1000-character limit (B) — refused, nothing changes.
        foreach (var invalid in new[] { null, "", "  ", new string('x', 1001) })
            Assert.Equal(ContractErrorCodes.ReasonRequired, (await signing.RejectAsync(flow.Manager.Id, flow.ContractId, invalid, null, None)).ErrorCode);
        Assert.Equal(ContractTechnicalReviewStatuses.PendingReview, (await ContractAsync(ctx, flow.ContractId)).TechnicalReviewStatus);
        Assert.Equal(CommonErrorCodes.Forbidden, (await signing.RejectAsync(flow.TechnicianId, flow.ContractId, "not mine", null, None)).ErrorCode);
        var revision = (await ContractAsync(ctx, flow.ContractId)).Revision;
        Assert.Equal(ContractErrorCodes.StaleRevision, (await signing.RejectAsync(flow.Manager.Id, flow.ContractId, "stale", revision - 1, None)).ErrorCode);
        // B: a reason of exactly 1000 characters is accepted and kept whole; notifications stay within their 500-character column.
        var reason = ("Sai số lượng tấm pin trên hợp đồng. " + new string('x', 1000))[..1000];
        var rejected = await signing.RejectAsync(flow.Manager.Id, flow.ContractId, reason, revision, None);
        Assert.True(rejected.Succeeded, rejected.ErrorCode + " " + rejected.Message);

        var contract = await ContractAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Draft, ContractTechnicalReviewStatuses.Returned, reason, 2, (string?)null),
            (contract.Status, contract.TechnicalReviewStatus, contract.TechnicalReviewReason, contract.SigningSession, contract.TechnicalApprovedFingerprint));
        var signature = await ctx.Db.ContractInAppSignatures.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId);
        Assert.Equal(InAppSignatureStatuses.Withdrawn, signature.Status);   // invalidated, kept as evidence
        Assert.Contains("Manager", signature.WithdrawalReason);
        Assert.Single(await ctx.Db.ContractSigningSnapshots.AsNoTracking().Where(s => s.ContractId == flow.ContractId && s.SigningSession == 1).ToListAsync());   // previous version kept
        Assert.Single(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId && e.EventType == "CONTRACT_REJECTED_BY_MANAGER").ToListAsync());
        var technicianNotice = await ctx.Db.AfterSalesNotifications.AsNoTracking().SingleAsync(n => n.RecipientUserId == flow.TechnicianId && n.Type == "CONTRACT_REJECTED_BY_MANAGER");
        var customerNotice = await ctx.Db.AfterSalesNotifications.AsNoTracking().SingleAsync(n => n.RecipientUserId == flow.CustomerId && n.Type == "CONTRACT_RETURNED_FOR_CORRECTION");
        Assert.StartsWith($"Hợp đồng {contract.ContractNumber} chưa được phê duyệt. Lý do: Sai số lượng tấm pin", customerNotice.Message);
        Assert.Contains("Lý do: Sai số lượng tấm pin", technicianNotice.Message);
        Assert.All(new[] { customerNotice.Message, technicianNotice.Message }, m => Assert.Equal(500, m.Length));
        // The customer-facing reason is on the customer's contract detail while the revision is RETURNED.
        var customerView = (await ctx.Contracts().GetForCustomerAsync(flow.CustomerId, flow.ContractId, None)).Value!;
        Assert.Equal((ContractTechnicalReviewStatuses.Returned, reason, 1), (customerView.ManagerReview!.Status, customerView.ManagerReview.RejectionReason, customerView.ManagerReview.Round));
        Assert.Equal(PaymentPlanErrorCodes.InstallmentNotPayable, (await OpenDepositAsync(ctx, flow)).ErrorCode);
        Assert.Equal(ContractSigningErrorCodes.NotReady, (await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).ErrorCode);
        Assert.Equal(ContractErrorCodes.InvalidState, (await signing.RejectAsync(flow.Manager.Id, flow.ContractId, "again", null, None)).ErrorCode);

        // The technician corrects and finalizes again; both parties sign the new version.
        var review = await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.Equal((ContractTechnicalReviewStatuses.PendingReview, 2), (review.Review.Status, review.Review.Round));
        Assert.Equal(SigningStates.AwaitingCustomer, (await signing.CustomerPackageAsync(flow.CustomerId, flow.ContractId, None)).Value!.State);
        Assert.Equal(ContractSigningErrorCodes.CustomerSignatureRequired, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).ErrorCode);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        Assert.True((await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).Succeeded);
        Assert.Equal(ContractErrorCodes.InvalidState, (await signing.RejectAsync(flow.Manager.Id, flow.ContractId, "too late", null, None)).ErrorCode);
        Assert.Equal(2, await ctx.Db.ContractSigningSnapshots.CountAsync(s => s.ContractId == flow.ContractId));
    }

    [Fact]
    public async Task SIGN04_signed_content_is_frozen_the_technician_cannot_change_it_and_a_changed_document_is_never_signed()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PreparedAsync(ctx);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        var signing = ctx.ContractSigning();
        var read = (await signing.CustomerPackageAsync(flow.CustomerId, flow.ContractId, None)).Value!;

        // Changing the finalized (unsigned) content un-finalizes it: the package the customer read can no longer be signed.
        var revision = (await ContractAsync(ctx, flow.ContractId)).Revision;
        // B2C only (2026-12-14): a company representative is not a particular of an individual's contract — refused, nothing changes.
        var corporate = await ctx.ContractReviews().SupplementAsync(flow.TechnicianId, flow.ContractId, revision,
            System.Text.Json.JsonDocument.Parse("""{"representativeName":"Nguyễn Văn A","identityNumber":"001099012345"}""").RootElement, None);
        Assert.Equal("VALIDATION_FAILED", corporate.ErrorCode);
        Assert.Equal(revision, (await ContractAsync(ctx, flow.ContractId)).Revision);
        var supplemented = await ctx.ContractReviews().SupplementAsync(flow.TechnicianId, flow.ContractId, revision,
            System.Text.Json.JsonDocument.Parse("""{"contactNote":"Gọi trước khi đến","identityNumber":"001099012345"}""").RootElement, None);   // the full set of particulars
        Assert.True(supplemented.Succeeded, supplemented.ErrorCode + " " + supplemented.Message);
        Assert.Equal(ContractTechnicalReviewStatuses.Draft, supplemented.Value!.Review.Status);
        var image = await ctx.VerifiedFileAsync(flow.CustomerId, FilePurposes.ContractSignature, "png");
        var stale = await signing.SignAsCustomerAsync(flow.CustomerId, flow.ContractId,
            new SignContractInput(read.DocumentHash, read.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image), None);
        Assert.Equal(ContractSigningErrorCodes.NotReady, stale.ErrorCode);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        var wrongHash = await signing.SignAsCustomerAsync(flow.CustomerId, flow.ContractId,
            new SignContractInput(read.DocumentHash, read.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image), None);
        Assert.Equal(ContractSigningErrorCodes.DocumentChanged, wrongHash.ErrorCode);

        // Once the customer signed, the technician can neither supplement nor finalize again (never regenerated after the signature).
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        revision = (await ContractAsync(ctx, flow.ContractId)).Revision;
        Assert.Equal(ContractErrorCodes.InvalidState, (await ctx.ContractReviews().SupplementAsync(flow.TechnicianId, flow.ContractId, revision,
            System.Text.Json.JsonDocument.Parse("""{"siteAccess":"Gate code 1234"}""").RootElement, None)).ErrorCode);
        Assert.Equal(ContractErrorCodes.InvalidState, (await ctx.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, revision, None)).ErrorCode);
        var frozen = await ctx.Db.ContractSigningSnapshots.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId);
        Assert.Equal(frozen.ContentSha256, (await signing.StaffPackageAsync(flow.Manager.Id, flow.ContractId, None)).Value!.DocumentHash);
    }

    [Fact]
    public async Task SIGN05_the_countersignature_revalidates_the_survey_and_the_company_identity()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PreparedAsync(ctx);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);

        // The survey was amended to NOT_FEASIBLE after the customer signed: the Manager cannot countersign.
        var contract = await ContractAsync(ctx, flow.ContractId);
        foreach (var report in await ctx.Db.OnSiteSurveyReports.Where(r => r.SurveyRequestId == contract.SurveyRequestId).ToListAsync())
            report.InstallationFeasibility = "NOT_FEASIBLE";
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var blocked = await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId);
        Assert.Equal(ContractSigningErrorCodes.NotReady, blocked.ErrorCode);
        Assert.Contains("SURVEY_NOT_FEASIBLE", System.Text.Json.JsonSerializer.Serialize(blocked.Details));
        await ContractSigningFlow.CompleteSurveyAssessmentAsync(ctx, contract.SurveyRequestId);

        // SmartSolar's identity removed from the configuration: nothing is signed blank.
        var legalName = ctx.ContractDocuments.Company.LegalName;
        ctx.ContractDocuments.Company.LegalName = "";
        blocked = await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId);
        Assert.Contains("COMPANY_IDENTITY_NOT_CONFIGURED", System.Text.Json.JsonSerializer.Serialize(blocked.Details));
        ctx.ContractDocuments.Company.LegalName = legalName;
        Assert.True((await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).Succeeded);
    }

    [Fact]
    public async Task SIGN06_finalization_needs_a_complete_survey_and_an_active_policy_for_every_line()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        var revision = (await ContractAsync(ctx, flow.ContractId)).Revision;
        // No warranty policy yet.
        var missing = await ctx.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, revision, None);
        Assert.Contains(missing.ErrorCode, new[] { ContractErrorCodes.WarrantyPolicyMissing, ContractErrorCodes.SurveyNotFeasible, ContractErrorCodes.CustomerIdentityInvalid });
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        var other = await ctx.Scheduling.SeedTechnicianAsync("Other technician", SchedulingTestContext.BinhTan);
        Assert.Equal(ContractErrorCodes.NotFound, (await ctx.ContractReviews().SubmitAsync(other.Id, flow.ContractId, revision, None)).ErrorCode);
        Assert.Equal(ContractErrorCodes.StaleRevision, (await ctx.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, revision - 1, None)).ErrorCode);
        Assert.True((await ctx.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, revision, None)).Succeeded);
    }

    [Fact]
    public async Task SIGN07_paper_pages_do_not_apply_to_contracts_signed_in_the_app_and_legacy_deposit_first_contracts_keep_them()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PreparedAsync(ctx);
        Assert.Equal(ContractErrorCodes.InvalidState, (await ctx.PaperSignatures().StartAsync(SignatureActor.Technician, flow.TechnicianId, flow.ContractId,
            new StartSignatureSetInput(2, null, null), None)).ErrorCode);

        var legacy = await PaymentPlanFlow.AgreedAsync(ctx, "Legacy customer");
        await PaymentPlanFlow.LegacyDepositFirstAsync(ctx, legacy);
        Assert.Equal(PaymentPlanErrorCodes.DepositRequired, (await ctx.PaperSignatures().StartAsync(SignatureActor.Technician, legacy.TechnicianId, legacy.ContractId,
            new StartSignatureSetInput(2, null, null), None)).ErrorCode);
        await PaymentPlanFlow.PayCashAsync(ctx, legacy, 1);
        Assert.Equal(ContractStatuses.AwaitingSignature, (await ContractAsync(ctx, legacy.ContractId)).Status);
        await PaymentPlanFlow.SignOnPaperAsync(ctx, legacy);
        var signed = await ContractAsync(ctx, legacy.ContractId);
        Assert.Equal(ContractStatuses.Signed, signed.Status);
        Assert.True(ContractStatuses.IsReadyForInstallation(signed));
        Assert.Equal(ContractSigningErrorCodes.NotReady, (await ContractSigningFlow.TryCustomerSignAsync(ctx, legacy.CustomerId, legacy.ContractId)).ErrorCode);
    }

    [Fact]
    public async Task SIGN08_in_flight_v3_contracts_approved_before_the_deposit_are_signed_like_v4_and_deposit_first_ones_become_ready_at_the_countersignature()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        // (a) V3 "approved, nothing paid" migrated to PENDING_REVIEW with its approved fingerprint kept: the customer signs the same content.
        var approved = await PreparedAsync(ctx, "Approved V3");
        await ContractSigningFlow.FinalizeAsync(ctx, approved.TechnicianId, approved.ContractId);   // same state the migration produces (fingerprint + revision kept)
        var signed = await ContractSigningFlow.SignedAsync(ctx, approved.TechnicianId, approved.CustomerId, approved.Manager.Id, approved.ContractId);
        Assert.Equal(SigningStates.SignedInApp, signed.State);

        // (b) V3 "submitted, never approved" (PENDING_REVIEW without fingerprint): not finalized until the technician finalizes it again.
        var submitted = await PreparedAsync(ctx, "Submitted V3");
        await ContractSigningFlow.FinalizeAsync(ctx, submitted.TechnicianId, submitted.ContractId);
        var row = await ctx.Db.CustomerContracts.SingleAsync(c => c.Id == submitted.ContractId);
        row.TechnicalApprovedFingerprint = null;
        row.TechnicalApprovedRevision = null;
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var package = (await ctx.ContractSigning().CustomerPackageAsync(submitted.CustomerId, submitted.ContractId, None)).Value!;
        Assert.Contains("CONTRACT_NOT_FINALIZED", package.Blockers);
        Assert.Null(package.DocumentHash);
        await ContractSigningFlow.FinalizeAsync(ctx, submitted.TechnicianId, submitted.ContractId);
        Assert.Empty((await ctx.ContractSigning().CustomerPackageAsync(submitted.CustomerId, submitted.ContractId, None)).Value!.Blockers);

        // (c) V3 deposit already paid (AWAITING_SIGNATURE) by an older API instance (no deposit_paid_at): ready as soon as both signed (self-healed).
        var paid = await PreparedAsync(ctx, "Deposit-first V3");
        await ContractSigningFlow.FinalizeAsync(ctx, paid.TechnicianId, paid.ContractId);
        // The V3 path: approved, deposit settled while DRAFT (→ AWAITING_SIGNATURE) by an older instance that did not record deposit_paid_at.
        await PaymentPlanFlow.LegacyDepositFirstAsync(ctx, paid);
        await PaymentPlanFlow.PayCashAsync(ctx, paid, 1);
        var c = await ctx.Db.CustomerContracts.SingleAsync(x => x.Id == paid.ContractId);
        Assert.Equal(ContractStatuses.AwaitingSignature, c.Status);
        c.TechnicalReviewStatus = ContractTechnicalReviewStatuses.Approved;
        c.TechnicalReviewedByUserId = paid.Manager.Id;
        c.TechnicalReviewedAt = ctx.Clock.GetUtcNow();
        c.DepositPaidAt = null;
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var deposit = await PaymentPlanFlow.InstallmentAsync(ctx, paid.ContractId, 1);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, paid.CustomerId, paid.ContractId)).Succeeded);
        Assert.True((await ContractSigningFlow.TryManagerCountersignAsync(ctx, paid.Manager.Id, paid.ContractId)).Succeeded);
        var ready = await ContractAsync(ctx, paid.ContractId);
        Assert.Equal((ContractStatuses.Signed, (DateTimeOffset?)deposit.PaidAt), (ready.Status, ready.DepositPaidAt));
        Assert.True(ContractStatuses.IsReadyForInstallation(ready));
    }

    [Fact]
    public async Task SIGN09_the_customer_can_withdraw_a_one_sided_signature_before_the_countersignature()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PreparedAsync(ctx);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var withdrawn = await ctx.ContractSigning().WithdrawAsCustomerAsync(flow.CustomerId, flow.ContractId, "Muốn đọc lại điều khoản", 1, None);
        Assert.True(withdrawn.Succeeded, withdrawn.ErrorCode + " " + withdrawn.Message);
        Assert.Equal((SigningStates.AwaitingCustomer, 2), (withdrawn.Value!.State, withdrawn.Value.SigningSession));
        Assert.Equal(ContractSigningErrorCodes.CustomerSignatureRequired, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).ErrorCode);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        Assert.True((await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).Succeeded);
    }

    [Fact]
    public void SIGN10_readiness_needs_both_signatures_and_the_deposit()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.False(ContractStatuses.IsReadyForInstallation(ContractStatuses.Draft, "30_70", ContractTechnicalReviewStatuses.PendingReview, null));
        Assert.False(ContractStatuses.IsReadyForInstallation(ContractStatuses.Signed, "30_70", ContractTechnicalReviewStatuses.Approved, null));   // signed, unpaid
        Assert.True(ContractStatuses.IsReadyForInstallation(ContractStatuses.Signed, "30_70", ContractTechnicalReviewStatuses.Approved, now));
        Assert.False(ContractStatuses.IsReadyForInstallation(ContractStatuses.AwaitingSignature, "30_70", ContractTechnicalReviewStatuses.Approved, now));   // paid, unsigned
        Assert.True(ContractStatuses.IsReadyForInstallation(ContractStatuses.Signed, "30_70", null, null));   // legacy deposit-first, signed after its deposit
        Assert.True(ContractStatuses.IsReadyForInstallation(ContractStatuses.Paid, "30_70", ContractTechnicalReviewStatuses.Approved, now));
        Assert.False(ContractStatuses.IsReadyForInstallation(ContractStatuses.Signed, null, null, now));   // legacy 100 %: PAID only
        Assert.True(ContractStatuses.IsReadyForInstallation(ContractStatuses.Paid, null, null, null));
    }

    [Fact]
    public async Task SIGN10_only_active_manager_signatories_are_notified_and_counted_an_admin_authorization_kept_from_v3_is_not()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PreparedAsync(ctx);
        // Business V3 let an Admin hold a signatory authorization; the row is still on record after the upgrade (never deleted).
        var admin = await ctx.Scheduling.SeedStaffAsync("V3 admin signatory", RoleCodes.Admin);
        ctx.Db.ContractSignatories.Add(new ContractSignatory { Id = Guid.NewGuid(), UserId = admin.Id, Title = "Giám đốc (V3)", AuthorizedByUserId = admin.Id,
            AuthorizedAt = ctx.Clock.GetUtcNow().AddDays(-30) });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        var contracts = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.ContractUnitOfWork(ctx.Db);
        Assert.Equal([flow.Manager.Id], await contracts.ListActiveSignatoryUserIdsAsync(None));   // readiness counts only who can countersign today

        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var awaiting = await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.Type == "CONTRACT_AWAITING_COMPANY_SIGNATURE").Select(n => n.RecipientUserId).ToListAsync();
        Assert.Equal([flow.Manager.Id], awaiting);   // the Admin, who can no longer countersign, is not asked to
        Assert.Equal(ContractSigningErrorCodes.SignatoryNotAuthorized, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, admin.Id, flow.ContractId)).ErrorCode);

        // A Manager whose account is disabled is neither notified nor counted, although the authorization is not revoked.
        var manager = await ctx.Db.UserAccounts.SingleAsync(u => u.Id == flow.Manager.Id);
        manager.Status = SmartSolar.Modules.Identity.Enums.UserStatus.Disabled;
        await ctx.Db.SaveChangesAsync();
        Assert.Empty(await contracts.ListActiveSignatoryUserIdsAsync(None));
    }
}
