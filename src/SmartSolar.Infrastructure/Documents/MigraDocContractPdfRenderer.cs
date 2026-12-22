using System.Globalization;
using System.Reflection;
using System.Text.Json;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using SmartSolar.Modules.CustomerContracts;

namespace SmartSolar.Infrastructure.Documents;

/// <summary>
/// Server-side PDF of a finalized (in-app signed) contract, rendered with PDFsharp / MigraDoc (MIT) and the embedded Tinos fonts (SIL OFL 1.1; metric-compatible
/// with Times New Roman, regular / bold / italic / bold-italic, full Vietnamese) so the document renders identically on any host, including Linux containers.
/// Uses only the frozen <see cref="FinalContractModel"/> and the verified signature images — never the catalog or current records.
/// <para>Content frozen with the current template (<see cref="ContractTemplate"/>) is laid out as a formal Vietnamese contract: national motto, parties,
/// ĐIỀU 1–10 with the structured survey, price, payment and warranty tables placed in their articles, and both signatures. Earlier content keeps its own
/// structure (its signed clauses are printed verbatim under "Điều khoản hợp đồng"); nothing is reworded or added to it.</para>
/// </summary>
public sealed class MigraDocContractPdfRenderer : IContractPdfRenderer
{
    private const string Font = "Tinos";
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly object FontLock = new();

    /// <summary>
    /// v5 (2026-12-19): a replacement purchase whose survey was carried over from the existing installation (survey source
    /// <c>CONFIRMED_ORIGINAL_SURVEY</c>) states that basis in article 2; text generated with the consolidated pricing clauses (<see cref="ContractTemplate.HasConsolidatedPricing"/>) gets one authoritative
    /// "TỔNG GIÁ TRỊ HỢP ĐỒNG" row, without the separate supply-and-installation subtotal; every other text keeps the v4 price table unchanged.
    /// v4 (2026-12-14): Tinos (Times New Roman metrics), A4 portrait, body 12 pt, title 16 pt, articles 13 pt, tables 11 pt, footer 10 pt, black-and-white;
    /// formal Vietnamese article layout for the current template; VNĐ; Vietnamese device labels. v3 (2026-12-13): customer identity, per-item warranty and free
    /// replacement, no internal identifiers. Integrity data stays in the stored package, the signing content and the PDF metadata.
    /// </summary>
    public string Version => "contract-pdf-v5 (PDFsharp-MigraDoc 6.2.4, Tinos)";

    private const double ContentWidthCm = 16.0;   // A4 21 cm − left 3 cm − right 2 cm

    public MigraDocContractPdfRenderer() => EnsureFonts();

