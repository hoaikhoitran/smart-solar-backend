using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SmartSolar.Modules.CustomerContracts;

/// <summary>
/// Formal Vietnamese contract template (2026-12-14, capstone review): the complete contractual text both parties sign — scope, technical survey, price, payment,
/// installation and acceptance, warranty and free replacement, the rights and obligations of Bên A (SmartSolar) and Bên B (the individual customer), general
/// terms and effectiveness — generated into <see cref="CustomerContract.Terms"/> of a 30/70 contract when it is created (or when an UNSIGNED draft created with
/// an earlier template is finalized), so it is part of the canonical hash, the frozen signing content and the final PDF. Each article starts with a line
/// "ĐIỀU n. TITLE"; the PDF places its own structured tables (survey, prices, payment, warranty schedule) under articles 2, 3, 4 and 6. Amounts come from the
/// installment split and the bundled package commitments; nothing is stated that the business rules do not support (no penalty, interest, refund or
/// repossession). Signed content is never rewritten.
/// </summary>
public static class ContractTemplate
{
    /// <summary>Template identifier (audit; the text itself is identified by <see cref="Marker"/>).</summary>
    /// <remarks>2026-12-19: consolidated pricing clauses 3.2–3.3 (one contract total, no separate supply-and-installation subtotal); otherwise the 2026-12-14 text.</remarks>
    public const string Version = "CONTRACT-TEMPLATE-VI-2026-12-19";

    /// <summary>A line only the current template contains (the PDF uses the article layout when it is present).</summary>
    public const string Marker = "ĐIỀU 7. QUYỀN VÀ NGHĨA VỤ CỦA BÊN A";

    public static bool IsCurrent(string? terms) => terms?.Contains(Marker, StringComparison.Ordinal) == true;

    /// <summary>Opening of clause 3.2 since 2026-12-19 (one authoritative contract total). Text generated earlier says "3.2. Tổng giá trị hợp đồng: …" and
    /// keeps its own price-table layout when it is rendered (see <see cref="HasConsolidatedPricing"/>).</summary>
    public const string ConsolidatedTotalClause = "3.2. Tổng giá trị hợp đồng là ";

    /// <summary>Whether <paramref name="terms"/> were generated with the consolidated pricing clauses (2026-12-19): only then does the PDF omit the separate
    /// supply-and-installation subtotal row. Checked on article 3 itself, so quotation terms quoted under article 9 can never switch the layout, and every
    /// signed or earlier text keeps exactly the layout it was signed with.</summary>
    public static bool HasConsolidatedPricing(string? terms)
        => IsCurrent(terms)
           && Parse(terms!).Articles.FirstOrDefault(a => a.Number == 3) is { } pricing
           && pricing.Lines.Any(l => l.StartsWith(ConsolidatedTotalClause, StringComparison.Ordinal));

    public static readonly IReadOnlyDictionary<int, string> ArticleTitles = new Dictionary<int, string>
    {
        [1] = "ĐỐI TƯỢNG VÀ PHẠM VI HỢP ĐỒNG",
        [2] = "KHẢO SÁT KỸ THUẬT VÀ CẤU HÌNH HỆ THỐNG",
        [3] = "DANH MỤC THIẾT BỊ, DỊCH VỤ VÀ GIÁ TRỊ HỢP ĐỒNG",
        [4] = "PHƯƠNG THỨC VÀ TIẾN ĐỘ THANH TOÁN",
        [5] = "THI CÔNG, NGHIỆM THU VÀ BÀN GIAO",
        [6] = "CHÍNH SÁCH BẢO HÀNH VÀ ĐỔI MỚI THIẾT BỊ",
        [7] = "QUYỀN VÀ NGHĨA VỤ CỦA BÊN A",
        [8] = "QUYỀN VÀ NGHĨA VỤ CỦA BÊN B",
        [9] = "ĐIỀU KHOẢN CHUNG VÀ GIẢI QUYẾT TRANH CHẤP",
        [10] = "HIỆU LỰC HỢP ĐỒNG",
    };

    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public static string Money(decimal amount) => $"{amount.ToString("N0", Vi)} VNĐ";

    /// <summary>Payment timing of the current template (also the frozen <see cref="PaymentObligation.DueText"/> of its installments). The contract states no
    /// hour count: the balance deadline (acceptance + configured hours) is an operational rule of the payment ledger only (owner decision 2026-12-14).</summary>
    public const string DepositTiming = "Sau khi hai bên hoàn tất ký kết hợp đồng";

