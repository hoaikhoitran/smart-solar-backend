namespace SmartSolar.Modules.CustomerContracts;

/// <summary>Configuration of the 30/70 payment plan (section <c>PaymentPlan</c>).</summary>
public sealed class PaymentPlanOptions
{
    public const string SectionName = "PaymentPlan";

    /// <summary>Hours between the customer's acceptance and the balance deadline. Business rule: at most 3 days (values above 72 are capped).</summary>
    public int BalanceDueHours { get; set; } = 72;

    /// <summary>
    /// Version label of the payment / ownership clauses generated into new contracts. The default says the text still needs legal approval; set the
    /// approved version label once Legal signs the clauses off (see guides/payment-30-70/LEGAL_REVIEW_CHECKLIST.md).
    /// </summary>
    public string TermsVersion { get; set; } = "PAYMENT_30_70_DRAFT_PENDING_LEGAL_REVIEW";

    /// <summary>Business timezone used for the dates printed in the clauses and the local views (UTC is stored).</summary>
    public string TimeZoneId { get; set; } = "Asia/Ho_Chi_Minh";

    /// <summary>Whether a photographed page may be a PDF (scanner apps) besides JPEG / PNG / WebP photos.</summary>
    public bool AllowPdfSignedPages { get; set; } = true;

    public int EffectiveBalanceDueHours => Math.Clamp(BalanceDueHours, 1, PaymentPlanCalculator.MaxBalanceDueHours);
}

/// <summary>Package kind names as the contract module records them (same strings as the after-sales catalog).</summary>
public static class ServicePackageKindNames
{
    public const string Maintenance = "MAINTENANCE";
    public const string DisasterProtection = "DISASTER_PROTECTION";
}

/// <summary>
/// The disaster-protection benefit disclosure (2026-12-18): repair costs only, never new replacement equipment. Written into contracts generated from now on;
/// a contract already signed keeps its frozen terms.
/// </summary>
public static class DisasterProtectionDisclosure
{
    public const string ReplacementExclusion = "Gói không hỗ trợ chi phí mua thiết bị mới để thay thế.";

    public const string Text =
        "Gói bảo vệ thiên tai hỗ trợ chi phí sửa chữa thiết bị bị hư hỏng do thiên tai trong phạm vi quyền lợi đã đăng ký. " + ReplacementExclusion;

    /// <summary>
    /// A package description with the disclosure appended once (DISASTER_PROTECTION only), within <paramref name="max"/> characters: the disclosure is never
    /// cut, the free text gives way. A description that already states the exclusion is kept as written.
    /// </summary>
    public static string? WithDisclosure(string? kind, string? description, int max = 2000)
    {
        if (kind != ServicePackageKindNames.DisasterProtection) return description;
        var text = description?.Trim();
        if (string.IsNullOrEmpty(text)) return Text;
        if (text.Contains(ReplacementExclusion, StringComparison.Ordinal)) return text;
        const string suffix = " " + Text;
        return text.Length + suffix.Length <= max ? text + suffix : text[..Math.Max(0, max - suffix.Length)].TrimEnd() + suffix;
    }
}

/// <summary>How much of one installment pays the installation and each kind of bundled package (Σ = <see cref="Amount"/>).</summary>
public sealed record InstallmentAllocation(int Sequence, decimal Amount, decimal Installation, decimal MaintenancePackages, decimal DisasterPackages);

/// <summary>The two amounts of a payment-plan contract.</summary>
public sealed record InstallmentSplit(decimal Total, decimal DepositPercent, decimal Deposit, decimal Balance);

/// <summary>Figures of one contract computed from its installments (never from a single "is paid" flag).</summary>
public sealed record ContractFinancialSummary(decimal Total, decimal Paid, decimal Outstanding, bool DepositPaid, bool FullyPaid, bool Overdue,
    DateTimeOffset? NextDueAt);

