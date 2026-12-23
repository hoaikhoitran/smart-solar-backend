namespace SmartSolar.Modules.SolarSimulation.Constants;

public static class MountingTypes
{
    /// <summary>Panels parallel to the surface (rails with a small air gap).</summary>
    public const string Flush = "FLUSH";

    /// <summary>Panels on a tilted support structure with their own absolute tilt and azimuth.</summary>
    public const string Rack = "RACK";

    public static bool IsKnown(string? value) => value is Flush or Rack;
}

public static class SimulationStatusCodes
{
    public const string Completed = "COMPLETED";
    public const string PartiallyCompleted = "PARTIALLY_COMPLETED";
}

public static class ComponentStatusCodes
{
    public const string Succeeded = "SUCCEEDED";
    public const string NotApplicable = "NOT_APPLICABLE";
    public const string Unavailable = "UNAVAILABLE";
    public const string Failed = "FAILED";
}

public static class AlgorithmVersions
{
    /// <summary>
    /// Bump when layout, footprint, shading or energy-mapping logic changes, so fingerprints change. The suffix
    /// <see cref="RegionalBaseline"/> marks results on the 2025 HCMC regional baseline (earlier results used the site's own point).
    /// </summary>
    public const string Current = "layout-v2+shading-v1+" + RegionalBaseline;

    /// <summary>Version of the regional baseline model (sampling, weighting, aggregation, scaling). Part of <see cref="Current"/>.</summary>
    public const string RegionalBaseline = "hcm2025-regional-v1";

    /// <summary>Version of the canonical fingerprint document.</summary>
    public const string Fingerprint = "fp-v1";

    /// <summary>Version of the PVGIS mounting-place mapping (flush: building primary + free comparison; rack: free).</summary>
    public const string PvgisMountingMapping = "pvgis-mounting-v1";
}

public static class SimulationErrorCodes
{
    public const string ValidationFailed = "SIMULATION_VALIDATION_FAILED";
    public const string SurfaceNotDefined = "SURFACE_NOT_DEFINED";
    public const string ProductNotFound = "PRODUCT_NOT_FOUND";
    public const string ProductNotSolarPanel = "PRODUCT_NOT_SOLAR_PANEL";
    public const string ProductSpecIncomplete = "PRODUCT_SPEC_INCOMPLETE";
    public const string InstallationBelowDocumentedMinimum = "INSTALLATION_BELOW_DOCUMENTED_MINIMUM";
    public const string InstallationParameterRequired = "INSTALLATION_PARAMETER_REQUIRED";
    public const string PanelFacesIntoSurface = "PANEL_FACES_INTO_SURFACE";
    public const string PanelOrientationUnsupported = "PANEL_ORIENTATION_UNSUPPORTED";
    public const string LayoutLimitExceeded = "SIMULATION_LAYOUT_LIMIT_EXCEEDED";
    public const string SourceChanged = "SIMULATION_SOURCE_CHANGED";
    public const string SimulationNotFound = "SIMULATION_NOT_FOUND";
    public const string AccessDenied = "SIMULATION_ACCESS_DENIED";

    /// <summary>The temporary result is no longer cached (TTL elapsed) and is not the stored selection.</summary>
    public const string SimulationExpired = "SIMULATION_EXPIRED";

    /// <summary>The result cache (Redis) could not be reached; distinct from expiry.</summary>
    public const string CacheUnavailable = "SIMULATION_CACHE_UNAVAILABLE";

    /// <summary>A concurrent selection for the same pre-survey won; reload and retry.</summary>
    public const string SelectionConflict = "SIMULATION_SELECTION_CONFLICT";
}

/// <summary>Warning codes returned with every simulation so the frontend can show limitations.</summary>
public static class SimulationWarningCodes
{
    public const string StructureNotAssessed = "STRUCTURE_NOT_ASSESSED";
    public const string MountingSystemRequirementsUnavailable = "MOUNTING_SYSTEM_REQUIREMENTS_UNAVAILABLE";
    public const string BuildingFireCodeNotChecked = "BUILDING_FIRE_CODE_NOT_CHECKED";
    public const string PreliminaryInstallationValues = "PRELIMINARY_INSTALLATION_VALUES";
    public const string SiteValuesNotVerified = "SITE_VALUES_NOT_VERIFIED";
    public const string ManufacturerValuesNotIndependentlyVerified = "MANUFACTURER_VALUES_NOT_INDEPENDENTLY_VERIFIED";
    public const string ProductInstallationSpecInvalid = "PRODUCT_INSTALLATION_SPEC_INVALID";
    public const string ModuleThicknessAssumed = "MODULE_THICKNESS_ASSUMED";
    public const string RackOnInclinedSurface = "RACK_ON_INCLINED_SURFACE";
    public const string FootprintConservativeBoundingBox = "FOOTPRINT_CONSERVATIVE_BOUNDING_BOX";
    public const string RackSupportHeightAbovePreliminaryThreshold = "RACK_SUPPORT_HEIGHT_ABOVE_PRELIMINARY_THRESHOLD";
    public const string ShadeSpacingNotEvaluated = "SHADE_SPACING_NOT_EVALUATED";
    public const string RowGapBelowShadeEstimate = "ROW_GAP_BELOW_SHADE_ESTIMATE";
    public const string ObstacleShadingNotModeled = "OBSTACLE_SHADING_NOT_MODELED";
    public const string ShadingNotApplied = "SHADING_NOT_APPLIED";
    public const string ShadingBaselineDiffers = "SHADING_BASELINE_DIFFERS";
    public const string SunPositionCheckDeviation = "SUN_POSITION_CHECK_DEVIATION";
    public const string DeclaredAreaDiffers = "DECLARED_AREA_DIFFERS";
    public const string LocationMissing = "LOCATION_MISSING";
    public const string FlushMountThermalAssumption = "FLUSH_MOUNT_THERMAL_ASSUMPTION";
    public const string EnergyProviderFailed = "ENERGY_PROVIDER_FAILED";
    public const string ClimateProviderFailed = "CLIMATE_PROVIDER_FAILED";
    public const string LayoutInfeasible = "LAYOUT_INFEASIBLE";

    /// <summary>Energy and climate are the 2025 HCMC area-weighted regional average, not a measurement or forecast for this roof.</summary>
    public const string RegionalEstimate = "REGIONAL_ESTIMATE";

    /// <summary>PVGIS and the data of this exact configuration were unavailable: the fixed regional reference yield was scaled instead.</summary>
    public const string RegionalReferenceYield = "REGIONAL_REFERENCE_YIELD";

    /// <summary>Some regional samples failed; the estimate is renormalised over the succeeded area (still above the coverage threshold).</summary>
    public const string RegionalBaselineDegraded = "REGIONAL_BASELINE_DEGRADED";

    /// <summary>The site is outside (or not known to be inside) the supported 2025 HCMC territory; no regional estimate is applied.</summary>
    public const string RegionNotSupported = "REGION_NOT_SUPPORTED";
}

public sealed record SimulationWarning(string Code, string Message);