    public byte[] Render(FinalContractModel m, IReadOnlyDictionary<Guid, byte[]> signatureImages)
    {
        var renderer = new PdfDocumentRenderer { Document = Compose(m, signatureImages) };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    /// <summary>The MigraDoc document of the contract (what <see cref="Render"/> prints); exposed so its text can be verified without parsing the PDF.</summary>
    public static Document Compose(FinalContractModel m, IReadOnlyDictionary<Guid, byte[]> signatureImages)
    {
        EnsureFonts();
        var c = m.Content;
        var document = new Document();
        document.Info.Title = $"Hợp đồng {c.ContractNumber}";
        // Integrity reference kept in the PDF metadata (not printed on the pages).
        document.Info.Subject = $"Signing document SHA-256 {m.DocumentHash}";
        document.Info.Author = c.Company.LegalName;
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = Font;
        normal.Font.Size = 12;
        normal.Font.Color = Colors.Black;
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(3);
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.Multiple;
        normal.ParagraphFormat.LineSpacing = 1.1;
        normal.ParagraphFormat.WidowControl = true;

        var section = document.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.Orientation = Orientation.Portrait;
        section.PageSetup.LeftMargin = Unit.FromCentimeter(3.0);
        section.PageSetup.RightMargin = Unit.FromCentimeter(2.0);
        section.PageSetup.TopMargin = Unit.FromCentimeter(2.0);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(2.2);
        section.PageSetup.FooterDistance = Unit.FromCentimeter(1.0);
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 10;
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.AddText($"Hợp đồng số {c.ContractNumber} – Trang ");
        footer.AddPageField();
        footer.AddText("/");
        footer.AddNumPagesField();

        if (ContractTemplate.IsCurrent(c.Terms)) RenderArticles(section, m);
        else RenderHistorical(section, m);
        Signatures(section, m, signatureImages, ContractTemplate.IsCurrent(c.Terms));
        return document;
    }

    // ================================================================== current template: formal article layout

    private static void RenderArticles(Section section, FinalContractModel m)
    {
        var c = m.Content;
        Centered(section, "CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM", 13, bold: true, after: 0);
        Centered(section, "Độc lập – Tự do – Hạnh phúc", 13, bold: true, after: 2);
        Centered(section, "———————————", 12, bold: false, after: 12);
        Centered(section, "HỢP ĐỒNG CUNG CẤP VÀ LẮP ĐẶT HỆ THỐNG ĐIỆN MẶT TRỜI", 16, bold: true, after: 4);
        Centered(section, $"Số hợp đồng: {c.ContractNumber}{(c.Version > 1 ? $" (sửa đổi lần {c.Version - 1})" : "")}", 12, bold: false, after: 2);
        if (c.References is { } r)
            Centered(section, $"Lập theo báo giá lần {r.QuotationVersion}" + (r.SurveyVersion is { } sv ? $" và biên bản khảo sát kỹ thuật lần {sv}" : ""), 12,
                bold: false, after: 8, italic: true);

        var (preamble, articles) = ContractTemplate.Parse(c.Terms!);
        foreach (var line in preamble)
        {
            if (line == "CĂN CỨ PHÁP LÝ") { SubHeading(section, "Căn cứ pháp lý"); continue; }
            var p = Body(section, line);
            p.Format.Font.Italic = true;
        }

        ArticleHeading(section, "THÔNG TIN CÁC BÊN");
        SubHeading(section, "BÊN A – BÊN CUNG CẤP VÀ LẮP ĐẶT");
        var a = Grid(section, 5.0);
        Row(a, "Tên doanh nghiệp", c.Company.LegalName);
        Row(a, "Địa chỉ", c.Company.Address);
        if (!string.IsNullOrWhiteSpace(c.Company.TaxCode)) Row(a, "Mã số thuế", c.Company.TaxCode!);
        if (!string.IsNullOrWhiteSpace(c.Company.Phone)) Row(a, "Điện thoại", c.Company.Phone!);
        if (!string.IsNullOrWhiteSpace(c.Company.Email)) Row(a, "Email", c.Company.Email!);
        // The representative is the authorized signatory who countersigned (from the signature record; never invented).
        if (m.Signatures.FirstOrDefault(x => x.Party == "COMPANY") is { } company)
        {
            Row(a, "Người đại diện", company.SignerName);
            Row(a, "Chức vụ", ContractPresentation.SignatoryTitle(company.SignatoryTitle));
        }
        KeepAll(a);

        SubHeading(section, "BÊN B – KHÁCH HÀNG");
        var b = Grid(section, 5.0);
        Row(b, "Họ và tên", Str(c.Customer, "customerName") ?? "-");
        if (ContractCustomerIdentity.IdentityNumber(c.Supplement) is { } identity) Row(b, "Số định danh cá nhân", identity);
        if (Str(c.Customer, "customerPhone") is { } phone) Row(b, "Số điện thoại", phone);
        if (Str(c.Customer, "customerEmail") is { } email) Row(b, "Email", email);
        Row(b, "Địa chỉ lắp đặt", Address(c.Customer));
        KeepAll(b);

        foreach (var article in articles)
        {
            ArticleHeading(section, $"ĐIỀU {article.Number}. {article.Title}");
            switch (article.Number)
            {
                case 2: SurveyTable(section, c); break;
                case 3: PricingTable(section, c, ContractTemplate.HasConsolidatedPricing(c.Terms)); break;
                case 4: PaymentTable(section, c, current: true); break;
            }
            Clauses(section, article.Lines, afterTable: article.Number is 2 or 3 or 4);
            if (article.Number == 6) WarrantySchedule(section, c, currentWording: true);
        }
    }

    // ================================================================== earlier content: its own structure, signed clauses verbatim

    private static void RenderHistorical(Section section, FinalContractModel m)
    {
        var c = m.Content;
        Centered(section, "HỢP ĐỒNG CUNG CẤP VÀ LẮP ĐẶT HỆ THỐNG ĐIỆN MẶT TRỜI", 16, bold: true, after: 4);
        Centered(section, $"Số hợp đồng: {c.ContractNumber}{(c.Version > 1 ? $" (sửa đổi lần {c.Version - 1})" : "")} · Ngày hoàn tất ký: {m.FinalizedAtLocal:dd/MM/yyyy}",
            12, bold: false, after: 8);
        if (c.References is { } r)
            Body(section, $"Hợp đồng được lập theo báo giá lần {r.QuotationVersion}" + (r.SurveyVersion is { } sv ? $" và biên bản khảo sát kỹ thuật lần {sv}." : "."));

        ArticleHeading(section, "1. Các bên tham gia hợp đồng");
        var parties = Grid(section, 5.4);
        Row(parties, "Bên A (bên bán)", c.Company.LegalName);
        Row(parties, "Địa chỉ", c.Company.Address);
        if (!string.IsNullOrWhiteSpace(c.Company.TaxCode)) Row(parties, "Mã số thuế", c.Company.TaxCode!);
        if (!string.IsNullOrWhiteSpace(c.Company.Phone) || !string.IsNullOrWhiteSpace(c.Company.Email))
            Row(parties, "Liên hệ", string.Join(" · ", new[] { c.Company.Phone, c.Company.Email }.Where(x => !string.IsNullOrWhiteSpace(x))));
        Row(parties, "Bên B", "Khách hàng (bên mua)");
        Row(parties, ContractCustomerIdentity.FullNameLabel, Str(c.Customer, "customerName") ?? "-");
        if (ContractCustomerIdentity.IdentityNumber(c.Supplement) is { } identity) Row(parties, ContractCustomerIdentity.IdentityNumberLabel, identity);
        var contact = string.Join(" · ", new[] { Str(c.Customer, "customerPhone"), Str(c.Customer, "customerEmail") }.Where(x => x is not null));
        if (contact.Length > 0) Row(parties, "Liên hệ", contact);
        Row(parties, "Địa chỉ lắp đặt", Address(c.Customer));

        ArticleHeading(section, "2. Khảo sát kỹ thuật và cấu hình hệ thống");
        SurveyTable(section, c);
        ArticleHeading(section, "3. Thiết bị, dịch vụ và giá trị hợp đồng");
        PricingTable(section, c, consolidated: false);
        ArticleHeading(section, "4. Điều khoản thanh toán");
        PaymentTable(section, c, current: false);
        ArticleHeading(section, "5. Bảo hành và đổi mới miễn phí");
        if (c.InstallationWarrantyMonths is { } months) Body(section, $"Bảo hành thi công lắp đặt: {months} tháng.");
        WarrantySchedule(section, c, currentWording: false);
        ArticleHeading(section, "6. Điều khoản hợp đồng");
        foreach (var paragraph in (c.Terms ?? "").Replace("\r\n", "\n").Split('\n'))
            if (!string.IsNullOrWhiteSpace(paragraph))
            {
                var text = paragraph.TrimEnd();
                var clause = Body(section, text);
                // Clause titles (upper-case lines) are kept with the clause that follows.
                if (text == text.ToUpper(Vi) && text.Any(char.IsLetter)) { clause.Format.Font.Bold = true; clause.Format.SpaceBefore = Unit.FromPoint(4); clause.Format.KeepWithNext = true; }
            }
    }

    // ================================================================== structured blocks (frozen snapshot values only)

    private static void SurveyTable(Section section, ContractSigningContent c)
    {
        var tech = Grid(section, 5.0);
        if (c.TechnicalSurvey is { } s)
        {
            // Replacement purchase (2026-12-19): the measurements were carried over from the existing installation's survey and confirmed on site — stated as
            // such, never as a new measurement. Content frozen with any other source prints exactly as before.
            if (s.Source == SmartSolar.Modules.OnSiteSurveys.TechnicalDataSources.ConfirmedOriginalSurvey)
                Row(tech, "Cơ sở số liệu khảo sát", "Kế thừa biên bản khảo sát kỹ thuật của hệ thống hiện hữu; kỹ thuật viên xác nhận tại chỗ thiết bị thay thế không cần "
                    + "thay đổi kết cấu, đấu nối điện hay cấu hình hệ thống và đánh giá lại ba tiêu chí");
            // 2026-12-21: the original survey reused as it stands (no new site survey, no on-site re-assessment) — stated as such.
            if (s.Source == SmartSolar.Modules.OnSiteSurveys.TechnicalDataSources.ReusedOriginalSurvey)
                Row(tech, "Cơ sở số liệu khảo sát", "Kế thừa nguyên trạng biên bản khảo sát kỹ thuật của hệ thống hiện hữu (số liệu, ba tiêu chí và kết luận; không khảo sát "
                    + "lại); kỹ thuật viên xác nhận từ kết quả chẩn đoán thiết bị thay thế không cần thay đổi kết cấu, đấu nối điện hay cấu hình hệ thống");
            Row(tech, "Kết luận khảo sát", $"{ContractPresentation.Feasibility(s.Feasibility)}{(s.FeasibilityReasons is { } why ? $" — {why}" : "")}");
            Row(tech, "Kết cấu mái", ContractPresentation.Suitability(s.StructuralSuitability));
            Row(tech, "Khả năng đấu nối điện", ContractPresentation.Suitability(s.ElectricalSuitability));
            if (s.FireSafetySuitability is not null) Row(tech, "Phòng cháy chữa cháy", ContractPresentation.Suitability(s.FireSafetySuitability));
            var roof = new List<string>();
            if (s.RoofType is not null) roof.Add(ContractPresentation.Roof(s.RoofType));
            if (s.RoofMaterial is not null) roof.Add($"vật liệu {ContractPresentation.Roof(s.RoofMaterial).ToLower(Vi)}");
            if (s.RoofCondition is not null) roof.Add($"tình trạng {ContractPresentation.RoofCondition(s.RoofCondition).ToLower(Vi)}");
            if (s.UsableAreaM2 is { } area) roof.Add($"diện tích sử dụng {area.ToString("0.##", Vi)} m²");
            if (s.TiltDegree is { } tilt) roof.Add($"độ nghiêng {tilt.ToString("0.#", Vi)}°");
            if (s.AzimuthDegree is { } azimuth) roof.Add($"hướng {azimuth.ToString("0.#", Vi)}°");
            if (roof.Count > 0) Row(tech, "Mái lắp đặt", string.Join("; ", roof));
            if (s.SafetyRequirements is { } safety) Row(tech, "Yêu cầu an toàn", safety);
        }
        if (c.Configuration is { } cfg)
            Row(tech, "Cấu hình hệ thống", $"{cfg.PanelQuantity.ToString("0.##", Vi)} tấm pin; công suất "
                + (cfg.SystemCapacityKwp is { } kwp ? $"{kwp.ToString("0.###", Vi)} kWp" : "chưa xác định"));
        if (c.EstimatedProduction is { } e)
            Row(tech, "Sản lượng ước tính (mô phỏng)",
                $"{(e.EstimatedAnnualEnergyKwh is { } kwh ? $"{kwh.ToString("N0", Vi)} kWh/năm" : "không có")} cho {e.EstimatedCapacityKwp.ToString("0.###", Vi)} kWp — {e.Disclaimer}");
        if (tech.Rows.Count == 0) Row(tech, "Kết quả khảo sát", "Không có dữ liệu trong nội dung đã ký");
        KeepHead(tech);
    }

    /// <param name="consolidated">The signed text states one contract total (<see cref="ContractTemplate.HasConsolidatedPricing"/>): the frozen installation
    /// amount ("totalAmount" of the pricing snapshot) is not printed as its own row, since the contract total already includes it. Lines, subtotal, discount,
    /// tax and the bundled packages are printed in both layouts; earlier signed text keeps its "Giá trị cung cấp và lắp đặt" row.</param>
    private static void PricingTable(Section section, ContractSigningContent c, bool consolidated)
    {
        var currency = Currency(c.Currency);
        var lines = section.AddTable();
        Style(lines);
        foreach (var w in new[] { 1.0, 5.6, 1.6, 1.6, 2.9, 3.3 }) lines.AddColumn(Unit.FromCentimeter(w));
        Header(lines, "STT", "Hạng mục", "Đơn vị", "Số lượng", $"Đơn giá ({currency})", $"Thành tiền ({currency})");
        if (c.Pricing.TryGetProperty("lines", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var l in items.EnumerateArray())
            {
                var row = Cells(lines, Str(l, "lineNumber") ?? "", $"{Str(l, "name")}{Brand(l)}", ContractPresentation.Unit(Str(l, "unit")), Num(l, "quantity", "0.##"),
                    Money(l, "unitPrice"), Money(l, "lineTotal"));
                row.Cells[0].Format.Alignment = ParagraphAlignment.Center;
                foreach (var i in new[] { 3, 4, 5 }) row.Cells[i].Format.Alignment = ParagraphAlignment.Right;
            }
        KeepTogether(lines);
        var totals = section.AddTable();
        Style(totals);
        totals.AddColumn(Unit.FromCentimeter(ContentWidthCm - 4.5));
        totals.AddColumn(Unit.FromCentimeter(4.5));
        foreach (var (key, label) in new[] { ("subtotal", "Tạm tính"), ("discountAmount", "Chiết khấu"), ("taxAmount", "Thuế"), ("totalAmount", "Giá trị cung cấp và lắp đặt"),
                     ("servicePackagesTotal", "Gói dịch vụ kèm theo") })
            if (!(consolidated && key == "totalAmount") && c.Pricing.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number) Row(totals, label, $"{v.GetDecimal().ToString("N0", Vi)} {currency}", right: true);
        Row(totals, "TỔNG GIÁ TRỊ HỢP ĐỒNG", $"{c.TotalAmount.ToString("N0", Vi)} {currency}", bold: true, right: true);
        KeepAll(totals);
    }

    private static void PaymentTable(Section section, ContractSigningContent c, bool current)
    {
        var pay = section.AddTable();
        Style(pay);
        foreach (var w in new[] { 1.2, 4.6, 3.4, 6.8 }) pay.AddColumn(Unit.FromCentimeter(w));
        Header(pay, "Đợt", "Nội dung", "Số tiền", "Thời điểm thanh toán");
        // Amounts and timing exactly as frozen in the signing content (earlier content defers to its own signed clauses).
        foreach (var i in c.PaymentObligations)
        {
            var percent = c.TotalAmount > 0 ? Math.Round(i.Amount * 100m / c.TotalAmount, 0, MidpointRounding.AwayFromZero) : 0m;
            // The current template words both installments as payments of the contract value (article 4.1); earlier documents keep their own labels.
            var kind = i.Kind == "DEPOSIT" ? (current ? $"Thanh toán {percent:0}% giá trị hợp đồng" : $"Đặt cọc {percent:0}%")
                : i.Kind == "BALANCE" ? (current ? $"Thanh toán {percent:0}% giá trị hợp đồng còn lại" : $"Thanh toán {percent:0}% còn lại")
                : ContractPresentation.InstallmentKind(i.Kind);
            var row = Cells(pay, i.Sequence.ToString(CultureInfo.InvariantCulture), kind, $"{i.Amount.ToString("N0", Vi)} {Currency(c.Currency)}",
                ContractPresentation.PaymentTiming(i));
            row.Cells[0].Format.Alignment = ParagraphAlignment.Center;
            row.Cells[2].Format.Alignment = ParagraphAlignment.Right;
        }
        KeepTogether(pay);
    }

    private static void WarrantySchedule(Section section, ContractSigningContent c, bool currentWording)
    {
        foreach (var w in c.WarrantySchedule)
        {
            var workmanship = w.Category == "INSTALLATION_WORKMANSHIP";
            var title = section.AddParagraph();
            title.Format.SpaceBefore = Unit.FromPoint(8);
            title.Format.KeepWithNext = true;
            title.AddFormattedText(workmanship ? "Bảo hành thi công lắp đặt" : w.Name, TextFormat.Bold);
            if (!workmanship) title.AddFormattedText($" – {ContractPresentation.WarrantyCategory(w.Category)}", TextFormat.Italic);
            SubHeading(section, "Chính sách bảo hành");
            var g = Grid(section, 4.6);
            Row(g, "Thiết bị được bảo hành", workmanship ? "Công việc thi công, lắp đặt hệ thống" : Device(w));
            Row(g, "Đơn vị bảo hành", w.ProviderName ?? ContractPresentation.WarrantyProvider(w.Provider));
            if (w.Status == "POLICY_MISSING")
            {
                Row(g, "Thời hạn bảo hành", "Chưa có chính sách bảo hành tại thời điểm lập hợp đồng");
                KeepHead(g);
                continue;
            }
            Row(g, "Thời hạn bảo hành", w.DurationMonths is { } d ? $"{d:00} tháng" : "-");
            Row(g, "Thời điểm bắt đầu", ContractPresentation.StartRule(w.StartRule));
            var scope = new List<string>();
            if (w.CoveredFaults.Count > 0) scope.Add(string.Join("; ", w.CoveredFaults.Select(f => f.Name)));
            if (w.RemedyScope.Count > 0) scope.Add("Phương thức khắc phục: " + string.Join(", ", w.RemedyScope.Select(ContractPresentation.Remedy)));
            Row(g, "Phạm vi bảo hành", scope.Count == 0 ? "-" : string.Join("\n", scope));
            var conditions = new List<string>();
            if (w.Conditions is { } cond) conditions.Add(cond);
            if (w.RequiredEvidence is { } ev) conditions.Add("Hồ sơ cần có: " + ev);
            if (conditions.Count > 0) Row(g, "Điều kiện bảo hành", string.Join("\n", conditions));
            var excluded = new List<string>();
            if (w.ExcludedFaults.Count > 0) excluded.Add(string.Join("; ", w.ExcludedFaults.Select(f => f.Name)));
            if (w.Exclusions is { } x) excluded.Add(x);
            if (excluded.Count > 0) Row(g, "Trường hợp loại trừ", string.Join("\n", excluded));
            KeepHead(g);
            if (workmanship || w.Category != "MANUFACTURER") continue;

            // Free replacement: only as agreed in the frozen snapshot (never inferred from the warranty period, a failed repair or the catalog).
            SubHeading(section, "Chính sách đổi mới miễn phí");
            var free = Grid(section, 4.6);
            if (w.ReplacementTermsModel == "INDEPENDENT" && w.ReplacementDurationMonths is { } replacement)
            {
                Row(free, "Thời hạn đổi mới", ContractPresentation.PeriodFrom(replacement, w.StartRule));
                Row(free, "Lỗi được đổi mới", w.ReplacementEligibleFaults is { Count: > 0 } rf ? string.Join("; ", rf.Select(f => f.Name)) : "-");
                // The policy's own conditions when it states them; otherwise the rule of the agreed policy (current template) or the wording of the earlier template.
                Row(free, "Điều kiện đổi mới", w.ReplacementConditions ?? (currentWording
                    ? "Thiết bị có lỗi thuộc danh mục đổi mới, phát sinh trong thời hạn đổi mới, có bằng chứng kiểm tra thực tế và không sửa chữa được; quyền đổi mới được xác định theo chính sách đã thỏa thuận."
                    : "Lỗi do nhà sản xuất được xác nhận, có đủ bằng chứng và được SmartSolar phê duyệt."));
                Row(free, "Trường hợp loại trừ", w.ReplacementExclusions ?? "-");
            }
            else if (w.ReplacementTermsModel == "INDEPENDENT")
                Row(free, "Đổi mới miễn phí", "Không áp dụng");
            else
                Row(free, "Đổi mới miễn phí", w.RemedyScope.Contains("REPLACEMENT")
                    ? "Không có thời hạn đổi mới riêng. Việc thay thế thiết bị được thực hiện theo phương thức khắc phục \"Thay thế\" của chính sách bảo hành nêu trên."
                    : "Không áp dụng: chính sách bảo hành của thiết bị không có phương thức thay thế.");
            KeepHead(free);
        }
    }

    /// <summary>
    /// Two aligned columns — Bên A's authorized signatory (name, Vietnamese title, signature, date) and Bên B (name, signature, date) — kept together on one
    /// page. A party without a signature record shows an empty block (never a signature it did not give). The handwritten signatures are images bound to
    /// authenticated accounts; the document does not describe them as certified digital signatures.
    /// </summary>
    private static void Signatures(Section section, FinalContractModel m, IReadOnlyDictionary<Guid, byte[]> signatureImages, bool current)
    {
        var heading = section.AddParagraph(current ? "CHỮ KÝ CỦA CÁC BÊN" : "7. Chữ ký của các bên");
        heading.Format.Font.Size = 13;
        heading.Format.Font.Bold = true;
        heading.Format.Alignment = current ? ParagraphAlignment.Center : ParagraphAlignment.Left;
        heading.Format.SpaceBefore = Unit.FromPoint(12);
        heading.Format.SpaceAfter = Unit.FromPoint(6);
        heading.Format.KeepWithNext = true;

        var table = section.AddTable();
        table.Borders.Visible = false;
        table.AddColumn(Unit.FromCentimeter(ContentWidthCm / 2));
        table.AddColumn(Unit.FromCentimeter(ContentWidthCm / 2));
        var head = table.AddRow();
        var body = table.AddRow();
        head.KeepWith = 1;   // the headings and both signature blocks stay on one page
        var company = m.Signatures.FirstOrDefault(x => x.Party == "COMPANY");
        var customer = m.Signatures.FirstOrDefault(x => x.Party == "CUSTOMER");
        foreach (var (signature, index, title) in new[]
                 {
                     (company, 0, current ? "ĐẠI DIỆN BÊN A" : "ĐẠI DIỆN SMARTSOLAR"),
                     (customer, 1, current ? "BÊN B – KHÁCH HÀNG" : "KHÁCH HÀNG"),
                 })
        {
            var top = head.Cells[index].AddParagraph(title);
            top.Format.Font.Bold = true;
            top.Format.Alignment = ParagraphAlignment.Center;
            var cell = body.Cells[index];
            cell.Format.Alignment = ParagraphAlignment.Center;
            if (signature is null)
            {
                cell.AddParagraph("(chưa ký)").Format.SpaceBefore = Unit.FromCentimeter(1.5);
                continue;
            }
            // Both columns have the same line count above the image so the two signatures start at the same height.
            cell.AddParagraph(index == 0 ? $"Chức vụ: {ContractPresentation.SignatoryTitle(signature.SignatoryTitle)}" : " ");
            if (signatureImages.TryGetValue(signature.SignatureFileId, out var bytes))
            {
                var holder = cell.AddParagraph();
                holder.Format.SpaceBefore = Unit.FromPoint(2);
                holder.Format.SpaceAfter = Unit.FromPoint(2);
                var image = holder.AddImage("base64:" + Convert.ToBase64String(bytes));
                // Never stretched: 1.8 cm high with the image's own aspect ratio, or fitted to the column width when that would be too wide.
                if (ImageSize(bytes) is { } size && size.Width > 0 && size.Height > 0 && 1.8 * size.Width / size.Height > MaxSignatureWidthCm)
                    image.Width = Unit.FromCentimeter(MaxSignatureWidthCm);
                else image.Height = Unit.FromCentimeter(1.8);
                image.LockAspectRatio = true;
            }
            var name = cell.AddParagraph(signature.SignerName);
            name.Format.Font.Bold = true;
            cell.AddParagraph($"Ngày ký: {signature.SignedAtLocal:dd/MM/yyyy} lúc {signature.SignedAtLocal:HH:mm}");
        }
    }

    private const double MaxSignatureWidthCm = 7.2;

    /// <summary>Pixel size of a PNG or JPEG signature image (null for another format: the fixed height is used).</summary>
    private static (int Width, int Height)? ImageSize(byte[] b)
    {
        if (b.Length > 24 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
            return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
        if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8)
            for (var i = 2; i + 9 < b.Length;)
            {
                if (b[i] != 0xFF) { i++; continue; }
                var marker = b[i + 1];
                var length = (b[i + 2] << 8) | b[i + 3];
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                    return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                i += 2 + length;
            }
        return null;
    }

    // ------------------------------------------------------------------ layout helpers

    private static void Centered(Section section, string text, double size, bool bold, double after, bool italic = false)
    {
        var p = section.AddParagraph(text);
        p.Format.Font.Size = size;
        p.Format.Font.Bold = bold;
        p.Format.Font.Italic = italic;
        p.Format.Alignment = ParagraphAlignment.Center;
        p.Format.SpaceAfter = Unit.FromPoint(after);
        p.Format.KeepWithNext = true;
    }

    private static void ArticleHeading(Section section, string text)
    {
        var p = section.AddParagraph(text);
        p.Format.Font.Size = 13;
        p.Format.Font.Bold = true;
        p.Format.SpaceBefore = Unit.FromPoint(10);
        p.Format.SpaceAfter = Unit.FromPoint(4);
        p.Format.KeepWithNext = true;   // a heading never stays alone at the bottom of a page
    }

    private static void SubHeading(Section section, string text)
    {
        var p = section.AddParagraph(text);
        p.Format.Font.Bold = true;
        p.Format.Font.Italic = true;
        p.Format.SpaceBefore = Unit.FromPoint(4);
        p.Format.SpaceAfter = Unit.FromPoint(2);
        p.Format.KeepWithNext = true;
    }

    private static Paragraph Body(Section section, string text)
    {
        var p = section.AddParagraph(text);
        p.Format.Alignment = ParagraphAlignment.Justify;
        return p;
    }

    /// <summary>Clause lines of an article, as signed: numbered clauses justified, list items ("– ") indented.</summary>
    private static void Clauses(Section section, IReadOnlyList<string> lines, bool afterTable = false)
    {
        foreach (var line in lines)
        {
            var p = Body(section, line);
            if (afterTable && line == lines[0]) p.Format.SpaceBefore = Unit.FromPoint(6);
            if (line.StartsWith("– ", StringComparison.Ordinal))
            {
                p.Format.LeftIndent = Unit.FromCentimeter(0.6);
            }
        }
    }

    private static string Device(ContractWarrantyItemView w)
    {
        var parts = new List<string> { w.Name };
        if (w.Manufacturer is { } maker) parts.Add($"nhà sản xuất {maker}");
        if (w.Model is { } model) parts.Add($"mẫu thiết bị {model}");
        if (w.Quantity > 0) parts.Add($"số lượng {w.Quantity.ToString("0.##", Vi)}");
        return string.Join(" — ", parts);
    }

    private static string Address(JsonElement customer)
    {
        var text = string.Join(", ", new[] { Str(customer, "propertyName"), Str(customer, "streetLine"), Str(customer, "district"), Str(customer, "province") }
            .Where(x => x is not null));
        return text.Length == 0 ? "-" : text;
    }

    /// <summary>Currency as written in Vietnamese documents (VND → VNĐ); another code is shown as stored.</summary>
    private static string Currency(string? code) => string.Equals(code, "VND", StringComparison.OrdinalIgnoreCase) ? "VNĐ" : code ?? "";

    private static void Style(Table table)
    {
        table.Borders.Width = 0.5;
        table.Borders.Color = Colors.Black;
        table.Format.Font.Size = 11;
        table.LeftPadding = table.RightPadding = Unit.FromPoint(4);
        table.TopPadding = table.BottomPadding = Unit.FromPoint(2);
    }

    private static Table Grid(Section section, double labelCm)
    {
        var table = section.AddTable();
        Style(table);
        table.AddColumn(Unit.FromCentimeter(labelCm));
        table.AddColumn(Unit.FromCentimeter(ContentWidthCm - labelCm));
        return table;
    }

    private static void Row(Table table, string label, string value, bool bold = false, bool right = false)
    {
        var row = table.AddRow();
        row.Cells[0].AddParagraph(label).Format.Font.Bold = true;
        var p = row.Cells[1].AddParagraph(value);
        if (bold) p.Format.Font.Bold = true;
        if (right) p.Format.Alignment = ParagraphAlignment.Right;
    }

    /// <summary>A heading row repeated on every page the table continues on.</summary>
    private static void Header(Table table, params string[] titles)
    {
        var row = table.AddRow();
        row.HeadingFormat = true;
        for (var i = 0; i < titles.Length; i++)
        {
            var p = row.Cells[i].AddParagraph(titles[i]);
            p.Format.Font.Bold = true;
            p.Format.Alignment = ParagraphAlignment.Center;
        }
    }

    /// <summary>Keeps a short table (≤ 12 rows) on one page; a longer one may continue on the next page (its rows never split; the header repeats).</summary>
    private static void KeepTogether(Table table)
    {
        if (table.Rows.Count is > 1 and <= 12) table.Rows[0].KeepWith = table.Rows.Count - 1;
    }

    /// <summary>A small key-value table that always stays on one page.</summary>
    private static void KeepAll(Table table)
    {
        if (table.Rows.Count > 1) table.Rows[0].KeepWith = table.Rows.Count - 1;
    }

    /// <summary>A long key-value table may continue on the next page (rows never split); its first rows stay with the heading above it.</summary>
    private static void KeepHead(Table table)
    {
        if (table.Rows.Count > 1) table.Rows[0].KeepWith = Math.Min(2, table.Rows.Count - 1);
    }

    private static Row Cells(Table table, params string[] values)
    {
        var row = table.AddRow();
        for (var i = 0; i < values.Length; i++) row.Cells[i].AddParagraph(values[i]);
        return row;
    }

    private static string? Str(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) is { Length: > 0 } text ? text : null
            : null;

    private static string Num(JsonElement element, string name, string format)
        => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal().ToString(format, Vi) : "";

    private static string Money(JsonElement element, string name) => Num(element, name, "N0");

    private static string Brand(JsonElement line)
        => (Str(line, "brand"), Str(line, "model")) is var (brand, model) && (brand ?? model) is not null ? $" ({string.Join(" ", new[] { brand, model }.Where(x => x is not null))})" : "";

    // ------------------------------------------------------------------ fonts

    private static void EnsureFonts()
    {
        lock (FontLock)
        {
            if (GlobalFontSettings.FontResolver is not EmbeddedTinosFontResolver) GlobalFontSettings.FontResolver = new EmbeddedTinosFontResolver();
        }
    }

    /// <summary>
    /// Resolves every family to the embedded Tinos faces (regular, bold, italic, bold-italic: real faces, never simulated), independent of the host fonts — the
    /// same bytes on macOS, Windows and Linux containers. The faces are embedded (subset) in every PDF.
    /// </summary>
    private sealed class EmbeddedTinosFontResolver : IFontResolver
    {
        private static readonly Dictionary<string, Lazy<byte[]>> Faces = new[] { "Regular", "Bold", "Italic", "BoldItalic" }
            .ToDictionary(f => $"Tinos-{f}", f => new Lazy<byte[]>(() => Load($"SmartSolar.Fonts.Tinos-{f}.ttf")));

        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
            => new(bold && italic ? "Tinos-BoldItalic" : bold ? "Tinos-Bold" : italic ? "Tinos-Italic" : "Tinos-Regular", false, false);

        public byte[]? GetFont(string faceName) => (Faces.TryGetValue(faceName, out var face) ? face : Faces["Tinos-Regular"]).Value;

        private static byte[] Load(string resource)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"Embedded font {resource} is missing.");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }
}
