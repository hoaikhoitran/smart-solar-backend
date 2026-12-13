using System.Globalization;
using System.Text;

namespace SmartSolar.Modules.CustomerContracts;

/// <summary>
/// Vietnamese presentation of contract values for customer-facing documents (2026-12-13). Display only: API, JSON, database and signed-content values never
/// change. Brand, manufacturer, model, serial, SKU, contract numbers and free texts (roof type / material, units typed in the catalog) are shown as they
/// were entered. A value of a closed code list that has no label is shown as "Không xác định" (never a raw identifier, never an invented translation).
/// </summary>
public static class ContractPresentation
{
    public static string WarrantyCategory(string? value) => Map(value, new()
    {
        ["MANUFACTURER"] = "Bảo hành của nhà sản xuất",
        ["INSTALLATION_WORKMANSHIP"] = "Bảo hành thi công lắp đặt",
        ["REPAIR_WORKMANSHIP"] = "Bảo hành công việc sửa chữa",
    });

    public static string WarrantyProvider(string? value) => Map(value, new()
    {
        ["MANUFACTURER"] = "Nhà sản xuất",
        ["SMARTSOLAR"] = "SmartSolar",
    });

    public static string StartRule(string? value) => Map(value, new()
    {
        ["INSTALLATION_ACCEPTANCE"] = "Kể từ ngày nghiệm thu công trình",
        ["MANUFACTURER_ACTIVATION"] = "Kể từ ngày kích hoạt bảo hành của nhà sản xuất",
        ["HANDOVER"] = "Kể từ ngày bàn giao công trình",
        ["REPAIR_COMPLETION"] = "Kể từ ngày hoàn thành sửa chữa",
    });

    /// <summary>
    /// A period stated from its start rule, e.g. "02 tháng kể từ ngày nghiệm thu công trình". The free-replacement period runs from the device's warranty start
    /// (<c>ContractWarrantySchedule.ReplacementEndsAt</c>), so it uses the warranty start rule; an unknown rule says so plainly.
    /// </summary>
    public static string PeriodFrom(int months, string? startRule)
    {
        var start = StartRule(startRule);
        var from = start == UnknownCode ? "kể từ thời điểm bắt đầu bảo hành của thiết bị" : char.ToLowerInvariant(start[0]) + start[1..];
        return $"{months:00} tháng {from}";
    }

    public static string Remedy(string? value) => Map(value, new()
    {
        ["REPAIR"] = "Sửa chữa",
        ["REPLACEMENT"] = "Thay thế",
        ["PARTS"] = "Linh kiện, vật tư",
        ["LABOR"] = "Nhân công",
        ["TRANSPORT"] = "Vận chuyển",
    });

    public static string Treatment(string? value) => Map(value, new()
    {
        ["COVERED"] = "Thuộc phạm vi bảo hành",
        ["EXCLUDED"] = "Không thuộc phạm vi bảo hành",
    });

    public static string Feasibility(string? value) => Map(value, new()
    {
        ["FEASIBLE"] = "Đủ điều kiện lắp đặt",
        ["NOT_FEASIBLE"] = "Không đủ điều kiện lắp đặt",
        // History of reports before 2026-12-12 (shown as recorded).
        ["FEASIBLE_WITH_CONDITIONS"] = "Đủ điều kiện lắp đặt, kèm điều kiện",
    });

    public static string Suitability(string? value) => Map(value, new()
    {
        ["SUITABLE"] = "Đạt",
        ["NOT_SUITABLE"] = "Không đạt",
        ["SUITABLE_WITH_CONDITIONS"] = "Đạt, kèm điều kiện",
    });

    public static string RoofCondition(string? value) => Map(value, new()
    {
        ["GOOD"] = "Tốt",
        ["FAIR"] = "Trung bình",
        ["POOR"] = "Kém",
    });

    /// <summary>Roof type / material: free text typed by the technician (shown as typed); the known codes are translated.</summary>
    public static string Roof(string? value) => Map(value, keepUnknown: true, labels: new()
    {
        ["FLAT_CONCRETE"] = "Mái bằng bê tông",
        ["CONCRETE"] = "Bê tông",
        ["FLAT"] = "Mái bằng",
        ["PITCHED"] = "Mái dốc",
        ["SLOPED"] = "Mái dốc",
        ["TILE"] = "Ngói",
        ["CLAY_TILE"] = "Ngói đất nung",
        ["CONCRETE_TILE"] = "Ngói xi măng",
        ["METAL"] = "Tôn, kim loại",
        ["METAL_SHEET"] = "Tôn",
        ["CORRUGATED_METAL"] = "Tôn sóng",
        ["STEEL"] = "Thép",
        ["ASBESTOS"] = "Tấm fibro xi măng",
        ["WOOD"] = "Gỗ",
        ["GROUND"] = "Mặt đất",
        ["GROUND_MOUNT"] = "Lắp trên mặt đất",
    });

