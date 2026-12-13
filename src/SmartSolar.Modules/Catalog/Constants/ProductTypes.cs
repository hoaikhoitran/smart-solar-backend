namespace SmartSolar.Modules.Catalog.Constants;

/// <summary>
/// Product types with catalog rules attached. product_type is free text so
/// other types can be added without a schema change; only the types listed
/// here carry extra validation.
/// </summary>
public static class ProductTypes
{
    public const string SolarPanel = "SOLAR_PANEL";
    public const string Inverter = "INVERTER";

    // Priced services (catalog items with a unit price per unit such as JOB, KWP or TRIP). The automatic installation
    // quotation prices the technician's confirmed service items from these instead of anyone typing an amount.
    public const string InstallationLabor = "INSTALLATION_LABOR";
    public const string Transport = "TRANSPORT";
    public const string OtherService = "OTHER_SERVICE";

    public static readonly IReadOnlyList<string> ServiceTypes = [InstallationLabor, Transport, OtherService];

    /// <summary>True for a priced service type (labor, transport, other service); false for equipment.</summary>
    public static bool IsService(string? productType)
        => productType is not null && ServiceTypes.Contains(Normalize(productType));

    /// <summary>
    /// Physical equipment sold by whole units (2026-11-25): a quotation line of these types must have a positive integer quantity. Other types keep the
    /// existing decimal precision (services; equipment types not listed here need a catalog decision before being restricted).
    /// </summary>
    public static readonly IReadOnlyList<string> WholeUnitTypes = [SolarPanel, Inverter];

    public static bool RequiresWholeQuantity(string? productType)
        => productType is not null && WholeUnitTypes.Contains(Normalize(productType));

    /// <summary>Battery storage, managed as an installed asset (asset type BATTERY) when installed.</summary>
    public const string Battery = "BATTERY";

    /// <summary>Energy meter, managed as an installed asset (asset type METER) when installed.</summary>
    public const string Meter = "METER";

    /// <summary>
    /// Equipment managed device by device (or by lot) as an installed asset with warranty and after-sales tracking (2026-12-01). The codes are the
    /// installation asset types (PANEL ↔ SOLAR_PANEL, INVERTER, BATTERY, METER). Every other non-service product type is a physical material whose actual
    /// consumption is recorded as a quantity. The catalog's product type is free text: an Admin must use exactly these codes for tracked equipment.
    /// </summary>
    public static readonly IReadOnlyList<string> TrackedEquipmentTypes = [SolarPanel, Inverter, Battery, Meter];

    /// <summary>EQUIPMENT, MATERIAL or SERVICE for a catalog product type (by its code, never by the product's name).</summary>
    public static string TrackingKindOf(string productType)
    {
        var type = Normalize(productType);
        return IsService(type) ? ProductTrackingKinds.Service
            : TrackedEquipmentTypes.Contains(type) ? ProductTrackingKinds.Equipment
            : ProductTrackingKinds.Material;
    }

    /// <summary>
    /// An installation contract installs physical equipment (owner decision 2026-12-14): at least one catalog line of a tracked equipment type (EQUIPMENT
    /// tracking kind: SOLAR_PANEL, INVERTER, BATTERY, METER). Services and materials alone are not an installation; custom lines without a catalog product
    /// never count. A Flow 2 replacement purchase of a single device satisfies it.
    /// </summary>
    public static bool HasInstallationEquipment(IEnumerable<string?> productTypes)
        => productTypes.Any(t => !string.IsNullOrWhiteSpace(t) && TrackingKindOf(t) == ProductTrackingKinds.Equipment);

    /// <summary>Product types are compared and stored upper-cased.</summary>
    public static string Normalize(string productType) => productType.Trim().ToUpperInvariant();
}

/// <summary>How an installation handles a catalog product (<see cref="ProductTypes.TrackingKindOf"/>).</summary>
public static class ProductTrackingKinds
{
    /// <summary>Registered as installed assets (serialised devices or whole-unit lots).</summary>
    public const string Equipment = "EQUIPMENT";
    /// <summary>Physical material whose actual consumption is recorded as a decimal quantity (cables, connectors, mounting material…).</summary>
    public const string Material = "MATERIAL";
    /// <summary>Labor, transport, other services: never installed, never consumed.</summary>
    public const string Service = "SERVICE";
}
