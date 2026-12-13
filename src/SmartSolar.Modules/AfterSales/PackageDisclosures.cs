using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SmartSolar.Modules.Installations;

namespace SmartSolar.Modules.AfterSales;

// =====================================================================================================================
// Service packages for equipment temporarily off site (2026-12-13).
// A panel collected by SmartSolar for inspection / repair (pickup item UNDER_REPAIR, no final unsuccessful outcome) stays eligible for per-panel
// packages, but only after the CUSTOMER read a disclosure of its actual state and explicitly acknowledged it. The acknowledgement is persisted with an
// immutable snapshot of what was disclosed (and its SHA-256), the customer's identity and time, and is consumed once by the payment attempt it
// authorized. A technician never acknowledges for the customer: a technician-assisted order uses the customer's own acknowledgement.
// A final unsuccessful outcome (NOT_REPAIRED) or an approved replacement makes the device ineligible (it is not "temporarily" off site any more).
// =====================================================================================================================

/// <summary>The customer's acknowledgement of the off-site disclosure for a selection of panels of one contract (single use).</summary>
public sealed class PackageDisclosureAcknowledgement
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public Guid CustomerUserId { get; set; }
    /// <summary>Always the customer (the authenticated user who acknowledged); never a staff member.</summary>
    public Guid AcknowledgedByUserId { get; set; }
    public DateTimeOffset AcknowledgedAt { get; set; }
    /// <summary><see cref="PackageDisclosures.Version"/> of the wording.</summary>
    public string DisclosureVersion { get; set; } = null!;
    /// <summary>SHA-256 of <see cref="DisclosureJson"/> (the disclosure token shown to the customer).</summary>
    public string DisclosureHash { get; set; } = null!;
    /// <summary>Immutable snapshot: every disclosed device (asset, serial, pickup receipt, repair status and outcome at that time) and the message text.</summary>
    public string DisclosureJson { get; set; } = null!;
    /// <summary>The acknowledged off-site assets (sorted, comma separated).</summary>
    public string AssetIds { get; set; } = null!;
    /// <summary>The statement the customer accepted (not preselected by the clients).</summary>
    public string Statement { get; set; } = null!;
    /// <summary>CUSTOMER_APP (acknowledgement endpoint) or CUSTOMER_PURCHASE (inline in the customer's own purchase).</summary>
    public string Channel { get; set; } = null!;
    public DateTimeOffset ExpiresAt { get; set; }
    /// <summary>When a package order used it (with that order's payment attempt); a used acknowledgement never authorizes another order.</summary>
    public DateTimeOffset? ConsumedAt { get; set; }
    public Guid? PaymentAttemptId { get; set; }
    /// <summary>The user who placed the order that consumed it (the customer, or the technician who assisted).</summary>
    public Guid? ConsumedByUserId { get; set; }
}

public static class DisclosureChannels
{
    public const string CustomerApp = "CUSTOMER_APP";
    public const string CustomerPurchase = "CUSTOMER_PURCHASE";
    public static readonly IReadOnlyList<string> All = [CustomerApp, CustomerPurchase];
}

/// <summary>The current state of a device that is off site (derived from its pickup records; nothing is estimated).</summary>
public static class OffSiteRepairStatuses
{
    /// <summary>The technician created the pickup receipt; the customer has not acknowledged the handover yet.</summary>
    public const string AwaitingPickupAcknowledgement = "AWAITING_PICKUP_ACKNOWLEDGEMENT";
    /// <summary>Off site, no repair outcome recorded yet.</summary>
    public const string UnderRepair = "UNDER_REPAIR";
    /// <summary>Repaired, back at SmartSolar, not reinstalled yet.</summary>
    public const string RepairedAwaitingReturn = "REPAIRED_AWAITING_RETURN";
}

/// <summary>One disclosed device, in readable form (no internal identifier other than <see cref="AssetId"/> for the integration).</summary>
public sealed record OffSiteDisclosure(Guid AssetId, string? ProductName, string Manufacturer, string Model, string? SerialNumber, string? ContractNumber,
    string ReceiptNumber, DateTimeOffset CollectedAt, string DestinationType, string DestinationName, string RepairStatus, string? LatestOutcome,
    DateTimeOffset? ExpectedReturnAt, bool ResultUnknown, string Message);

