using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Infrastructure.Documents;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Warranty;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Contract refinement (2026-12-13): customer identity (account name + 12-digit personal identification number) required at finalization and frozen at the
/// customer's signature; the Manager's countersignature (optional review note) and rejection (mandatory reason, persisted, notified, customer-facing, no
/// payment for the rejected revision, correction and re-signing); V4 payment clauses without internal notes; warranty and free replacement terms; and the
/// generated PDF for three synthetic contracts (written to SMARTSOLAR_PDF_SAMPLES_DIR when that variable is set, for visual inspection).
/// </summary>
public sealed class ContractRefinementTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly byte[] SignatureImage = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAWgAAABuCAAAAAAvoNagAAADTklEQVR42u3cXXLjIBAEYA7R97/q7EOyWVsSMD+0LDY9j6lyh/oEMkLgZqpbqolA0IJWCVrQglYJWtAqQQta0CpBC1olaEELWiVoQasELWhBqwQtaJWgBS1o1U/hqwT9xgFaMLaC5nOAFoyNoPfj+M7cDBosj7+RpGRjJNOhmRzLo//lrW90YztvxPEatw/0S6sJHsZIfg1b3qXvgLblHDBC8rvtLtCgdY8TBxjBW0FTWg1W8vGaLZZuN3TopR2PxnFM2gea0upT0AbJRGjsB33O2QWa0uqLGFry2hleu6VDPx/6KmUP6Iu/Ua6goBmtvgx5eDIRekOO64wtoVe0uh+M3wjdaR6NY0FyL2Gh9E7QPI4toUFrdTegmozHQo/eT93PsSTZjCvd0syDO8RuHA+FxvCt66Bp81aPXuWilJxz/ig0Xt/JXz6npVs9HSpWS058epl0yzn3uh8KjZ6PlHpydKj4krPQw48e3wWel0NhuVYPR4rjs64rmGpV7gLWoM9vMANvUuBLBsJrlj6O+FCZ3sDd1Bno7tCBY6DlRorlk4/3usTNIfNl5YSGdy4LRLZZTFrd/z9rkhNDZfzU2P+yKkL3GurdOBSDjuwq8M0K40NlAu1f12rlh7v3EVRYVOiPlAL0+AIWkqM9oZU4wt8J/kUFBPeUOacUiO8LcX2FTpvYahzRWU7guR1vu3ORS+7M9EN7qHxzlVlSK7Xa8+icaXV89jS4rVltqHTfCCP06BKFrj6JhqayS6Bn04VM8uwC1qDBgp6OFHiTfVM3JMYKvCMwuNbBe/t+4xaY8epG8Bq6L2AZGixo3A4dPcbkXWgYRbbQOFzEcc82RcwXQFLJmD2Vh5ZJYwuglY4HJrTZsmTXlHAR9PpGG28rOUjHLpIrwW3FOKx0PJA63vpzRLUzZu3B47ByDSln7hC8tbugjTsOCRfQjmcblx72qR4Dbm4OygE20mFP3jlxEjTnhsc7VMs7f27VX/Jono5HuuHZ8/odr5qj47F+n4D6ExO2GzTzhzGeCPIJaHvsDe9/g7Zf1+8+BW1ivglaJWhBqwQtaEGrBC1olaAFLWiVoAWtErSgBa0StKBVgha0oFWCFrRK0IIWtErQglYJ+jP1B51wW2P1q6nuAAAAAElFTkSuQmCC");

    private static async Task<(InstallationWorkflowTestContext Ctx, PaymentPlanFlow.Agreed Flow)> PreparedAsync(string customer = "Nguyễn Văn An")
    {
        var ctx = InstallationWorkflowTestContext.Create();
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, customer);
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        return (ctx, flow);
    }

    private static async Task<int> RevisionAsync(InstallationWorkflowTestContext ctx, Guid contractId)
        => (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).Revision;

    // ================================================================== customer identity

    [Fact]
    public async Task The_identity_number_is_12_digits_kept_as_text_and_the_name_never_comes_from_the_technician()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        var reviews = ctx.ContractReviews();
        async Task<string?> SupplementAsync(object value)
            => (await reviews.SupplementAsync(flow.TechnicianId, flow.ContractId, await RevisionAsync(ctx, flow.ContractId), JsonSerializer.SerializeToElement(value), None)).ErrorCode;

        Assert.Equal("VALIDATION_FAILED", await SupplementAsync(new { identityNumber = "01234567890" }));      // 11 digits
        Assert.Equal("VALIDATION_FAILED", await SupplementAsync(new { identityNumber = "0123456789AB" }));     // letters
        Assert.Equal("VALIDATION_FAILED", await SupplementAsync(new { identityNumber = "   " }));
        Assert.Equal("VALIDATION_FAILED", await SupplementAsync(new { customerFullName = "Tên khác" }));       // a replacement name is refused
        Assert.Null(await SupplementAsync(new { citizenId = "001 099 012 346" }));                              // spaces removed, stored under identityNumber
        var stored = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).SupplementJson!;
        Assert.Equal("001099012346", JsonDocument.Parse(stored).RootElement.GetProperty("identityNumber").GetString());   // leading zeros kept
        Assert.DoesNotContain(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId).Select(e => e.Detail).ToListAsync(),
            d => d != null && d.Contains("001099012346"));   // never in the audit details
    }

    [Fact]
    public async Task Finalization_requires_the_identity_number_and_takes_the_name_from_the_account_frozen_at_signature()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        await ctx.Db.CustomerContracts.Where(c => c.Id == flow.ContractId).ExecuteUpdateAsync(s => s.SetProperty(c => c.SupplementJson, (string?)null));
        var missing = await ctx.ContractReviews().SubmitAsync(flow.TechnicianId, flow.ContractId, await RevisionAsync(ctx, flow.ContractId), None);
        Assert.Equal(ContractErrorCodes.CustomerIdentityInvalid, missing.ErrorCode);
        Assert.Contains("identityNumber", JsonSerializer.Serialize(missing.Details));

        // The account name is the contract's name, even if the snapshot recorded another one.
        await ctx.Db.UserAccounts.Where(u => u.Id == flow.CustomerId).ExecuteUpdateAsync(s => s.SetProperty(u => u.FullName, "Trần Thị Bình"));
        await ContractSigningFlow.IdentityAsync(ctx, flow.ContractId);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var frozen = SigningContentSerializer.Deserialize((await ctx.Db.ContractSigningSnapshots.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId)).ContentJson);
        Assert.Equal("Trần Thị Bình", frozen.Customer.GetProperty("customerName").GetString());
        Assert.Equal(ContractSigningFlow.SyntheticIdentityNumber, ContractCustomerIdentity.IdentityNumber(frozen.Supplement));

        // A later profile change never touches the signed content.
        await ctx.Db.UserAccounts.Where(u => u.Id == flow.CustomerId).ExecuteUpdateAsync(s => s.SetProperty(u => u.FullName, "Tên đã đổi"));
        var again = SigningContentSerializer.Deserialize((await ctx.Db.ContractSigningSnapshots.AsNoTracking().SingleAsync(s => s.ContractId == flow.ContractId)).ContentJson);
        Assert.Equal("Trần Thị Bình", again.Customer.GetProperty("customerName").GetString());
    }

    // ================================================================== Manager review

    [Fact]
    public async Task The_Manager_countersigns_only_after_the_customer_with_an_authorization_and_records_the_decision_once()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);

        // Before the customer's signature.
        Assert.Equal(ContractSigningErrorCodes.CustomerSignatureRequired, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).ErrorCode);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        // A Manager without a signatory authorization.
        var other = await ctx.Scheduling.SeedStaffAsync("Unauthorized manager", SmartSolar.Modules.Identity.Constants.RoleCodes.Manager);
        Assert.Equal(ContractSigningErrorCodes.SignatoryNotAuthorized, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, other.Id, flow.ContractId)).ErrorCode);
        // A customer cannot add a review note; the Manager's note is recorded with the decision.
        var package = (await ctx.ContractSigning().StaffPackageAsync(flow.Manager.Id, flow.ContractId, None)).Value!;
        var image = await ctx.VerifiedFileAsync(flow.Manager.Id, SmartSolar.Modules.Files.FilePurposes.ContractSignature, "png");
        var signed = await ctx.ContractSigning().SignAsCompanyAsync(flow.Manager.Id, flow.ContractId,
            new SignContractInput(package.DocumentHash, package.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image, "  Đã kiểm tra cấu hình và bảo hành.  "), None);
        Assert.True(signed.Succeeded, signed.ErrorCode + " " + signed.Message);
        var approval = await ctx.Db.ContractEvents.AsNoTracking().SingleAsync(e => e.ContractId == flow.ContractId && e.EventType == "CONTRACT_APPROVED_BY_MANAGER");
        Assert.Equal(flow.Manager.Id, approval.ActorUserId);
        Assert.Contains($"approved revision {package.ApprovedRevision}", approval.Detail);
        Assert.Contains("note: Đã kiểm tra cấu hình và bảo hành.", approval.Detail);
        // Duplicate approval and a rejection after it.
        Assert.False((await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).Succeeded);
        Assert.Equal(ContractErrorCodes.InvalidState, (await ctx.ContractSigning().RejectAsync(flow.Manager.Id, flow.ContractId, "late", null, None)).ErrorCode);
        Assert.Single(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId && e.EventType == "CONTRACT_APPROVED_BY_MANAGER").ToListAsync());
    }

    [Fact]
    public async Task A_rejection_needs_a_reason_is_persisted_notified_and_shown_to_the_customer_and_blocks_payment_until_resigned()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var signing = ctx.ContractSigning();

        foreach (var blank in new[] { null, "", "   " })
            Assert.Equal(ContractErrorCodes.ReasonRequired, (await signing.RejectAsync(flow.Manager.Id, flow.ContractId, blank, null, None)).ErrorCode);
        Assert.Equal(ContractErrorCodes.StaleRevision, (await signing.RejectAsync(flow.Manager.Id, flow.ContractId, "x", 1, None)).ErrorCode);
        var technicianAsManager = await signing.RejectAsync(flow.TechnicianId, flow.ContractId, "not mine", null, None);
        Assert.False(technicianAsManager.Succeeded);

        var reason = "Công suất biến tần không khớp với biên bản khảo sát; cần cập nhật cấu hình. " + new string('x', 700);
        Assert.True((await signing.RejectAsync(flow.Manager.Id, flow.ContractId, reason, await RevisionAsync(ctx, flow.ContractId), None)).Succeeded);
        Assert.Equal(ContractErrorCodes.InvalidState, (await signing.RejectAsync(flow.Manager.Id, flow.ContractId, "again", null, None)).ErrorCode);   // duplicate

        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.Equal((ContractTechnicalReviewStatuses.Returned, reason, flow.Manager.Id), (contract.TechnicalReviewStatus, contract.TechnicalReviewReason, contract.TechnicalReviewedByUserId));
        var customerNotice = await ctx.Db.AfterSalesNotifications.AsNoTracking().SingleAsync(n => n.RecipientUserId == flow.CustomerId && n.Type == "CONTRACT_RETURNED_FOR_CORRECTION");
        Assert.StartsWith($"Hợp đồng {contract.ContractNumber} chưa được phê duyệt. Lý do: Công suất biến tần", customerNotice.Message);
        Assert.True(customerNotice.Message.Length <= 500);
        var technicianNotice = await ctx.Db.AfterSalesNotifications.AsNoTracking().SingleAsync(n => n.RecipientUserId == flow.TechnicianId && n.Type == "CONTRACT_REJECTED_BY_MANAGER");
        Assert.Contains("Lý do: Công suất biến tần", technicianNotice.Message);
        // Customer-facing reason in the contract detail.
        var view = (await ctx.Contracts().GetForCustomerAsync(flow.CustomerId, flow.ContractId, None)).Value!;
        Assert.Equal((ContractTechnicalReviewStatuses.Returned, reason), (view.ManagerReview!.Status, view.ManagerReview.RejectionReason));

        // No deposit for the rejected revision.
        Assert.False((await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, "ONLINE", None)).Succeeded);
        // Correction: finalized again; the customer signs again (the old signature is WITHDRAWN and never reused); the Manager countersigns.
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.Equal(ContractSigningErrorCodes.CustomerSignatureRequired, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).ErrorCode);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        Assert.True((await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId)).Succeeded);
        Assert.Equal(2, await ctx.Db.ContractSigningSnapshots.CountAsync(s => s.ContractId == flow.ContractId));   // history kept, never mutated
        Assert.Single(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId && e.EventType == "CONTRACT_REJECTED_BY_MANAGER").ToListAsync());
        Assert.True((await ctx.InstallmentPayments().StartAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, "ONLINE", None)).Succeeded);
    }

    // ================================================================== clauses

    [Fact]
    public async Task New_contracts_state_the_V4_payment_clauses_without_internal_notes_and_older_drafts_are_corrected_at_finalization()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        var terms = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Terms!;
        AssertV4(terms);

        const string legacy = "ĐIỀU KHOẢN THANH TOÁN (PAYMENT_30_70_DRAFT_PENDING_LEGAL_REVIEW)\n"
            + "1. Tổng giá trị hợp đồng: 20,000,000 VND, thanh toán 2 đợt.\n"
            + "2. Đợt 1 (30%): 6,000,000 VND, thanh toán trước khi ký hợp đồng giấy. Khoản này là khoản thanh toán trước một phần giá trị hợp đồng; tính chất pháp lý (có hay không phải là đặt cọc theo Điều 328 BLDS 2015) theo kết luận của bộ phận pháp chế.\n"
            + "3. Đợt 2 (70%): 14,000,000 VND, thanh toán trong vòng 72 giờ kể từ thời điểm khách hàng nghiệm thu công trình trên hệ thống.\n"
            + "4. Hình thức: chuyển khoản qua mã QR PayOS hoặc tiền mặt có phiếu thu của SmartSolar. Nhân viên kỹ thuật không được nhận xác nhận thanh toán thay công ty.\n"
            + "ĐIỀU KIỆN NGHIỆM THU\n"
            + "5. Khách hàng nghiệm thu hoặc yêu cầu sửa chữa (kèm lý do) trên ứng dụng sau khi kỹ thuật viên báo hoàn thành; kỹ thuật viên không nghiệm thu thay khách hàng.\n"
            + "BẢO LƯU QUYỀN SỞ HỮU\n"
            + "6. Thiết bị thuộc quyền sở hữu của SmartSolar cho đến khi khách hàng thanh toán đủ hai đợt (bảo lưu quyền sở hữu theo Điều 331–332 BLDS 2015 — nội dung chờ pháp chế phê duyệt). Việc chậm thanh toán được xử lý theo thỏa thuận và quy định pháp luật; hệ thống không tự động thu hồi tài sản hay khấu trừ khoản đã thanh toán.";
        var modern = PaymentPlanCalculator.ModernizeLegacyClauses(legacy);
        AssertV4(modern);
        Assert.Contains("6,000,000 VND", modern);   // amounts kept exactly
        Assert.Equal(modern, PaymentPlanCalculator.ModernizeLegacyClauses(modern));   // idempotent
        Assert.Equal(terms, PaymentPlanCalculator.ModernizeLegacyClauses(terms));

        // An unsigned draft carrying the legacy wording is corrected when finalized; the signed content then states the V4 clauses.
        await ctx.Db.CustomerContracts.Where(c => c.Id == flow.ContractId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Terms, legacy));
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        AssertV4((await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Terms!);
    }

    private static void AssertV4(string terms)
    {
        Assert.Contains("CĂN CỨ PHÁP LÝ", terms);
        Assert.Contains("Bộ luật Dân sự số 91/2015/QH13", terms);
        Assert.Contains("ĐIỀU KHOẢN THANH TOÁN\n", terms.Replace("\r\n", "\n"));
        Assert.Contains("thanh toán sau khi khách hàng ký hợp đồng và đại diện có thẩm quyền của SmartSolar ký xác nhận trên hệ thống.", terms);
        Assert.Contains("Khoản thanh toán tiền mặt được nhân viên kỹ thuật được phân công xác nhận trên hệ thống SmartSolar", terms);
        Assert.Contains("vẫn được ghi nhận là thanh toán trễ hạn", terms);
        foreach (var obsolete in new[] { "PAYMENT_30_70", "pháp chế", "hợp đồng giấy", "phiếu thu", "không được nhận xác nhận thanh toán", "hoàn tiền", "thu hồi nợ" })
            Assert.DoesNotContain(obsolete, terms);
    }

    // ================================================================== PDF samples

    [Fact]
    public async Task Sample_PDFs_render_the_frozen_content_with_independent_replacement_without_it_and_for_a_legacy_contract()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        var admin = await ctx.Db.UserRoles.AsNoTracking().Where(r => r.Role.Code == SmartSolar.Modules.Identity.Constants.RoleCodes.Admin).Select(r => r.UserId).FirstAsync();
        var now = ctx.Clock.GetUtcNow();
        var covered = new DiagnosticFault { Id = Guid.NewGuid(), Code = "PNL-CELL-01", Name = "Hỏng cell pin do lỗi sản xuất", AppliesTo = FaultScopes.Panel, IsActive = true,
            CreatedByUserId = admin, CreatedAt = now, UpdatedAt = now, Revision = 1 };
        var excluded = new DiagnosticFault { Id = Guid.NewGuid(), Code = "PNL-IMPACT-01", Name = "Nứt kính do va đập", AppliesTo = FaultScopes.Panel, IsActive = true,
            CreatedByUserId = admin, CreatedAt = now, UpdatedAt = now, Revision = 1 };
        ctx.Db.DiagnosticFaults.AddRange(covered, excluded);
        foreach (var policy in await ctx.Db.WarrantyPolicies.Where(p => p.Category == WarrantyCategories.Manufacturer).ToListAsync())
        {
            policy.ReplacementTermsModel = ReplacementTermsModels.Independent;
            policy.ReplacementDurationMonths = 24;
            policy.ReplacementConditions = "Lỗi do nhà sản xuất được kỹ thuật viên xác nhận, có ảnh và số serial; được SmartSolar phê duyệt.";
            policy.ReplacementExclusions = "Thiết bị bị tác động vật lý, tự ý tháo lắp hoặc sửa chữa.";
            policy.Exclusions = "Thiên tai, sét đánh, sử dụng sai hướng dẫn.";
            policy.RequiredEvidence = "Ảnh thiết bị, ảnh tem serial, mô tả lỗi.";
            ctx.Db.WarrantyPolicyFaults.Add(new WarrantyPolicyFault { Id = Guid.NewGuid(), PolicyId = policy.Id, FaultId = covered.Id, Treatment = FaultTreatments.Covered, ReplacementEligible = true });
            ctx.Db.WarrantyPolicyFaults.Add(new WarrantyPolicyFault { Id = Guid.NewGuid(), PolicyId = policy.Id, FaultId = excluded.Id, Treatment = FaultTreatments.Excluded });
        }
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        await ContractSigningFlow.SignedAsync(ctx, flow.TechnicianId, flow.CustomerId, flow.Manager.Id, flow.ContractId);

        var model = await FinalModelAsync(ctx, flow.ContractId);
        var c = model.Content;
        // The signing content (what both parties signed) carries every customer-facing fact the PDF prints.
        Assert.Equal(ContractSigningFlow.SyntheticIdentityNumber, ContractCustomerIdentity.IdentityNumber(c.Supplement));
        AssertV4(c.Terms!);
        var panel = c.WarrantySchedule.First(w => w.Category == WarrantyCategories.Manufacturer);
        Assert.Equal((ReplacementTermsModels.Independent, 24), (panel.ReplacementTermsModel, panel.ReplacementDurationMonths!.Value));
        Assert.Equal("PNL-CELL-01", Assert.Single(panel.ReplacementEligibleFaults!).Code);
        Assert.Contains(c.PaymentObligations, o => o.DueText == "Sau khi khách hàng ký và đại diện có thẩm quyền của SmartSolar ký xác nhận hợp đồng");

        var renderer = new MigraDocContractPdfRenderer();
        var images = model.Signatures.ToDictionary(s => s.SignatureFileId, _ => SignatureImage);
        var withReplacement = renderer.Render(model, images);
        // Without free replacement: the same contract, the agreed replacement period absent (INDEPENDENT, no duration).
        var none = model with { Content = c with { WarrantySchedule = c.WarrantySchedule.Select(w => w.Category == WarrantyCategories.Manufacturer
            ? w with { ReplacementDurationMonths = null, ReplacementEligibleFaults = [], ReplacementConditions = null, ReplacementExclusions = null } : w).ToList() } };
        var withoutReplacement = renderer.Render(none, images);
        // Historical content (before 2026-12-13): legacy clauses, legacy remedy-scope warranty, identity under an older key — rendered as signed, never rewritten.
        var legacyTerms = "ĐIỀU KHOẢN THANH TOÁN (PAYMENT_30_70_DRAFT_PENDING_LEGAL_REVIEW)\n1. Tổng giá trị hợp đồng: thanh toán 2 đợt.\n"
            + "2. Đợt 1 (30%): thanh toán trước khi ký hợp đồng giấy.\n4. Hình thức: chuyển khoản qua mã QR PayOS hoặc tiền mặt có phiếu thu của SmartSolar.";
        var legacy = model with { Content = c with { Terms = legacyTerms, Supplement = JsonSerializer.SerializeToElement(new { citizenId = "079088001234", siteAccess = "Cổng sau" }),
            PaymentObligations = c.PaymentObligations.Select(o => o with { DueRule = null, DueText = null }).ToList(),
            WarrantySchedule = c.WarrantySchedule.Select(w => w.Category == WarrantyCategories.Manufacturer
                ? w with { ReplacementTermsModel = ReplacementTermsModels.LegacyRemedyScope, ReplacementDurationMonths = null, ReplacementEligibleFaults = [] } : w).ToList() } };
        var legacyPdf = renderer.Render(legacy, images);

        foreach (var pdf in new[] { withReplacement, withoutReplacement, legacyPdf })
        {
            Assert.True(pdf.Length > 10_000);
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
        }
        if (Environment.GetEnvironmentVariable("SMARTSOLAR_PDF_SAMPLES_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, "1-v4-independent-free-replacement.pdf"), withReplacement);
            await File.WriteAllBytesAsync(Path.Combine(dir, "2-v4-no-free-replacement.pdf"), withoutReplacement);
            await File.WriteAllBytesAsync(Path.Combine(dir, "3-historical-legacy-contract.pdf"), legacyPdf);
            await File.WriteAllTextAsync(Path.Combine(dir, "1-signing-content.json"), SigningContentSerializer.Serialize(c));
        }
    }

    private static async Task<FinalContractModel> FinalModelAsync(InstallationWorkflowTestContext ctx, Guid contractId)
    {
        var document = await ctx.Db.ContractFinalDocuments.AsNoTracking().SingleAsync(d => d.ContractId == contractId);
        var package = JsonSerializer.Deserialize<FinalDocumentPackage>(document.PackageJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        return new FinalContractModel(SigningContentSerializer.Deserialize(package.SnapshotJson), package.SnapshotSha256, package.Signatures, package.FinalizedAtLocal);
    }
}