/// <summary>
/// Pure financial rules of the 30/70 plan (unit-tested; no I/O). Money is <see cref="decimal"/> in whole VND:
/// <list type="bullet">
/// <item>deposit = round(total × 30%) to whole VND, midpoint away from zero; balance = total − deposit (so deposit + balance = total exactly);</item>
/// <item>balance due = acceptance time (UTC) + <see cref="PaymentPlanOptions.EffectiveBalanceDueHours"/> (≤ 72 h);</item>
/// <item>overdue ⇔ the installment is DUE and now is strictly after its due time (exactly at the due time is still on time);</item>
/// <item>paid = Σ amounts of PAID installments; outstanding = total − paid (never negative; money beyond the plan is never applied here).</item>
/// </list>
/// </summary>
public static class PaymentPlanCalculator
{
    public const decimal DepositPercent = 30m;
    public const int MaxBalanceDueHours = 72;

    /// <summary>Null when the total cannot be split (not a whole VND amount ≥ 2).</summary>
    public static InstallmentSplit? Split(decimal total)
    {
        if (total < 2 || decimal.Truncate(total) != total) return null;
        var deposit = Math.Round(total * DepositPercent / 100m, 0, MidpointRounding.AwayFromZero);
        var balance = total - deposit;
        if (deposit <= 0 || balance <= 0) return null;
        return new InstallmentSplit(total, DepositPercent, deposit, balance);
    }

