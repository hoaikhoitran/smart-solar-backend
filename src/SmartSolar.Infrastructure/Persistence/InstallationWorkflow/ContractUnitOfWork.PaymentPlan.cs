using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Identity.Enums;
using SmartSolar.Modules.Payments;

namespace SmartSolar.Infrastructure.Persistence.InstallationWorkflow;

/// <summary>Persistence of the 30/70 payment plan (installments, paper signature, collection, contract read-all and access audit).</summary>
public sealed partial class ContractUnitOfWork
{
    public async Task LockContractAsync(Guid contractId, CancellationToken cancellationToken)
    {
        // SQLite serialises writers itself.
        if (Db.Database.IsNpgsql())
            await Db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM customer_contract WHERE id = {contractId} FOR UPDATE", cancellationToken);
    }

    public async Task<IReadOnlyList<ContractInstallment>> GetInstallmentsAsync(Guid contractId, bool track, CancellationToken cancellationToken)
        => await (track ? Db.ContractInstallments : Db.ContractInstallments.AsNoTracking()).Where(i => i.ContractId == contractId).OrderBy(i => i.Sequence)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ContractInstallment>> GetInstallmentsForContractsAsync(IReadOnlyCollection<Guid> contractIds, CancellationToken cancellationToken)
        => contractIds.Count == 0 ? []
            : await Db.ContractInstallments.AsNoTracking().Where(i => contractIds.Contains(i.ContractId)).OrderBy(i => i.Sequence).ToListAsync(cancellationToken);

    public Task<ContractInstallment?> FindInstallmentAsync(Guid installmentId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ContractInstallments : Db.ContractInstallments.AsNoTracking()).FirstOrDefaultAsync(i => i.Id == installmentId, cancellationToken);

    public Task<bool> HasPayableInstallmentAttemptAsync(Guid installmentId, CancellationToken cancellationToken)
        => Db.PaymentAttemptItems.AsNoTracking().Where(i => i.ContractInstallmentId == installmentId)
            .Join(Db.PaymentAttempts, i => i.PaymentAttemptId, a => a.Id, (i, a) => a.Status)
            .AnyAsync(s => s == PaymentStatuses.Pending || s == PaymentStatuses.Processing, cancellationToken);

    public void AddInstallment(ContractInstallment installment) => Db.ContractInstallments.Add(installment);

    public async Task<IReadOnlyList<ContractSignatureSet>> GetSignatureSetsAsync(Guid contractId, bool track, CancellationToken cancellationToken)
        => await (track ? Db.ContractSignatureSets : Db.ContractSignatureSets.AsNoTracking()).Where(s => s.ContractId == contractId).OrderBy(s => s.Version)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ContractSignedPage>> GetSignedPagesAsync(Guid contractId, bool track, CancellationToken cancellationToken)
        => await (track ? Db.ContractSignedPages : Db.ContractSignedPages.AsNoTracking()).Where(p => p.ContractId == contractId)
            .OrderBy(p => p.PageNumber).ThenBy(p => p.UploadedAt).ToListAsync(cancellationToken);

    public void AddSignatureSet(ContractSignatureSet set) => Db.ContractSignatureSets.Add(set);
    public void AddSignedPage(ContractSignedPage page) => Db.ContractSignedPages.Add(page);

    public async Task<IReadOnlyList<ContractInAppSignature>> GetInAppSignaturesAsync(Guid contractId, CancellationToken cancellationToken)
        => await Db.ContractInAppSignatures.AsNoTracking().Where(s => s.ContractId == contractId).OrderBy(s => s.SignedAt).ToListAsync(cancellationToken);

    public void AddInAppSignature(ContractInAppSignature signature) => Db.ContractInAppSignatures.Add(signature);

    public async Task WithdrawSignatureAsync(Guid signatureId, Guid actorUserId, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var signature = await Db.ContractInAppSignatures.FirstAsync(s => s.Id == signatureId && s.Status == ContractInAppSignatureStatusValid, cancellationToken);
        signature.Status = InAppSignatureStatuses.Withdrawn;
        signature.WithdrawnAt = now;
        signature.WithdrawnByUserId = actorUserId;
        signature.WithdrawalReason = reason;
    }

    private const string ContractInAppSignatureStatusValid = InAppSignatureStatuses.Valid;

    public Task<bool> IsSignatureFileUsedAsync(Guid fileId, CancellationToken cancellationToken)
        => Db.ContractInAppSignatures.AsNoTracking().AnyAsync(s => s.SignatureFileId == fileId, cancellationToken);

