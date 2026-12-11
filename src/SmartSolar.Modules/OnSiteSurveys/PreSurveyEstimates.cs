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