    /// <summary>The 30 % share of one component (whole VND, midpoint away from zero) — the same rounding as <see cref="Split"/>.</summary>
    public static decimal DepositShare(decimal componentTotal) => Math.Round(componentTotal * DepositPercent / 100m, 0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Internal allocation of each installment to the installation and to the bundled packages (accounting only; the customer pays the installment
    /// amounts). Each package gets <see cref="DepositShare"/> of its amount in installment 1 and the rest in installment 2; the installation gets the
    /// remainder of each installment, so every rounding difference is absorbed once and Σ allocations = installment amounts = contract total exactly.
    /// Null when the installation share of an installment would be negative (cannot happen for real totals; refused rather than misallocated).
    /// </summary>
    public static IReadOnlyList<InstallmentAllocation>? Allocate(InstallmentSplit split, IReadOnlyCollection<(string Kind, decimal Total)> packages)
    {
        var shares = packages.Select(p => (p.Kind, Deposit: DepositShare(p.Total), Balance: p.Total - DepositShare(p.Total))).ToList();
        decimal Of(string kind, bool deposit) => shares.Where(s => s.Kind == kind).Sum(s => deposit ? s.Deposit : s.Balance);
        var result = new List<InstallmentAllocation>();
        foreach (var (sequence, amount, deposit) in new[] { (1, split.Deposit, true), (2, split.Balance, false) })
        {
            var maintenance = Of(ServicePackageKindNames.Maintenance, deposit);
            var disaster = Of(ServicePackageKindNames.DisasterProtection, deposit);
            var installation = amount - maintenance - disaster;
            if (installation < 0) return null;
            result.Add(new InstallmentAllocation(sequence, amount, installation, maintenance, disaster));
        }
        return result;
    }

    public static DateTimeOffset BalanceDueAt(DateTimeOffset acceptedAt, PaymentPlanOptions options)
        => acceptedAt.ToUniversalTime().AddHours(options.EffectiveBalanceDueHours);

    public static bool IsOverdue(ContractInstallment installment, DateTimeOffset now)
        => installment.Status == InstallmentStatuses.Due && installment.DueAt is { } due && now.ToUniversalTime() > due.ToUniversalTime();

    public static bool IsLate(DateTimeOffset? dueAt, DateTimeOffset paidAt) => dueAt is { } due && paidAt.ToUniversalTime() > due.ToUniversalTime();

    public static ContractFinancialSummary Summarize(decimal total, IReadOnlyCollection<ContractInstallment> installments, DateTimeOffset now)
    {
        var paid = installments.Where(i => i.Status == InstallmentStatuses.Paid).Sum(i => i.Amount);
        var outstanding = Math.Max(0m, total - paid);
        var deposit = installments.FirstOrDefault(i => i.Kind == InstallmentKinds.Deposit);
        var nextDue = installments.Where(i => i.Status == InstallmentStatuses.Due).OrderBy(i => i.Sequence).Select(i => i.DueAt).FirstOrDefault();
        return new ContractFinancialSummary(total, paid, outstanding, deposit?.Status == InstallmentStatuses.Paid,
            installments.Count > 0 && installments.All(i => i.Status == InstallmentStatuses.Paid), installments.Any(i => IsOverdue(i, now)), nextDue);
    }

    /// <summary>The two installments of a new contract: the deposit is payable at once, the balance waits for the customer's acceptance.</summary>
    public static IReadOnlyList<ContractInstallment> CreateInstallments(Guid contractId, InstallmentSplit split, DateTimeOffset now) =>
    [
        new()
        {
            Id = Guid.NewGuid(), ContractId = contractId, Sequence = 1, Kind = InstallmentKinds.Deposit, Percent = split.DepositPercent, Amount = split.Deposit,
            Status = InstallmentStatuses.Due, OpenedAt = now, CreatedAt = now, UpdatedAt = now,
        },
        new()
        {
            Id = Guid.NewGuid(), ContractId = contractId, Sequence = 2, Kind = InstallmentKinds.Balance, Percent = 100m - split.DepositPercent, Amount = split.Balance,
            Status = InstallmentStatuses.Pending, CreatedAt = now, UpdatedAt = now,
        },
    ];

    private static readonly System.Globalization.CultureInfo Vi = System.Globalization.CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>
    /// Payment and ownership clauses generated into the contract text (business wording; the terms version stays on the contract for audit, it is never
    /// printed). They state facts of this contract only: no forfeiture, penalty, refund right or repossession is stated. Template 2026-12-13 (V4): legal basis
    /// by law number and title (no legal approval is claimed), the deposit after BOTH signatures, cash confirmed by the assigned technician, the 70 % after the
    /// customer's acceptance (no hour count and no late-payment sentence in the text: the operational balance deadline of <paramref name="options"/> still applies
    /// to the ledger and its overdue notices), no internal legal-review notes. Amounts come from the installment split.
    /// </summary>
    public static string Clauses(InstallmentSplit split, PaymentPlanOptions options) =>
        $"""
        {LegalBasis}
        ĐIỀU KHOẢN THANH TOÁN
        1. Tổng giá trị hợp đồng: {split.Total.ToString("N0", Vi)} VND, thanh toán 2 đợt.
        2. Đợt 1 – đặt cọc {split.DepositPercent:0}%: {split.Deposit.ToString("N0", Vi)} VND{DepositTiming} Khoản này là khoản thanh toán trước một phần giá trị hợp đồng.
        3. Đợt 2 – {100m - split.DepositPercent:0}% còn lại: {split.Balance.ToString("N0", Vi)} VND, {BalanceTiming}
        {PaymentMethod}
        {Procedure}
        BẢO LƯU QUYỀN SỞ HỮU
        6. Thiết bị thuộc quyền sở hữu của SmartSolar cho đến khi khách hàng thanh toán đủ hai đợt. Việc chậm thanh toán được xử lý theo thỏa thuận và quy định pháp luật; hệ thống không tự động thu hồi tài sản hay khấu trừ khoản đã thanh toán.
        """;

    /// <summary>Laws the contract is made under (numbers and titles verified on official sources, 2026-12-13); no article-level legal conclusion is stated.</summary>
    public const string LegalBasis =
        "CĂN CỨ PHÁP LÝ\n"
        + "Bộ luật Dân sự số 91/2015/QH13; Luật Giao dịch điện tử số 20/2023/QH15; Luật Bảo vệ quyền lợi người tiêu dùng số 19/2023/QH15; "
        + "Luật Bảo vệ dữ liệu cá nhân số 91/2025/QH15; và thỏa thuận của các bên.";

    private const string DepositTiming = ", thanh toán sau khi khách hàng ký hợp đồng và đại diện có thẩm quyền của SmartSolar ký xác nhận trên hệ thống.";
    private const string BalanceTiming = "thanh toán sau khi khách hàng nghiệm thu công trình.";
    private const string PaymentMethod = "4. Hình thức: Khách hàng thanh toán bằng hình thức chuyển khoản thông qua mã QR PayOS hoặc tiền mặt. Khoản thanh toán tiền mặt được "
        + "nhân viên kỹ thuật được phân công xác nhận trên hệ thống SmartSolar theo quy trình thanh toán của công ty.";
    private const string Procedure = "TRÌNH TỰ THỰC HIỆN VÀ NGHIỆM THU\n"
        + "5. Kỹ thuật viên lập và hoàn tất hợp đồng; khách hàng ký; đại diện có thẩm quyền của SmartSolar ký xác nhận; khách hàng thanh toán đợt 1. "
        + "Việc lắp đặt bắt đầu khi khoản đặt cọc đã được xác nhận và kết quả khảo sát kỹ thuật đủ điều kiện lắp đặt. Sau khi kỹ thuật viên báo hoàn thành, "
        + "khách hàng nghiệm thu hoặc yêu cầu sửa chữa (kèm lý do) trên ứng dụng; kỹ thuật viên không nghiệm thu thay khách hàng.";

    /// <summary>
    /// Brings the generated payment clauses of an UNSIGNED draft that is being finalized to the current template wording (2026-12-13), whichever earlier
    /// template generated them: the technical terms version leaves the heading, the deposit is due after both signatures, cash is confirmed by the assigned
    /// technician, the balance is due after the customer's acceptance (the hour count and the late-payment sentence are removed), internal legal-review notes are
    /// removed and the legal basis is added. Amounts, the package
    /// breakdown and every clause the technician wrote stay exactly as they are. Idempotent. Signed or frozen content is never passed here.
    /// </summary>
    public static string ModernizeLegacyClauses(string terms)
    {
        if (!terms.Contains("ĐIỀU KHOẢN THANH TOÁN", StringComparison.Ordinal)) return terms;
        var text = System.Text.RegularExpressions.Regex.Replace(terms, @"ĐIỀU KHOẢN THANH TOÁN \([A-Z0-9_]+\)", "ĐIỀU KHOẢN THANH TOÁN");
        foreach (var old in new[] { ", thanh toán trước khi ký hợp đồng giấy.", ", thanh toán sau khi khách hàng và đại diện SmartSolar ký hợp đồng." })
            text = text.Replace(old, DepositTiming, StringComparison.Ordinal);
        text = text.Replace("; tính chất pháp lý (có hay không phải là đặt cọc theo Điều 328 BLDS 2015) theo kết luận của bộ phận pháp chế.", ".", StringComparison.Ordinal);
        // Every earlier balance wording ("(70%): … trong vòng N giờ kể từ (thời điểm|khi) … trên hệ thống." with or without the late-payment sentence).
        text = System.Text.RegularExpressions.Regex.Replace(text,
            @"(\d+\. Đợt 2) \((\d+)%\): ", "$1 – $2% còn lại: ");
        text = System.Text.RegularExpressions.Regex.Replace(text,
            @"thanh toán trong vòng \d+ giờ kể từ (?:thời điểm |khi )khách hàng nghiệm thu công trình trên hệ thống\.(?: Khoản thanh toán sau thời hạn này vẫn được ghi nhận là thanh toán trễ hạn\.)?",
            BalanceTiming);
        foreach (var old in new[]
                 {
                     "4. Hình thức: chuyển khoản qua mã QR PayOS hoặc tiền mặt có phiếu thu của SmartSolar. Nhân viên kỹ thuật không được nhận xác nhận thanh toán thay công ty.",
                     "4. Hình thức: chuyển khoản qua mã QR PayOS, hoặc tiền mặt trả trực tiếp cho kỹ thuật viên SmartSolar phụ trách công trình và được xác nhận trên hệ thống.",
                 })
            text = text.Replace(old, PaymentMethod, StringComparison.Ordinal);
        text = text.Replace("ĐIỀU KIỆN NGHIỆM THU\n5. Khách hàng nghiệm thu hoặc yêu cầu sửa chữa (kèm lý do) trên ứng dụng sau khi kỹ thuật viên báo hoàn thành; "
                            + "kỹ thuật viên không nghiệm thu thay khách hàng.", Procedure, StringComparison.Ordinal);
        text = text.Replace(" (bảo lưu quyền sở hữu theo Điều 331–332 BLDS 2015 — nội dung chờ pháp chế phê duyệt)", "", StringComparison.Ordinal);
        text = text.Replace(" Giá gói là giá bán cuối cùng theo danh mục; việc áp dụng thuế đối với gói dịch vụ chờ bộ phận tài chính/pháp chế xác nhận.",
            " Giá gói là giá bán cuối cùng theo danh mục.", StringComparison.Ordinal);
        if (!text.Contains("CĂN CỨ PHÁP LÝ", StringComparison.Ordinal))
        {
            var at = text.IndexOf("ĐIỀU KHOẢN THANH TOÁN", StringComparison.Ordinal);
            text = text[..at] + LegalBasis + "\n" + text[at..];
        }
        return text;
    }

    /// <summary>Breakdown clauses of a contract with bundled per-panel service packages (every amount is inside the 30/70 total above). Wording of the template
    /// before 2026-12-14, kept for reference only: no contract is generated with it (current text: <see cref="ContractTemplate.Terms"/>, clauses 3.2–3.4).</summary>
    public static string PackageClauses(decimal installationTotal, IReadOnlyCollection<ContractServicePackage> packages, InstallmentSplit split)
    {
        var items = string.Join("\n", packages.Select((p, i) =>
            $"7.{i + 1}. {(p.Kind == ServicePackageKindNames.Maintenance ? "Gói bảo trì" : "Gói bảo vệ thiên tai")} \"{p.PackageName}\": {p.UnitPrice.ToString("N0", Vi)} VND/tấm pin × {p.Quantity} tấm = {p.TotalAmount.ToString("N0", Vi)} VND, thời hạn {p.DurationMonths} tháng."));
        return "GÓI DỊCH VỤ KÈM THEO (TÍNH THEO TẤM PIN)\n"
               + $"7. Tổng giá trị hợp đồng {split.Total.ToString("N0", Vi)} VND gồm giá trị lắp đặt {installationTotal.ToString("N0", Vi)} VND và gói dịch vụ {packages.Sum(p => p.TotalAmount).ToString("N0", Vi)} VND:\n"
               + items + "\n"
               + "8. Gói dịch vụ được thanh toán trong chính hai đợt nêu tại mục 2–3 (không có khoản thu riêng). Gói chỉ có hiệu lực sau khi hợp đồng được thanh toán đủ, "
               + "công trình đã bàn giao và số tấm pin thực tế lắp đặt đã được đối chiếu; thời hạn bắt đầu không sớm hơn thời điểm muộn hơn giữa ngày thanh toán đủ và ngày bàn giao; "
               + "gói bảo vệ thiên tai áp dụng thời gian chờ theo quy định. Giá gói là giá bán cuối cùng theo danh mục."
               + (packages.Any(p => p.Kind == ServicePackageKindNames.DisasterProtection) ? " " + DisasterProtectionDisclosure.Text : "");
    }
}
