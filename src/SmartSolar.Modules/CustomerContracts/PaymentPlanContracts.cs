namespace SmartSolar.Modules.CustomerContracts;

/// <summary>Filters of the staff contract list (read-all for Sales / Technician / Manager / Admin). All optional; combined with AND.</summary>
/// <param name="Search">Contract number, customer name, phone or e-mail (contains, case-insensitive).</param>
/// <param name="Overdue">true = only contracts with an overdue installment.</param>
public sealed record ContractListFilter(Guid? CustomerUserId = null, string? Status = null, string? PaymentPlan = null, Guid? SurveyRequestId = null,
    Guid? PropertySiteId = null, Guid? QuotationId = null, Guid? ProjectId = null, string? Search = null, bool? Overdue = null, DateTimeOffset? Now = null);

/// <summary>One row of the staff contract list (joined data; money figures from installments for payment-plan contracts).</summary>
public sealed record ContractListRow(Guid ContractId, string ContractNumber, int Version, string Status, string? PaymentPlan, Guid CustomerUserId, string CustomerName,
    string? CustomerPhone, Guid SurveyRequestId, Guid? PropertySiteId, string? PropertyName, Guid QuotationId, decimal TotalAmount, Guid? ProjectId,
    string? ProjectStatus, DateTimeOffset CreatedAt, DateTimeOffset? PaidAt);

/// <summary>Filters of the collection case list.</summary>
public sealed record CollectionCaseFilter(string? Status = null, bool OpenOnly = false, Guid? CustomerUserId = null, Guid? ContractId = null);

