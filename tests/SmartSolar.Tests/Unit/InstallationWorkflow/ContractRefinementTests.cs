using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Infrastructure.Documents;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Quotations;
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
    public async Task New_contracts_state_the_formal_contract_text_and_older_unsigned_drafts_are_upgraded_at_finalization()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        var terms = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Terms!;
        AssertCurrentTemplate(terms);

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
        AssertModernizedLegacy(modern);
        Assert.Contains("6,000,000 VND", modern);   // amounts kept exactly
        Assert.Equal(modern, PaymentPlanCalculator.ModernizeLegacyClauses(modern));   // idempotent
        Assert.Equal(terms, PaymentPlanCalculator.ModernizeLegacyClauses(terms));

        // An UNSIGNED draft carrying an earlier template is upgraded to the formal contract text when finalized (before its content is hashed and signed),
        // with the amounts of its own installments; the event is audited.
        await ctx.Db.CustomerContracts.Where(c => c.Id == flow.ContractId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Terms, legacy));
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        var upgraded = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        AssertCurrentTemplate(upgraded.Terms!);
        var installments = await ctx.Db.ContractInstallments.AsNoTracking().Where(i => i.ContractId == flow.ContractId).OrderBy(i => i.Sequence).ToListAsync();
        Assert.Contains($"sau khi hai bên hoàn tất ký kết. Số tiền: {installments[0].Amount.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"))} VNĐ.",
            upgraded.Terms);
        Assert.Equal(ContractHandlers.CanonicalHash(upgraded), upgraded.CanonicalHash);
        Assert.Single(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId && e.EventType == "CONTRACT_TEMPLATE_UPGRADED").ToListAsync());
    }

    /// <summary>The formal Vietnamese contract text of the current template (2026-12-14): articles 1–10, both parties' rights and obligations, exact 30/70 wording.</summary>
    internal static void AssertCurrentTemplate(string terms)
    {
        Assert.True(ContractTemplate.IsCurrent(terms));
        foreach (var (number, title) in ContractTemplate.ArticleTitles) Assert.Contains($"ĐIỀU {number}. {title}\n", terms.Replace("\r\n", "\n"));
        Assert.Contains("Bộ luật Dân sự số 91/2015/QH13", terms);
        foreach (var clause in new[] { "7.1. Cung cấp thiết bị đúng chủng loại, nhà sản xuất, mẫu thiết bị, số lượng và thông số kỹ thuật đã thỏa thuận.",
                     "7.6. Thực hiện nghĩa vụ bảo hành, sửa chữa và đổi mới thiết bị theo chính sách đã thỏa thuận.", "7.7. Có quyền yêu cầu Bên B thanh toán đầy đủ theo tiến độ hợp đồng.",
                     "8.3. Thanh toán đầy đủ theo giá trị và tiến độ quy định tại Điều 4.", "8.7. Có quyền yêu cầu giải thích và xử lý các sai lệch so với phạm vi hợp đồng.",
                     "2.2. Sản lượng điện nêu tại Điều này là số liệu ước tính", ApprovedPaymentBreach, ApprovedDisputeResolution })
            Assert.Contains(clause, terms);
        // Article 10 is exactly the approved wording and nothing else.
        Assert.EndsWith($"ĐIỀU 10. HIỆU LỰC HỢP ĐỒNG\n{ApprovedEffectiveness}", terms.Replace("\r\n", "\n"));
        // The approved 30/70 wording: no hour count in the contract (the 72-hour balance deadline stays an operational backend rule).
        Assert.Matches(@"\n– Đợt 1: Bên B thanh toán 30% giá trị hợp đồng sau khi hai bên hoàn tất ký kết\. Số tiền: [\d.]+ VNĐ\.\n", terms);
        Assert.Matches(@"\n– Đợt 2: Bên B thanh toán 70% giá trị hợp đồng còn lại sau khi xác nhận nghiệm thu hệ thống\. Số tiền: [\d.]+ VNĐ\.\n", terms);
        foreach (var obsolete in new[] { "PAYMENT_30_70", "pháp chế", "hợp đồng giấy", "phiếu thu", "hoàn tiền", "thu hồi nợ", "tiền phạt", "lãi suất", "phê duyệt", " VND",
                     "72 giờ", " giờ kể từ", "đặt cọc", "phạt vi phạm", "bồi thường" })
            Assert.DoesNotContain(obsolete, terms);
    }

    // The owner-approved wording (2026-12-14), spelled out here so a change to the template cannot silently change what is asserted.
    private const string ApprovedPaymentBreach = "8.8. Trường hợp Bên B không thực hiện đầy đủ nghĩa vụ thanh toán sau khi xác nhận nghiệm thu, Bên B phải chịu trách nhiệm đối với "
        + "việc vi phạm nghĩa vụ thanh toán theo hợp đồng và quy định pháp luật hiện hành.";
    private const string ApprovedDisputeResolution = "9.2. Mọi tranh chấp phát sinh trong quá trình thực hiện hợp đồng được ưu tiên giải quyết thông qua thương lượng giữa hai bên. "
        + "Trường hợp không đạt được thỏa thuận, tranh chấp được giải quyết theo quy định pháp luật Việt Nam hiện hành.";
    private const string ApprovedEffectiveness = "Hợp đồng có hiệu lực kể từ thời điểm hai bên hoàn tất việc ký kết. Hai bên có trách nhiệm thực hiện đầy đủ các quyền và nghĩa vụ "
        + "đã thỏa thuận. Các nghĩa vụ bảo hành và nghĩa vụ khác còn hiệu lực tiếp tục được thực hiện theo nội dung hợp đồng và quy định pháp luật hiện hành.";

    /// <summary>The 30/70 payment obligations of current-template content: contract timing without an hour count, the operational rule codes unchanged.</summary>
    private static void AssertCurrentPaymentObligations(ContractSigningContent c)
    {
        Assert.Equal(new[] { ("DEPOSIT", PaymentDueRules.AfterBothSignatures, "Sau khi hai bên hoàn tất ký kết hợp đồng"),
                ("BALANCE", PaymentDueRules.WithinHoursAfterAcceptance, "Sau khi Bên B xác nhận nghiệm thu hệ thống") },
            c.PaymentObligations.Select(o => (o.Kind, o.DueRule, o.DueText)));
    }

    /// <summary>The earlier (2026-12-13) payment clause wording, still produced by <see cref="PaymentPlanCalculator.ModernizeLegacyClauses"/> for old texts.</summary>
    private static void AssertModernizedLegacy(string terms)
    {
        Assert.Contains("CĂN CỨ PHÁP LÝ", terms);
        Assert.Contains("ĐIỀU KHOẢN THANH TOÁN\n", terms.Replace("\r\n", "\n"));
        Assert.Contains("thanh toán sau khi khách hàng ký hợp đồng và đại diện có thẩm quyền của SmartSolar ký xác nhận trên hệ thống.", terms);
        Assert.Matches(@"Đợt 2 – 70% còn lại: [\d.,]+ VND, thanh toán sau khi khách hàng nghiệm thu công trình\.\r?\n", terms);
        foreach (var obsolete in new[] { "PAYMENT_30_70", "pháp chế", "hợp đồng giấy", "phiếu thu", "không được nhận xác nhận thanh toán", "giờ kể từ", "trễ hạn" })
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
        AssertCurrentTemplate(c.Terms!);
        var panel = c.WarrantySchedule.First(w => w.Category == WarrantyCategories.Manufacturer);
        // The snapshot carries the new version: manufacturer duration kept, 2-month replacement, only the named faults eligible; the workmanship line has none.
        Assert.Equal((ReplacementTermsModels.Independent, 2, 120), (panel.ReplacementTermsModel, panel.ReplacementDurationMonths!.Value, panel.DurationMonths!.Value));
        Assert.Equal("PANEL_CELL_HOTSPOT", Assert.Single(panel.ReplacementEligibleFaults!).Code);
        Assert.Contains(panel.CoveredFaults, f => f.Code == "PANEL_CONNECTOR_WEAR");
        Assert.All(c.WarrantySchedule.Where(w => w.Category == WarrantyCategories.Manufacturer), w => Assert.Equal(2, w.ReplacementDurationMonths));
        Assert.Null(c.WarrantySchedule.Single(w => w.Category == WarrantyCategories.InstallationWorkmanship).ReplacementDurationMonths);
        Assert.Equal("02 tháng kể từ ngày nghiệm thu công trình", ContractPresentation.PeriodFrom(panel.ReplacementDurationMonths!.Value, panel.StartRule));
        AssertCurrentPaymentObligations(c);
        // The authorized signatory's English title is shown in Vietnamese to the customer (display only).
        Assert.Equal("Quản lý kỹ thuật", ContractPresentation.SignatoryTitle(" technical  manager "));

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
        // Historical content keeps its own structure and its signed clauses verbatim; nothing of the current template is added to it.
        var legacyText = DocumentText(MigraDocContractPdfRenderer.Compose(legacy, images));
        Assert.Contains("6. Điều khoản hợp đồng", legacyText);
        foreach (var line in legacyTerms.Split('\n')) Assert.Contains(line, legacyText);
        Assert.DoesNotContain("QUYỀN VÀ NGHĨA VỤ", legacyText);
        Assert.Contains(ContractPresentation.LegacyPaymentTiming, legacyText);
        if (Environment.GetEnvironmentVariable("SMARTSOLAR_PDF_SAMPLES_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, "1-v4-independent-free-replacement.pdf"), withReplacement);
            await File.WriteAllBytesAsync(Path.Combine(dir, "2-v4-no-free-replacement.pdf"), withoutReplacement);
            await File.WriteAllBytesAsync(Path.Combine(dir, "4-historical-legacy-contract.pdf"), legacyPdf);
            await File.WriteAllTextAsync(Path.Combine(dir, "1-signing-content.json"), SigningContentSerializer.Serialize(c));
        }
        foreach (var pdf in new[] { withReplacement, withoutReplacement, legacyPdf }) AssertEmbeddedTinos(pdf);
    }

    // ================================================================== formal Vietnamese contract document (2026-12-14)

    /// <summary>Every text of a MigraDoc document in reading order (paragraphs and table cells), one line per paragraph.</summary>
    private static string DocumentText(MigraDoc.DocumentObjectModel.Document document)
    {
        var text = new System.Text.StringBuilder();
        void Collect(MigraDoc.DocumentObjectModel.DocumentObject? o)
        {
            switch (o)
            {
                case MigraDoc.DocumentObjectModel.Text t: text.Append(t.Content); break;
                case MigraDoc.DocumentObjectModel.Character ch:
                    text.Append(ch.SymbolName == MigraDoc.DocumentObjectModel.SymbolName.LineBreak ? '\n' : ' ', Math.Max(1, ch.Count)); break;
                case MigraDoc.DocumentObjectModel.FormattedText f: foreach (var e in f.Elements) Collect(e); break;
                case MigraDoc.DocumentObjectModel.Paragraph p: foreach (var e in p.Elements) Collect(e); text.Append('\n'); break;
                case MigraDoc.DocumentObjectModel.Tables.Table table:
                    foreach (var row in table.Rows.Cast<MigraDoc.DocumentObjectModel.Tables.Row>())
                        for (var i = 0; i < table.Columns.Count; i++) foreach (var e in row.Cells[i].Elements) Collect(e);
                    break;
            }
        }
        foreach (var section in document.Sections.Cast<MigraDoc.DocumentObjectModel.Section>()) foreach (var e in section.Elements) Collect(e);
        return text.ToString();
    }

    /// <summary>The genuine Tinos faces are embedded (font programs, subset prefix) and nothing else: no host font, no other family.</summary>
    private static void AssertEmbeddedTinos(byte[] pdf)
    {
        var raw = System.Text.Encoding.Latin1.GetString(pdf);
        // PDFsharp names the subsets "XXXXXX+Tinos#20Regular" / "XXXXXX+Tinos,Bold" (,Italic / ,BoldItalic when used).
        Assert.Matches(@"/BaseFont\s*/[A-Z]{6}\+Tinos#20Regular", raw);
        Assert.Matches(@"/BaseFont\s*/[A-Z]{6}\+Tinos,Bold\b", raw);
        Assert.Contains("/FontFile2", raw);
        Assert.DoesNotMatch(@"/BaseFont\s*/(?![A-Z]{6}\+Tinos)", raw);
    }

    [Fact]
    public async Task The_signed_document_is_a_formal_Vietnamese_contract_stating_both_parties_obligations_exactly_as_signed()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        await ContractSigningFlow.SignedAsync(ctx, flow.TechnicianId, flow.CustomerId, flow.Manager.Id, flow.ContractId);
        var model = await FinalModelAsync(ctx, flow.ContractId);
        var c = model.Content;
        var images = model.Signatures.ToDictionary(x => x.SignatureFileId, _ => SignatureImage);

        var document = MigraDocContractPdfRenderer.Compose(model, images);
        var text = DocumentText(document);

        // Structure: national motto, title, parties, articles 1–10 in order, both signature columns.
        string[] order = ["CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", "Độc lập – Tự do – Hạnh phúc", "HỢP ĐỒNG CUNG CẤP VÀ LẮP ĐẶT HỆ THỐNG ĐIỆN MẶT TRỜI",
            $"Số hợp đồng: {c.ContractNumber}", "THÔNG TIN CÁC BÊN", "BÊN A – BÊN CUNG CẤP VÀ LẮP ĐẶT", "BÊN B – KHÁCH HÀNG",
            .. ContractTemplate.ArticleTitles.Select(a => $"ĐIỀU {a.Key}. {a.Value}"), "CHỮ KÝ CỦA CÁC BÊN", "ĐẠI DIỆN BÊN A"];
        var at = 0;
        foreach (var part in order)
        {
            var found = text.IndexOf(part, at, StringComparison.Ordinal);
            Assert.True(found >= 0, $"'{part}' missing or out of order");
            at = found + part.Length;
        }
        // Agreement between the signing content and the document: every signed clause line is printed verbatim.
        foreach (var line in c.Terms!.Split('\n').Where(l => l.Length > 0 && !l.StartsWith("ĐIỀU ", StringComparison.Ordinal) && l != "CĂN CỨ PHÁP LÝ"))
            Assert.Contains(line, text);
        // Exact 30/70 obligations (amounts and timing from the frozen content) and real party data (never invented).
        var vi = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");
        foreach (var o in c.PaymentObligations)
        {
            Assert.Contains($"{o.Amount.ToString("N0", vi)} VNĐ", text);
            Assert.Contains(o.DueText!, text);
        }
        AssertCurrentPaymentObligations(c);
        Assert.Contains("Thanh toán 30% giá trị hợp đồng", text);
        Assert.Contains("Thanh toán 70% giá trị hợp đồng còn lại", text);
        foreach (var hours in new[] { "72 giờ", " giờ kể từ", "Đặt cọc", "đặt cọc" }) Assert.DoesNotContain(hours, text);
        Assert.Contains(c.Company.LegalName, text);
        Assert.Contains(ContractSigningFlow.SyntheticIdentityNumber, text);
        var company = model.Signatures.Single(x => x.Party == "COMPANY");
        Assert.Contains(company.SignerName, text);
        Assert.Contains(model.Signatures.Single(x => x.Party == "CUSTOMER").SignerName, text);
        // Formal Vietnamese only: no raw codes, English labels or the approval wording of the earlier template.
        foreach (var raw in new[] { "MANUFACTURER", "INSTALLATION_WORKMANSHIP", "INSTALLATION_ACCEPTANCE", "DEPOSIT", "BALANCE", "INDEPENDENT", " VND", "Model ",
                     "model ", "Serial", "được SmartSolar phê duyệt", "(chưa ký)" })
            Assert.DoesNotContain(raw, text);
        Assert.Contains("mẫu thiết bị", text);
        // Typography: Tinos throughout, 12 pt body; the two signature columns are one block that is never split.
        var normal = document.Styles["Normal"]!;
        Assert.Equal(("Tinos", 12.0), (normal.Font.Name, normal.Font.Size.Point));
        var signatures = document.Sections[0].Elements.OfType<MigraDoc.DocumentObjectModel.Tables.Table>().Last();
        Assert.Equal((2, 2, 1), (signatures.Columns.Count, signatures.Rows.Count, signatures.Rows[0].KeepWith));
        Assert.All(new[] { 0, 1 }, i => Assert.Contains(signatures.Rows[1].Cells[i].Elements.OfType<MigraDoc.DocumentObjectModel.Paragraph>(),
            p => p.Elements.OfType<MigraDoc.DocumentObjectModel.Shapes.Image>().Any()));
        AssertEmbeddedTinos(new MigraDocContractPdfRenderer().Render(model, images));
    }

    [Fact]
    public async Task Missing_optional_fields_are_never_invented_and_long_lists_continue_with_repeated_headers()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        await ContractSigningFlow.SignedAsync(ctx, flow.TechnicianId, flow.CustomerId, flow.Manager.Id, flow.ContractId);
        var model = await FinalModelAsync(ctx, flow.ContractId);
        var c = model.Content;
        var images = model.Signatures.ToDictionary(x => x.SignatureFileId, _ => SignatureImage);
        // No company tax code / phone / email, no customer phone / email / identity, no survey, configuration, estimate or references; 60 price lines and long
        // warranty conditions.
        var lines = Enumerable.Range(1, 60).Select(i => new { lineNumber = i, name = $"Tấm pin năng lượng mặt trời loại {i}", brand = "Jinko", model = "Tiger Neo",
            unit = "PANEL", quantity = 1, unitPrice = 1_000_000, lineTotal = 1_000_000 }).ToArray();
        var sparse = model with { Content = c with
        {
            Company = new CompanyIdentity { LegalName = c.Company.LegalName, Address = c.Company.Address }, Supplement = null, References = null, TechnicalSurvey = null,
            Configuration = null, EstimatedProduction = null, Customer = JsonSerializer.SerializeToElement(new { customerName = "Nguyễn Văn B" }),
            Pricing = JsonSerializer.SerializeToElement(new { lines, subtotal = 60_000_000, totalAmount = 60_000_000 }),
            WarrantySchedule = c.WarrantySchedule.Select(w => w with { Conditions = string.Join(" ", Enumerable.Repeat("Điều kiện bảo hành chi tiết của nhà sản xuất.", 40)) }).ToList(),
        } };

        var document = MigraDocContractPdfRenderer.Compose(sparse, images);
        var text = DocumentText(document);
        foreach (var absent in new[] { "Mã số thuế", "Điện thoại", "Số định danh cá nhân", "Số điện thoại", "Email", "Lập theo báo giá" })
            Assert.DoesNotContain(absent, text);
        Assert.Contains("Không có dữ liệu trong nội dung đã ký", text);
        Assert.Contains("Tấm pin năng lượng mặt trời loại 60 (Jinko Tiger Neo)", text);
        var priceTable = document.Sections[0].Elements.OfType<MigraDoc.DocumentObjectModel.Tables.Table>().First(t => t.Columns.Count == 6);
        Assert.True(priceTable.Rows[0].HeadingFormat);   // repeated on every page the table continues on
        Assert.Equal(61, priceTable.Rows.Count);
        var pdf = new MigraDocContractPdfRenderer().Render(sparse, images);
        Assert.True(System.Text.RegularExpressions.Regex.Matches(System.Text.Encoding.Latin1.GetString(pdf), @"/Type\s*/Page\b").Count >= 4);
        AssertEmbeddedTinos(pdf);
    }

    [Fact]
    public async Task Sample_PDF_of_a_contract_with_a_disaster_protection_package()
    {
        var (w, flow) = await SmartSolar.Tests.Unit.InstallationWorkflow.PerPanelServicePackageTests.AgreedBundleAsync();
        await using var _ = w.After;
        var ctx = w.Ctx;
        await ContractSigningFlow.SignedAsync(ctx, flow.TechnicianId, flow.CustomerId, flow.Manager.Id, flow.ContractId);
        var model = await FinalModelAsync(ctx, flow.ContractId);
        AssertCurrentTemplate(model.Content.Terms!);
        var text = DocumentText(MigraDocContractPdfRenderer.Compose(model, model.Signatures.ToDictionary(x => x.SignatureFileId, _ => SignatureImage)));
        // One authoritative total (2026-12-19): clause 3.2 states it once, including the package; 3.3 lists the package without the installation subtotal.
        Assert.Contains("3.2. Tổng giá trị hợp đồng là 57.000.000 VNĐ, đã bao gồm chiết khấu và thuế (nếu có) và các gói dịch vụ kèm theo tại khoản 3.3.", text);
        Assert.Contains("3.3. Gói dịch vụ kèm theo (tính theo tấm pin):", text);
        Assert.Contains("– Gói bảo vệ thiên tai \"", text);
        Assert.Contains(DisasterProtectionDisclosure.Text, text);   // the replacement exclusion stays in clause 3.4
        Assert.DoesNotContain("giá trị cung cấp và lắp đặt", text);
        Assert.DoesNotContain("Giá trị cung cấp và lắp đặt", text);
        Assert.DoesNotContain("50.000.000", model.Content.Terms!);
        // The price summary: the package total, then the contract total (installation + package); no separate supply-and-installation row.
        var rows = TotalRows(model);
        Assert.Equal([("Gói dịch vụ kèm theo", "7.000.000 VNĐ"), ("TỔNG GIÁ TRỊ HỢP ĐỒNG", "57.000.000 VNĐ")], rows.TakeLast(2));
        Assert.DoesNotContain(rows, r => r.Label == "Giá trị cung cấp và lắp đặt");
        Assert.Equal((50_000_000m, 7_000_000m, 57_000_000m), (model.Content.InstallationTotal!.Value, model.Content.ServicePackagesTotal!.Value, model.Content.TotalAmount));
        Assert.Equal(57_000_000m, model.Content.PaymentObligations.Sum(o => o.Amount));
        var pdf = new MigraDocContractPdfRenderer().Render(model, model.Signatures.ToDictionary(x => x.SignatureFileId, _ => SignatureImage));
        if (Environment.GetEnvironmentVariable("SMARTSOLAR_PDF_SAMPLES_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, "3-v4-disaster-protection-package.pdf"), pdf);
        }
        AssertEmbeddedTinos(pdf);
    }

    // ================================================================== one contract total (2026-12-19)

    [Fact]
    public async Task A_contract_without_packages_prints_one_contract_total_that_its_preview_signing_content_and_30_70_obligations_agree_with()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        await ContractSigningFlow.SignedAsync(ctx, flow.TechnicianId, flow.CustomerId, flow.Manager.Id, flow.ContractId);
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(x => x.Id == flow.ContractId);
        var model = await FinalModelAsync(ctx, flow.ContractId);
        var c = model.Content;
        var total = $"{contract.TotalAmount.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"))} VNĐ";

        // The text the customer previews (the contract's terms) is the signed text the PDF prints: one total in 3.2, no subtotal, no package clause.
        Assert.Equal(contract.Terms, c.Terms);
        Assert.True(ContractTemplate.HasConsolidatedPricing(c.Terms));
        Assert.Contains($"\n3.2. Tổng giá trị hợp đồng là {total}, đã bao gồm chiết khấu và thuế (nếu có).\n", c.Terms);
        Assert.DoesNotContain("3.3.", c.Terms);
        Assert.DoesNotContain("giá trị cung cấp và lắp đặt", c.Terms);
        // Amounts unchanged: the signed total is the contract total, split 30/70 into the two obligations.
        Assert.Equal(contract.TotalAmount, c.TotalAmount);
        Assert.Equal(["DEPOSIT", "BALANCE"], c.PaymentObligations.Select(o => o.Kind));
        Assert.Equal(contract.TotalAmount, c.PaymentObligations.Sum(o => o.Amount));
        Assert.Equal(PaymentPlanCalculator.Split(contract.TotalAmount)!.Deposit, c.PaymentObligations[0].Amount);

        // The price summary: subtotal, discount and tax as before, then ONE authoritative total (the supply-and-installation row equalled it).
        var rows = TotalRows(model);
        Assert.Equal(("TỔNG GIÁ TRỊ HỢP ĐỒNG", total), rows[^1]);
        Assert.Single(rows, r => r.Label == "TỔNG GIÁ TRỊ HỢP ĐỒNG");
        Assert.DoesNotContain(rows, r => r.Label is "Giá trị cung cấp và lắp đặt" or "Gói dịch vụ kèm theo");
        Assert.Contains(rows, r => r.Label == "Tạm tính");
        var text = DocumentText(MigraDocContractPdfRenderer.Compose(model, model.Signatures.ToDictionary(x => x.SignatureFileId, _ => SignatureImage)));
        Assert.DoesNotContain("Giá trị cung cấp và lắp đặt", text);
        // Every equipment line keeps its quantity, unit price and amount.
        foreach (var line in c.Pricing.GetProperty("lines").EnumerateArray())
            Assert.Contains(line.GetProperty("name").GetString()!, text);
        var lines = MigraDocContractPdfRenderer.Compose(model, model.Signatures.ToDictionary(x => x.SignatureFileId, _ => SignatureImage)).Sections[0].Elements.OfType<MigraDoc.DocumentObjectModel.Tables.Table>()
            .First(t => t.Columns.Count == 6);
        Assert.Equal(c.Pricing.GetProperty("lines").GetArrayLength() + 1, lines.Rows.Count);
    }

    [Fact]
    public async Task Documents_signed_with_the_earlier_pricing_clauses_keep_their_layout_and_a_generated_PDF_is_never_rendered_again()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        await ContractSigningFlow.SignedAsync(ctx, flow.TechnicianId, flow.CustomerId, flow.Manager.Id, flow.ContractId);
        var model = await FinalModelAsync(ctx, flow.ContractId);
        var c = model.Content;
        var installation = $"{c.Pricing.GetProperty("totalAmount").GetDecimal().ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"))} VNĐ";

        // Text signed with the 2026-12-14 pricing clauses ("3.2. Tổng giá trị hợp đồng: …") prints the price table it was signed with.
        var consolidated = c.Terms!.Split('\n').Single(l => l.StartsWith(ContractTemplate.ConsolidatedTotalClause, StringComparison.Ordinal));
        var earlierTerms = c.Terms.Replace(consolidated, $"3.2. Tổng giá trị hợp đồng: {ContractTemplate.Money(c.TotalAmount)}.");
        Assert.True(ContractTemplate.IsCurrent(earlierTerms));
        Assert.False(ContractTemplate.HasConsolidatedPricing(earlierTerms));
        var earlier = TotalRows(model with { Content = c with { Terms = earlierTerms } });
        Assert.Equal(("Giá trị cung cấp và lắp đặt", installation), earlier[^2]);
        Assert.Equal("TỔNG GIÁ TRỊ HỢP ĐỒNG", earlier[^1].Label);
        // Content signed before the article template (its own structure) also keeps the row.
        var legacy = model with { Content = c with { Terms = "ĐIỀU KHOẢN THANH TOÁN\n1. Tổng giá trị hợp đồng: thanh toán 2 đợt." } };
        Assert.Contains(("Giá trị cung cấp và lắp đặt", installation), TotalRows(legacy));
        // The current text drops only that row; every other row is identical.
        Assert.Equal(earlier.Where(r => r.Label != "Giá trị cung cấp và lắp đặt"), TotalRows(model));

        // A GENERATED final document is returned as stored: its PDF, hash and renderer version are never re-rendered by a new renderer version.
        var stored = await ctx.Db.ContractFinalDocuments.AsNoTracking().SingleAsync(d => d.ContractId == flow.ContractId);
        var pdfFile = await ctx.VerifiedFileAsync(flow.TechnicianId, SmartSolar.Modules.Files.FilePurposes.FinalizedContract, "pdf");
        await ctx.Db.ContractFinalDocuments.Where(d => d.Id == stored.Id).ExecuteUpdateAsync(s => s
            .SetProperty(d => d.Status, ContractFinalDocumentStatuses.Generated).SetProperty(d => d.PdfSha256, "a".PadLeft(64, 'a'))
            .SetProperty(d => d.FileId, pdfFile).SetProperty(d => d.GeneratedAt, ctx.Clock.GetUtcNow())
            .SetProperty(d => d.RendererVersion, "contract-pdf-v4 (PDFsharp-MigraDoc 6.2.4, Tinos)"));
        var service = new ContractFinalDocumentService(new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.ContractUnitOfWork(ctx.Db), null!, null!,
            new SmartSolar.Modules.Files.StorageOptions(), new ContractDocumentOptions(), ctx.Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ContractFinalDocumentService>.Instance, new ThrowingRenderer());
        var result = await service.GenerateAsync(flow.ContractId, None);
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal((ContractFinalDocumentStatuses.Generated, "a".PadLeft(64, 'a'), "contract-pdf-v4 (PDFsharp-MigraDoc 6.2.4, Tinos)", stored.DocumentHash),
            (result.Value!.Status, result.Value.PdfSha256, result.Value.RendererVersion, result.Value.DocumentHash));
        Assert.Equal(stored.PackageJson, (await ctx.Db.ContractFinalDocuments.AsNoTracking().SingleAsync(d => d.Id == stored.Id)).PackageJson);
        Assert.StartsWith("contract-pdf-v5", new MigraDocContractPdfRenderer().Version);
    }

    [Fact]
    public async Task An_unsigned_draft_with_the_earlier_pricing_clauses_gets_the_single_total_at_finalization_with_unchanged_amounts()
    {
        var (ctx, flow) = await PreparedAsync();
        await using var _ = ctx;
        var draft = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(x => x.Id == flow.ContractId);
        var consolidated = draft.Terms!.Split('\n').Single(l => l.StartsWith(ContractTemplate.ConsolidatedTotalClause, StringComparison.Ordinal));
        var earlierTerms = draft.Terms.Replace(consolidated, $"3.2. Tổng giá trị hợp đồng: {ContractTemplate.Money(draft.TotalAmount)}.");
        await ctx.Db.CustomerContracts.Where(x => x.Id == flow.ContractId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Terms, earlierTerms));

        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);

        var upgraded = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(x => x.Id == flow.ContractId);
        Assert.Equal(draft.Terms, upgraded.Terms);
        Assert.Equal((draft.TotalAmount, draft.InstallationTotal, draft.ServicePackagesTotal, draft.PricingSnapshot),
            (upgraded.TotalAmount, upgraded.InstallationTotal, upgraded.ServicePackagesTotal, upgraded.PricingSnapshot));
        Assert.Equal(ContractHandlers.CanonicalHash(upgraded), upgraded.CanonicalHash);
        Assert.Single(await ctx.Db.ContractEvents.AsNoTracking().Where(e => e.ContractId == flow.ContractId && e.EventType == "CONTRACT_TEMPLATE_UPGRADED").ToListAsync());
    }

    /// <summary>Every text of the rendered contract (paragraphs and table cells), for assertions outside this class.</summary>
    internal static string PdfText(FinalContractModel model)
        => DocumentText(MigraDocContractPdfRenderer.Compose(model, model.Signatures.ToDictionary(x => x.SignatureFileId, _ => SignatureImage)));

    /// <summary>The rows (label, amount) of the price summary table of the rendered contract, in order.</summary>
    internal static IReadOnlyList<(string Label, string Amount)> TotalRows(FinalContractModel model)
    {
        static string CellText(MigraDoc.DocumentObjectModel.Tables.Cell cell)
        {
            var text = new System.Text.StringBuilder();
            void Collect(MigraDoc.DocumentObjectModel.DocumentObject? o)
            {
                switch (o)
                {
                    case MigraDoc.DocumentObjectModel.Text t: text.Append(t.Content); break;
                    case MigraDoc.DocumentObjectModel.FormattedText f: foreach (var e in f.Elements) Collect(e); break;
                    case MigraDoc.DocumentObjectModel.Paragraph p: foreach (var e in p.Elements) Collect(e); break;
                }
            }
            foreach (var e in cell.Elements) Collect(e);
            return text.ToString();
        }
        var tables = MigraDocContractPdfRenderer.Compose(model, model.Signatures.ToDictionary(x => x.SignatureFileId, _ => SignatureImage)).Sections[0].Elements.OfType<MigraDoc.DocumentObjectModel.Tables.Table>();
        var totals = tables.Single(t => t.Columns.Count == 2 && t.Rows.Count > 0 && CellText(t.Rows[t.Rows.Count - 1].Cells[0]) == "TỔNG GIÁ TRỊ HỢP ĐỒNG");
        return totals.Rows.Cast<MigraDoc.DocumentObjectModel.Tables.Row>().Select(r => (CellText(r.Cells[0]), CellText(r.Cells[1]))).ToList();
    }

    private sealed class ThrowingRenderer : IContractPdfRenderer
    {
        public string Version => "contract-pdf-test";
        public byte[] Render(FinalContractModel model, IReadOnlyDictionary<Guid, byte[]> signatureImages) => throw new InvalidOperationException("A generated document is never rendered again.");
    }

    // ================================================================== no length limit on the contract text (2026-12-14)

    /// <summary>Quotation terms of about <paramref name="length"/> characters (far beyond the former 4,000-character quotation limit), one numbered clause per line.</summary>
    private static string LongQuotationTerms(int length = 12_000)
    {
        var lines = new List<string>();
        for (var i = 1; ; i++)
        {
            var line = $"{i}. Thỏa thuận bổ sung số {i}: Bên A thông báo trước lịch thi công cho Bên B, giữ gìn vệ sinh khu vực thi công và hoàn trả mặt bằng "
                + "sau khi hoàn thành công việc trong ngày.";
            if (string.Join("\n", lines.Append(line)).Length > length) break;
            lines.Add(line);
        }
        lines[^1] += " Hết thỏa thuận bổ sung.";
        return string.Join("\n", lines);
    }

    private static string LongPolicyText(string subject, int length)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 1; text.Length < length - 120; i++)
            text.Append($"{subject} {i}: thiết bị được sử dụng, bảo quản và vận hành đúng hướng dẫn của nhà sản xuất và của Bên A. ");
        return text.Append($"Hết nội dung {subject.ToLowerInvariant()}.").ToString();
    }

    /// <summary>
    /// A bundled disaster-protection contract whose quotation terms (12,000 characters, three times the former quotation limit) and warranty policies are long:
    /// the contract text is far longer than the former 8,000-character limit and is stored, frozen, hashed, signed and printed COMPLETE (nothing truncated),
    /// across many pages, in Tinos.
    /// </summary>
    [Fact]
    public async Task A_contract_text_longer_than_8000_characters_is_kept_complete_from_creation_to_the_signed_PDF()
    {
        var quotationTerms = LongQuotationTerms();
        var conditions = LongPolicyText("Điều kiện bảo hành", 2000);
        var exclusions = LongPolicyText("Trường hợp loại trừ", 2000);
        var (w, flow) = await PerPanelServicePackageTests.AgreedBundleAsync(beforeAgreement: world =>
            world.Ctx.Db.Quotations.Where(q => q.Id == world.QuotationId).ExecuteUpdateAsync(x => x.SetProperty(q => q.Terms, quotationTerms)));
        await using var _ = w.After;
        var ctx = w.Ctx;

        // Creation: the complete template, the package clauses and the quotation's terms verbatim; longer than the former limit.
        var created = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Terms!;
        Assert.True(quotationTerms.Length > 11_500 && created.Length > 16_000, $"quotation terms: {quotationTerms.Length}, contract text: {created.Length} characters");
        Assert.Equal(quotationTerms, (await ctx.Db.Quotations.AsNoTracking().SingleAsync(q => q.Id == w.QuotationId)).Terms);
        AssertCurrentTemplate(created);
        Assert.Contains($"9.3. Các thỏa thuận khác đã ghi trong báo giá:\n{quotationTerms}\nĐIỀU 10.", created);
        Assert.Contains("Gói bảo vệ thiên tai", created);

        // Finalization hashes the complete text; both parties sign it; the frozen content carries it in full.
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        // Warranty policies at their own maximum (2,000-character conditions and exclusions), copied into the schedule at finalization.
        await ctx.Db.WarrantyPolicies.ExecuteUpdateAsync(x => x.SetProperty(p => p.Conditions, conditions).SetProperty(p => p.Exclusions, exclusions));
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        var finalized = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.Equal(created, finalized.Terms);
        Assert.Equal(ContractHandlers.CanonicalHash(finalized), finalized.CanonicalHash);
        var customerSigned = await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId);
        Assert.True(customerSigned.Succeeded, customerSigned.Message);
        var companySigned = await ContractSigningFlow.TryManagerCountersignAsync(ctx, flow.Manager.Id, flow.ContractId);
        Assert.True(companySigned.Succeeded, companySigned.Message);
        Assert.Equal(created, (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Terms);
        var model = await FinalModelAsync(ctx, flow.ContractId);
        Assert.Equal(created, model.Content.Terms);
        Assert.Contains(model.Content.WarrantySchedule, i => i.Conditions == conditions && i.Exclusions == exclusions);
        AssertCurrentPaymentObligations(model.Content);

        // The document prints every signed line and the long warranty texts in full; it continues over several pages with the signatures kept together.
        var images = model.Signatures.ToDictionary(x => x.SignatureFileId, _ => SignatureImage);
        var text = DocumentText(MigraDocContractPdfRenderer.Compose(model, images));
        foreach (var line in created.Split('\n').Where(l => l.Length > 0 && !l.StartsWith("ĐIỀU ", StringComparison.Ordinal) && l != "CĂN CỨ PHÁP LÝ"))
            Assert.Contains(line, text);
        Assert.Contains(conditions, text);
        Assert.Contains(exclusions, text);
        var pdf = new MigraDocContractPdfRenderer().Render(model, images);
        Assert.True(System.Text.RegularExpressions.Regex.Matches(System.Text.Encoding.Latin1.GetString(pdf), @"/Type\s*/Page\b").Count >= 12);
        AssertEmbeddedTinos(pdf);
        if (Environment.GetEnvironmentVariable("SMARTSOLAR_PDF_SAMPLES_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, "5-v4-long-contract.pdf"), pdf);
        }
    }

    /// <summary>
    /// Quotation terms have no length limit (2026-12-14): a quotation created or edited with 12,000-character terms stores them complete (only surrounding
    /// whitespace removed), and the automatic-terms setting accepts any length (it is printed on automatically issued quotations).
    /// </summary>
    [Fact]
    public async Task Quotation_terms_longer_than_4000_characters_are_stored_complete_and_the_automatic_terms_setting_has_no_length_limit()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var s = await ctx.QuotableSurveyAsync("Long quotation terms");
        var q = ctx.Quotations();
        var terms = LongQuotationTerms();
        Assert.True(terms.Length > 11_500);
        var created = await q.CreateAsync(s.Sales.Id, s.Request.Request.Id, new QuotationHeaderInput(5_000_000m, 1_000_000m, 0m, 0m, 8m,
            ctx.Clock.Now.AddDays(30), $"  {terms}\n ", null), None);
        Assert.True(created.Succeeded, created.Message);
        Assert.Equal(terms, created.Value!.Terms);
        Assert.Equal(terms, (await ctx.Db.Quotations.AsNoTracking().SingleAsync(x => x.Id == created.Value.QuotationId)).Terms);

        var longer = LongQuotationTerms(20_000);
        var edited = await q.UpdateHeaderAsync(s.Sales.Id, created.Value.QuotationId, created.Value.Revision, new QuotationHeaderInput(5_000_000m, 1_000_000m,
            0m, 0m, 8m, ctx.Clock.Now.AddDays(30), longer, null), None);
        Assert.True(edited.Succeeded, edited.Message);
        Assert.Equal(longer, (await ctx.Db.Quotations.AsNoTracking().SingleAsync(x => x.Id == created.Value.QuotationId)).Terms);

        Assert.Empty(new SmartSolar.Modules.Quotations.QuotationOptions { AutomaticTerms = longer }.Validate());
    }

    /// <summary>
    /// Staff-entered terms of a draft (earlier flow) are stored complete beyond 8,000 characters (only surrounding whitespace removed, never truncated); the
    /// endpoints that accept terms keep a request body limit instead of a character limit.
    /// </summary>
    [Fact]
    public async Task Staff_entered_terms_longer_than_8000_characters_are_stored_complete_and_the_terms_endpoints_keep_a_request_body_limit()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var (survey, quotation) = await QuotationTests.IssuedAsync(ctx);
        var contractId = await LegacyFlowData.CustomerAcceptedWithDraftAsync(ctx.Db, quotation.QuotationId, ctx.Clock.GetUtcNow());
        var contracts = ctx.Contracts();
        var initial = (await contracts.GetForStaffAsync(survey.Sales.Id, true, contractId, None)).Value!;
        var terms = string.Join("\n", Enumerable.Range(1, 120).Select(i => $"{i}. Điều khoản thỏa thuận riêng số {i} giữa Bên A và Bên B về phạm vi công việc."));
        Assert.True(terms.Length > 8000);

        var updated = await contracts.UpdateTermsAsync(survey.Sales.Id, contractId, initial.Revision, $"  {terms}\n ", None);
        Assert.True(updated.Succeeded, updated.Message);
        Assert.Equal(terms, updated.Value!.Terms);
        Assert.Equal(terms, (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).Terms);

        foreach (var action in new[] { nameof(SmartSolar.Api.Controllers.SalesContractsController.Create),
                     nameof(SmartSolar.Api.Controllers.SalesContractsController.UpdateTerms), nameof(SmartSolar.Api.Controllers.SalesContractsController.Amend) })
            Assert.Single(typeof(SmartSolar.Api.Controllers.SalesContractsController).GetMethod(action)!
                .GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute), false));
        Assert.Equal(1024 * 1024, SmartSolar.Api.Contracts.InstallationWorkflow.ContractTermsRequest.MaxBodyBytes);
    }

    internal static async Task<FinalContractModel> FinalModelAsync(InstallationWorkflowTestContext ctx, Guid contractId)
    {
        var document = await ctx.Db.ContractFinalDocuments.AsNoTracking().SingleAsync(d => d.ContractId == contractId);
        var package = JsonSerializer.Deserialize<FinalDocumentPackage>(document.PackageJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        return new FinalContractModel(SigningContentSerializer.Deserialize(package.SnapshotJson), package.SnapshotSha256, package.Signatures, package.FinalizedAtLocal);
    }
}
