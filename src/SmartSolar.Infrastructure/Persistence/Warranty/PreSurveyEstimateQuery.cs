using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.OnSiteSurveys;

namespace SmartSolar.Infrastructure.Persistence.Warranty;

public sealed class PreSurveyEstimateQuery(AppDbContext db) : IPreSurveyEstimateQuery
{
    public async Task<PreSurveyEstimate?> GetForSurveyRequestAsync(Guid surveyRequestId, CancellationToken cancellationToken)
        => await (from r in db.SurveyRequests.AsNoTracking()
                  where r.Id == surveyRequestId
                  join p in db.PreSurveys.AsNoTracking() on r.PreSurveyId equals p.Id
                  join s in db.SelectedSimulations.AsNoTracking() on new { PreSurveyId = p.Id, SimulationId = p.SelectedSimulationId!.Value }
                      equals new { s.PreSurveyId, s.SimulationId }
                  select new PreSurveyEstimate(TechnicalDataSources.SimulationEstimate, p.Id, s.SimulationId, s.SelectedAt, s.AlgorithmVersion, s.EnergyStatus,
                      s.MountingType, s.ProductId, s.ProductSku, s.ProductName, s.PanelCount, s.InstalledCapacityKwp, s.AnnualEnergyKwh,
                      s.SpecificYieldKwhPerKwpYear, s.PanelTiltDegree, s.PanelAzimuthDegree, PreSurveyEstimate.DisclaimerText))
            .FirstOrDefaultAsync(cancellationToken);
}