    /// <inheritdoc cref="DepositTiming"/>
    public const string BalanceTiming = "Sau khi Bên B xác nhận nghiệm thu hệ thống";

    /// <summary>The contractual text of a 30/70 contract, complete (never truncated). <paramref name="packages"/>: bundled per-panel packages (inside the total);
    /// <paramref name="otherTerms"/>: terms written on the agreed quotation (kept verbatim under article 9).</summary>
    public static string Terms(InstallmentSplit split, decimal? installationTotal, IReadOnlyCollection<ContractServicePackage> packages, string? otherTerms)
    {
        var s = new StringBuilder();
        void Article(int n) => s.Append("ĐIỀU ").Append(n).Append(". ").Append(ArticleTitles[n]).Append('\n');
        void L(string line) => s.Append(line).Append('\n');

        L("CĂN CỨ PHÁP LÝ");
        L("Bộ luật Dân sự số 91/2015/QH13; Luật Giao dịch điện tử số 20/2023/QH15; Luật Bảo vệ quyền lợi người tiêu dùng số 19/2023/QH15; "
          + "Luật Bảo vệ dữ liệu cá nhân số 91/2025/QH15; và thỏa thuận của các bên.");

        Article(1);
        L("1.1. Bên A cung cấp cho Bên B thiết bị của hệ thống điện mặt trời theo danh mục tại Điều 3 và thực hiện thi công lắp đặt, kiểm tra, vận hành thử, "
          + "nghiệm thu và bàn giao hệ thống tại địa chỉ lắp đặt của Bên B.");
        L("1.2. Phạm vi hợp đồng được xác định theo báo giá đã được Bên B đồng ý và kết quả khảo sát kỹ thuật tại Điều 2. Sau khi hai bên ký kết, thiết bị, "
          + "số lượng và giá trị đã thỏa thuận không bị thay đổi.");

        Article(2);
        L("2.1. Kết quả khảo sát kỹ thuật và cấu hình hệ thống nêu tại Điều này là cơ sở để Bên A thi công lắp đặt.");
        L("2.2. Sản lượng điện nêu tại Điều này là số liệu ước tính theo mô phỏng, phụ thuộc vào thời tiết, bức xạ mặt trời và điều kiện sử dụng thực tế; "
          + "đây không phải là cam kết về sản lượng điện thực tế của hệ thống.");

        Article(3);
        L("3.1. Thiết bị, dịch vụ, đơn giá, chiết khấu và thuế được nêu tại bảng của Điều này theo báo giá đã được Bên B đồng ý. Giá đã ký không thay đổi "
          + "theo giá danh mục sau thời điểm ký kết.");
        // 2026-12-19: one authoritative total (the "TỔNG GIÁ TRỊ HỢP ĐỒNG" row of the price table), stated once here; the installation subtotal is not repeated
        // and 3.3 lists the bundled packages without restating the total. The amounts themselves are unchanged.
        var breakdown = packages.Count > 0 && installationTotal is not null;
        L($"{ConsolidatedTotalClause}{Money(split.Total)}, đã bao gồm chiết khấu và thuế (nếu có){(breakdown ? " và các gói dịch vụ kèm theo tại khoản 3.3" : "")}.");
        if (breakdown)
        {
            L("3.3. Gói dịch vụ kèm theo (tính theo tấm pin):");
            foreach (var p in packages)
                L($"– {PackageName(p.Kind)} \"{p.PackageName}\": {Money(p.UnitPrice)}/tấm pin × {p.Quantity} tấm = {Money(p.TotalAmount)}, thời hạn {p.DurationMonths} tháng.");
            L("3.4. Gói dịch vụ được thanh toán trong hai đợt tại Điều 4 (không có khoản thu riêng) và chỉ có hiệu lực sau khi hợp đồng được thanh toán đủ, "
              + "công trình đã được bàn giao và số tấm pin thực tế lắp đặt đã được đối chiếu. Thời hạn của gói bắt đầu không sớm hơn thời điểm muộn hơn giữa "
              + "ngày thanh toán đủ và ngày bàn giao; gói bảo vệ thiên tai áp dụng thời gian chờ theo quy định của gói. Giá gói là giá bán cuối cùng theo danh mục."
              + (packages.Any(p => p.Kind == ServicePackageKindNames.DisasterProtection) ? " " + DisasterProtectionDisclosure.Text : ""));
        }

        Article(4);
        L("4.1. Bên B thanh toán tổng giá trị hợp đồng thành hai (02) đợt:");
        L($"– Đợt 1: Bên B thanh toán {split.DepositPercent:0}% giá trị hợp đồng sau khi hai bên hoàn tất ký kết. Số tiền: {Money(split.Deposit)}.");
        L($"– Đợt 2: Bên B thanh toán {100m - split.DepositPercent:0}% giá trị hợp đồng còn lại sau khi xác nhận nghiệm thu hệ thống. Số tiền: {Money(split.Balance)}.");
        L("4.2. Hình thức thanh toán: chuyển khoản qua mã QR PayOS hoặc tiền mặt. Khoản thanh toán bằng tiền mặt được nhân viên kỹ thuật được phân công "
          + "xác nhận trên hệ thống SmartSolar.");
        L("4.3. Bên A bắt đầu thi công khi khoản thanh toán Đợt 1 đã được xác nhận và kết quả khảo sát kỹ thuật đủ điều kiện lắp đặt.");

        Article(5);
        L("5.1. Bên A thi công lắp đặt đúng thiết bị và cấu hình kỹ thuật đã thỏa thuận; kiểm tra, vận hành thử và bàn giao hệ thống cho Bên B.");
        L("5.2. Sau khi Bên A thông báo hoàn thành, Bên B kiểm tra và xác nhận nghiệm thu hoặc yêu cầu khắc phục (nêu rõ lý do) trên ứng dụng SmartSolar. "
          + "Nhân viên của Bên A không xác nhận nghiệm thu thay Bên B.");
        L("5.3. Trường hợp Bên B yêu cầu khắc phục, Bên A thực hiện khắc phục và thông báo hoàn thành để Bên B nghiệm thu lại.");

        Article(6);
        L("6.1. Bảo hành thi công lắp đặt, bảo hành của nhà sản xuất và chính sách đổi mới miễn phí được áp dụng riêng cho từng thiết bị theo bảng chính sách "
          + "tại Điều này.");
        L("6.2. Quyền bảo hành và quyền đổi mới miễn phí được xác định theo chính sách đã thỏa thuận, loại lỗi do kỹ thuật viên phân loại, thời hạn áp dụng "
          + "và bằng chứng kiểm tra thực tế.");
        L("6.3. Thiết bị được đổi mới miễn phí là thiết bị cùng mẫu với thiết bị ban đầu và tiếp tục thời hạn bảo hành còn lại của thiết bị ban đầu.");

        Article(7);
        L("7.1. Cung cấp thiết bị đúng chủng loại, nhà sản xuất, mẫu thiết bị, số lượng và thông số kỹ thuật đã thỏa thuận.");
        L("7.2. Thực hiện thi công theo phạm vi hợp đồng và kết quả khảo sát kỹ thuật.");
        L("7.3. Thực hiện các biện pháp bảo đảm an toàn trong quá trình thi công, lắp đặt.");
        L("7.4. Kiểm tra, vận hành thử, hướng dẫn sử dụng và bàn giao hệ thống cho Bên B.");
        L("7.5. Cung cấp thông tin thiết bị, số sê-ri và thời hạn bảo hành theo hồ sơ bàn giao.");
        L("7.6. Thực hiện nghĩa vụ bảo hành, sửa chữa và đổi mới thiết bị theo chính sách đã thỏa thuận.");
        L("7.7. Có quyền yêu cầu Bên B thanh toán đầy đủ theo tiến độ hợp đồng.");

        Article(8);
        L("8.1. Cung cấp thông tin cá nhân, địa điểm lắp đặt và thông tin khảo sát chính xác.");
        L("8.2. Tạo điều kiện để Bên A thực hiện khảo sát, thi công, kiểm tra và bảo hành.");
        L("8.3. Thanh toán đầy đủ theo giá trị và tiến độ quy định tại Điều 4.");
        L("8.4. Kiểm tra thiết bị, chất lượng thi công và kết quả bàn giao trước khi xác nhận nghiệm thu.");
        L("8.5. Sử dụng hệ thống theo hướng dẫn và thông báo cho Bên A khi phát hiện sự cố.");
        L("8.6. Có quyền yêu cầu Bên A cung cấp thiết bị, thực hiện thi công và bảo hành đúng nội dung đã thỏa thuận.");
        L("8.7. Có quyền yêu cầu giải thích và xử lý các sai lệch so với phạm vi hợp đồng.");
        L(PaymentBreach);

        Article(9);
        L("9.1. Thiết bị thuộc quyền sở hữu của Bên A cho đến khi Bên B thanh toán đủ hai đợt. Việc chậm thanh toán được xử lý theo thỏa thuận và quy định "
          + "pháp luật; Bên A không tự động thu hồi tài sản hay khấu trừ khoản đã thanh toán.");
        L(DisputeResolution);
        if (!string.IsNullOrWhiteSpace(otherTerms))
        {
            L("9.3. Các thỏa thuận khác đã ghi trong báo giá:");
            foreach (var line in otherTerms.Trim().Replace("\r\n", "\n").Split('\n')) L(line.TrimEnd());
        }

        Article(10);
        // Approved wording (2026-12-14). Effectiveness = both signatures; it is distinct from the Đợt 1 payment (4.1), the start of installation (4.3) and the
        // transfer of ownership (9.1), none of which is a condition of effectiveness.
        L(Effectiveness);
        return s.ToString().TrimEnd('\n');
    }

