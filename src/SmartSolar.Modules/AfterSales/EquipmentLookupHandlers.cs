using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Installations;

namespace SmartSolar.Modules.AfterSales;

/// <summary>
/// Read-only equipment lookup for staff (Technician, Sales, Manager, Admin; 2026-12-08): registered devices and count-based lots with their serials, by customer,
/// contract, installation, site, after-sales request (fault, warranty or maintenance) or part of a serial. One paged query per call (no per-device
/// requests; product, customer, lineage and off-site state are loaded once per page). At least one criterion is required: never an unrestricted export.
/// Nothing here creates, changes or replaces equipment.
/// </summary>
public sealed class EquipmentLookupHandlers(IAfterSalesUnitOfWork data, Scheduling.Domain.WorkingCalendar calendar)
{
    public async Task<OperationResult<PagedResult<EquipmentRecordView>>> PageAsync(EquipmentFilter filter, PageRequest page, CancellationToken cancellationToken)
    {
        var serial = Text.Trim(filter.Serial, 100);
        if (serial is { Length: < 3 })
            return Invalid("serial", "Give at least 3 characters of the serial.");
        var type = filter.AssetType?.Trim().ToUpperInvariant();
        if (type is not null && !AssetTypes.All.Contains(type)) return Invalid("assetType", $"One of {string.Join(", ", AssetTypes.All)}.");
        var normalized = filter with { Serial = serial, AssetType = type };
        if (normalized.IsEmpty)
            return Invalid("filter", "Give at least one of serial, customerUserId, contractId, projectId, propertySiteId or requestId.");

        var (rows, total) = await data.PageEquipmentAsync(normalized, page.Skip, page.PageSize, cancellationToken);
        var ids = rows.Select(r => r.Asset.Id).ToList();
        var replacedBy = await data.GetReplacedByAsync(ids, cancellationToken);
        var offSite = (await data.ListActivePickupItemsForAssetsAsync(ids, cancellationToken)).Select(i => i.AssetId).ToHashSet();
        var zone = calendar.TimeZone;
        DateTimeOffset? L(DateTimeOffset? v) => v is { } x ? TimeZoneInfo.ConvertTime(x, zone) : null;
        var views = rows.Select(r => new EquipmentRecordView(r.Asset.Id, r.Asset.ProductId, r.ProductName, r.Asset.AssetType, r.Asset.Manufacturer, r.Asset.Model,
            r.Asset.SerialNumber, r.Asset.Quantity, r.Asset.PositionCode, r.Asset.ProjectId, r.ContractId, r.ContractNumber, r.CustomerUserId, r.CustomerName,
            r.PropertySiteId, TimeZoneInfo.ConvertTime(r.Asset.RegisteredAt, zone), L(r.HandoverAt), r.Asset.WarrantyMonths, r.Asset.WarrantySource,
            L(r.Asset.WarrantyStartsAt), L(r.Asset.WarrantyEndsAt), r.Asset.Status, offSite.Contains(r.Asset.Id) ? PickupItemStatuses.UnderRepair : null,
            r.Asset.ReplacesAssetId, replacedBy.TryGetValue(r.Asset.Id, out var next) ? next : null, r.Asset.ServiceRequestId)).ToList();
        return OperationResult<PagedResult<EquipmentRecordView>>.Ok(page.Result(views, total));
    }

    private static OperationResult<PagedResult<EquipmentRecordView>> Invalid(string field, string message)
        => OperationResult<PagedResult<EquipmentRecordView>>.Fail(AfterSalesErrorCodes.ValidationFailed, "One or more fields are invalid.",
            new Dictionary<string, string[]> { [field] = [message] });
}
