using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Quotations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.SimplifiedFlowFixture;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Flow 2 contract signing and on-site payment scenarios that complete the Normal / Abnormal / Boundary coverage (2026-12-14 unit-test expansion): the
/// customer's electronic signature of the finalized package (hash + revision), the authorized Manager's countersignature, the Manager's rejection, and
/// the validity edge of an agreed quotation paid on site. Test names carry the scenario kind (<c>_N_</c>, <c>_A_</c>, <c>_B_</c>). Production handlers on
/// SQLite with a fixed clock; data is SYNTHETIC.
/// </summary>
public sealed class ContractSigningClosureTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A 30/70 contract with its signing preconditions met (policies, survey assessment, Manager authorization), finalized by the technician.</summary>
    private static async Task<PaymentPlanFlow.Agreed> FinalizedAsync(InstallationWorkflowTestContext ctx)
    {
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        return flow;
    }

    private static async Task<CustomerContract> ContractAsync(InstallationWorkflowTestContext ctx, Guid contractId)
        => await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);

    // ------------------------------------------------------------------ customer signature

    [Fact]
    public async Task SignAsCustomer_N_the_customer_signs_exactly_the_finalized_package_and_its_content_is_frozen()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await FinalizedAsync(ctx);
        var package = (await ctx.ContractSigning().CustomerPackageAsync(flow.CustomerId, flow.ContractId, None)).Value!;
        var image = await ctx.VerifiedFileAsync(flow.CustomerId, FilePurposes.ContractSignature, "png");

        var signed = await ctx.ContractSigning().SignAsCustomerAsync(flow.CustomerId, flow.ContractId,
            new SignContractInput(package.DocumentHash, package.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image), None);

        Assert.True(signed.Succeeded, signed.ErrorCode + " " + signed.Message);
        Assert.Equal((SigningStates.AwaitingCompany, true), (signed.Value!.State, signed.Value.SigningContentFrozen));
        var snapshot = await ctx.Db.ContractSigningSnapshots.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId);
        Assert.Equal(package.DocumentHash, snapshot.ContentSha256);
        var signature = await ctx.Db.ContractInAppSignatures.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId);
        Assert.Equal((SigningParties.Customer, InAppSignatureStatuses.Valid, flow.CustomerId, image, package.DocumentHash),
            (signature.Party, signature.Status, signature.SignerUserId, signature.SignatureFileId, signature.DocumentHash));
        Assert.Equal(ContractStatuses.Draft, (await ContractAsync(ctx, flow.ContractId)).Status);   // one signature does not make a contract
    }

    [Fact]
    public async Task SignAsCustomer_B_an_upper_case_hash_with_spaces_is_the_same_hash_and_replaying_the_same_signature_writes_nothing()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await FinalizedAsync(ctx);
        var package = (await ctx.ContractSigning().CustomerPackageAsync(flow.CustomerId, flow.ContractId, None)).Value!;
        var image = await ctx.VerifiedFileAsync(flow.CustomerId, FilePurposes.ContractSignature, "png");

        SignContractInput Input(string hash) => new(hash, package.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image);
        var signed = await ctx.ContractSigning().SignAsCustomerAsync(flow.CustomerId, flow.ContractId, Input("  " + package.DocumentHash!.ToUpperInvariant() + " "), None);
        Assert.True(signed.Succeeded, signed.ErrorCode + " " + signed.Message);
        var replay = await ctx.ContractSigning().SignAsCustomerAsync(flow.CustomerId, flow.ContractId, Input(package.DocumentHash), None);

        Assert.True(replay.Succeeded, replay.ErrorCode + " " + replay.Message);
        var signature = await ctx.Db.ContractInAppSignatures.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId);   // still one row
        Assert.Equal(package.DocumentHash, signature.DocumentHash);                                                               // stored normalized
        Assert.Single(await ctx.Db.ContractSigningSnapshots.AsNoTracking().Where(s => s.ContractId == flow.ContractId).ToListAsync());
        Assert.Equal(CommonErrorCodes.ValidationFailed,
            (await ctx.ContractSigning().SignAsCustomerAsync(flow.CustomerId, flow.ContractId, Input(package.DocumentHash[..63]), None)).ErrorCode);   // 63 hex digits
    }

    // ------------------------------------------------------------------ company countersignature

    [Fact]
    public async Task SignAsCompany_N_the_authorized_manager_countersigns_after_the_customer_and_the_deposit_becomes_payable()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await FinalizedAsync(ctx);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var reviewed = (await ctx.ContractSigning().StaffPackageAsync(flow.Manager.Id, flow.ContractId, None)).Value!;
        var image = await ctx.VerifiedFileAsync(flow.Manager.Id, FilePurposes.ContractSignature, "png");

        var countersigned = await ctx.ContractSigning().SignAsCompanyAsync(flow.Manager.Id, flow.ContractId,
            new SignContractInput(reviewed.DocumentHash, reviewed.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image), None);

        Assert.True(countersigned.Succeeded, countersigned.ErrorCode + " " + countersigned.Message);
        Assert.Equal(SigningStates.SignedInApp, countersigned.Value!.State);
        var contract = await ContractAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Signed, ContractTechnicalReviewStatuses.Approved, (Guid?)flow.Manager.Id, (DateTimeOffset?)null),
            (contract.Status, contract.TechnicalReviewStatus, contract.TechnicalReviewedByUserId, contract.DepositPaidAt));
        Assert.Equal(PaymentPlanStages.SignedAwaitingDeposit, (await PaymentPlanFlow.StaffViewAsync(ctx, flow.ContractId)).PaymentPlan!.Stage);
        Assert.False(ContractStatuses.IsReadyForInstallation(contract));                     // both signatures, deposit not yet paid
    }

    [Fact]
    public async Task SignAsCompany_B_a_review_note_of_exactly_1000_characters_is_accepted_and_recorded_with_the_approval()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await FinalizedAsync(ctx);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var reviewed = (await ctx.ContractSigning().StaffPackageAsync(flow.Manager.Id, flow.ContractId, None)).Value!;
        var image = await ctx.VerifiedFileAsync(flow.Manager.Id, FilePurposes.ContractSignature, "png");
        var note = new string('n', 999) + "E";

        var countersigned = await ctx.ContractSigning().SignAsCompanyAsync(flow.Manager.Id, flow.ContractId,
            new SignContractInput(reviewed.DocumentHash, reviewed.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image, "   " + note + "   "), None);

        Assert.True(countersigned.Succeeded, countersigned.ErrorCode + " " + countersigned.Message);
        var approval = await ctx.Db.ContractEvents.AsNoTracking().SingleAsync(e => e.ContractId == flow.ContractId && e.EventType == "CONTRACT_APPROVED_BY_MANAGER");
        // The decision event's detail holds at most 500 characters (reported separately: a longer accepted note is cut in this audit text).
        Assert.True(approval.Detail!.Length <= 500);
        Assert.Contains("; note: nnnnnnnnnn", approval.Detail);
        Assert.Equal(ContractStatuses.Signed, (await ContractAsync(ctx, flow.ContractId)).Status);
    }

    // ------------------------------------------------------------------ manager rejection

    [Fact]
    public async Task Reject_N_the_manager_rejects_a_customer_signed_draft_back_to_the_technician_and_the_signature_is_withdrawn()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await FinalizedAsync(ctx);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var revision = (await ContractAsync(ctx, flow.ContractId)).Revision;

        var rejected = await ctx.ContractSigning().RejectAsync(flow.Manager.Id, flow.ContractId, "Sai số lượng tấm pin", revision, None);

        Assert.True(rejected.Succeeded, rejected.ErrorCode + " " + rejected.Message);
        var contract = await ContractAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Draft, ContractTechnicalReviewStatuses.Returned, "Sai số lượng tấm pin", 2),
            (contract.Status, contract.TechnicalReviewStatus, contract.TechnicalReviewReason, contract.SigningSession));
        Assert.Equal(InAppSignatureStatuses.Withdrawn, (await ctx.Db.ContractInAppSignatures.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId)).Status);
        Assert.Single(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId && e.EventType == "CONTRACT_REJECTED_BY_MANAGER").ToListAsync());
    }

    [Fact]
    public async Task Reject_B_a_padded_reason_of_exactly_1000_characters_is_stored_whole_and_1001_characters_are_refused()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var flow = await FinalizedAsync(ctx);
        var reason = "R" + new string('x', 998) + "Z";

        Assert.Equal(ContractErrorCodes.ReasonRequired,
            (await ctx.ContractSigning().RejectAsync(flow.Manager.Id, flow.ContractId, reason + "!", null, None)).ErrorCode);
        Assert.Equal(ContractTechnicalReviewStatuses.PendingReview, (await ContractAsync(ctx, flow.ContractId)).TechnicalReviewStatus);
        var rejected = await ctx.ContractSigning().RejectAsync(flow.Manager.Id, flow.ContractId, "  " + reason + "  ", null, None);

        Assert.True(rejected.Succeeded, rejected.ErrorCode + " " + rejected.Message);
        Assert.Equal((ContractTechnicalReviewStatuses.Returned, reason), ((await ContractAsync(ctx, flow.ContractId)).TechnicalReviewStatus,
            (await ContractAsync(ctx, flow.ContractId)).TechnicalReviewReason));
    }

    // ------------------------------------------------------------------ on-site payment of the agreed quotation

    [Fact]
    public async Task OnSitePaymentStart_B_the_last_second_of_validity_starts_the_payment_and_the_exact_end_is_expired()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var cart = await IssuedAsync(ctx);
        await ctx.EnsureInstallationWarrantyOptionAsync();
        var agreed = await AgreedAsync(ctx, cart, "agreed at home");
        var payments = ctx.OnSitePayments();

        ctx.Clock.Now = agreed.ValidUntil!.Value.ToUniversalTime();
        Assert.Equal(QuotationErrorCodes.Expired, (await payments.StartAsync(cart.TechnicianId, agreed.QuotationId, "CASH", None)).ErrorCode);
        Assert.Equal(0, await ctx.Db.PaymentAttempts.CountAsync());

        ctx.Clock.Now = agreed.ValidUntil.Value.AddSeconds(-1).ToUniversalTime();
        var started = await payments.StartAsync(cart.TechnicianId, agreed.QuotationId, "CASH", None);
        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        Assert.Equal(1, await ctx.Db.PaymentAttempts.CountAsync());
    }
}