    /// <summary>Article 10 (approved wording, 2026-12-14).</summary>
    public const string Effectiveness = "Hợp đồng có hiệu lực kể từ thời điểm hai bên hoàn tất việc ký kết. Hai bên có trách nhiệm thực hiện đầy đủ các quyền và "
        + "nghĩa vụ đã thỏa thuận. Các nghĩa vụ bảo hành và nghĩa vụ khác còn hiệu lực tiếp tục được thực hiện theo nội dung hợp đồng và quy định pháp luật hiện hành.";

    /// <summary>Clause 9.2 (approved wording, 2026-12-14).</summary>
    public const string DisputeResolution = "9.2. Mọi tranh chấp phát sinh trong quá trình thực hiện hợp đồng được ưu tiên giải quyết thông qua thương lượng giữa hai "
        + "bên. Trường hợp không đạt được thỏa thuận, tranh chấp được giải quyết theo quy định pháp luật Việt Nam hiện hành.";

    /// <summary>Clause 8.8 (approved wording, 2026-12-14): states responsibility under the contract and the law only — no automatic penalty, interest, refund
    /// or repossession.</summary>
    public const string PaymentBreach = "8.8. Trường hợp Bên B không thực hiện đầy đủ nghĩa vụ thanh toán sau khi xác nhận nghiệm thu, Bên B phải chịu trách nhiệm đối "
        + "với việc vi phạm nghĩa vụ thanh toán theo hợp đồng và quy định pháp luật hiện hành.";

