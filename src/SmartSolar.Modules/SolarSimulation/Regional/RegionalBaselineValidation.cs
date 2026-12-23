namespace SmartSolar.Modules.SolarSimulation.Regional;

/// <summary>Validity of a stored regional PV aggregate: it is used only when complete; nothing is repaired or filled in.</summary>
public static class RegionalBaselineValidation
{
    private const decimal FullCoverageTolerance = 0.000001m;

    /// <summary>Every published sample succeeded (full area weight), twelve distinct calendar months, non-negative yields, annual = Σ monthly.</summary>
    public static bool IsCompletePv(RegionalPvBaseline baseline, RegionalDataset dataset, decimal referenceKwp)
    {
        var c = baseline.Coverage;
        if (c is null || c.Quality != RegionalQualities.Complete || c.SampleCount != dataset.Samples.Count || c.SucceededSampleCount != c.SampleCount
            || c.MissingLocationIds is not { Count: 0 } || c.CoveredWeightFraction + FullCoverageTolerance < 1m)
            return false;
        if (baseline.ReferenceKwp != referenceKwp || baseline.ReferenceRequest is null || baseline.Monthly is not { Count: 12 } monthly)
            return false;
        if (monthly.Any(m => m is null || m.SpecificYieldKwhPerKwp < 0) || monthly.Select(m => m.Month).Distinct().Count() != 12
            || monthly.Any(m => m.Month is < 1 or > 12))
            return false;
        return baseline.AnnualSpecificYieldKwhPerKwp == monthly.Sum(m => m.SpecificYieldKwhPerKwp);
    }
}
