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
/// Server-side PDF of a finalized (in-app signed) contract, rendered with PDFsharp / MigraDoc (MIT) and the embedded Noto Sans fonts (SIL OFL 1.1) so Vietnamese
/// text renders correctly on any host. Uses only the frozen <see cref="FinalContractModel"/> and the verified signature images — never the catalog or current
/// records. States that the handwritten signatures are images bound to authenticated accounts, not certified digital signatures.
/// </summary>
public sealed class MigraDocContractPdfRenderer : IContractPdfRenderer
{
    private const string Font = "NotoSans";
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly object FontLock = new();

    /// <summary>v3 (2026-12-13): customer identity in the parties section (account name + personal identification number), warranty and free replacement
    /// as separate policies per equipment item, no internal policy version / source / template identifiers. Integrity data (document / signature SHA-256,
    /// approval revision, signing session) and the policy references stay in the stored package, the signing content and the PDF metadata, not on pages.</summary>
    public string Version => "contract-pdf-v3 (PDFsharp-MigraDoc 6.2.4, Noto Sans)";

    public MigraDocContractPdfRenderer() => EnsureFonts();

    public byte[] Render(FinalContractModel m, IReadOnlyDictionary<Guid, byte[]> signatureImages)
    {
        var c = m.Content;
        var document = new Document();
        document.Info.Title = $"Hợp đồng {c.ContractNumber}";
        // Integrity reference kept in the PDF metadata (not printed on the pages).
        document.Info.Subject = $"Signing document SHA-256 {m.DocumentHash}";
        document.Info.Author = c.Company.LegalName;
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = Font;
        normal.Font.Size = 9.5;
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(2);
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.Multiple;
        normal.ParagraphFormat.LineSpacing = 1.05;

        var section = document.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromCentimeter(2.0);
        section.PageSetup.TopMargin = Unit.FromCentimeter(1.8);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(2.2);
        section.PageSetup.FooterDistance = Unit.FromCentimeter(1.0);
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 8;
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.AddText($"Hợp đồng {c.ContractNumber} | Trang ");
        footer.AddPageField();
        footer.AddText("/");
        footer.AddNumPagesField();

        Title(section, "HỢP ĐỒNG CUNG CẤP VÀ LẮP ĐẶT HỆ THỐNG ĐIỆN MẶT TRỜI");
        var sub = section.AddParagraph();
        sub.Format.Alignment = ParagraphAlignment.Center;
        sub.Format.SpaceAfter = Unit.FromPoint(8);
        sub.AddText($"Số hợp đồng: {c.ContractNumber}{(c.Version > 1 ? $" (sửa đổi lần {c.Version - 1})" : "")} · Ngày hoàn tất ký: {m.FinalizedAtLocal:dd/MM/yyyy}");
        if (c.References is { } r)
            Line(section, $"Hợp đồng được lập theo báo giá lần {r.QuotationVersion}" + (r.SurveyVersion is { } sv ? $" và biên bản khảo sát kỹ thuật lần {sv}." : "."));

        Heading(section, "1. Các bên tham gia hợp đồng");
        var parties = Grid(section, 5.4, 11.6);
        Row(parties, "Bên A (bên bán)", c.Company.LegalName);
        Row(parties, "Địa chỉ", c.Company.Address);
        if (!string.IsNullOrWhiteSpace(c.Company.TaxCode)) Row(parties, "Mã số thuế", c.Company.TaxCode!);
        if (!string.IsNullOrWhiteSpace(c.Company.Phone) || !string.IsNullOrWhiteSpace(c.Company.Email))
            Row(parties, "Liên hệ", string.Join(" · ", new[] { c.Company.Phone, c.Company.Email }.Where(x => !string.IsNullOrWhiteSpace(x))));
        Row(parties, "Bên B", "Khách hàng (bên mua)");
        Row(parties, ContractCustomerIdentity.FullNameLabel, Str(c.Customer, "customerName") ?? "-");
        if (ContractCustomerIdentity.IdentityNumber(c.Supplement) is { } identity) Row(parties, ContractCustomerIdentity.IdentityNumberLabel, identity);
        var customerContact = string.Join(" · ", new[] { Str(c.Customer, "customerPhone"), Str(c.Customer, "customerEmail") }.Where(x => x is not null));
        if (customerContact.Length > 0) Row(parties, "Liên hệ", customerContact);
        Row(parties, "Địa chỉ lắp đặt", string.Join(", ", new[] { Str(c.Customer, "propertyName"), Str(c.Customer, "streetLine"), Str(c.Customer, "district"),
            Str(c.Customer, "province") }.Where(x => x is not null)));

        Heading(section, "2. Khảo sát kỹ thuật và cấu hình hệ thống");
        var tech = Grid(section, 5.2, 11.8);
        if (c.TechnicalSurvey is { } s)
        {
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

        Heading(section, "3. Thiết bị, dịch vụ và giá trị hợp đồng");
        var lines = section.AddTable();
        Style(lines);
        foreach (var w in new[] { 0.8, 7.0, 1.5, 1.3, 3.0, 3.4 }) lines.AddColumn(Unit.FromCentimeter(w));
        Header(lines, "STT", "Hạng mục", "Đơn vị", "SL", "Đơn giá (VND)", "Thành tiền (VND)");
        if (c.Pricing.TryGetProperty("lines", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var l in items.EnumerateArray())
            {
                var row = Cells(lines, Str(l, "lineNumber") ?? "", $"{Str(l, "name")}{Brand(l)}", ContractPresentation.Unit(Str(l, "unit")), Num(l, "quantity", "0.##"),
                    Money(l, "unitPrice"), Money(l, "lineTotal"));
                foreach (var i in new[] { 3, 4, 5 }) row.Cells[i].Format.Alignment = ParagraphAlignment.Right;
            }
        var totals = Grid(section, 12.5, 4.5);
        foreach (var (key, label) in new[] { ("subtotal", "Tạm tính"), ("discountAmount", "Chiết khấu"), ("taxAmount", "Thuế"), ("totalAmount", "Giá trị lắp đặt"),
                     ("servicePackagesTotal", "Gói dịch vụ kèm theo") })
            if (c.Pricing.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number) Row(totals, label, $"{v.GetDecimal().ToString("N0", Vi)} {c.Currency}", right: true);
        Row(totals, "TỔNG GIÁ TRỊ HỢP ĐỒNG", $"{c.TotalAmount.ToString("N0", Vi)} {c.Currency}", bold: true, right: true);

        Heading(section, "4. Điều khoản thanh toán");
        var pay = section.AddTable();
        Style(pay);
        foreach (var w in new[] { 1.2, 4.8, 3.6, 7.4 }) pay.AddColumn(Unit.FromCentimeter(w));
        Header(pay, "Đợt", "Loại", "Số tiền", "Thời điểm thanh toán");
        // Amounts and (for content frozen since 2026-12-13) the timing stated in the signed content; earlier content defers to its own clauses (section 6).
        foreach (var i in c.PaymentObligations)
        {
            var percent = c.TotalAmount > 0 ? Math.Round(i.Amount * 100m / c.TotalAmount, 0, MidpointRounding.AwayFromZero) : 0m;
            var kind = i.Kind == "DEPOSIT" ? $"Đặt cọc {percent:0}%" : i.Kind == "BALANCE" ? $"Thanh toán {percent:0}% còn lại" : ContractPresentation.InstallmentKind(i.Kind);
            var row = Cells(pay, i.Sequence.ToString(CultureInfo.InvariantCulture), kind, $"{i.Amount.ToString("N0", Vi)} {c.Currency}", ContractPresentation.PaymentTiming(i));
            row.Cells[2].Format.Alignment = ParagraphAlignment.Right;
        }
        KeepTogether(pay);

        Heading(section, "5. Bảo hành và đổi mới miễn phí");
        if (c.InstallationWarrantyMonths is { } months) Line(section, $"Bảo hành thi công lắp đặt: {months} tháng.");
        foreach (var w in c.WarrantySchedule)
        {
            var workmanship = w.Category == "INSTALLATION_WORKMANSHIP";
            var p = section.AddParagraph();
            p.Format.SpaceBefore = Unit.FromPoint(6);
            p.Format.KeepWithNext = true;
            p.AddFormattedText(workmanship ? "Bảo hành thi công lắp đặt" : w.Name, TextFormat.Bold);
            SubHeading(section, "Chính sách bảo hành");
            var g = Grid(section, 4.6, 12.4);
            Row(g, "Thiết bị được bảo hành", workmanship ? "Công việc thi công, lắp đặt hệ thống" : Device(w));
            Row(g, "Đơn vị bảo hành", w.ProviderName ?? ContractPresentation.WarrantyProvider(w.Provider));
            if (w.Status == "POLICY_MISSING")
            {
                Row(g, "Thời hạn bảo hành", "Chưa có chính sách bảo hành tại thời điểm lập hợp đồng");
                KeepHead(g);
                continue;
            }
            Row(g, "Thời hạn bảo hành", w.DurationMonths is { } d ? $"{d} tháng" : "-");
            Row(g, "Thời điểm bắt đầu bảo hành", ContractPresentation.StartRule(w.StartRule));
            var scope = new List<string>();
            if (w.CoveredFaults.Count > 0) scope.Add("Lỗi được bảo hành: " + string.Join("; ", w.CoveredFaults.Select(f => f.Name)));
            if (w.RemedyScope.Count > 0) scope.Add("Phương thức khắc phục: " + string.Join(", ", w.RemedyScope.Select(ContractPresentation.Remedy)));
            Row(g, "Phạm vi bảo hành", scope.Count == 0 ? "-" : string.Join("\n", scope));
            if (w.Conditions is { } cond) Row(g, "Điều kiện bảo hành", cond);
            var excluded = new List<string>();
            if (w.ExcludedFaults.Count > 0) excluded.Add(string.Join("; ", w.ExcludedFaults.Select(f => f.Name)));
            if (w.Exclusions is { } x) excluded.Add(x);
            if (excluded.Count > 0) Row(g, "Trường hợp không được bảo hành", string.Join("\n", excluded));
            if (w.RequiredEvidence is { } ev) Row(g, "Hồ sơ và bằng chứng cần thiết", ev);
            KeepHead(g);
            if (workmanship || w.Category != "MANUFACTURER") continue;

            // Free replacement: only as agreed in the frozen snapshot (never inferred from the warranty period, a failed repair or the catalog).
            SubHeading(section, "Chính sách đổi mới miễn phí");
            var free = Grid(section, 4.6, 12.4);
            if (w.ReplacementTermsModel == "INDEPENDENT" && w.ReplacementDurationMonths is { } replacement)
            {
                Row(free, "Thời hạn đổi mới miễn phí", $"{replacement} tháng, tính từ thời điểm bắt đầu bảo hành của thiết bị (độc lập với thời hạn bảo hành)");
                Row(free, "Các lỗi được đổi mới", w.ReplacementEligibleFaults is { Count: > 0 } rf ? string.Join("; ", rf.Select(f => f.Name)) : "-");
                Row(free, "Điều kiện đổi mới", w.ReplacementConditions ?? "Lỗi do nhà sản xuất được xác nhận, có đủ bằng chứng và được SmartSolar phê duyệt.");
                if (w.ReplacementExclusions is { } rx) Row(free, "Trường hợp không được đổi mới", rx);
            }
            else if (w.ReplacementTermsModel == "INDEPENDENT")
                Row(free, "Đổi mới miễn phí", "Không áp dụng: hợp đồng không có thỏa thuận đổi mới miễn phí cho thiết bị này.");
            else
                Row(free, "Đổi mới miễn phí", w.RemedyScope.Contains("REPLACEMENT")
                    ? "Không có thời hạn đổi mới riêng. Việc thay thế thiết bị được thực hiện theo phương thức khắc phục \"Thay thế\" của chính sách bảo hành nêu trên."
                    : "Không áp dụng: chính sách bảo hành của thiết bị không có phương thức thay thế.");
            KeepHead(free);
        }

        Heading(section, "6. Điều khoản hợp đồng");
        foreach (var paragraph in (c.Terms ?? "").Split('\n'))
            if (!string.IsNullOrWhiteSpace(paragraph))
            {
                var text = paragraph.TrimEnd();
                var clause = section.AddParagraph(text);
                // Clause titles (upper case lines) are kept with the clause that follows.
                if (text == text.ToUpper(Vi) && text.Any(char.IsLetter)) { clause.Format.Font.Bold = true; clause.Format.SpaceBefore = Unit.FromPoint(4); clause.Format.KeepWithNext = true; }
            }
        // Other supplemented particulars; the identity number is printed with the parties (section 1) and a name never comes from the supplement.
        var particulars = c.Supplement is { ValueKind: JsonValueKind.Object } supplement
            ? supplement.EnumerateObject().Where(x => !ContractCustomerIdentity.IsIdentityKey(x.Name) && !ContractCustomerIdentity.IsNameKey(x.Name)).ToList()
            : [];
        if (particulars.Count > 0)
        {
            var label = section.AddParagraph("Thông tin bổ sung");
            label.Format.Font.Bold = true;
            label.Format.SpaceBefore = Unit.FromPoint(4);
            label.Format.KeepWithNext = true;
            var sup = Grid(section, 5.2, 11.8);
            foreach (var property in particulars) Row(sup, ContractPresentation.SupplementLabel(property.Name), property.Value.ToString());
        }

        Signatures(section, m, signatureImages);

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    /// <summary>
    /// Two columns — SmartSolar's representative (name, title, signature, date) and the customer (name, signature, date) — kept together on one page. A party
    /// without a signature record shows an empty block (never a signature it did not give). One plain sentence states the signing method.
    /// </summary>
    private static void Signatures(Section section, FinalContractModel m, IReadOnlyDictionary<Guid, byte[]> signatureImages)
    {
        var heading = section.AddParagraph("7. Chữ ký của các bên");
        heading.Format.Font.Size = 11;
        heading.Format.Font.Bold = true;
        heading.Format.SpaceBefore = Unit.FromPoint(9);
        heading.Format.SpaceAfter = Unit.FromPoint(3);
        heading.Format.KeepWithNext = true;

        var table = section.AddTable();
        table.Borders.Visible = false;
        table.AddColumn(Unit.FromCentimeter(8.5));
        table.AddColumn(Unit.FromCentimeter(8.5));
        var head = table.AddRow();
        var body = table.AddRow();
        var method = table.AddRow();
        // The heading row, the signatures and the signing-method sentence stay on one page.
        head.KeepWith = 2;
        var company = m.Signatures.FirstOrDefault(x => x.Party == "COMPANY");
        var customer = m.Signatures.FirstOrDefault(x => x.Party == "CUSTOMER");
        foreach (var (signature, index, title) in new[] { (company, 0, "ĐẠI DIỆN SMARTSOLAR"), (customer, 1, "KHÁCH HÀNG") })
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
            var name = cell.AddParagraph($"Họ và tên: {signature.SignerName}");
            name.Format.SpaceBefore = Unit.FromPoint(2);
            // The customer column keeps an empty title line so both signature images start at the same height.
            cell.AddParagraph(index == 0 ? $"Chức vụ: {signature.SignatoryTitle ?? "Đại diện SmartSolar"}" : " ");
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
            cell.AddParagraph($"Ngày ký: {signature.SignedAtLocal:dd/MM/yyyy} lúc {signature.SignedAtLocal:HH:mm}");
        }

        method.Cells[0].MergeRight = 1;
        var note = method.Cells[0].AddParagraph();
        note.Format.SpaceBefore = Unit.FromPoint(6);
        note.Format.Font.Size = 8;
        // Plain statement of the signing method (same meaning as the signed disclaimer: not a certified digital signature).
        note.AddText("Hợp đồng được hai bên ký bằng chữ ký tay trên ứng dụng SmartSolar, gắn với tài khoản đã xác thực của từng bên; đây không phải chữ ký số "
            + "có chứng thư số. Nội dung đã ký được SmartSolar lưu trữ để đối chiếu khi cần.");
    }

    private const double MaxSignatureWidthCm = 7.8;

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

    private static void Title(Section section, string text)
    {
        var p = section.AddParagraph(text);
        p.Format.Font.Size = 13;
        p.Format.Font.Bold = true;
        p.Format.Alignment = ParagraphAlignment.Center;
        p.Format.SpaceAfter = Unit.FromPoint(6);
    }

    private static void Heading(Section section, string text)
    {
        var p = section.AddParagraph(text);
        p.Format.Font.Size = 11;
        p.Format.Font.Bold = true;
        p.Format.SpaceBefore = Unit.FromPoint(9);
        p.Format.SpaceAfter = Unit.FromPoint(3);
        // A heading never stays alone at the bottom of a page.
        p.Format.KeepWithNext = true;
    }

    private static void Line(Section section, string text) => section.AddParagraph(text);

    private static void SubHeading(Section section, string text)
    {
        var p = section.AddParagraph(text);
        p.Format.Font.Bold = true;
        p.Format.Font.Italic = true;
        p.Format.SpaceBefore = Unit.FromPoint(3);
        p.Format.SpaceAfter = Unit.FromPoint(1);
        p.Format.KeepWithNext = true;
    }

    private static string Device(ContractWarrantyItemView w)
    {
        var parts = new List<string> { w.Name };
        if (w.Manufacturer is { } maker) parts.Add($"nhà sản xuất {maker}");
        if (w.Model is { } model) parts.Add($"model {model}");
        if (w.Quantity > 0) parts.Add($"số lượng {w.Quantity.ToString("0.##", Vi)}");
        return string.Join(" — ", parts);
    }

    private static void Style(Table table)
    {
        table.Borders.Width = 0.4;
        table.Borders.Color = Colors.Gray;
        table.LeftPadding = table.RightPadding = Unit.FromPoint(3);
        table.TopPadding = table.BottomPadding = Unit.FromPoint(1);
    }

    private static Table Grid(Section section, double labelCm, double valueCm)
    {
        var table = section.AddTable();
        Style(table);
        table.AddColumn(Unit.FromCentimeter(labelCm));
        table.AddColumn(Unit.FromCentimeter(valueCm));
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

    private static void Header(Table table, params string[] titles)
    {
        var row = table.AddRow();
        row.HeadingFormat = true;
        row.Shading.Color = Colors.LightGray;
        for (var i = 0; i < titles.Length; i++) row.Cells[i].AddParagraph(titles[i]).Format.Font.Bold = true;
    }

    /// <summary>
    /// Keeps a short table (≤ 12 rows) on one page; a longer one may continue on the next page instead of leaving a large blank space (its rows never split).
    /// </summary>
    private static void KeepTogether(Table table)
    {
        if (table.Rows.Count is > 1 and <= 12) table.Rows[0].KeepWith = table.Rows.Count - 1;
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
            if (GlobalFontSettings.FontResolver is not EmbeddedNotoFontResolver) GlobalFontSettings.FontResolver = new EmbeddedNotoFontResolver();
        }
    }

    /// <summary>Resolves every family to the embedded Noto Sans regular / bold faces (Vietnamese-capable), independent of host fonts.</summary>
    private sealed class EmbeddedNotoFontResolver : IFontResolver
    {
        private static readonly Lazy<byte[]> Regular = new(() => Load("SmartSolar.Fonts.NotoSans-Regular.ttf"));
        private static readonly Lazy<byte[]> Bold = new(() => Load("SmartSolar.Fonts.NotoSans-Bold.ttf"));

        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
            => new(bold ? "NotoSans-Bold" : "NotoSans-Regular", false, italic);

        public byte[]? GetFont(string faceName) => faceName == "NotoSans-Bold" ? Bold.Value : Regular.Value;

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