/// <summary>
/// The disclosure of a selection: every selected off-site device, the version, the token (SHA-256 of the exact disclosed content) and the statement the
/// customer must accept. An empty <see cref="Devices"/> list means no acknowledgement is needed.
/// </summary>
public sealed record PackageDisclosureView(Guid ContractId, string? ContractNumber, IReadOnlyList<OffSiteDisclosure> Devices, string Version, string? DisclosureToken,
    string AcknowledgementStatement, bool AcknowledgementRequired);

public sealed record PackageDisclosureAcknowledgementView(Guid AcknowledgementId, Guid ContractId, IReadOnlyList<Guid> AssetIds, string DisclosureToken,
    DateTimeOffset AcknowledgedAt, DateTimeOffset ExpiresAt, bool Consumed);

/// <summary>A device's active off-site pickup (item + receipt).</summary>
public sealed record OffSiteState(EquipmentPickupItem Item, EquipmentPickupReceipt Receipt)
{
    /// <summary>A final unsuccessful outcome or an approved replacement: the device is not temporarily off site any more (ineligible for new packages).</summary>
    public bool Final => Item.RepairOutcome is OffSiteRepairOutcomes.NotRepaired or OffSiteRepairOutcomes.ReplacedByManufacturer;
}

public static class PackageDisclosures
{
    public const string Version = "OFFSITE_PACKAGE_DISCLOSURE_V1";

    /// <summary>How long an acknowledgement stays usable for an order (the device state is re-checked anyway when the order is created).</summary>
    public const int ValidHours = 24;

    public const string Statement =
        "Tôi đã đọc, hiểu tình trạng hiện tại của thiết bị và các rủi ro được thông báo. Tôi đồng ý tiếp tục mua gói dịch vụ cho các thiết bị đã chọn.";

    private const string NoRetroactiveCoverage =
        "Quý khách vẫn có thể lựa chọn mua gói dịch vụ cho thiết bị này. Tuy nhiên, gói dịch vụ không áp dụng hồi tố đối với hư hỏng đã phát sinh trước thời "
        + "điểm gói có hiệu lực. Quyền lợi được thực hiện theo điều khoản của gói dịch vụ đã mua.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The active off-site pickup of each given asset (an asset is in at most one active pickup).</summary>
    public static async Task<IReadOnlyDictionary<Guid, OffSiteState>> OffSiteAsync(IAfterSalesUnitOfWork data, IReadOnlyCollection<Guid> assetIds,
        CancellationToken token)
    {
        if (assetIds.Count == 0) return new Dictionary<Guid, OffSiteState>();
        var items = await data.ListActivePickupItemsForAssetsAsync(assetIds, token);
        var receipts = (await data.ListPickupReceiptsByIdsAsync(items.Select(i => i.ReceiptId).ToList(), token)).ToDictionary(r => r.Id);
        return items.Where(i => receipts.TryGetValue(i.ReceiptId, out var r) && r.Status != PickupReceiptStatuses.Cancelled)
            .GroupBy(i => i.AssetId).ToDictionary(g => g.Key, g => new OffSiteState(g.First(), receipts[g.First().ReceiptId]));
    }

