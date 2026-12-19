using System.Text.Json;
using System.Text.RegularExpressions;
using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Modules.CustomerContracts;

public sealed record ContractWarrantyItemView(Guid WarrantyItemId, string LineKey, int? LineNumber, Guid? ProductId, string? Sku, string Name, string? Manufacturer,
    string? Model, string? ProductType, decimal Quantity, string Category, string Status, Guid? PolicyId, string? PolicyKey, int? PolicyVersion, string? Provider,
    string? ProviderName, int? DurationMonths, string? StartRule, string? Conditions, string? Exclusions, string? RequiredEvidence, IReadOnlyList<string> RemedyScope,
    string? SourceReference, IReadOnlyList<SnapshotFault> CoveredFaults, IReadOnlyList<SnapshotFault> ExcludedFaults, int? ReplacementDurationMonths = null,
    string? ReplacementConditions = null, string? ReplacementExclusions = null, IReadOnlyList<SnapshotFault>? ReplacementEligibleFaults = null,
    string? ReplacementTermsModel = null)
{
    /// <summary>
    /// The snapshot as agreed. <see cref="ReplacementTermsModel"/> LEGACY_REMEDY_SCOPE: the previous rule (free replacement when the remedy scope lists
    /// REPLACEMENT); INDEPENDENT with <see cref="ReplacementDurationMonths"/> null: intentionally no free replacement for this line.
    /// </summary>
    public static ContractWarrantyItemView From(ContractWarrantyItem i)
    {
        var faults = WarrantyEligibilityEngine.Faults(i);
        return new(i.Id, i.LineKey, i.LineNumber, i.ProductId, i.Sku, i.Name, i.Manufacturer, i.Model, i.ProductType, i.Quantity, i.Category, i.Status, i.PolicyId,
            i.PolicyKey, i.PolicyVersion, i.Provider, i.ProviderName, i.DurationMonths, i.StartRule, i.Conditions, i.Exclusions, i.RequiredEvidence,
            FaultScopes.Parse(i.RemedyScope), i.SourceReference, faults.Where(f => f.Treatment == FaultTreatments.Covered).ToList(),
            faults.Where(f => f.Treatment == FaultTreatments.Excluded).ToList(), i.ReplacementDurationMonths, i.ReplacementConditions, i.ReplacementExclusions,
            i.ReplacementDurationMonths is null ? [] : faults.Where(f => f.Treatment == FaultTreatments.Covered && f.ReplacementEligible).ToList(),
            i.ReplacementTermsModel);
    }
}

/// <summary>The warranty schedule of a contract; <see cref="State"/> NOT_RECORDED for a legacy contract (never filled from the current catalog).</summary>
public sealed record ContractWarrantyScheduleView(string State, IReadOnlyList<ContractWarrantyItemView> Items, IReadOnlyList<string> MissingPolicyLines);

public sealed record TechnicalReviewState(string? Status, int Round, DateTimeOffset? SubmittedAt, DateTimeOffset? ReviewedAt, string? Reason, bool ApprovalCurrent);

/// <param name="CanSubmit">Technician: finalize (or finalize again) for signing.</param>
/// <param name="CanApprove">Always false since Business V4 (no separate Manager approval; kept for client compatibility).</param>
/// <param name="CanReturn">Manager: may reject the finalized contract (same as <paramref name="CanReject"/>; kept for client compatibility).</param>
/// <param name="CanReject">Manager: may reject the finalized, not yet countersigned contract with a reason.</param>
/// <param name="CanCountersign">Manager: the customer signed the current finalized content; the Manager may countersign (needs an active signatory authorization).</param>
public sealed record ContractReviewActions(bool CanSupplement, bool CanSubmit, bool CanApprove, bool CanReturn, bool CanReject = false, bool CanCountersign = false);

/// <summary>
/// Structured contract for review and rendering: summary, technical configuration (on-site survey measurements, distinct from simulation estimates which
/// stay in the pre-survey), equipment and service schedule (the frozen pricing snapshot), payment terms, detailed warranty schedule and contractual terms.
/// </summary>
public sealed record ContractTechnicalReviewView(Guid ContractId, string ContractNumber, int Version, string Status, string? PaymentPlan, string Currency,
    decimal TotalAmount, decimal? InstallationTotal, decimal? ServicePackagesTotal, int? InstallationWarrantyMonths, JsonElement Customer, JsonElement Pricing,
    SurveyConclusion? TechnicalSurvey, IReadOnlyList<InstallmentSummary> PaymentTerms, ContractWarrantyScheduleView WarrantySchedule, string? Terms,
    JsonElement? Supplement, TechnicalReviewState Review, ContractReviewActions AllowedActions, int Revision,
    ContractReferences? References = null, OnSiteSurveys.PreSurveyEstimate? EstimatedProduction = null, ApprovedConfiguration? ApprovedConfiguration = null);

