using SmartSolar.Modules.Common.Notifications;
using SmartSolar.Modules.Common.Persistence;

namespace SmartSolar.Modules.OnSiteSurveys;

/// <summary>The Flow 1 appointment a technician surveys, as seen by Installation Flow.</summary>
public sealed record SurveyAppointmentContext(
    Guid AppointmentId, Guid SurveyRequestId, Guid TechnicianUserId, string AppointmentStatus,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, Guid? AssignedSaleId, string SurveyRequestStatus,
    Guid PropertySiteId, decimal? SiteLatitude, decimal? SiteLongitude);

/// <summary>
/// A REPLACEMENT_PURCHASE survey request's original device and the survey request of the installation that device belongs to
/// (<c>OriginAssetId → InstalledAsset.ProjectId → InstallationProject.SurveyRequestId</c>); <see cref="OriginalSurveyRequestId"/> is null when the device has
/// no installation project.
/// </summary>
public sealed record ReplacementSurveyOrigin(Guid OriginAssetId, string? OriginalSerialNumber, Guid? OriginServiceRequestId, Guid? OriginalSurveyRequestId);

/// <summary>What the bill-of-materials check needs about a catalog product (never its price).</summary>
public sealed record SurveyCatalogProduct(Guid ProductId, string ProductType, string Unit, bool IsActive);

public interface IOnSiteSurveyUnitOfWork : ITransactionalUnitOfWork, IInAppNotificationWriter
{
    /// <summary>The customer account that owns the survey request's property (the recipient of the survey result), or null.</summary>
    Task<Guid?> GetSurveyRequestCustomerUserIdAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    /// <summary>The non-deleted catalog products among <paramref name="productIds"/> (unknown ids are simply absent).</summary>
    Task<IReadOnlyList<SurveyCatalogProduct>> GetCatalogProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);

    /// <summary>The ACTIVE (not cancelled/replaced) appointment, or null.</summary>
    Task<SurveyAppointmentContext?> GetActiveAppointmentAsync(Guid appointmentId, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the technician's scheduling profile inside the current transaction (the lock staff reassignment takes), so an
    /// on-site write and a reassignment of the same appointment are serialised.
    /// </summary>
    Task LockTechnicianAsync(Guid technicianUserId, CancellationToken cancellationToken);

    Task<OnSiteSurveyReport?> FindReportBySurveyRequestAsync(Guid surveyRequestId, bool track, CancellationToken cancellationToken);
    Task<OnSiteSurveyReport?> FindReportAsync(Guid reportId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<OnSiteSurveyObstacle>> GetObstaclesAsync(Guid reportId, CancellationToken cancellationToken);
    Task<IReadOnlyList<OnSiteSurveyAttachment>> GetAttachmentsAsync(Guid reportId, CancellationToken cancellationToken);
    Task<IReadOnlyList<OnSiteSurveyAmendment>> GetAmendmentsAsync(Guid reportId, CancellationToken cancellationToken);
    Task<bool> IsFileAttachedAsync(Guid fileId, CancellationToken cancellationToken);
    Task ReplaceObstaclesAsync(Guid reportId, IReadOnlyList<OnSiteSurveyObstacle> obstacles, CancellationToken cancellationToken);
    Task<bool> RemoveAttachmentAsync(Guid reportId, Guid attachmentId, CancellationToken cancellationToken);

    /// <summary>
    /// Moves the appointment from ACCEPTED/ASSIGNED to COMPLETED (conditional update, sets completed_at) only while
    /// <paramref name="technicianUserId"/> is still its confirmed technician; false otherwise (e.g. reassigned meanwhile).
    /// </summary>
    Task<bool> TryCompleteAppointmentAsync(Guid appointmentId, Guid technicianUserId, DateTimeOffset completedAt, CancellationToken cancellationToken);

    /// <summary>
    /// Cancels the ACCEPTED / ASSIGNED appointment (conditional update: status, cancelled_at, reason) only while <paramref name="technicianUserId"/> is its
    /// confirmed technician; false otherwise. Used when an older replacement purchase's survey is reused instead of performed (2026-12-21).
    /// </summary>
    Task<bool> TryCancelAppointmentAsync(Guid appointmentId, Guid technicianUserId, string reason, DateTimeOffset cancelledAt, CancellationToken cancellationToken);

    /// <summary>
    /// The survey request of an appointment CANCELLED with <paramref name="reason"/> whose confirmed technician is <paramref name="technicianUserId"/> (null
    /// otherwise): a repeated reuse of an older replacement purchase's survey finds its completed report through it.
    /// </summary>
    Task<Guid?> FindCancelledAppointmentSurveyRequestAsync(Guid appointmentId, Guid technicianUserId, string reason, CancellationToken cancellationToken);

    /// <summary>The Sales owner of the survey request (null when unclaimed).</summary>
    Task<Guid?> GetSurveyRequestAssignedSaleIdAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    /// <summary>Moves the survey request from Scheduled to Completed (conditional update); false when it was not Scheduled.</summary>
    Task<bool> TryCompleteSurveyRequestAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    /// <summary>True when a contract that is not SUPERSEDED exists for the survey request (the commercial deal is formed).</summary>
    Task<bool> HasLiveContractAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    /// <summary>The original device of a REPLACEMENT_PURCHASE survey request; null for every other request.</summary>
    Task<ReplacementSurveyOrigin?> GetReplacementOriginAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    /// <summary>True when the report was completed by the replacement-purchase compatibility confirmation.</summary>
    Task<bool> IsReplacementCompatibilityConfirmedAsync(Guid reportId, CancellationToken cancellationToken);

    /// <summary>
    /// Audits the compatibility confirmation (after_sales_event, no event-type constraint): on the purchase's report (the marker that labels its facts
    /// <see cref="TechnicalDataSources.ConfirmedOriginalSurvey"/>), on the original device and on the after-sales request that opened the purchase.
    /// </summary>
    void RecordReplacementCompatibility(Guid reportId, ReplacementSurveyOrigin origin, Guid actorUserId, string eventType, string detail, DateTimeOffset now);

    void AddReport(OnSiteSurveyReport report);
    void AddAttachment(OnSiteSurveyAttachment attachment);
    void AddAmendment(OnSiteSurveyAmendment amendment);
}
