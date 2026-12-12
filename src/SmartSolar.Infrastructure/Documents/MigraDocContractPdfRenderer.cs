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

    public string Version => "contract-pdf-v1 (PDFsharp-MigraDoc 6.2.4, Noto Sans)";

    public MigraDocContractPdfRenderer() => EnsureFonts();

    public byte[] Render(FinalContractModel m, IReadOnlyDictionary<Guid, byte[]> signatureImages)
    {
        var document = new Document();
        document.Info.Title = $"Hợp đồng {m.Content.ContractNumber}";
        document.Info.Subject = $"Signing document SHA-256 {m.DocumentHash}";
        document.Info.Author = m.Content.Company.LegalName;
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = Font;
        normal.Font.Size = 9;
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(2);

        var section = document.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromCentimeter(1.8);
        section.PageSetup.TopMargin = Unit.FromCentimeter(1.6);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(2.0);
        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Font.Size = 7;
        footer.AddText($"Hợp đồng {m.Content.ContractNumber} v{m.Content.Version} · SHA-256 văn bản ký: {m.DocumentHash} · phiên bản phê duyệt {m.Content.ApprovedRevision} · trang ");
        footer.AddPageField();
        footer.AddText("/");
        footer.AddNumPagesField();

        Title(section, "HỢP ĐỒNG CUNG CẤP VÀ LẮP ĐẶT HỆ THỐNG ĐIỆN MẶT TRỜI");
        Line(section, $"Số hợp đồng: {m.Content.ContractNumber} — phiên bản {m.Content.Version} — hoàn tất ký: {m.FinalizedAtLocal:dd/MM/yyyy HH:mm} (giờ Việt Nam)");
        if (m.Content.References is { } r) Line(section, $"Theo báo giá phiên bản {r.QuotationVersion}; khảo sát kỹ thuật phiên bản {r.SurveyVersion?.ToString() ?? "-"}");

        Heading(section, "1. Các bên");
        var parties = Grid(section, 3.2, 14.2);
        Row(parties, "Bên A (bên bán)", m.Content.Company.LegalName);
        Row(parties, "Địa chỉ", m.Content.Company.Address);
        if (!string.IsNullOrWhiteSpace(m.Content.Company.TaxCode)) Row(parties, "Mã số thuế", m.Content.Company.TaxCode!);
        if (!string.IsNullOrWhiteSpace(m.Content.Company.Phone) || !string.IsNullOrWhiteSpace(m.Content.Company.Email))
            Row(parties, "Liên hệ", string.Join(" · ", new[] { m.Content.Company.Phone, m.Content.Company.Email }.Where(s => !string.IsNullOrWhiteSpace(s))));
        Row(parties, "Bên B (khách hàng)", Str(m.Content.Customer, "customerName") ?? "-");
        Row(parties, "Liên hệ", string.Join(" · ", new[] { Str(m.Content.Customer, "customerPhone"), Str(m.Content.Customer, "customerEmail") }.Where(s => s is not null)));
        Row(parties, "Địa chỉ lắp đặt", string.Join(", ", new[] { Str(m.Content.Customer, "propertyName"), Str(m.Content.Customer, "streetLine"), Str(m.Content.Customer, "district"),
            Str(m.Content.Customer, "province") }.Where(s => s is not null)));

        Heading(section, "2. Khảo sát kỹ thuật và cấu hình được phê duyệt");
        var tech = Grid(section, 5.2, 12.2);
        if (m.Content.TechnicalSurvey is { } s)
        {
            Row(tech, "Kết luận khả thi (đo đạc tại chỗ)", $"{s.Feasibility}{(s.FeasibilityReasons is { } why ? $" — {why}" : "")}");
            Row(tech, "Kết cấu / điện", $"{s.StructuralSuitability ?? "-"} / {s.ElectricalSuitability ?? "-"}");
            Row(tech, "Mái", $"{s.RoofType} {s.RoofMaterial}, tình trạng {s.RoofCondition}; diện tích sử dụng {s.UsableAreaM2:0.##} m²; nghiêng {s.TiltDegree:0.#}°, hướng {s.AzimuthDegree:0.#}°");
            if (s.SafetyRequirements is { } safety) Row(tech, "Yêu cầu an toàn", safety);
        }
        if (m.Content.Configuration is { } cfg)
            Row(tech, "Cấu hình đã duyệt", $"{cfg.PanelQuantity:0.##} tấm pin; công suất hệ thống {(cfg.SystemCapacityKwp is { } kwp ? $"{kwp:0.###} kWp" : "chưa xác định")}");
        if (m.Content.EstimatedProduction is { } e)
            Row(tech, "Sản lượng ƯỚC TÍNH (mô phỏng)",
                $"{(e.EstimatedAnnualEnergyKwh is { } kwh ? $"{kwh.ToString("N0", Vi)} kWh/năm" : "không có")} cho {e.EstimatedCapacityKwp:0.###} kWp — {e.Disclaimer}");

        Heading(section, "3. Thiết bị, dịch vụ và giá");
        var lines = section.AddTable();
        Style(lines);
        foreach (var w in new[] { 0.8, 7.0, 1.6, 1.4, 3.0, 3.6 }) lines.AddColumn(Unit.FromCentimeter(w));
        Header(lines, "#", "Hạng mục", "ĐVT", "SL", "Đơn giá", "Thành tiền");
        if (m.Content.Pricing.TryGetProperty("lines", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var l in items.EnumerateArray())
                Cells(lines, Str(l, "lineNumber") ?? "", $"{Str(l, "name")}{Brand(l)}", Str(l, "unit") ?? "", Num(l, "quantity", "0.##"), Money(l, "unitPrice"), Money(l, "lineTotal"));
        var totals = Grid(section, 12.4, 5.0);
        foreach (var (key, label) in new[] { ("subtotal", "Tạm tính"), ("discountAmount", "Chiết khấu"), ("taxAmount", "Thuế"), ("totalAmount", "Tổng lắp đặt"),
                     ("servicePackagesTotal", "Gói dịch vụ kèm theo") })
            if (m.Content.Pricing.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number) Row(totals, label, $"{v.GetDecimal().ToString("N0", Vi)} {m.Content.Currency}");
        Row(totals, "TỔNG GIÁ TRỊ HỢP ĐỒNG", $"{m.Content.TotalAmount.ToString("N0", Vi)} {m.Content.Currency}", bold: true);

        Heading(section, "4. Điều khoản thanh toán (30/70)");
        var pay = section.AddTable();
        Style(pay);
        foreach (var w in new[] { 1.2, 5.0, 5.0, 6.2 }) pay.AddColumn(Unit.FromCentimeter(w));
        Header(pay, "Đợt", "Loại", "Số tiền", "Thời điểm thanh toán");
        // Obligations only (amounts owed); payment status and due dates are operational and not part of the signed content.
        foreach (var i in m.Content.PaymentObligations)
            Cells(pay, i.Sequence.ToString(CultureInfo.InvariantCulture), i.Kind == "DEPOSIT" ? "Đặt cọc 30%" : "Thanh toán 70% còn lại",
                $"{i.Amount.ToString("N0", Vi)} {m.Content.Currency}", i.Kind == "DEPOSIT" ? "Trước khi ký hợp đồng" : "Sau khi nghiệm thu công trình, theo điều khoản thanh toán");

        Heading(section, "5. Bảng bảo hành chi tiết");
        if (m.Content.InstallationWarrantyMonths is { } months) Line(section, $"Bảo hành thi công lắp đặt: {months} tháng.");
        foreach (var w in m.Content.WarrantySchedule)
        {
            var p = section.AddParagraph();
            p.Format.SpaceBefore = Unit.FromPoint(4);
            p.AddFormattedText($"{w.Name}{(w.Manufacturer is { } mf ? $" — {mf}" : "")}{(w.Model is { } md ? $" {md}" : "")} (SL {w.Quantity:0.##})", TextFormat.Bold);
            var g = Grid(section, 4.0, 13.4);
            Row(g, "Loại / bên bảo hành", $"{w.Category} / {w.ProviderName ?? w.Provider ?? "-"}");
            Row(g, "Thời hạn / bắt đầu", $"{(w.DurationMonths is { } d ? $"{d} tháng" : "-")} / {w.StartRule ?? "-"}");
            Row(g, "Chính sách", w.Status == "POLICY_MISSING" ? "KHÔNG CÓ CHÍNH SÁCH tại thời điểm lập hợp đồng" : $"{w.PolicyKey} phiên bản {w.PolicyVersion}; nguồn: {w.SourceReference}");
            Row(g, "Lỗi được bảo hành", w.CoveredFaults.Count == 0 ? "-" : string.Join("; ", w.CoveredFaults.Select(f => $"{f.Code} – {f.Name}")));
            if (w.ExcludedFaults.Count > 0) Row(g, "Lỗi loại trừ", string.Join("; ", w.ExcludedFaults.Select(f => $"{f.Code} – {f.Name}")));
            if (w.Conditions is { } c) Row(g, "Điều kiện", c);
            if (w.Exclusions is { } x) Row(g, "Loại trừ khác", x);
            if (w.RequiredEvidence is { } ev) Row(g, "Bằng chứng cần có", ev);
            Row(g, "Phạm vi khắc phục", w.RemedyScope.Count == 0 ? "-" : string.Join(", ", w.RemedyScope));
            // Free manufacturer replacement (2026-12-12): its own period from the same warranty start; shown only when the snapshot agreed one.
            if (w.ReplacementDurationMonths is { } replacement)
            {
                Row(g, "Đổi mới miễn phí", $"{replacement} tháng kể từ ngày bắt đầu bảo hành (độc lập với thời hạn bảo hành)");
                Row(g, "Lỗi được đổi mới", w.ReplacementEligibleFaults is { Count: > 0 } rf ? string.Join("; ", rf.Select(f => $"{f.Code} – {f.Name}")) : "-");
                if (w.ReplacementConditions is { } rc) Row(g, "Điều kiện đổi mới", rc);
                if (w.ReplacementExclusions is { } rx) Row(g, "Loại trừ đổi mới", rx);
            }
            else if (w.Category == "MANUFACTURER" && w.Status != "POLICY_MISSING" && w.ReplacementTermsModel == "INDEPENDENT") Row(g, "Đổi mới miễn phí", "Không áp dụng");
        }

        Heading(section, "6. Điều khoản hợp đồng");
        foreach (var paragraph in (m.Content.Terms ?? "").Split('\n')) if (!string.IsNullOrWhiteSpace(paragraph)) Line(section, paragraph.TrimEnd());
        if (m.Content.Supplement is { ValueKind: JsonValueKind.Object } supplement)
        {
            var sup = Grid(section, 5.2, 12.2);
            foreach (var property in supplement.EnumerateObject()) Row(sup, property.Name, property.Value.ToString());
        }

        Heading(section, "7. Chữ ký");
        var signatures = section.AddTable();
        Style(signatures);
        signatures.Borders.Visible = false;
        signatures.AddColumn(Unit.FromCentimeter(8.7));
        signatures.AddColumn(Unit.FromCentimeter(8.7));
        var row = signatures.AddRow();
        foreach (var (signature, index) in m.Signatures.OrderBy(x => x.Party == "COMPANY" ? 0 : 1).Select((x, i) => (x, i)))
        {
            var cell = row.Cells[index];
            cell.AddParagraph(signature.Party == "COMPANY" ? "ĐẠI DIỆN BÊN A" : "BÊN B").Format.Font.Bold = true;
            if (signatureImages.TryGetValue(signature.SignatureFileId, out var bytes))
            {
                var image = cell.AddImage("base64:" + Convert.ToBase64String(bytes));
                image.Width = Unit.FromCentimeter(4.5);
                image.LockAspectRatio = true;
            }
            cell.AddParagraph(signature.SignerName);
            cell.AddParagraph(signature.SignatoryTitle is { } title ? $"{title} ({signature.SignerRole})" : signature.SignerRole);
            cell.AddParagraph($"Ký lúc {signature.SignedAtLocal:dd/MM/yyyy HH:mm:ss} · {signature.Method}");
            cell.AddParagraph($"SHA-256 ảnh chữ ký: {signature.SignatureFileSha256}").Format.Font.Size = 6;
        }

        var note = section.AddParagraph();
        note.Format.SpaceBefore = Unit.FromPoint(8);
        note.Format.Font.Size = 7;
        note.AddText($"Nội dung hợp đồng được ký (SHA-256): {m.DocumentHash} · phiên bản phê duyệt {m.Content.ApprovedRevision} · phiên ký {m.Content.SigningSession}. "
            + $"Tệp PDF này được tạo từ đúng nội dung đã ký; mã băm của tệp PDF được lưu riêng. {m.Content.Disclaimer}");

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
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
        p.Format.Font.Size = 10.5;
        p.Format.Font.Bold = true;
        p.Format.SpaceBefore = Unit.FromPoint(10);
        p.Format.SpaceAfter = Unit.FromPoint(3);
    }

    private static void Line(Section section, string text) => section.AddParagraph(text);

    private static void Style(Table table)
    {
        table.Borders.Width = 0.4;
        table.Borders.Color = Colors.Gray;
        table.LeftPadding = table.RightPadding = Unit.FromPoint(3);
        table.TopPadding = table.BottomPadding = Unit.FromPoint(1.5);
    }

    private static Table Grid(Section section, double labelCm, double valueCm)
    {
        var table = section.AddTable();
        Style(table);
        table.AddColumn(Unit.FromCentimeter(labelCm));
        table.AddColumn(Unit.FromCentimeter(valueCm));
        return table;
    }

    private static void Row(Table table, string label, string value, bool bold = false)
    {
        var row = table.AddRow();
        row.Cells[0].AddParagraph(label).Format.Font.Bold = true;
        var p = row.Cells[1].AddParagraph(value);
        if (bold) p.Format.Font.Bold = true;
    }

    private static void Header(Table table, params string[] titles)
    {
        var row = table.AddRow();
        row.HeadingFormat = true;
        row.Shading.Color = Colors.LightGray;
        for (var i = 0; i < titles.Length; i++) row.Cells[i].AddParagraph(titles[i]).Format.Font.Bold = true;
    }

    private static void Cells(Table table, params string[] values)
    {
        var row = table.AddRow();
        for (var i = 0; i < values.Length; i++) row.Cells[i].AddParagraph(values[i]);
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