    public Task<ContractSignatory?> FindActiveSignatoryAsync(Guid userId, CancellationToken cancellationToken)
        => Db.ContractSignatories.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId && s.RevokedAt == null, cancellationToken);

    public Task<ContractSignatory?> FindSignatoryAsync(Guid signatoryId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ContractSignatories : Db.ContractSignatories.AsNoTracking()).FirstOrDefaultAsync(s => s.Id == signatoryId, cancellationToken);

    public async Task<IReadOnlyList<ContractSignatory>> ListSignatoriesAsync(bool includeRevoked, CancellationToken cancellationToken)
        => await Db.ContractSignatories.AsNoTracking().Where(s => includeRevoked || s.RevokedAt == null).OrderByDescending(s => s.AuthorizedAt).ToListAsync(cancellationToken);

    /// <summary>
    /// The signatories who can countersign today: an unrevoked authorization held by an ACTIVE Manager account (Business V4). An authorization granted to
    /// an Admin under Business V3, or held by a deactivated / demoted account, stays on record but is neither notified nor counted as ready.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ListActiveSignatoryUserIdsAsync(CancellationToken cancellationToken)
        => await Db.ContractSignatories.AsNoTracking()
            .Where(s => s.RevokedAt == null && Db.UserAccounts.Any(u => u.Id == s.UserId && u.DeletedAt == null && u.Status == UserStatus.Active
                && u.UserRoles.Any(r => r.Role.Code == SmartSolar.Modules.Identity.Constants.RoleCodes.Manager)))
            .Select(s => s.UserId).Distinct().ToListAsync(cancellationToken);

    public void AddSignatory(ContractSignatory signatory) => Db.ContractSignatories.Add(signatory);

    public Task<ContractFinalDocument?> FindFinalDocumentAsync(Guid contractId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ContractFinalDocuments : Db.ContractFinalDocuments.AsNoTracking()).FirstOrDefaultAsync(d => d.ContractId == contractId, cancellationToken);

    public void AddFinalDocument(ContractFinalDocument document) => Db.ContractFinalDocuments.Add(document);

    public Task<DateTimeOffset?> LatestGeneratedFinalDocumentAtAsync(CancellationToken cancellationToken)
        => Db.ContractFinalDocuments.AsNoTracking().Where(d => d.Status == ContractFinalDocumentStatuses.Generated).MaxAsync(d => d.GeneratedAt, cancellationToken);

    public async Task<ContractSigningSnapshot?> FindSigningSnapshotAsync(Guid contractId, int signingSession, CancellationToken cancellationToken)
        => Db.ContractSigningSnapshots.Local.FirstOrDefault(s => s.ContractId == contractId && s.SigningSession == signingSession)
           ?? await Db.ContractSigningSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.ContractId == contractId && s.SigningSession == signingSession, cancellationToken);

    public void AddSigningSnapshot(ContractSigningSnapshot snapshot) => Db.ContractSigningSnapshots.Add(snapshot);

    public async Task<IReadOnlyList<Guid>> ListFinalDocumentsToGenerateAsync(DateTimeOffset attemptedBefore, int maxAttempts, int take, CancellationToken cancellationToken)
        => await Db.ContractFinalDocuments.AsNoTracking()
            .Where(d => d.Status != ContractFinalDocumentStatuses.Generated && d.Attempts < maxAttempts && (d.LastAttemptAt == null || d.LastAttemptAt < attemptedBefore))
            .OrderBy(d => d.RequestedAt).Select(d => d.ContractId).Take(take).ToListAsync(cancellationToken);

    public Task<bool> IsActiveStaffAsync(Guid userId, IReadOnlyCollection<string> roleCodes, CancellationToken cancellationToken)
        => Db.UserAccounts.AsNoTracking().AnyAsync(u => u.Id == userId && u.DeletedAt == null && u.Status == SmartSolar.Modules.Identity.Enums.UserStatus.Active
            && u.UserRoles.Any(r => roleCodes.Contains(r.Role.Code)), cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> GetUserNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        return ids.Count == 0 ? new Dictionary<Guid, string>()
            : await Db.UserAccounts.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
    }

    public async Task<(IReadOnlyList<CustomerContract> Rows, int Total)> PageByTechnicalReviewStatusAsync(string status, int skip, int take,
        CancellationToken cancellationToken, bool awaitingCountersignature = false)
    {
        var query = Db.CustomerContracts.AsNoTracking().Where(c => c.TechnicalReviewStatus == status);
        if (awaitingCountersignature)
            query = query.Where(c => (c.Status == ContractStatuses.Draft || c.Status == ContractStatuses.AwaitingSignature)
                && Db.ContractInAppSignatures.Any(s => s.ContractId == c.Id && s.SigningSession == c.SigningSession && s.Status == InAppSignatureStatuses.Valid
                    && s.Party == SigningParties.Customer)
                && !Db.ContractInAppSignatures.Any(s => s.ContractId == c.Id && s.Status == InAppSignatureStatuses.Valid && s.Party == SigningParties.Company));
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(c => c.TechnicalSubmittedAt ?? c.CreatedAt).ThenBy(c => c.Id).Skip(skip).Take(take).ToListAsync(cancellationToken);
        return (rows, total);
    }

    public async Task<SurveyConclusion?> GetSurveyConclusionAsync(Guid surveyRequestId, CancellationToken cancellationToken)
        => await Db.OnSiteSurveyReports.AsNoTracking().Where(r => r.SurveyRequestId == surveyRequestId)
            .OrderByDescending(r => r.Status == SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyStatuses.Completed).ThenByDescending(r => r.UpdatedAt)
            .Select(r => new SurveyConclusion(r.Id, r.Version, r.Status, r.InstallationFeasibility, r.CompletedAt, r.TechnicianUserId, r.RoofType, r.RoofMaterial,
                r.RoofCondition, r.UsableAreaM2, r.TiltDegree, r.AzimuthDegree, r.ElectricalConnectionNotes, r.ProposedInverterLocation, r.ProposedPanelLayoutNotes, r.Notes,
                r.StructuralSuitability, r.StructuralAssessmentNotes, r.ElectricalSuitability, r.SafetyRequirements, r.FeasibilityReasons,
                SmartSolar.Modules.OnSiteSurveys.TechnicalDataSources.OnSiteMeasurement, r.FireSafetySuitability, r.RequiredPermits, r.ConditionsConfirmedVersion))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<Guid?> GetSurveyTechnicianAsync(Guid surveyRequestId, CancellationToken cancellationToken)
        => await Db.OnSiteSurveyReports.AsNoTracking()
            .Where(r => r.SurveyRequestId == surveyRequestId && r.Status == SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyStatuses.Completed)
            .OrderByDescending(r => r.CompletedAt).Select(r => (Guid?)r.TechnicianUserId).FirstOrDefaultAsync(cancellationToken);

    public Task<ContractCollectionCase?> FindCollectionCaseAsync(Guid caseId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ContractCollectionCases : Db.ContractCollectionCases.AsNoTracking()).FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken);

    public Task<ContractCollectionCase?> FindOpenCollectionCaseAsync(Guid installmentId, bool track, CancellationToken cancellationToken)
        => (track ? Db.ContractCollectionCases : Db.ContractCollectionCases.AsNoTracking())
            .FirstOrDefaultAsync(c => c.InstallmentId == installmentId && c.Status != CollectionCaseStatuses.Resolved, cancellationToken);

    public async Task<IReadOnlyList<ContractCollectionCase>> GetCollectionCasesAsync(Guid contractId, CancellationToken cancellationToken)
        => await Db.ContractCollectionCases.AsNoTracking().Where(c => c.ContractId == contractId).OrderByDescending(c => c.OpenedAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ContractCollectionActivity>> GetCollectionActivitiesAsync(Guid caseId, CancellationToken cancellationToken)
        => await Db.ContractCollectionActivities.AsNoTracking().Where(a => a.CaseId == caseId).OrderBy(a => a.OccurredAt).ToListAsync(cancellationToken);

    public async Task<(IReadOnlyList<ContractCollectionCase> Rows, int Total)> PageCollectionCasesAsync(CollectionCaseFilter filter, int skip, int take,
        CancellationToken cancellationToken)
    {
        var query = Db.ContractCollectionCases.AsNoTracking().AsQueryable();
        if (filter.Status is { } status) query = query.Where(c => c.Status == status);
        if (filter.OpenOnly) query = query.Where(c => c.Status != CollectionCaseStatuses.Resolved);
        if (filter.CustomerUserId is { } customer) query = query.Where(c => c.CustomerUserId == customer);
        if (filter.ContractId is { } contract) query = query.Where(c => c.ContractId == contract);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(c => c.DueAt).ThenBy(c => c.Id).Skip(skip).Take(take).ToListAsync(cancellationToken);
        return (rows, total);
    }

    public async Task<IReadOnlyList<Guid>> ListOverdueInstallmentsWithoutCaseAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
        => await Db.ContractInstallments.AsNoTracking()
            .Where(i => i.Status == InstallmentStatuses.Due && i.DueAt != null && i.DueAt < now
                        && !Db.ContractCollectionCases.Any(c => c.InstallmentId == i.Id && c.Status != CollectionCaseStatuses.Resolved))
            .OrderBy(i => i.DueAt).Select(i => i.Id).Take(limit).ToListAsync(cancellationToken);

    public void AddCollectionCase(ContractCollectionCase collectionCase) => Db.ContractCollectionCases.Add(collectionCase);
    public void AddCollectionActivity(ContractCollectionActivity activity) => Db.ContractCollectionActivities.Add(activity);
    public void AddAccessAudit(ContractAccessAudit audit) => Db.ContractAccessAudits.Add(audit);

    public async Task<(IReadOnlyList<ContractListRow> Rows, int Total)> PageContractsAsync(ContractListFilter filter, int skip, int take,
        CancellationToken cancellationToken)
    {
        var contracts = Db.CustomerContracts.AsNoTracking().AsQueryable();
        if (filter.CustomerUserId is { } customer) contracts = contracts.Where(c => c.CustomerUserId == customer);
        if (filter.Status is { } status) contracts = contracts.Where(c => c.Status == status);
        if (filter.PaymentPlan is { } plan)
            contracts = plan == "LEGACY" ? contracts.Where(c => c.PaymentPlan == null) : contracts.Where(c => c.PaymentPlan == plan);
        if (filter.SurveyRequestId is { } request) contracts = contracts.Where(c => c.SurveyRequestId == request);
        if (filter.QuotationId is { } quotation) contracts = contracts.Where(c => c.QuotationId == quotation);
        if (filter.PropertySiteId is { } site)
            contracts = contracts.Where(c => Db.SurveyRequests.Any(s => s.Id == c.SurveyRequestId && s.PropertySiteId == site));
        if (filter.ProjectId is { } project)
            contracts = contracts.Where(c => Db.InstallationProjects.Any(p => p.Id == project && p.ContractId == c.Id));
        if (filter.Overdue == true && filter.Now is { } now)
            contracts = contracts.Where(c => Db.ContractInstallments.Any(i => i.ContractId == c.Id && i.Status == InstallmentStatuses.Due && i.DueAt != null && i.DueAt < now));
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim().ToLower();
            contracts = contracts.Where(c => c.ContractNumber.ToLower().Contains(term)
                || Db.UserAccounts.Any(u => u.Id == c.CustomerUserId && (u.FullName.ToLower().Contains(term) || u.Email.ToLower().Contains(term)
                    || (u.Phone != null && u.Phone.Contains(term)))));
        }
        var total = await contracts.CountAsync(cancellationToken);
        var rows = await Rows(contracts.OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Skip(skip).Take(take)).ToListAsync(cancellationToken);
        return (rows, total);
    }

    public Task<ContractListRow?> GetContractRowAsync(Guid contractId, CancellationToken cancellationToken)
        => Rows(Db.CustomerContracts.AsNoTracking().Where(c => c.Id == contractId)).FirstOrDefaultAsync(cancellationToken);

    private IQueryable<ContractListRow> Rows(IQueryable<CustomerContract> contracts)
        => contracts.Select(c => new ContractListRow(c.Id, c.ContractNumber, c.Version, c.Status, c.PaymentPlan, c.CustomerUserId,
            Db.UserAccounts.Where(u => u.Id == c.CustomerUserId).Select(u => u.FullName).FirstOrDefault() ?? "",
            Db.UserAccounts.Where(u => u.Id == c.CustomerUserId).Select(u => u.Phone).FirstOrDefault(),
            c.SurveyRequestId,
            Db.SurveyRequests.Where(s => s.Id == c.SurveyRequestId).Select(s => (Guid?)s.PropertySiteId).FirstOrDefault(),
            Db.SurveyRequests.Where(s => s.Id == c.SurveyRequestId).Join(Db.PropertySites, s => s.PropertySiteId, p => p.Id, (s, p) => p.Name).FirstOrDefault(),
            c.QuotationId, c.TotalAmount,
            Db.InstallationProjects.Where(p => p.ContractId == c.Id).Select(p => (Guid?)p.Id).FirstOrDefault(),
            Db.InstallationProjects.Where(p => p.ContractId == c.Id).Select(p => p.Status).FirstOrDefault(),
            c.CreatedAt, c.PaidAt));
}