    /// <summary>A closed code list value without a label.</summary>
    public const string UnknownCode = "Không xác định";

    public static string ProductType(string? value) => Map(value, new()
    {
        ["SOLAR_PANEL"] = "Tấm pin năng lượng mặt trời",
        ["INVERTER"] = "Bộ biến tần",
        ["BATTERY"] = "Pin lưu trữ điện",
        ["METER"] = "Đồng hồ đo điện",
        ["MOUNTING"] = "Khung giá đỡ",
        ["CABLE"] = "Cáp điện",
        ["MATERIAL"] = "Vật tư",
        ["SERVICE"] = "Dịch vụ",
        ["INSTALLATION_LABOR"] = "Nhân công lắp đặt",
        ["TRANSPORT"] = "Vận chuyển",
        ["OTHER_SERVICE"] = "Dịch vụ khác",
    });

    /// <summary>Catalog units: common codes are translated, Vietnamese or measurement units are kept.</summary>
    public static string Unit(string? value) => string.IsNullOrWhiteSpace(value) ? "" : Map(value, new()
    {
        ["PCS"] = "cái", ["PC"] = "cái", ["PIECE"] = "cái", ["UNIT"] = "cái",
        ["PANEL"] = "tấm", ["PER_PANEL"] = "tấm pin",
        ["SET"] = "bộ", ["KIT"] = "bộ",
        ["SYSTEM"] = "hệ thống", ["LOT"] = "lô", ["ROLL"] = "cuộn",
        ["M"] = "m", ["METER"] = "m", ["METRE"] = "m", ["KWP"] = "kWp", ["KW"] = "kW", ["KWH"] = "kWh",
    }, keepUnknown: true);

    public static string PaymentMethod(string? value) => Map(value, new()
    {
        ["CASH"] = "Tiền mặt",
        ["ONLINE"] = "Thanh toán trực tuyến",
    });

    public static string SigningParty(string? value) => Map(value, new()
    {
        ["CUSTOMER"] = "Khách hàng",
        ["COMPANY"] = "Đại diện SmartSolar",
    });

    public static string InstallmentKind(string? value) => Map(value, new()
    {
        ["DEPOSIT"] = "Đặt cọc",
        ["BALANCE"] = "Thanh toán phần còn lại",
    });

