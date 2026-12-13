using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Infrastructure.Documents;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Warranty;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Contract refinement (2026-12-13): customer identity (account name + 12-digit personal identification number) required at finalization and frozen at the
/// customer's signature; V4 payment clauses without internal notes; warranty and free replacement terms in the frozen content and the generated PDF (three
/// synthetic contracts, written to SMARTSOLAR_PDF_SAMPLES_DIR when set). The Manager's countersignature and rejection rules are ContractSignBeforeDepositTests
/// SIGN02 / SIGN03.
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

    /// <summary>
    /// N/A/B of the one hand-typed identity particular: 12 digits (B: 11 and 13 refused), digits only, leading zeros kept as text, spaces removed; a name is
    /// never accepted from the technician. A refused supplement changes nothing; the number never appears in the audit details.
    /// </summary>
    [Theory]
    [InlineData("identityNumber", "001099012346", "001099012346")]      // N/B: exactly 12 digits, leading zeros kept
    [InlineData("citizenId", "001 099 012 346", "001099012346")]        // N: an older key with spaces → canonical identityNumber
    [InlineData("identityNumber", "00109901234", null)]                 // B: 11 digits
    [InlineData("identityNumber", "0010990123456", null)]               // B: 13 digits
    [InlineData("identityNumber", "0010990123AB", null)]                // A: not only digits
    [InlineData("identityNumber", "   ", null)]                         // A: whitespace only
    [InlineData("customerFullName", "Tên khác", null)]                  // A: a replacement name
    public async Task The_identity_number_is_exactly_12_digits_kept_as_text_and_the_name_never_comes_from_the_technician(string key, string value, string? stored)
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        var before = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).SupplementJson;

        var result = await ctx.ContractReviews().SupplementAsync(flow.TechnicianId, flow.ContractId, await RevisionAsync(ctx, flow.ContractId),
            JsonSerializer.SerializeToElement(new Dictionary<string, string> { [key] = value }), None);

        var after = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).SupplementJson;
        if (stored is null)
        {
            Assert.Equal("VALIDATION_FAILED", result.ErrorCode);
            Assert.Contains("supplement", JsonSerializer.Serialize(result.Details));
            Assert.Equal(before, after);   // nothing changed
            return;
        }
        Assert.True(result.Succeeded, result.ErrorCode + " " + result.Message);
        Assert.Equal(stored, JsonDocument.Parse(after!).RootElement.GetProperty("identityNumber").GetString());
        Assert.DoesNotContain(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId).Select(e => e.Detail).ToListAsync(),
            d => d != null && d.Contains(stored));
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
        Assert.Matches(@"Đợt 2 – 70% còn lại: [\d.,]+ VND, thanh toán sau khi khách hàng nghiệm thu công trình\.\r?\n", terms);
        foreach (var obsolete in new[] { "PAYMENT_30_70", "pháp chế", "hợp đồng giấy", "phiếu thu", "không được nhận xác nhận thanh toán", "hoàn tiền", "thu hồi nợ",
                     "giờ kể từ", "trễ hạn" })
            Assert.DoesNotContain(obsolete, terms);
    }

    // ================================================================== PDF samples

    [Fact]
    public async Task Sample_PDFs_render_the_frozen_content_with_independent_replacement_without_it_and_for_a_legacy_contract()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        var admin = await ctx.Db.UserRoles.AsNoTracking().Where(r => r.Role.Code == SmartSolar.Modules.Identity.Constants.RoleCodes.Admin).Select(r => r.UserId).FirstAsync();
        // The owner's TEST replacement terms, set up exactly as an Admin and a Manager do it (no direct row edits): faults registered, a NEW version of every
        // active manufacturer policy (same warranty terms) with a 2-month replacement period and only the named faults replacement-eligible, then activated.
        var data = new SmartSolar.Infrastructure.Persistence.Warranty.WarrantyUnitOfWork(ctx.Db);
        var catalog = new WarrantyCatalogHandlers(data, new SmartSolar.Modules.Scheduling.Domain.WorkingCalendar(new SmartSolar.Modules.Scheduling.Options.SchedulingOptions()), ctx.Clock);
        var eligible = new Dictionary<string, string[]>
        {
            [FaultScopes.Panel] = ["PANEL_CELL_HOTSPOT"], [FaultScopes.Inverter] = ["INVERTER_HARDWARE_ALARM", "INVERTER_NO_OUTPUT"], [FaultScopes.Battery] = ["BATTERY_BMS_FAULT"],
        };
        var names = new Dictionary<string, string>
        {
            ["PANEL_CELL_HOTSPOT"] = "Điểm nóng trên cell pin", ["INVERTER_HARDWARE_ALARM"] = "Biến tần báo lỗi phần cứng", ["INVERTER_NO_OUTPUT"] = "Biến tần không phát điện",
            ["BATTERY_BMS_FAULT"] = "Lỗi hệ thống quản lý pin (BMS)",
        };
        foreach (var (scope, codes) in eligible)
            foreach (var code in codes.Append($"{scope}_CONNECTOR_WEAR").Append($"{scope}_PHYSICAL_IMPACT"))
                Assert.True((await catalog.CreateFaultAsync(admin, new FaultInput(code, names.GetValueOrDefault(code, code.EndsWith("_IMPACT") ? "Hư hỏng do va đập" : "Đầu nối xuống cấp"),
                    null, [scope], null, true, null), CancellationToken.None)).Succeeded);
        var manufacturer = await ctx.Db.WarrantyPolicies.AsNoTracking().Where(p => p.Category == WarrantyCategories.Manufacturer && p.Status == WarrantyPolicyStatuses.Active).ToListAsync();
        foreach (var active in manufacturer)
        {
            var scope = WarrantyCatalogHandlers.AssetScopeOf(await data.GetProductTypeAsync(active.ProductId!.Value, CancellationToken.None))!;
            var faults = eligible[scope].Select(code => new PolicyFaultInput(code, FaultTreatments.Covered, true))
                .Append(new PolicyFaultInput($"{scope}_CONNECTOR_WEAR", FaultTreatments.Covered, false))   // covered, repaired, never replaced for free
                .Append(new PolicyFaultInput($"{scope}_PHYSICAL_IMPACT", FaultTreatments.Excluded)).ToList();
            var created = await catalog.CreatePolicyAsync(admin, new PolicyInput(active.Category, active.ProductId, active.Provider, active.ProviderName, active.DurationMonths,
                active.StartRule, active.Conditions, "Thiên tai, sét đánh, sử dụng sai hướng dẫn.", "Ảnh thiết bị, ảnh tem serial, mô tả lỗi.", active.RemedyScope.Split(','),
                "Chính sách bảo hành của nhà sản xuất (TEST)", faults, null, 2,
                "Lỗi sản xuất được xác nhận; số serial hợp lệ; có đủ bằng chứng; đáp ứng điều kiện đổi mới.",
                "Tác động vật lý; thiên tai; ngập nước; sét đánh; tự ý sửa chữa."), CancellationToken.None);
            Assert.True(created.Succeeded, created.Message);
            Assert.Equal((active.Version + 1, WarrantyPolicyStatuses.Draft), (created.Value!.Version, created.Value.Status));
            Assert.True((await catalog.ActivatePolicyAsync(flow.Manager.Id, created.Value.PolicyId, created.Value.Revision, CancellationToken.None)).Succeeded);
        }
        ctx.Db.ChangeTracker.Clear();
        await ContractSigningFlow.SignedAsync(ctx, flow.TechnicianId, flow.CustomerId, flow.Manager.Id, flow.ContractId);

        var model = await FinalModelAsync(ctx, flow.ContractId);
        var c = model.Content;
        // The signing content (what both parties signed) carries every customer-facing fact the PDF prints.
        Assert.Equal(ContractSigningFlow.SyntheticIdentityNumber, ContractCustomerIdentity.IdentityNumber(c.Supplement));
        AssertV4(c.Terms!);
        var panel = c.WarrantySchedule.First(w => w.Category == WarrantyCategories.Manufacturer);
        // The snapshot carries the new version: manufacturer duration kept, 2-month replacement, only the named faults eligible; the workmanship line has none.
        Assert.Equal((ReplacementTermsModels.Independent, 2, 120), (panel.ReplacementTermsModel, panel.ReplacementDurationMonths!.Value, panel.DurationMonths!.Value));
        Assert.Equal("PANEL_CELL_HOTSPOT", Assert.Single(panel.ReplacementEligibleFaults!).Code);
        Assert.Contains(panel.CoveredFaults, f => f.Code == "PANEL_CONNECTOR_WEAR");
        Assert.All(c.WarrantySchedule.Where(w => w.Category == WarrantyCategories.Manufacturer), w => Assert.Equal(2, w.ReplacementDurationMonths));
        Assert.Null(c.WarrantySchedule.Single(w => w.Category == WarrantyCategories.InstallationWorkmanship).ReplacementDurationMonths);
        Assert.Equal("02 tháng kể từ ngày nghiệm thu công trình", ContractPresentation.PeriodFrom(panel.ReplacementDurationMonths!.Value, panel.StartRule));
        Assert.Contains(c.PaymentObligations, o => o.DueText == "Sau khi khách hàng nghiệm thu công trình");
        // The authorized signatory's English title is shown in Vietnamese to the customer (display only).
        Assert.Equal("Quản lý kỹ thuật", ContractPresentation.SignatoryTitle(" technical  manager "));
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