/// <summary>Persistence of the 30/70 plan (installments, paper signature, collection, access audit) — part of <see cref="IContractUnitOfWork"/>.</summary>
public interface IPaymentPlanStore
{
    /// <summary>Row lock (FOR UPDATE) on the contract (PostgreSQL). Taken before installment / signature / collection rows of the contract.</summary>
    Task LockContractAsync(Guid contractId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ContractInstallment>> GetInstallmentsAsync(Guid contractId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ContractInstallment>> GetInstallmentsForContractsAsync(IReadOnlyCollection<Guid> contractIds, CancellationToken cancellationToken);
    Task<ContractInstallment?> FindInstallmentAsync(Guid installmentId, bool track, CancellationToken cancellationToken);
    /// <summary>True when an attempt with a payable (PENDING / PROCESSING) status holds a line of the installment.</summary>
    Task<bool> HasPayableInstallmentAttemptAsync(Guid installmentId, CancellationToken cancellationToken);
    void AddInstallment(ContractInstallment installment);

    Task<IReadOnlyList<ContractSignatureSet>> GetSignatureSetsAsync(Guid contractId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ContractSignedPage>> GetSignedPagesAsync(Guid contractId, bool track, CancellationToken cancellationToken);
    void AddSignatureSet(ContractSignatureSet set);
    void AddSignedPage(ContractSignedPage page);
    /// <summary>The technician of the request's latest COMPLETED on-site survey (the technician assigned to the on-site sale); null when none.</summary>
    Task<Guid?> GetSurveyTechnicianAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    /// <summary>The request's latest on-site survey (status, feasibility conclusion, technical measurements); null when none.</summary>
    Task<SurveyConclusion?> GetSurveyConclusionAsync(Guid surveyRequestId, CancellationToken cancellationToken);

    // ---- in-app signing (Business V3)
    Task<IReadOnlyList<ContractInAppSignature>> GetInAppSignaturesAsync(Guid contractId, CancellationToken cancellationToken);
    void AddInAppSignature(ContractInAppSignature signature);
    /// <summary>Marks a VALID signature WITHDRAWN (kept, never deleted); saved with the caller's transaction.</summary>
    Task WithdrawSignatureAsync(Guid signatureId, Guid actorUserId, string reason, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> IsSignatureFileUsedAsync(Guid fileId, CancellationToken cancellationToken);
    Task<ContractSignatory?> FindActiveSignatoryAsync(Guid userId, CancellationToken cancellationToken);
    Task<ContractSignatory?> FindSignatoryAsync(Guid signatoryId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ContractSignatory>> ListSignatoriesAsync(bool includeRevoked, CancellationToken cancellationToken);
    /// <summary>Users who can countersign now: unrevoked authorization held by an active Manager (V3 Admin authorizations excluded).</summary>
    Task<IReadOnlyList<Guid>> ListActiveSignatoryUserIdsAsync(CancellationToken cancellationToken);
    void AddSignatory(ContractSignatory signatory);
    Task<ContractFinalDocument?> FindFinalDocumentAsync(Guid contractId, bool track, CancellationToken cancellationToken);
    Task<ContractSigningSnapshot?> FindSigningSnapshotAsync(Guid contractId, int signingSession, CancellationToken cancellationToken);
    void AddSigningSnapshot(ContractSigningSnapshot snapshot);
    void AddFinalDocument(ContractFinalDocument document);
    /// <summary>When the latest finalized PDF was generated (operational evidence for readiness); null when none.</summary>
    Task<DateTimeOffset?> LatestGeneratedFinalDocumentAtAsync(CancellationToken cancellationToken);
    /// <summary>Contracts whose finalized PDF is PENDING / FAILED, last attempted before <paramref name="attemptedBefore"/>, below the attempt limit.</summary>
    Task<IReadOnlyList<Guid>> ListFinalDocumentsToGenerateAsync(DateTimeOffset attemptedBefore, int maxAttempts, int take, CancellationToken cancellationToken);
    Task<bool> IsActiveStaffAsync(Guid userId, IReadOnlyCollection<string> roleCodes, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, string>> GetUserNamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>Contracts in a technical review state (Manager queue), oldest submission first.</summary>
    /// <param name="awaitingCountersignature">Business V4: only DRAFT contracts of the status with a VALID customer signature of the current session and no company one.</param>
    Task<(IReadOnlyList<CustomerContract> Rows, int Total)> PageByTechnicalReviewStatusAsync(string status, int skip, int take, CancellationToken cancellationToken,
        bool awaitingCountersignature = false);

    Task<ContractCollectionCase?> FindCollectionCaseAsync(Guid caseId, bool track, CancellationToken cancellationToken);
    Task<ContractCollectionCase?> FindOpenCollectionCaseAsync(Guid installmentId, bool track, CancellationToken cancellationToken);
    Task<IReadOnlyList<ContractCollectionCase>> GetCollectionCasesAsync(Guid contractId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ContractCollectionActivity>> GetCollectionActivitiesAsync(Guid caseId, CancellationToken cancellationToken);
    Task<(IReadOnlyList<ContractCollectionCase> Rows, int Total)> PageCollectionCasesAsync(CollectionCaseFilter filter, int skip, int take, CancellationToken cancellationToken);
    /// <summary>DUE installments whose deadline passed (strictly before <paramref name="now"/>) and that have no open collection case.</summary>
    Task<IReadOnlyList<Guid>> ListOverdueInstallmentsWithoutCaseAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);
    void AddCollectionCase(ContractCollectionCase collectionCase);
    void AddCollectionActivity(ContractCollectionActivity activity);

    void AddAccessAudit(ContractAccessAudit audit);
    Task<(IReadOnlyList<ContractListRow> Rows, int Total)> PageContractsAsync(ContractListFilter filter, int skip, int take, CancellationToken cancellationToken);
    Task<ContractListRow?> GetContractRowAsync(Guid contractId, CancellationToken cancellationToken);
}

/// <summary>The technical survey facts a contract review needs (measured on site; not the simulation estimates).</summary>
public sealed record SurveyConclusion(Guid ReportId, int Version, string Status, string? Feasibility, DateTimeOffset? CompletedAt, Guid TechnicianUserId,
    string? RoofType, string? RoofMaterial, string? RoofCondition, decimal? UsableAreaM2, decimal? TiltDegree, decimal? AzimuthDegree,
    string? ElectricalConnectionNotes, string? ProposedInverterLocation, string? ProposedPanelLayoutNotes, string? Notes,
    string? StructuralSuitability = null, string? StructuralAssessmentNotes = null, string? ElectricalSuitability = null, string? SafetyRequirements = null,
    string? FeasibilityReasons = null, string Source = OnSiteSurveys.TechnicalDataSources.OnSiteMeasurement,
    string? FireSafetySuitability = null, string? RequiredPermits = null, int? ConditionsConfirmedVersion = null)
{
    /// <summary>The mandatory technical assessment the contract finalization, the countersignature and the start need (empty = complete).</summary>
    public IReadOnlyList<string> MissingAssessment()
    {
        var missing = new List<string>();
        if (Status != OnSiteSurveys.OnSiteSurveyStatuses.Completed) missing.Add("survey completion");
        if (Feasibility is null) missing.Add("installationFeasibility");
        if (StructuralSuitability is null) missing.Add("structuralSuitability");
        if (ElectricalSuitability is null) missing.Add("electricalSuitability");
        if (UsableAreaM2 is null) missing.Add("usableAreaM2");
        if (Feasibility is "NOT_FEASIBLE" or "FEASIBLE_WITH_CONDITIONS" && string.IsNullOrWhiteSpace(FeasibilityReasons)) missing.Add("feasibilityReasons");
        return missing;
    }

    public bool Blocks => Feasibility == "NOT_FEASIBLE" || StructuralSuitability == "NOT_SUITABLE" || ElectricalSuitability == "NOT_SUITABLE"
                          || FireSafetySuitability == "NOT_SUITABLE";

    /// <summary>A conditional conclusion (FEASIBLE_WITH_CONDITIONS or an assessment SUITABLE_WITH_CONDITIONS).</summary>
    public bool HasConditions => OnSiteSurveys.OnSiteSurveyHandlers.HasConditions(Feasibility, StructuralSuitability, ElectricalSuitability, FireSafetySuitability);

    /// <summary>No condition, or the technician confirmed them met for this very survey version.</summary>
    public bool ConditionsConfirmed => !HasConditions || ConditionsConfirmedVersion == Version;

    /// <summary>The legal documents the technician assessed as needed (null = not assessed: an older report, every document is then required).</summary>
    public IReadOnlyList<string>? Permits => OnSiteSurveys.OnSiteSurveyVocabulary.ParsePermits(RequiredPermits);
}