/// <summary>Where the contract comes from: the agreed quotation version and the on-site survey report it was based on.</summary>
public sealed record ContractReferences(Guid QuotationId, int QuotationVersion, Guid SurveyRequestId, Guid? SurveyReportId, int? SurveyVersion);

/// <summary>The agreed equipment configuration (APPROVED_CONFIGURATION): panel count and capacity from the contracted catalog lines (null when a rating is missing).</summary>
public sealed record ApprovedConfiguration(string Source, decimal PanelQuantity, decimal? SystemCapacityKwp, IReadOnlyList<ConfigurationLine> Lines);

public sealed record ConfigurationLine(int LineNumber, Guid? ProductId, string Name, string? Brand, string? Model, string? ProductType, decimal Quantity, decimal? RatedPowerW);

public sealed record TechnicalReviewSummary(Guid ContractId, string ContractNumber, string Status, string TechnicalReviewStatus, int Round, DateTimeOffset? SubmittedAt,
    decimal TotalAmount, string Currency, int Revision);

public sealed record InstallmentSummary(int Sequence, string Kind, decimal Amount, string Status, DateTimeOffset? DueAt);

public enum ContractReviewer
{
    Technician,
    Manager,
    Staff,
    /// <summary>The contract's own customer (read only; signing package).</summary>
    Customer,
}

