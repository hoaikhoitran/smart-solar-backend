namespace SmartSolar.Modules.OnSiteSurveys;

/// <summary>Where a technical figure comes from: never present a simulation estimate as measured or contracted data.</summary>
public static class TechnicalDataSources
{
    /// <summary>Pre-survey simulation (PVGIS / weather model): an estimate, not guaranteed actual production.</summary>
    public const string SimulationEstimate = "SIMULATION_ESTIMATE";
    /// <summary>Measured or assessed by the technician on site.</summary>
    public const string OnSiteMeasurement = "ON_SITE_MEASUREMENT";
    /// <summary>The equipment configuration of the agreed quotation / contract.</summary>
    public const string ApprovedConfiguration = "APPROVED_CONFIGURATION";
    /// <summary>
    /// Replacement purchase (2026-12-19): the measurements of the original installation's verified on-site survey, carried over to the purchase's own
    /// survey after the technician confirmed on site that the replacement needs no structural, electrical or configuration change and re-assessed the three
    /// criteria. Not a new measurement; the purchase survey's notes name the original survey and its version.
    /// </summary>
    public const string ConfirmedOriginalSurvey = "CONFIRMED_ORIGINAL_SURVEY";
    /// <summary>
    /// Replacement purchase (2026-12-21): the original installation's completed survey reused as it stands — measurements, obstacles, the three criteria
    /// and the FEASIBLE conclusion (report <c>reused_from_report_id</c> / <c>reused_from_version</c>); no new site survey and no on-site re-assessment.
    /// The technician stated from the diagnosis that the replacement needs no structural, electrical or configuration change.
    /// </summary>
    public const string ReusedOriginalSurvey = "REUSED_ORIGINAL_SURVEY";
}

/// <summary>The customer's selected pre-survey simulation, labelled as an estimate.</summary>
public sealed record PreSurveyEstimate(string Source, Guid PreSurveyId, Guid SimulationId, DateTimeOffset SelectedAt, string AlgorithmVersion, string EnergyStatus,
    string MountingType, Guid ProductId, string ProductSku, string ProductName, int EstimatedPanelCount, decimal EstimatedCapacityKwp,
    decimal? EstimatedAnnualEnergyKwh, decimal? EstimatedSpecificYieldKwhPerKwpYear, decimal PanelTiltDegree, decimal PanelAzimuthDegree, string Disclaimer)
{
    public const string DisclaimerText = "Ước tính từ mô phỏng khảo sát sơ bộ; không phải sản lượng thực tế đo được và không được cam kết.";
}

/// <summary>Reads the selected pre-survey simulation of a survey request (read only; the simulation module is unchanged).</summary>
public interface IPreSurveyEstimateQuery
{
    Task<PreSurveyEstimate?> GetForSurveyRequestAsync(Guid surveyRequestId, CancellationToken cancellationToken);
}