    /// <summary>The disclosure of the selected off-site devices (sorted by asset): readable facts from the pickup records, in the company's local time.</summary>
    public static PackageDisclosureView Build(Guid contractId, string? contractNumber, IEnumerable<(InstalledAsset Asset, OffSiteState State, string? ProductName)> devices,
        TimeZoneInfo zone)
    {
        var list = devices.OrderBy(d => d.Asset.Id).Select(d =>
        {
            var (asset, state, productName) = d;
            var collected = TimeZoneInfo.ConvertTime(state.Receipt.PickedUpAt, zone);
            var status = state.Receipt.Status == PickupReceiptStatuses.PendingAcknowledgement ? OffSiteRepairStatuses.AwaitingPickupAcknowledgement
                : state.Item.RepairOutcome == OffSiteRepairOutcomes.Repaired ? OffSiteRepairStatuses.RepairedAwaitingReturn
                : OffSiteRepairStatuses.UnderRepair;
            var unknown = state.Item.RepairOutcome is null;
            var name = productName ?? $"{asset.Manufacturer} {asset.Model}";
            var serial = asset.SerialNumber ?? "(chưa định danh)";
            var date = collected.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var message = unknown
                ? $"Thiết bị {name}, số serial {serial}, đã được SmartSolar tiếp nhận để kiểm tra và sửa chữa vào ngày {date}. Hiện tại, chưa có kết luận cuối cùng "
                  + $"về khả năng sửa chữa hoặc thay thế thiết bị. {NoRetroactiveCoverage}"
                : $"Thiết bị {name}, số serial {serial}, đã được SmartSolar tiếp nhận để kiểm tra và sửa chữa vào ngày {date}. Kết quả: thiết bị đã được sửa chữa "
                  + $"và đang chờ lắp đặt lại tại công trình. {NoRetroactiveCoverage}";
            return new OffSiteDisclosure(asset.Id, productName, asset.Manufacturer, asset.Model, asset.SerialNumber, contractNumber, state.Receipt.ReceiptNumber,
                collected, state.Receipt.DestinationType, state.Receipt.DestinationName, status, state.Item.RepairOutcome,
                state.Receipt.ExpectedReturnAt is { } back ? TimeZoneInfo.ConvertTime(back, zone) : null, unknown, message);
        }).ToList();
        return new PackageDisclosureView(contractId, contractNumber, list, Version, list.Count == 0 ? null : Token(list), Statement, list.Count > 0);
    }

    /// <summary>
    /// The disclosure of a package selection: the selected panels that are temporarily off site (not final), with product names from the catalog and the
    /// contract number. Returns the off-site state of every selected panel too (a FINAL one must be refused by the caller).
    /// </summary>
    public static async Task<(PackageDisclosureView View, IReadOnlyDictionary<Guid, OffSiteState> OffSite)> ForSelectionAsync(IAfterSalesUnitOfWork data,
        ContractFacts contract, IReadOnlyList<InstalledAsset> selected, TimeZoneInfo zone, CancellationToken token)
    {
        var offSite = await OffSiteAsync(data, selected.Select(a => a.Id).ToList(), token);
        var devices = selected.Where(a => offSite.TryGetValue(a.Id, out var s) && !s.Final).ToList();
        var products = await data.GetCatalogProductsAsync(devices.Where(a => a.ProductId is not null).Select(a => a.ProductId!.Value).Distinct().ToList(), token);
        return (Build(contract.ContractId, contract.ContractNumber,
            devices.Select(a => (a, offSite[a.Id], a.ProductId is { } p && products.TryGetValue(p, out var product) ? product.Name : (string?)null)), zone), offSite);
    }

    /// <summary>The snapshot stored with an acknowledgement (exactly what the token is computed on).</summary>
    public static string Snapshot(IReadOnlyList<OffSiteDisclosure> devices) => JsonSerializer.Serialize(new { version = Version, devices }, Json);

    /// <summary>SHA-256 (hex) of the disclosed content: a changed device state, outcome, return estimate or selection gives another token.</summary>
    public static string Token(IReadOnlyList<OffSiteDisclosure> devices)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Snapshot(devices)))).ToLowerInvariant();

    public static string AssetKey(IEnumerable<Guid> assetIds) => string.Join(",", assetIds.Distinct().OrderBy(id => id).Select(id => id.ToString("D")));

    public static PackageDisclosureAcknowledgementView View(PackageDisclosureAcknowledgement a, TimeZoneInfo zone)
        => new(a.Id, a.ContractId, a.AssetIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList(), a.DisclosureHash,
            TimeZoneInfo.ConvertTime(a.AcknowledgedAt, zone), TimeZoneInfo.ConvertTime(a.ExpiresAt, zone), a.ConsumedAt is not null);
}

public static class PackageDisclosureErrorCodes
{
    /// <summary>The selection contains devices that are off site: the customer must read and acknowledge the disclosure first (409, details = disclosure).</summary>
    public const string AcknowledgementRequired = "SERVICE_PACKAGE_DISCLOSURE_ACKNOWLEDGEMENT_REQUIRED";
    /// <summary>The disclosed state changed (or another selection was acknowledged): show the new disclosure and acknowledge again (409).</summary>
    public const string DisclosureChanged = "SERVICE_PACKAGE_DISCLOSURE_CHANGED";
}
