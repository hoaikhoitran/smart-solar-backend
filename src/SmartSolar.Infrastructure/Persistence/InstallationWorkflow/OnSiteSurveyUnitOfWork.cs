using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.OnSiteSurveys;
using SmartSolar.Modules.PreSurvey.Enums;
using SmartSolar.Modules.Scheduling.Constants;

namespace SmartSolar.Infrastructure.Persistence.InstallationWorkflow;

public sealed class OnSiteSurveyUnitOfWork(AppDbContext db) : TransactionalUnitOfWork(db), IOnSiteSurveyUnitOfWork
{
    public Task<Guid?> GetSurveyRequestCustomerUserIdAsync(Guid surveyRequestId, CancellationToken cancellationToken)
        => Db.SurveyRequests.AsNoTracking().Where(s => s.Id == surveyRequestId).Select(s => (Guid?)s.PropertySite.Customer.UserId).FirstOrDefaultAsync(cancellationToken);

    public async Task<SurveyAppointmentContext?> GetActiveAppointmentAsync(Guid appointmentId, CancellationToken cancellationToken)
    {
        var row = await Db.TechnicianAppointments.AsNoTracking()
            .Where(a => a.Id == appointmentId && a.Status != AppointmentStatuses.Cancelled && a.ReplacedByAppointmentId == null && a.SurveyRequestId != null)
            .Join(Db.SurveyRequests, a => a.SurveyRequestId, s => s.Id, (a, s) => new { a, s.AssignedSaleId, s.Status })
            .Join(Db.PropertySites, x => x.a.PropertySiteId, p => p.Id, (x, p) => new { x.a, x.AssignedSaleId, x.Status, p.Latitude, p.Longitude })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null
            ? null
            : new SurveyAppointmentContext(row.a.Id, row.a.SurveyRequestId!.Value, row.a.AssignedTechnicianUserId ?? Guid.Empty, row.a.Status,
                row.a.StartsAt, row.a.EndsAt, row.AssignedSaleId, row.Status.ToString(), row.a.PropertySiteId, row.Latitude, row.Longitude);
    }