    public static string PackageName(string kind) => kind == ServicePackageKindNames.DisasterProtection ? "Gói bảo vệ thiên tai"
        : kind == ServicePackageKindNames.Maintenance ? "Gói bảo trì" : "Gói dịch vụ";

    /// <summary>One article of the current template: its number, title and clause lines.</summary>
    public sealed record ArticleText(int Number, string Title, IReadOnlyList<string> Lines);

    /// <summary>Splits current-template terms into the preamble (before article 1) and the articles, in order. Lines are returned as signed.</summary>
    public static (IReadOnlyList<string> Preamble, IReadOnlyList<ArticleText> Articles) Parse(string terms)
    {
        var preamble = new List<string>();
        var articles = new List<ArticleText>();
        (int Number, string Title, List<string> Lines)? current = null;
        foreach (var raw in terms.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (ArticleLine().Match(line) is { Success: true } m)
            {
                if (current is { } done) articles.Add(new ArticleText(done.Number, done.Title, done.Lines));
                current = (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Groups[2].Value, []);
                continue;
            }
            if (line.Length == 0) continue;
            if (current is { } open) open.Lines.Add(line);
            else preamble.Add(line);
        }
        if (current is { } last) articles.Add(new ArticleText(last.Number, last.Title, last.Lines));
        return (preamble, articles);
    }

    private static Regex ArticleLine() => new(@"^ĐIỀU (\d+)\. (.+)$", RegexOptions.CultureInvariant);
}