/// <summary>
/// Contract preparation (Business V3, simplified by Business V4 on 2026-12-12): the technician who made the on-site sale reviews the generated draft,
/// supplements the contractual particulars and finalizes it. There is no separate Manager approval any more: the customer signs the finalized contract, then
/// the Manager reviews, revalidates and countersigns it or rejects it with a reason (<see cref="ContractSigningHandlers"/>); the 30 % deposit opens after both
/// signatures (<see cref="InstallmentPaymentHandlers.PayableProblem"/>). Contracts created before this lifecycle (no review status) are never forced through it.
/// </summary>
public sealed partial class ContractTechnicalReviewHandlers(IContractUnitOfWork contracts, IWarrantyUnitOfWork warranty, WorkingCalendar calendar, TimeProvider time,
    OnSiteSurveys.IPreSurveyEstimateQuery? estimates = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,49}$")]
    private static partial Regex KeyPattern();

    /// <summary>Supplement keys that would override agreed commercial or warranty terms are refused.</summary>
    private static readonly string[] ForbiddenKeys = ["price", "unitprice", "amount", "total", "totalamount", "discount", "tax", "quantity", "warranty", "warrantymonths", "terms"];

    /// <summary>The current template's text for an unsigned 30/70 draft from its stored installments and package commitments (null when they do not form a
    /// 30/70 split). Complete: the quotation's terms are kept verbatim, nothing is truncated.</summary>
    private async Task<string?> CurrentTemplateTermsAsync(CustomerContract c, CancellationToken token)
    {
        var installments = await contracts.GetInstallmentsAsync(c.Id, false, token);
        var deposit = installments.FirstOrDefault(i => i.Kind == InstallmentKinds.Deposit);
        var balance = installments.FirstOrDefault(i => i.Kind == InstallmentKinds.Balance);
        if (deposit is null || balance is null || deposit.Amount + balance.Amount != c.TotalAmount) return null;
        var packages = await contracts.GetServicePackagesAsync(c.Id, false, token);
        var quotationTerms = (await contracts.GetQuotationAsync(c.QuotationId, token))?.Terms;
        return ContractTemplate.Terms(new InstallmentSplit(c.TotalAmount, deposit.Percent, deposit.Amount, balance.Amount), c.InstallationTotal, packages,
            quotationTerms);
    }

    /// <summary>
    /// Customer-side corporate particulars (2026-12-14, B2C: SmartSolar contracts with individual customers only): company name, customer tax code, business
    /// registration and a company representative. Refused in new supplements and removed from an unsigned draft at finalization; SmartSolar's own legal
    /// identity (company name, tax code, authorized signatory) is configuration, never a supplement, and is not affected. Signed content is never changed.
    /// </summary>
    internal static readonly string[] CorporateCustomerKeys =
    [
        "companyname", "businessname", "enterprisename", "taxcode", "taxnumber", "businessregistrationnumber", "representativename",
        "representativetitle", "representativeposition", "representativephone", "representativeemail",
    ];

    private static bool IsCorporateKey(string key) => CorporateCustomerKeys.Contains(key.Replace("_", "").Replace("-", "").ToLowerInvariant());

    public async Task<OperationResult<ContractTechnicalReviewView>> GetAsync(ContractReviewer reviewer, Guid actorUserId, Guid contractId, CancellationToken cancellationToken)
    {
        var contract = await VisibleAsync(reviewer, actorUserId, contractId, cancellationToken);
        return contract is null ? NotFound() : OperationResult<ContractTechnicalReviewView>.Ok(await ViewAsync(contract, reviewer, cancellationToken));
    }

    /// <summary>Technician: supplements the individual customer's missing particulars (identity number, site access…; never corporate particulars); a change after finalization un-finalizes it.</summary>
    public async Task<OperationResult<ContractTechnicalReviewView>> SupplementAsync(Guid technicianUserId, Guid contractId, int expectedRevision, JsonElement? supplement,
        CancellationToken cancellationToken)
    {
        var existing = await contracts.FindAsync(contractId, false, cancellationToken);
        var (json, error) = ValidateSupplement(supplement, existing?.CustomerSnapshot);
        if (error is not null) return OperationResult<ContractTechnicalReviewView>.Fail(CommonErrorCodes.ValidationFailed, "One or more fields are invalid.",
            new Dictionary<string, string[]> { ["supplement"] = [error] });
        return await MutateAsync(ContractReviewer.Technician, technicianUserId, contractId, expectedRevision, async (c, now, token) =>
        {
            if (await EditableAsync(c, token) is { } problem) return problem;
            if (await InvalidateFinalizationAsync(c, technicianUserId, "supplement changed", now, token) is { } blocked) return blocked;
            c.SupplementJson = json;
            c.CanonicalHash = ContractHandlers.CanonicalHash(c);
            Event(c, "SUPPLEMENT_UPDATED", c.Status, c.Status, technicianUserId, $"technical review {c.TechnicalReviewStatus}", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
    }

    /// <summary>
    /// Technician: finalizes the draft (DRAFT, RETURNED, or a finalized contract nobody signed yet) for signing — Business V4, replaces the submission to a
    /// separate Manager approval. Validated now: survey completed with its mandatory assessment and not NOT_FEASIBLE; warranty schedule re-copied from the
    /// policies active now with an active policy for every line; the canonical content hashed. The finalized content (fingerprint + revision) is what the
    /// customer signs and the Manager countersigns; any later change before the customer's signature un-finalizes it, and after it only the Manager's rejection
    /// reopens it.
    /// </summary>
    public Task<OperationResult<ContractTechnicalReviewView>> SubmitAsync(Guid technicianUserId, Guid contractId, int expectedRevision, CancellationToken cancellationToken)
        => MutateAsync(ContractReviewer.Technician, technicianUserId, contractId, expectedRevision, async (c, now, token) =>
        {
            if (await EditableAsync(c, token) is { } problem) return problem;
            if (await InvalidateFinalizationAsync(c, technicianUserId, "finalized again", now, token) is { } blocked) return blocked;
            if (await SurveyProblemAsync(c, token) is { } survey) return survey;
            // 2026-12-14: the signed equipment must exist — at least one catalog physical equipment line (panel, inverter, battery, meter); custom lines
            // without a catalog product never count. A contract that installs nothing cannot be signed (and could not be validated at installation).
            if (!Catalog.Constants.ProductTypes.HasInstallationEquipment((await warranty.ListScheduleLinesAsync(c.QuotationId, token)).Where(l => l.ProductId is not null).Select(l => l.ProductType)))
                return OperationResult<bool>.Fail(ContractErrorCodes.EquipmentRequired,
                    "The contract's quotation lists no catalog equipment to install (solar panel, inverter, battery or meter). Revise the quotation through the "
                    + "technician cart; the contract cannot be finalized without its equipment.",
                    new { requiredTrackingKind = Catalog.Constants.ProductTrackingKinds.Equipment, equipmentTypes = Catalog.Constants.ProductTypes.TrackedEquipmentTypes });
            // 2026-12-13: the customer is identified by the account's full name and the 12-digit personal identification number (never logged). The name is
            // taken from the customer account at finalization (a client never supplies it); the signing content freezes it at the customer's signature.
            if ((await contracts.GetUserNamesAsync([c.CustomerUserId], token)).GetValueOrDefault(c.CustomerUserId)?.Trim() is { Length: > 0 } accountName
                && ContractCustomerIdentity.FullName(c.CustomerSnapshot) != accountName
                && System.Text.Json.Nodes.JsonNode.Parse(c.CustomerSnapshot) is System.Text.Json.Nodes.JsonObject snapshot)
            {
                snapshot["customerName"] = accountName;
                c.CustomerSnapshot = snapshot.ToJsonString();
            }
            var identityErrors = new Dictionary<string, string[]>();
            if (ContractCustomerIdentity.FullName(c.CustomerSnapshot) is null)
                identityErrors["customerName"] = ["The customer's full name is missing from the customer account; the customer updates the profile, then finalize again."];
            if (c.PaymentPlan is not null && ContractCustomerIdentity.Normalize(ContractCustomerIdentity.IdentityNumber(c.SupplementJson)) is null)
                identityErrors[ContractCustomerIdentity.IdentityNumberKey] = [$"{ContractCustomerIdentity.IdentityNumberLabel} (12 digits) is required before finalization."];
            if (identityErrors.Count > 0)
                return OperationResult<bool>.Fail(ContractErrorCodes.CustomerIdentityInvalid, "The customer's identity is incomplete.", identityErrors);
            var schedule = await ContractWarrantySchedule.RebuildAsync(warranty, c.Id, c.QuotationId, now, token);
            var missing = schedule.Where(i => i.Status == ContractWarrantyItemStatuses.PolicyMissing).Select(i => i.Name).ToList();
            if (schedule.Count == 0 || missing.Count > 0)
                return OperationResult<bool>.Fail(ContractErrorCodes.WarrantyPolicyMissing,
                    "Every equipment line and the installation workmanship need an active warranty policy: an Admin configures it, a Manager activates it, then finalize again.",
                    new { missingPolicyLines = missing });
            if (schedule.FirstOrDefault(i => i.Category == WarrantyCategories.InstallationWorkmanship) is { DurationMonths: { } months }) c.WarrantyMonths = months;
            // 2026-12-13: an unsigned draft created with the earlier clause wording is corrected before its content is hashed (deposit after both signatures,
            // V4 cash confirmation, no technical version in the heading). Nobody signed it yet (EditableAsync); signed content is never changed.
            // 2026-12-14: an unsigned 30/70 draft created with an earlier template gets the formal Vietnamese contract template (rights and obligations of both
            // parties included) BEFORE its content is hashed and signed; amounts from its own installments and package commitments, the quotation's terms kept.
            // 2026-12-19: likewise an unsigned draft generated with the earlier pricing clauses (separate supply-and-installation subtotal) gets the consolidated
            // ones; its amounts, installments and package commitments are unchanged.
            if (c.PaymentPlan is not null && !ContractTemplate.HasConsolidatedPricing(c.Terms) && await CurrentTemplateTermsAsync(c, token) is { } upgraded)
            {
                c.Terms = upgraded;
                Event(c, "CONTRACT_TEMPLATE_UPGRADED", c.Status, c.Status, technicianUserId, $"contract text regenerated from {ContractTemplate.Version} before finalization", now);
            }
            if (c.PaymentPlan is not null && c.Terms is { } terms && PaymentPlanCalculator.ModernizeLegacyClauses(terms) is var corrected && corrected != terms)
            {
                c.Terms = corrected;
                Event(c, "PAYMENT_CLAUSES_CORRECTED", c.Status, c.Status, technicianUserId, "legacy payment clause wording corrected before finalization", now);
            }
            // 2026-12-14 (B2C): customer-side corporate particulars of an unsigned draft are removed before the content is hashed (names of the keys audited,
            // never their values). The draft is unsigned (EditableAsync); signed snapshots are never rewritten.
            if (RemoveCorporateParticulars(c.SupplementJson) is { } cleaned)
            {
                Event(c, "CORPORATE_PARTICULARS_REMOVED", c.Status, c.Status, technicianUserId, $"removed before finalization: {string.Join(", ", cleaned.Removed)}", now);
                c.SupplementJson = cleaned.Json;
            }
            c.CanonicalHash = ContractHandlers.CanonicalHash(c);
            var from = c.TechnicalReviewStatus;
            c.TechnicalReviewStatus = ContractTechnicalReviewStatuses.PendingReview;
            c.TechnicalReviewRound++;
            c.TechnicalSubmittedByUserId = technicianUserId;
            c.TechnicalSubmittedAt = now;
            c.TechnicalReviewedByUserId = null;
            c.TechnicalReviewedAt = null;
            c.TechnicalReviewReason = null;   // the previous rejection reason stays in the event history
            // Bound to the schedule as stored (every reader — signing, countersignature, views — fingerprints the stored rows): saved first, read back.
            await contracts.SaveChangesAsync(token);
            c.TechnicalApprovedFingerprint = Fingerprint(c, await warranty.ListContractItemsAsync(c.Id, token));
            // The revision the finalized content is bound to (the transaction increments it once after this change); both signatures bind to it.
            c.TechnicalApprovedRevision = c.Revision + 1;
            Event(c, "CONTRACT_FINALIZED", c.Status, c.Status, technicianUserId,
                $"round {c.TechnicalReviewRound} (from {from}); warranty schedule {schedule.Count} line(s); open for the customer's signature", now);
            contracts.AddNotification(c.CustomerUserId, "CONTRACT_READY_FOR_SIGNATURE",
                $"Hợp đồng {c.ContractNumber} đã sẵn sàng. Vui lòng xem toàn bộ nội dung và ký trên ứng dụng.", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);

    /// <summary>The contract's warranty schedule for any authorised reader (customer, technician, staff).</summary>
    public async Task<ContractWarrantyScheduleView> ScheduleAsync(Guid contractId, CancellationToken cancellationToken)
    {
        var items = await warranty.ListContractItemsAsync(contractId, cancellationToken);
        return new ContractWarrantyScheduleView(items.Count == 0 ? "NOT_RECORDED" : items.Any(i => i.Status == ContractWarrantyItemStatuses.PolicyMissing) ? "INCOMPLETE" : "COMPLETE",
            items.OrderBy(i => i.LineNumber ?? int.MaxValue).Select(ContractWarrantyItemView.From).ToList(),
            items.Where(i => i.Status == ContractWarrantyItemStatuses.PolicyMissing).Select(i => i.LineKey).ToList());
    }

    /// <summary>Pseudo-status of the Manager queue (Business V4): finalized contracts the customer signed, waiting for the Manager's review and countersignature.</summary>
    public const string AwaitingCountersignature = "AWAITING_COUNTERSIGNATURE";

    /// <summary>
    /// Manager queue: contracts in a review state, summarised. Default (Business V4) <see cref="AwaitingCountersignature"/>: signed by the customer, waiting for
    /// the Manager's review / countersignature or rejection. PENDING_REVIEW = every finalized contract waiting for signatures; RETURNED / DRAFT / APPROVED.
    /// </summary>
    public async Task<Common.Paging.PagedResult<TechnicalReviewSummary>> PageAsync(string? status, Common.Paging.PageRequest page, CancellationToken cancellationToken)
    {
        var s = status?.Trim().ToUpperInvariant();
        var awaiting = string.IsNullOrEmpty(s) || s == AwaitingCountersignature;
        var wanted = !awaiting && ContractTechnicalReviewStatuses.All.Contains(s!) ? s! : ContractTechnicalReviewStatuses.PendingReview;
        var (rows, total) = await contracts.PageByTechnicalReviewStatusAsync(wanted, page.Skip, page.PageSize, cancellationToken, awaitingCountersignature: awaiting);
        return page.Result(rows.Select(c => new TechnicalReviewSummary(c.Id, c.ContractNumber, c.Status, c.TechnicalReviewStatus!, c.TechnicalReviewRound,
            LocalOrNull(c.TechnicalSubmittedAt), c.TotalAmount, c.Currency, c.Revision)).ToList(), total);
    }

    /// <summary>The customer's own contract warranty schedule (visible contracts only).</summary>
    public async Task<OperationResult<ContractWarrantyScheduleView>> CustomerScheduleAsync(Guid customerUserId, Guid contractId, CancellationToken cancellationToken)
    {
        var contract = await contracts.FindAsync(contractId, false, cancellationToken);
        return contract is null || contract.CustomerUserId != customerUserId || !ContractStatuses.IsCustomerVisible(contract)
            ? OperationResult<ContractWarrantyScheduleView>.Fail(ContractErrorCodes.NotFound, "Contract was not found.")
            : OperationResult<ContractWarrantyScheduleView>.Ok(await ScheduleAsync(contractId, cancellationToken));
    }

    public async Task<OperationResult<ContractWarrantyScheduleView>> StaffScheduleAsync(Guid contractId, CancellationToken cancellationToken)
        => await contracts.FindAsync(contractId, false, cancellationToken) is null
            ? OperationResult<ContractWarrantyScheduleView>.Fail(ContractErrorCodes.NotFound, "Contract was not found.")
            : OperationResult<ContractWarrantyScheduleView>.Ok(await ScheduleAsync(contractId, cancellationToken));

    // ------------------------------------------------------------------ internals

    /// <summary>
    /// Whether the technician may change (or finalize) the contract: a DRAFT payment-plan contract under the review lifecycle that no party has signed. Once the
    /// customer signed the finalized content, only the Manager's rejection reopens it (the signed content is never regenerated).
    /// </summary>
    private async Task<OperationResult<bool>?> EditableAsync(CustomerContract c, CancellationToken token)
    {
        if (c.TechnicalReviewStatus is null)
            return Fail(PaymentPlanErrorCodes.NotApplicable, "This contract was created before the contract review lifecycle; it is not reviewed again.");
        if (c.Status != ContractStatuses.Draft) return Fail(ContractErrorCodes.InvalidState, $"The contract is {c.Status}; signed or paid contracts are never edited.");
        if ((await contracts.GetInAppSignaturesAsync(c.Id, token)).Any(s => s.Status == InAppSignatureStatuses.Valid))
            return Fail(ContractErrorCodes.InvalidState,
                "The customer has signed this version: it can no longer be changed. The Manager rejects it with a reason to return it for correction.");
        return null;
    }

    /// <summary>
    /// A change to a finalized (unsigned) draft puts it back to DRAFT: the finalized content is no longer what will be signed. Refused while a deposit payment
    /// opened before Business V4 is still open.
    /// </summary>
    private async Task<OperationResult<bool>?> InvalidateFinalizationAsync(CustomerContract c, Guid actorUserId, string why, DateTimeOffset now, CancellationToken token)
    {
        if (c.TechnicalReviewStatus is not (ContractTechnicalReviewStatuses.PendingReview or ContractTechnicalReviewStatuses.Approved)) return null;
        foreach (var installment in await contracts.GetInstallmentsAsync(c.Id, false, token))
            if (await contracts.HasPayableInstallmentAttemptAsync(installment.Id, token))
                return Fail(ContractErrorCodes.PaymentOpen, "A deposit payment is open on this contract; cancel it before changing the contract.");
        c.TechnicalReviewStatus = ContractTechnicalReviewStatuses.Draft;
        c.TechnicalApprovedFingerprint = null;
        c.TechnicalApprovedRevision = null;
        Event(c, "CONTRACT_FINALIZATION_INVALIDATED", c.Status, c.Status, actorUserId, why, now);
        return null;
    }

    private async Task<OperationResult<bool>?> SurveyProblemAsync(CustomerContract c, CancellationToken token)
    {
        var survey = await contracts.GetSurveyConclusionAsync(c.SurveyRequestId, token);
        if (survey is null) return Fail(ContractErrorCodes.SurveyNotFeasible, "The technical survey is not completed.");
        if (survey.MissingAssessment() is { Count: > 0 } missing)
            return OperationResult<bool>.Fail(ContractErrorCodes.SurveyNotFeasible,
                "The mandatory technical assessment of the survey is incomplete: amend the survey first.", new { missingAssessment = missing });
        return survey.Blocks
            ? Fail(ContractErrorCodes.SurveyNotFeasible,
                "The technical survey is not FEASIBLE (fire safety, roof structure or electrical connection not suitable, or an older conditional conclusion): "
                + "the technician re-assesses the survey before the contract can proceed.")
            : null;
    }

    private static string Fingerprint(CustomerContract c, IEnumerable<ContractWarrantyItem> schedule)
        => $"{c.CanonicalHash}:{ContractWarrantySchedule.Fingerprint(schedule)}";

    /// <summary>The supplement without its corporate customer keys, or null when it has none.</summary>
    private static (string? Json, IReadOnlyList<string> Removed)? RemoveCorporateParticulars(string? supplementJson)
    {
        if (string.IsNullOrWhiteSpace(supplementJson) || System.Text.Json.Nodes.JsonNode.Parse(supplementJson) is not System.Text.Json.Nodes.JsonObject supplement) return null;
        var removed = supplement.Select(p => p.Key).Where(IsCorporateKey).ToList();
        if (removed.Count == 0) return null;
        foreach (var key in removed) supplement.Remove(key);
        return (supplement.Count == 0 ? null : supplement.ToJsonString(Json), removed);
    }

    private static (string? Json, string? Error) ValidateSupplement(JsonElement? supplement, string? customerSnapshot)
    {
        // Only MISSING particulars: a key the generated customer / site snapshot already holds is never re-entered or overridden.
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!string.IsNullOrWhiteSpace(customerSnapshot) && JsonDocument.Parse(customerSnapshot).RootElement is { ValueKind: JsonValueKind.Object } root)
                foreach (var p in root.EnumerateObject()) if (p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) known.Add(p.Name);
        }
        catch (JsonException) { }
        if (supplement is null || supplement.Value.ValueKind == JsonValueKind.Null) return (null, null);
        if (supplement.Value.ValueKind != JsonValueKind.Object) return (null, "Must be a JSON object of short texts.");
        var values = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in supplement.Value.EnumerateObject())
        {
            if (!KeyPattern().IsMatch(property.Name)) return (null, $"Invalid key '{property.Name}' (letters, digits, '_', at most 50).");
            // The customer's name comes from their account only; the identity number is the one particular typed by hand (12 digits, canonical key).
            if (ContractCustomerIdentity.IsNameKey(property.Name))
                return (null, $"'{property.Name}' cannot be supplemented: the customer's full name comes from the customer account.");
            if (ContractCustomerIdentity.IsIdentityKey(property.Name))
            {
                var number = property.Value.ValueKind == JsonValueKind.String ? ContractCustomerIdentity.Normalize(property.Value.GetString()) : null;
                if (number is null) return (null, $"'{property.Name}': {ContractCustomerIdentity.IdentityNumberLabel} must be exactly 12 digits.");
                if (values.ContainsKey(ContractCustomerIdentity.IdentityNumberKey)) return (null, "Give the identity number once (identityNumber).");
                values[ContractCustomerIdentity.IdentityNumberKey] = number;
                continue;
            }
            if (known.Contains(property.Name))
                return (null, $"'{property.Name}' is already in the contract's customer / site data; only missing particulars are supplemented.");
            if (IsCorporateKey(property.Name))
                return (null, $"'{property.Name}' cannot be supplemented: SmartSolar contracts with individual customers only (no company name, tax code or company representative).");
            if (ForbiddenKeys.Contains(property.Name.Replace("_", "").ToLowerInvariant()))
                return (null, $"'{property.Name}' cannot be supplemented: agreed prices, quantities and warranty terms come from the quotation and policies.");
            if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString()!.Trim().Length is 0 or > 500)
                return (null, $"'{property.Name}' must be a non-empty text of at most 500 characters.");
            values[property.Name] = property.Value.GetString()!.Trim();
        }
        return values.Count > 30 ? (null, "At most 30 entries.") : (values.Count == 0 ? null : JsonSerializer.Serialize(values, Json), null);
    }

    private async Task<CustomerContract?> VisibleAsync(ContractReviewer reviewer, Guid actorUserId, Guid contractId, CancellationToken token)
    {
        var contract = await contracts.FindAsync(contractId, false, token);
        if (contract is null) return null;
        if (reviewer == ContractReviewer.Customer)
            return contract.CustomerUserId == actorUserId && ContractStatuses.IsCustomerVisible(contract) ? contract : null;
        return reviewer == ContractReviewer.Technician && await contracts.GetSurveyTechnicianAsync(contract.SurveyRequestId, token) != actorUserId ? null : contract;
    }

    private async Task<OperationResult<ContractTechnicalReviewView>> MutateAsync(ContractReviewer reviewer, Guid actorUserId, Guid contractId, int expectedRevision,
        Func<CustomerContract, DateTimeOffset, CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        if (await VisibleAsync(reviewer, actorUserId, contractId, cancellationToken) is null) return NotFound();
        var role = reviewer == ContractReviewer.Manager ? RoleCodes.Manager : RoleCodes.Technician;
        if (await ActorRoles.RequireAsync(warranty, actorUserId, role, cancellationToken) is { } forbidden) return forbidden.As<ContractTechnicalReviewView>();
        OperationResult<bool> outcome;
        try
        {
            outcome = await contracts.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                // Same lock as the deposit checkout and the signature: a review decision never races a payment start or another review step.
                await contracts.LockContractAsync(contractId, token);
                var c = (await contracts.FindAsync(contractId, true, token))!;
                if (c.Revision != expectedRevision)
                    return (OperationResult<bool>.Fail(ContractErrorCodes.StaleRevision, "The contract was changed meanwhile. Reload and try again.", new { currentRevision = c.Revision }), false);
                var now = time.GetUtcNow();
                var result = await change(c, now, token);
                if (!result.Succeeded) return (result, false);
                c.UpdatedAt = now;
                c.Revision++;
                await contracts.SaveChangesAsync(token);
                return (result, true);
            }, cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<ContractTechnicalReviewView>.Fail(ContractErrorCodes.StaleRevision, "The contract was changed meanwhile. Reload and try again.");
        }
        if (!outcome.Succeeded) return outcome.As<ContractTechnicalReviewView>();
        return await GetAsync(reviewer, actorUserId, contractId, cancellationToken);
    }

    private async Task<ContractTechnicalReviewView> ViewAsync(CustomerContract c, ContractReviewer reviewer, CancellationToken token)
    {
        var schedule = await ScheduleAsync(c.Id, token);
        var items = await warranty.ListContractItemsAsync(c.Id, token);
        var installments = await contracts.GetInstallmentsAsync(c.Id, false, token);
        // "Current": the finalized (Business V4) or V3-approved content still matches the contract and its warranty schedule.
        var approvalCurrent = c.TechnicalReviewStatus is ContractTechnicalReviewStatuses.PendingReview or ContractTechnicalReviewStatuses.Approved
            && c.TechnicalApprovedFingerprint is not null && c.TechnicalApprovedFingerprint == Fingerprint(c, items);
        var editable = await EditableAsync(c, token) is null;
        var signatures = (await contracts.GetInAppSignaturesAsync(c.Id, token)).Where(s => s.Status == InAppSignatureStatuses.Valid).ToList();
        var companySigned = signatures.Any(s => s.Party == SigningParties.Company);
        var canReject = reviewer == ContractReviewer.Manager && c.Status == ContractStatuses.Draft
            && c.TechnicalReviewStatus == ContractTechnicalReviewStatuses.PendingReview && !companySigned;
        var actions = new ContractReviewActions(
            CanSupplement: reviewer == ContractReviewer.Technician && editable,
            CanSubmit: reviewer == ContractReviewer.Technician && editable,
            CanApprove: false,
            CanReturn: canReject,
            CanReject: canReject,
            CanCountersign: reviewer == ContractReviewer.Manager && approvalCurrent && !companySigned && c.Status is ContractStatuses.Draft or ContractStatuses.AwaitingSignature
                && signatures.Any(s => s.Party == SigningParties.Customer && s.SigningSession == c.SigningSession));
        var survey = await contracts.GetSurveyConclusionAsync(c.SurveyRequestId, token);
        var lines = await warranty.ListScheduleLinesAsync(c.QuotationId, token);
        var panels = lines.Where(l => l.ProductType is { } t && Catalog.Constants.ProductTypes.Normalize(t) == Catalog.Constants.ProductTypes.SolarPanel).ToList();
        var configuration = new ApprovedConfiguration(OnSiteSurveys.TechnicalDataSources.ApprovedConfiguration, panels.Sum(l => l.Quantity),
            panels.Count > 0 && panels.All(l => l.RatedPowerW is not null) ? Math.Round(panels.Sum(l => l.Quantity * l.RatedPowerW!.Value) / 1000m, 3) : null,
            lines.Select(l => new ConfigurationLine(l.LineNumber, l.ProductId, l.Name, l.Brand, l.Model, l.ProductType, l.Quantity, l.RatedPowerW)).ToList());
        var references = new ContractReferences(c.QuotationId, c.QuotationVersion, c.SurveyRequestId, survey?.ReportId, survey?.Version);
        var estimate = estimates is null ? null : await estimates.GetForSurveyRequestAsync(c.SurveyRequestId, token);
        return new ContractTechnicalReviewView(c.Id, c.ContractNumber, c.Version, c.Status, c.PaymentPlan, c.Currency, c.TotalAmount, c.InstallationTotal,
            c.ServicePackagesTotal, c.WarrantyMonths, Parse(c.CustomerSnapshot), Parse(c.PricingSnapshot), survey,
            installments.OrderBy(i => i.Sequence).Select(i => new InstallmentSummary(i.Sequence, i.Kind, i.Amount, i.Status, LocalOrNull(i.DueAt))).ToList(),
            schedule, c.Terms, c.SupplementJson is null ? null : Parse(c.SupplementJson),
            new TechnicalReviewState(c.TechnicalReviewStatus, c.TechnicalReviewRound, LocalOrNull(c.TechnicalSubmittedAt), LocalOrNull(c.TechnicalReviewedAt),
                c.TechnicalReviewReason, approvalCurrent),
            actions, c.Revision, references, estimate, configuration);
    }

    private async Task NotifyTechnicianAsync(CustomerContract c, string type, string message, DateTimeOffset now, CancellationToken token)
    {
        var technician = c.TechnicalSubmittedByUserId ?? await contracts.GetSurveyTechnicianAsync(c.SurveyRequestId, token);
        if (technician is { } id) contracts.AddNotification(id, type, message, now);
    }

    private void Event(CustomerContract c, string type, string? from, string? to, Guid actor, string? detail, DateTimeOffset now)
        => contracts.AddEvent(new ContractEvent { Id = Guid.NewGuid(), ContractId = c.Id, EventType = type, FromStatus = from, ToStatus = to, ActorUserId = actor,
            Detail = Trim(detail, 500), CreatedAt = now });

    private static JsonElement Parse(string json) => JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json).RootElement.Clone();

    private DateTimeOffset? LocalOrNull(DateTimeOffset? instant) => instant is { } value ? TimeZoneInfo.ConvertTime(value, calendar.TimeZone) : null;

    private static string? Trim(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    private static OperationResult<bool> Fail(string code, string message) => OperationResult<bool>.Fail(code, message);

    private static OperationResult<ContractTechnicalReviewView> NotFound()
        => OperationResult<ContractTechnicalReviewView>.Fail(ContractErrorCodes.NotFound, "Contract was not found.");
}