    public async Task<IReadOnlyList<SurveyCatalogProduct>> GetCatalogProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
        => await Db.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id) && p.DeletedAt == null)
            .Select(p => new SurveyCatalogProduct(p.Id, p.ProductType, p.Unit, p.Status == SmartSolar.Modules.Catalog.Enums.ProductStatus.Active))
            .ToListAsync(cancellationToken);

    public Task LockTechnicianAsync(Guid technicianUserId, CancellationToken cancellationToken)
        => LockTechnicianProfilesAsync([technicianUserId], cancellationToken);

    public Task<OnSiteSurveyReport?> FindReportBySurveyRequestAsync(Guid surveyRequestId, bool track, CancellationToken cancellationToken)
        => (track ? Db.OnSiteSurveyReports : Db.OnSiteSurveyReports.AsNoTracking()).FirstOrDefaultAsync(r => r.SurveyRequestId == surveyRequestId, cancellationToken);

    public Task<OnSiteSurveyReport?> FindReportAsync(Guid reportId, bool track, CancellationToken cancellationToken)
        => (track ? Db.OnSiteSurveyReports : Db.OnSiteSurveyReports.AsNoTracking()).FirstOrDefaultAsync(r => r.Id == reportId, cancellationToken);

    public async Task<IReadOnlyList<OnSiteSurveyObstacle>> GetObstaclesAsync(Guid reportId, CancellationToken cancellationToken)
        => await Db.OnSiteSurveyObstacles.AsNoTracking().Where(o => o.ReportId == reportId).OrderBy(o => o.SortOrder).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OnSiteSurveyAttachment>> GetAttachmentsAsync(Guid reportId, CancellationToken cancellationToken)
        => (await Db.OnSiteSurveyAttachments.AsNoTracking().Where(a => a.ReportId == reportId).ToListAsync(cancellationToken)).OrderBy(a => a.AddedAt).ToList();

    public async Task<IReadOnlyList<OnSiteSurveyAmendment>> GetAmendmentsAsync(Guid reportId, CancellationToken cancellationToken)
        => await Db.OnSiteSurveyAmendments.AsNoTracking().Where(a => a.ReportId == reportId).OrderBy(a => a.AmendmentNumber).ToListAsync(cancellationToken);

    public Task<bool> IsFileAttachedAsync(Guid fileId, CancellationToken cancellationToken)
        => Db.OnSiteSurveyAttachments.AsNoTracking().AnyAsync(a => a.FileId == fileId, cancellationToken);

    public async Task ReplaceObstaclesAsync(Guid reportId, IReadOnlyList<OnSiteSurveyObstacle> obstacles, CancellationToken cancellationToken)
    {
        Db.OnSiteSurveyObstacles.RemoveRange(await Db.OnSiteSurveyObstacles.Where(o => o.ReportId == reportId).ToListAsync(cancellationToken));
        Db.OnSiteSurveyObstacles.AddRange(obstacles);
    }

    public async Task<bool> RemoveAttachmentAsync(Guid reportId, Guid attachmentId, CancellationToken cancellationToken)
    {
        var attachment = await Db.OnSiteSurveyAttachments.FirstOrDefaultAsync(a => a.Id == attachmentId && a.ReportId == reportId, cancellationToken);
        if (attachment is null) return false;
        Db.OnSiteSurveyAttachments.Remove(attachment);
        return true;
    }

    public async Task<bool> TryCompleteAppointmentAsync(Guid appointmentId, Guid technicianUserId, DateTimeOffset completedAt, CancellationToken cancellationToken)
        => await Db.TechnicianAppointments
            .Where(a => a.Id == appointmentId && a.AssignedTechnicianUserId == technicianUserId
                        && (a.Status == AppointmentStatuses.Accepted || a.Status == AppointmentStatuses.Assigned))
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, AppointmentStatuses.Completed)
                .SetProperty(a => a.CompletedAt, completedAt)
                .SetProperty(a => a.UpdatedAt, completedAt)
                .SetProperty(a => a.Revision, a => a.Revision + 1), cancellationToken) == 1;

    public async Task<ReplacementSurveyOrigin?> GetReplacementOriginAsync(Guid surveyRequestId, CancellationToken cancellationToken)
    {
        var purchase = await Db.SurveyRequests.AsNoTracking()
            .Where(s => s.Id == surveyRequestId && s.Source == SmartSolar.Modules.PreSurvey.Entities.SurveyRequestSources.ReplacementPurchase && s.OriginAssetId != null)
            .Select(s => new { AssetId = s.OriginAssetId!.Value, s.OriginServiceRequestId })
            .FirstOrDefaultAsync(cancellationToken);
        if (purchase is null) return null;
        var asset = await Db.InstalledAssets.AsNoTracking().Where(a => a.Id == purchase.AssetId)
            .Select(a => new
            {
                a.SerialNumber,
                SurveyRequestId = Db.InstallationProjects.Where(p => p.Id == a.ProjectId).Select(p => (Guid?)p.SurveyRequestId).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(cancellationToken);
        return new ReplacementSurveyOrigin(purchase.AssetId, asset?.SerialNumber, purchase.OriginServiceRequestId, asset?.SurveyRequestId);
    }

    public Task<bool> IsReplacementCompatibilityConfirmedAsync(Guid reportId, CancellationToken cancellationToken)
        => Db.AfterSalesEvents.AsNoTracking().AnyAsync(e => e.SubjectType == SmartSolar.Modules.AfterSales.EventSubjects.SurveyReport && e.SubjectId == reportId
            && e.EventType == ReplacementSurveyReasons.ConfirmedEvent, cancellationToken);

    public void RecordReplacementCompatibility(Guid reportId, ReplacementSurveyOrigin origin, Guid actorUserId, string eventType, string detail, DateTimeOffset now)
    {
        void Add(string subject, Guid id) => Db.AfterSalesEvents.Add(new SmartSolar.Modules.AfterSales.AfterSalesEvent
        {
            Id = Guid.NewGuid(), SubjectType = subject, SubjectId = id, EventType = eventType, ActorUserId = actorUserId,
            Detail = detail.Length <= 2000 ? detail : detail[..2000], CreatedAt = now,
        });
        Add(SmartSolar.Modules.AfterSales.EventSubjects.SurveyReport, reportId);
        Add(SmartSolar.Modules.AfterSales.EventSubjects.Asset, origin.OriginAssetId);
        if (origin.OriginServiceRequestId is { } request) Add(SmartSolar.Modules.AfterSales.EventSubjects.Request, request);
    }

    public Task<bool> HasLiveContractAsync(Guid surveyRequestId, CancellationToken cancellationToken)
        => Db.CustomerContracts.AsNoTracking()
            .AnyAsync(c => c.SurveyRequestId == surveyRequestId && c.Status != SmartSolar.Modules.CustomerContracts.ContractStatuses.Superseded && c.Status != SmartSolar.Modules.CustomerContracts.ContractStatuses.Discarded, cancellationToken);

    public async Task<bool> TryCancelAppointmentAsync(Guid appointmentId, Guid technicianUserId, string reason, DateTimeOffset cancelledAt, CancellationToken cancellationToken)
        => await Db.TechnicianAppointments
            .Where(a => a.Id == appointmentId && a.AssignedTechnicianUserId == technicianUserId
                        && (a.Status == AppointmentStatuses.Accepted || a.Status == AppointmentStatuses.Assigned))
            .ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, AppointmentStatuses.Cancelled)
                .SetProperty(a => a.CancelledAt, cancelledAt)
                .SetProperty(a => a.CancellationReason, reason)
                .SetProperty(a => a.UpdatedAt, cancelledAt)
                .SetProperty(a => a.Revision, a => a.Revision + 1), cancellationToken) == 1;

    public Task<Guid?> FindCancelledAppointmentSurveyRequestAsync(Guid appointmentId, Guid technicianUserId, string reason, CancellationToken cancellationToken)
        => Db.TechnicianAppointments.AsNoTracking()
            .Where(a => a.Id == appointmentId && a.Status == AppointmentStatuses.Cancelled && a.AssignedTechnicianUserId == technicianUserId
                        && a.CancellationReason == reason)
            .Select(a => a.SurveyRequestId).FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> GetSurveyRequestAssignedSaleIdAsync(Guid surveyRequestId, CancellationToken cancellationToken)
        => Db.SurveyRequests.AsNoTracking().Where(s => s.Id == surveyRequestId).Select(s => s.AssignedSaleId).FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> TryCompleteSurveyRequestAsync(Guid surveyRequestId, CancellationToken cancellationToken)
        => await Db.SurveyRequests
            .Where(s => s.Id == surveyRequestId && s.Status == SurveyRequestStatus.Scheduled)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, SurveyRequestStatus.Completed), cancellationToken) == 1;

    public void AddReport(OnSiteSurveyReport report) => Db.OnSiteSurveyReports.Add(report);
    public void AddAttachment(OnSiteSurveyAttachment attachment) => Db.OnSiteSurveyAttachments.Add(attachment);
    public void AddAmendment(OnSiteSurveyAmendment amendment) => Db.OnSiteSurveyAmendments.Add(amendment);
}