    /// <summary>
    /// Vietnamese labels of supplemented contract particulars. The supplement fills particulars missing from the contract's customer / site snapshot
    /// (customerName, customerPhone, customerEmail, propertyName, province, district, streetLine) and the contractual identity of the signer (representative,
    /// identity document, tax code…). Keys are matched without case, '_' or '-'. A key nobody defined gets the truthful label "Thông tin bổ sung khác"
    /// (the value is shown as entered; its meaning is not guessed).
    /// </summary>
    /// <summary>
    /// Customer-facing wording of SmartSolar's authorized signatory title (stored as entered by the Admin, often an English job title): known English titles
    /// are shown in Vietnamese ("Technical Manager" → "Quản lý kỹ thuật"); any other title is shown as entered; none → "Đại diện SmartSolar". Display only: the
    /// stored title, the roles and the signed records are never changed.
    /// </summary>
    public static string SignatoryTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Đại diện SmartSolar";
        var key = string.Join(' ', title.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return SignatoryTitles.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)) is { Value: { } vi } ? vi : title.Trim();
    }

    private static readonly Dictionary<string, string> SignatoryTitles = new()
    {
        ["Technical Manager"] = "Quản lý kỹ thuật",
        ["Manager"] = "Quản lý",
        ["Director"] = "Giám đốc",
        ["General Director"] = "Tổng giám đốc",
        ["Administrator"] = "Quản trị viên",
    };

    public static string SupplementLabel(string key)
        => SupplementLabels.TryGetValue(Normalize(key), out var label) ? label : UnknownSupplementLabel;

    /// <summary>Label of a supplemented particular whose key has no defined Vietnamese label.</summary>
    public const string UnknownSupplementLabel = "Thông tin bổ sung khác";

    private static string Normalize(string key) => new(key.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static readonly Dictionary<string, string> SupplementLabels = new Dictionary<string, string>
    {
        // the customer / site snapshot of the contract (only missing ones can be supplemented)
        ["customerName"] = "Tên khách hàng",
        ["customerPhone"] = "Số điện thoại khách hàng",
        ["customerEmail"] = "Email khách hàng",
        ["propertyName"] = "Tên công trình",
        ["province"] = "Tỉnh/Thành phố",
        ["district"] = "Quận/Huyện",
        ["ward"] = "Phường/Xã",
        ["commune"] = "Phường/Xã",
        ["streetLine"] = "Số nhà, đường",
        ["address"] = "Địa chỉ",
        // signer and identity particulars
        ["representativeName"] = "Người đại diện",
        ["representativeTitle"] = "Chức vụ người đại diện",
        ["representativePosition"] = "Chức vụ người đại diện",
        ["representativePhone"] = "Số điện thoại người đại diện",
        ["representativeEmail"] = "Email người đại diện",
        ["authorizationDocument"] = "Giấy ủy quyền",
        ["authorizationNumber"] = "Số giấy ủy quyền",
        ["identityDocumentType"] = "Loại giấy tờ tùy thân",
        ["identityDocumentNumber"] = "Số giấy tờ tùy thân",
        ["identityNumber"] = "Số giấy tờ tùy thân",
        ["identityIssuedAt"] = "Ngày cấp giấy tờ tùy thân",
        ["identityIssuedDate"] = "Ngày cấp giấy tờ tùy thân",
        ["identityIssuedBy"] = "Nơi cấp giấy tờ tùy thân",
        ["idNumber"] = "Số CCCD",
        ["citizenId"] = "Số CCCD",
        ["citizenIdNumber"] = "Số CCCD",
        ["passportNumber"] = "Số hộ chiếu",
        ["dateOfBirth"] = "Ngày sinh",
        ["birthDate"] = "Ngày sinh",
        ["permanentAddress"] = "Địa chỉ thường trú",
        ["taxCode"] = "Mã số thuế",
        ["companyName"] = "Tên doanh nghiệp",
        ["businessRegistrationNumber"] = "Số đăng ký kinh doanh",
        // contact, site and payment particulars
        ["contactName"] = "Người liên hệ",
        ["contactPhone"] = "Số điện thoại liên hệ",
        ["contactEmail"] = "Email liên hệ",
        ["email"] = "Email",
        ["phone"] = "Số điện thoại",
        ["siteAccess"] = "Lối vào công trình",
        ["siteAccessNotes"] = "Ghi chú lối vào công trình",
        ["bankAccount"] = "Số tài khoản ngân hàng",
        ["bankAccountNumber"] = "Số tài khoản ngân hàng",
        ["bankAccountName"] = "Chủ tài khoản ngân hàng",
        ["bankName"] = "Ngân hàng",
        ["invoiceName"] = "Tên xuất hóa đơn",
        ["invoiceAddress"] = "Địa chỉ xuất hóa đơn",
        ["invoiceEmail"] = "Email nhận hóa đơn",
        ["note"] = "Ghi chú",
        ["notes"] = "Ghi chú",
    }.ToDictionary(p => Normalize(p.Key), p => p.Value);

    /// <summary>The timing of an installment as stated in new signing content (frozen <see cref="PaymentObligation.DueText"/>), or a neutral reference.</summary>
    public static string PaymentTiming(PaymentObligation obligation)
        => !string.IsNullOrWhiteSpace(obligation.DueText) ? obligation.DueText!
            // Content frozen before 2026-12-13 states no timing in its obligations: the signed payment clauses are authoritative; nothing is reworded and no
            // section number is assumed (the clauses are part of the contract terms of that document).
            : LegacyPaymentTiming;

    /// <summary>Timing shown for an obligation of content frozen before 2026-12-13 (no timing stated in its obligations).</summary>
    public const string LegacyPaymentTiming = "Theo các điều khoản thanh toán trong phần điều khoản hợp đồng đã ký";

    // ------------------------------------------------------------------ helpers

    private static string Map(string? value, Dictionary<string, string> labels, bool keepUnknown = false, bool ignoreCase = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return "-";
        var key = value.Trim();
        if (labels.TryGetValue(key, out var label)) return label;
        if (!ignoreCase && labels.TryGetValue(key.ToUpperInvariant(), out label)) return label;
        if (ignoreCase && labels.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)) is { Value: { } found }) return found;
        return keepUnknown ? key : UnknownCode;
    }
}
