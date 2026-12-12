using System.Text.RegularExpressions;
using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Common.Persistence;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Scheduling.Domain;

namespace SmartSolar.Modules.Warranty;

public sealed record FaultInput(string? Code, string? Name, string? Description, IReadOnlyList<string>? AppliesTo, string? DiagnosticConditions, bool? IsActive,
    int? ExpectedRevision);

/// <param name="ReplacementEligible">COVERED faults only: the manufacturer replaces the device for this fault within the policy's replacement period.</param>
public sealed record PolicyFaultInput(string? FaultCode, string? Treatment, bool? ReplacementEligible = null);

public sealed record PolicyInput(string? Category, Guid? ProductId, string? Provider, string? ProviderName, int? DurationMonths, string? StartRule,
    string? Conditions, string? Exclusions, string? RequiredEvidence, IReadOnlyList<string>? RemedyScope, string? SourceReference,
    IReadOnlyList<PolicyFaultInput>? Faults, int? ExpectedRevision, int? ReplacementDurationMonths = null, string? ReplacementConditions = null,
    string? ReplacementExclusions = null);

public sealed record FaultView(Guid FaultId, string Code, string Name, string? Description, IReadOnlyList<string> AppliesTo, string? DiagnosticConditions,
    bool IsActive, int Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record PolicyFaultView(Guid FaultId, string Code, string Name, string? Description, string Treatment, bool FaultIsActive, bool ReplacementEligible = false);

public sealed record PolicyView(Guid PolicyId, string PolicyKey, int Version, string Category, Guid? ProductId, string Provider, string? ProviderName,
    int DurationMonths, string StartRule, string? Conditions, string? Exclusions, string? RequiredEvidence, IReadOnlyList<string> RemedyScope,
    string? SourceReference, string Status, IReadOnlyList<PolicyFaultView> Faults, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    DateTimeOffset? ActivatedAt, DateTimeOffset? RetiredAt, int Revision, int? ReplacementDurationMonths = null, string? ReplacementConditions = null,
    string? ReplacementExclusions = null, string ReplacementTermsModel = ReplacementTermsModels.Independent);

/// <summary>
/// Admin: the diagnostic fault catalog and warranty policy drafts (entered from the product documentation or company policy, never invented).
/// Manager: validates a policy draft and activates it. Codes are never deleted; policies are versioned and immutable once active.
/// </summary>
public sealed partial class WarrantyCatalogHandlers(IWarrantyUnitOfWork data, WorkingCalendar calendar, TimeProvider time)
{
    /// <summary>Catch-all codes are refused: a fault outside the catalog follows the unresolved-diagnosis path instead.</summary>
    private static readonly string[] CatchAll = ["OTHER", "OTHERS", "UNKNOWN", "MISC", "MISCELLANEOUS", "GENERAL", "UNSPECIFIED", "UNCLASSIFIED", "NONE", "NA", "N_A"];

    [GeneratedRegex("^[A-Z][A-Z0-9_]{2,59}$")]
    private static partial Regex CodePattern();

    // ================================================================== fault catalog

    public async Task<PagedResult<FaultView>> PageFaultsAsync(FaultFilter filter, PageRequest page, CancellationToken cancellationToken)
    {
        var result = await data.PageFaultsAsync(filter with { Scope = filter.Scope?.Trim().ToUpperInvariant(), Search = Text(filter.Search, 100) }, page, cancellationToken);
        return page.Result(result.Items.Select(View).ToList(), result.TotalItems);
    }

    public async Task<OperationResult<FaultView>> GetFaultAsync(Guid faultId, CancellationToken cancellationToken)
        => await data.FindFaultAsync(faultId, false, cancellationToken) is { } fault
            ? OperationResult<FaultView>.Ok(View(fault))
            : OperationResult<FaultView>.Fail(WarrantyErrorCodes.FaultNotFound, "Diagnostic fault was not found.");

    public async Task<OperationResult<FaultView>> CreateFaultAsync(Guid adminUserId, FaultInput input, CancellationToken cancellationToken)
    {
        if (await ActorRoles.RequireAsync(data, adminUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<FaultView>();
        var errors = new Dictionary<string, string[]>();
        var code = input.Code?.Trim().ToUpperInvariant();
        if (code is null || !CodePattern().IsMatch(code)) errors["code"] = ["3–60 characters: upper-case letters, digits and '_', starting with a letter."];
        else if (IsCatchAll(code))
            return OperationResult<FaultView>.Fail(WarrantyErrorCodes.CatchAllFaultCode,
                "Catch-all codes (OTHER, UNKNOWN…) are not allowed: register the specific fault. An unlisted fault is reported as an unresolved diagnosis.");
        var scopes = (input.AppliesTo ?? []).Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
        if (scopes.Count == 0 || scopes.Any(s => !FaultScopes.All.Contains(s))) errors["appliesTo"] = [$"One or more of: {string.Join(", ", FaultScopes.All)}."];
        var name = Text(input.Name, 200);
        if (name is null) errors["name"] = ["Required, at most 200 characters."];
        var description = Optional(errors, "description", input.Description, 2000);
        var conditions = Optional(errors, "diagnosticConditions", input.DiagnosticConditions, 2000);
        if (errors.Count > 0) return OperationResult<FaultView>.Fail(WarrantyErrorCodes.ValidationFailed, "One or more fields are invalid.", errors);
        if (await data.FindFaultByCodeAsync(code!, cancellationToken) is not null)
            return OperationResult<FaultView>.Fail(WarrantyErrorCodes.FaultCodeExists, "This fault code is already registered (codes are never reused).");
        var now = time.GetUtcNow();
        var fault = new DiagnosticFault
        {
            Id = Guid.NewGuid(), Code = code!, Name = name!, Description = description, AppliesTo = string.Join(",", scopes.OrderBy(s => s, StringComparer.Ordinal)),
            DiagnosticConditions = conditions, IsActive = input.IsActive ?? true, CreatedByUserId = adminUserId, CreatedAt = now, UpdatedAt = now,
        };
        try
        {
            await data.ExecuteInTransactionAsync<bool>(async token =>
            {
                data.AddFault(fault);
                await data.SaveChangesAsync(token);
                return (true, true);
            }, cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<FaultView>.Fail(WarrantyErrorCodes.FaultCodeExists, "This fault code is already registered (codes are never reused).");
        }
        return OperationResult<FaultView>.Ok(View(fault));
    }

    /// <summary>
    /// Name, description, diagnostic conditions and active flag. The code and its scope are fixed (their historical meaning never changes); contract
    /// snapshots and diagnoses keep the texts of their own time.
    /// </summary>
    public async Task<OperationResult<FaultView>> UpdateFaultAsync(Guid adminUserId, Guid faultId, FaultInput input, CancellationToken cancellationToken)
    {
        if (await ActorRoles.RequireAsync(data, adminUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<FaultView>();
        if (input.ExpectedRevision is null)
            return OperationResult<FaultView>.Fail(WarrantyErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["expectedRevision"] = ["Required."] });
        if (input.Code is not null || input.AppliesTo is not null)
            return OperationResult<FaultView>.Fail(WarrantyErrorCodes.ValidationFailed, "The code and scope of a registered fault cannot change; register a new fault instead.");
        var name = input.Name is null ? null : Text(input.Name, 200);
        if (input.Name is not null && name is null)
            return OperationResult<FaultView>.Fail(WarrantyErrorCodes.ValidationFailed, "One or more fields are invalid.", new Dictionary<string, string[]> { ["name"] = ["At most 200 characters, not blank."] });
        var errors = new Dictionary<string, string[]>();
        var description = Optional(errors, "description", input.Description, 2000);
        var conditions = Optional(errors, "diagnosticConditions", input.DiagnosticConditions, 2000);
        if (errors.Count > 0) return OperationResult<FaultView>.Fail(WarrantyErrorCodes.ValidationFailed, "One or more fields are invalid.", errors);
        DiagnosticFault? fault = null;
        var outcome = await RunAsync(async token =>
        {
            fault = await data.FindFaultAsync(faultId, true, token);
            if (fault is null) return OperationResult<bool>.Fail(WarrantyErrorCodes.FaultNotFound, "Diagnostic fault was not found.");
            if (fault.Revision != input.ExpectedRevision)
                return OperationResult<bool>.Fail(WarrantyErrorCodes.StaleRevision, "The fault was changed meanwhile. Reload and try again.", new { currentRevision = fault.Revision });
            if (name is not null) fault.Name = name;
            if (input.Description is not null) fault.Description = description;
            if (input.DiagnosticConditions is not null) fault.DiagnosticConditions = conditions;
            if (input.IsActive is { } active) fault.IsActive = active;
            fault.UpdatedAt = time.GetUtcNow();
            fault.Revision++;
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return outcome.Succeeded ? OperationResult<FaultView>.Ok(View(fault!)) : outcome.As<FaultView>();
    }

    // ================================================================== policies

    public async Task<PagedResult<PolicyView>> PagePoliciesAsync(PolicyFilter filter, PageRequest page, CancellationToken cancellationToken)
    {
        var result = await data.PagePoliciesAsync(filter with { Category = filter.Category?.Trim().ToUpperInvariant(), Status = filter.Status?.Trim().ToUpperInvariant() },
            page, cancellationToken);
        return page.Result(await ViewsAsync(result.Items, cancellationToken), result.TotalItems);
    }

    public async Task<OperationResult<PolicyView>> GetPolicyAsync(Guid policyId, CancellationToken cancellationToken)
        => await data.FindPolicyAsync(policyId, false, cancellationToken) is { } policy
            ? OperationResult<PolicyView>.Ok((await ViewsAsync([policy], cancellationToken))[0])
            : OperationResult<PolicyView>.Fail(WarrantyErrorCodes.PolicyNotFound, "Warranty policy was not found.");

    /// <summary>Admin: a new DRAFT version of the policy family (the next version number). Managers are notified to validate it.</summary>
    public async Task<OperationResult<PolicyView>> CreatePolicyAsync(Guid adminUserId, PolicyInput input, CancellationToken cancellationToken)
    {
        if (await ActorRoles.RequireAsync(data, adminUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<PolicyView>();
        var (valid, error) = await ValidateAsync(input, null, cancellationToken);
        if (error is not null) return error;
        var policy = new WarrantyPolicy { Id = Guid.NewGuid(), Status = WarrantyPolicyStatuses.Draft, CreatedByUserId = adminUserId };
        var outcome = await RunAsync(async token =>
        {
            var now = time.GetUtcNow();
            Apply(policy, valid!, now);
            await data.LockPolicyKeyAsync(policy.PolicyKey, token);
            policy.Version = await data.MaxPolicyVersionAsync(policy.PolicyKey, token) + 1;
            policy.CreatedAt = now;
            data.AddPolicy(policy);
            foreach (var (fault, treatment, replaceable) in valid!.Faults)
                data.AddPolicyFault(new WarrantyPolicyFault { Id = Guid.NewGuid(), PolicyId = policy.Id, FaultId = fault.Id, Treatment = treatment, ReplacementEligible = replaceable });
            foreach (var manager in await data.ListActiveUserIdsWithRoleAsync(RoleCodes.Manager, token))
                data.AddNotification(manager, "WARRANTY_POLICY_PENDING_VALIDATION",
                    $"Warranty policy {policy.PolicyKey} v{policy.Version} ({policy.Category}) is waiting for technical validation.", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return outcome.Succeeded ? await GetPolicyAsync(policy.Id, cancellationToken) : outcome.As<PolicyView>();
    }

    /// <summary>Admin: edits a DRAFT version (category and product are fixed: they define the policy family).</summary>
    public async Task<OperationResult<PolicyView>> UpdatePolicyAsync(Guid adminUserId, Guid policyId, PolicyInput input, CancellationToken cancellationToken)
    {
        if (await ActorRoles.RequireAsync(data, adminUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<PolicyView>();
        if (input.ExpectedRevision is null)
            return OperationResult<PolicyView>.Fail(WarrantyErrorCodes.ValidationFailed, "One or more fields are invalid.",
                new Dictionary<string, string[]> { ["expectedRevision"] = ["Required."] });
        var existing = await data.FindPolicyAsync(policyId, false, cancellationToken);
        if (existing is null) return OperationResult<PolicyView>.Fail(WarrantyErrorCodes.PolicyNotFound, "Warranty policy was not found.");
        var (valid, error) = await ValidateAsync(input with { Category = existing.Category, ProductId = existing.ProductId }, existing, cancellationToken);
        if (error is not null) return error;
        var outcome = await RunAsync(async token =>
        {
            var policy = await data.FindPolicyAsync(policyId, true, token);
            if (policy is null) return OperationResult<bool>.Fail(WarrantyErrorCodes.PolicyNotFound, "Warranty policy was not found.");
            if (policy.Status != WarrantyPolicyStatuses.Draft)
                return OperationResult<bool>.Fail(WarrantyErrorCodes.PolicyImmutable, "Active and retired policy versions never change: create a new version.");
            if (policy.Revision != input.ExpectedRevision)
                return OperationResult<bool>.Fail(WarrantyErrorCodes.StaleRevision, "The policy was changed meanwhile. Reload and try again.", new { currentRevision = policy.Revision });
            Apply(policy, valid!, time.GetUtcNow());
            data.RemovePolicyFaults(await data.ListPolicyFaultsAsync([policy.Id], true, token));
            foreach (var (fault, treatment, replaceable) in valid!.Faults)
                data.AddPolicyFault(new WarrantyPolicyFault { Id = Guid.NewGuid(), PolicyId = policy.Id, FaultId = fault.Id, Treatment = treatment, ReplacementEligible = replaceable });
            policy.Revision++;
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return outcome.Succeeded ? await GetPolicyAsync(policyId, cancellationToken) : outcome.As<PolicyView>();
    }

    /// <summary>
    /// Manager: validates the technical definition of a DRAFT and activates it; the previous ACTIVE version of the family is RETIRED. Contracts already
    /// approved or signed keep their own snapshot; only contracts prepared afterwards copy the new version.
    /// </summary>
    public async Task<OperationResult<PolicyView>> ActivatePolicyAsync(Guid managerUserId, Guid policyId, int expectedRevision, CancellationToken cancellationToken)
    {
        if (await ActorRoles.RequireAsync(data, managerUserId, RoleCodes.Manager, cancellationToken) is { } forbidden) return forbidden.As<PolicyView>();
        var outcome = await RunAsync(async token =>
        {
            var draft = await data.FindPolicyAsync(policyId, false, token);
            if (draft is null) return OperationResult<bool>.Fail(WarrantyErrorCodes.PolicyNotFound, "Warranty policy was not found.");
            await data.LockPolicyKeyAsync(draft.PolicyKey, token);
            var policy = (await data.FindPolicyAsync(policyId, true, token))!;
            if (policy.Status != WarrantyPolicyStatuses.Draft) return OperationResult<bool>.Fail(WarrantyErrorCodes.InvalidState, "Only a draft version can be activated.");
            if (policy.Revision != expectedRevision)
                return OperationResult<bool>.Fail(WarrantyErrorCodes.StaleRevision, "The policy was changed meanwhile. Reload and try again.", new { currentRevision = policy.Revision });
            var links = await data.ListPolicyFaultsAsync([policy.Id], false, token);
            var faults = await data.ListFaultsAsync(links.Select(l => l.FaultId).ToList(), token);
            if (!links.Any(l => l.Treatment == FaultTreatments.Covered))
                return OperationResult<bool>.Fail(WarrantyErrorCodes.ValidationFailed, "A policy must list at least one covered fault code.");
            if (faults.Any(f => !f.IsActive))
                return OperationResult<bool>.Fail(WarrantyErrorCodes.FaultNotApplicable, "The draft lists inactive fault codes; the Admin must correct it first.",
                    new { inactive = faults.Where(f => !f.IsActive).Select(f => f.Code).ToList() });
            var now = time.GetUtcNow();
            if (await data.FindActivePolicyAsync(policy.PolicyKey, true, token) is { } previous)
            {
                previous.Status = WarrantyPolicyStatuses.Retired;
                previous.RetiredAt = now;
                previous.UpdatedAt = now;
                previous.Revision++;
                // The retirement must reach the database before the new ACTIVE row (one ACTIVE version per family, unique index).
                await data.SaveChangesAsync(token);
            }
            policy.Status = WarrantyPolicyStatuses.Active;
            policy.ActivatedByUserId = managerUserId;
            policy.ActivatedAt = now;
            policy.UpdatedAt = now;
            policy.Revision++;
            data.AddNotification(policy.CreatedByUserId, "WARRANTY_POLICY_ACTIVATED", $"Warranty policy {policy.PolicyKey} v{policy.Version} was validated and activated.", now);
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return outcome.Succeeded ? await GetPolicyAsync(policyId, cancellationToken) : outcome.As<PolicyView>();
    }

    /// <summary>Admin: retires the ACTIVE version (no policy for future contracts of the family until a new version is activated). History is unchanged.</summary>
    public async Task<OperationResult<PolicyView>> RetirePolicyAsync(Guid adminUserId, Guid policyId, int expectedRevision, CancellationToken cancellationToken)
    {
        if (await ActorRoles.RequireAsync(data, adminUserId, RoleCodes.Admin, cancellationToken) is { } forbidden) return forbidden.As<PolicyView>();
        var outcome = await RunAsync(async token =>
        {
            var policy = await data.FindPolicyAsync(policyId, true, token);
            if (policy is null) return OperationResult<bool>.Fail(WarrantyErrorCodes.PolicyNotFound, "Warranty policy was not found.");
            if (policy.Status != WarrantyPolicyStatuses.Active) return OperationResult<bool>.Fail(WarrantyErrorCodes.InvalidState, "Only the active version can be retired.");
            if (policy.Revision != expectedRevision)
                return OperationResult<bool>.Fail(WarrantyErrorCodes.StaleRevision, "The policy was changed meanwhile. Reload and try again.", new { currentRevision = policy.Revision });
            var now = time.GetUtcNow();
            policy.Status = WarrantyPolicyStatuses.Retired;
            policy.RetiredAt = now;
            policy.UpdatedAt = now;
            policy.Revision++;
            return OperationResult<bool>.Ok(true);
        }, cancellationToken);
        return outcome.Succeeded ? await GetPolicyAsync(policyId, cancellationToken) : outcome.As<PolicyView>();
    }

    // ================================================================== helpers

    public static bool IsCatchAll(string code)
        => CatchAll.Contains(code, StringComparer.Ordinal) || code.Split('_').Any(part => part is "OTHER" or "OTHERS" or "UNKNOWN" or "MISC" or "UNSPECIFIED");

    private sealed record ValidPolicy(string Category, Guid? ProductId, string Provider, string? ProviderName, int DurationMonths, string StartRule, string? Conditions,
        string? Exclusions, string? RequiredEvidence, string RemedyScope, string? SourceReference,
        IReadOnlyList<(DiagnosticFault Fault, string Treatment, bool ReplacementEligible)> Faults, int? ReplacementDurationMonths, string? ReplacementConditions,
        string? ReplacementExclusions);

    private async Task<(ValidPolicy? Valid, OperationResult<PolicyView>? Error)> ValidateAsync(PolicyInput input, WarrantyPolicy? existing, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var category = input.Category?.Trim().ToUpperInvariant();
        if (category is null || !WarrantyCategories.All.Contains(category)) errors["category"] = [$"One of: {string.Join(", ", WarrantyCategories.All)}."];
        var provider = input.Provider?.Trim().ToUpperInvariant();
        var expectedProvider = category == WarrantyCategories.Manufacturer ? WarrantyProviders.Manufacturer : WarrantyProviders.SmartSolar;
        if (provider != expectedProvider) errors["provider"] = [$"{expectedProvider} for a {category ?? "?"} policy."];
        if (category == WarrantyCategories.Manufacturer)
        {
            if (input.ProductId is not { } productId) errors["productId"] = ["Required for a manufacturer policy."];
            else if (existing is null && !await data.ProductExistsAsync(productId, cancellationToken)) errors["productId"] = ["Product was not found."];
        }
        else if (input.ProductId is not null) errors["productId"] = ["Only a manufacturer policy belongs to a product."];
        if (input.DurationMonths is not (>= 1 and <= 600)) errors["durationMonths"] = ["Between 1 and 600."];
        var startRule = input.StartRule?.Trim().ToUpperInvariant();
        var allowedStart = category switch
        {
            WarrantyCategories.Manufacturer => new[] { WarrantyStartRules.InstallationAcceptance, WarrantyStartRules.ManufacturerActivation },
            WarrantyCategories.InstallationWorkmanship => [WarrantyStartRules.Handover],
            WarrantyCategories.RepairWorkmanship => [WarrantyStartRules.RepairCompletion],
            _ => [],
        };
        if (startRule is null || !allowedStart.Contains(startRule)) errors["startRule"] = [$"One of: {string.Join(", ", allowedStart)}."];
        var remedies = (input.RemedyScope ?? []).Select(s => s.Trim().ToUpperInvariant()).Distinct().ToList();
        if (remedies.Count == 0 || remedies.Any(r => !RemedyScopes.All.Contains(r))) errors["remedyScope"] = [$"One or more of: {string.Join(", ", RemedyScopes.All)}."];
        var conditions = Optional(errors, "conditions", input.Conditions, 2000);
        var exclusions = Optional(errors, "exclusions", input.Exclusions, 2000);
        var evidence = Optional(errors, "requiredEvidence", input.RequiredEvidence, 1000);
        var providerName = Optional(errors, "providerName", input.ProviderName, 200);
        var source = Optional(errors, "sourceReference", input.SourceReference, 500);
        if (source is null && !errors.ContainsKey("sourceReference")) errors["sourceReference"] = ["Name the document or company policy these terms come from (at most 500 characters)."];

        // Free replacement terms (2026-12-12): manufacturer policies only, independent of the warranty duration, never implied by REPLACEMENT in the remedy scope.
        var replacementConditions = Optional(errors, "replacementConditions", input.ReplacementConditions, 2000);
        var replacementExclusions = Optional(errors, "replacementExclusions", input.ReplacementExclusions, 2000);
        if (input.ReplacementDurationMonths is { } replacementMonths)
        {
            if (category != WarrantyCategories.Manufacturer) errors["replacementDurationMonths"] = ["Only a manufacturer policy grants a free replacement."];
            else if (replacementMonths is < 1 or > 600) errors["replacementDurationMonths"] = ["Between 1 and 600."];
        }
        else if (replacementConditions is not null || replacementExclusions is not null)
            errors["replacementDurationMonths"] = ["Replacement conditions or exclusions need a replacement duration."];
        var faults = new List<(DiagnosticFault, string, bool)>();
        var rawFaults = input.Faults ?? [];
        if (rawFaults.Count is 0 or > 300) errors["faults"] = ["List 1 to 300 fault codes (at least one COVERED)."];
        var productScope = category == WarrantyCategories.Manufacturer && input.ProductId is { } pid ? await ProductScopeAsync(pid, cancellationToken) : null;
        foreach (var (raw, index) in rawFaults.Select((f, i) => (f, i)))
        {
            var code = raw.FaultCode?.Trim().ToUpperInvariant();
            var treatment = raw.Treatment?.Trim().ToUpperInvariant();
            if (treatment is null || !FaultTreatments.All.Contains(treatment)) { errors[$"faults[{index}].treatment"] = ["COVERED or EXCLUDED."]; continue; }
            var fault = code is null ? null : await data.FindFaultByCodeAsync(code, cancellationToken);
            if (fault is null) { errors[$"faults[{index}].faultCode"] = ["Not a registered fault code."]; continue; }
            if (!fault.IsActive) { errors[$"faults[{index}].faultCode"] = ["The fault code is inactive."]; continue; }
            var applies = category switch
            {
                WarrantyCategories.Manufacturer => productScope is not null && fault.Scopes.Contains(productScope),
                WarrantyCategories.InstallationWorkmanship => fault.Scopes.Contains(FaultScopes.Installation),
                _ => true,
            };
            if (!applies) { errors[$"faults[{index}].faultCode"] = [$"{fault.Code} does not apply to this policy's equipment or workmanship scope."]; continue; }
            if (faults.Any(f => f.Item1.Id == fault.Id)) { errors[$"faults[{index}].faultCode"] = ["Listed twice."]; continue; }
            var replaceable = raw.ReplacementEligible == true;
            if (replaceable && treatment != FaultTreatments.Covered) { errors[$"faults[{index}].replacementEligible"] = ["Only a COVERED fault can be replacement-eligible."]; continue; }
            if (replaceable && input.ReplacementDurationMonths is null)
            { errors[$"faults[{index}].replacementEligible"] = ["Set replacementDurationMonths: a replacement-eligible fault needs a replacement period."]; continue; }
            faults.Add((fault, treatment, replaceable));
        }
        if (category == WarrantyCategories.Manufacturer && input.ProductId is not null && productScope is null && !errors.ContainsKey("productId"))
            errors["productId"] = ["Manufacturer policies apply to tracked equipment products (SOLAR_PANEL, INVERTER, BATTERY, METER)."];
        if (rawFaults.Count > 0 && faults.Count == rawFaults.Count && faults.All(f => f.Item2 != FaultTreatments.Covered))
            errors["faults"] = ["At least one fault must be COVERED."];
        if (input.ReplacementDurationMonths is not null && !errors.ContainsKey("replacementDurationMonths") && rawFaults.Count > 0 && faults.Count == rawFaults.Count
            && !faults.Any(f => f.Item3))
            errors["faults"] = ["A replacement period needs at least one replacement-eligible COVERED fault (replacementEligible = true)."];
        // INDEPENDENT model (every version created or edited since 2026-12-12): REPLACEMENT in a manufacturer remedy scope and a replacement period go together,
        // so "no free replacement" is explicit (neither) and never inferred from the remedy scope alone.
        if (category == WarrantyCategories.Manufacturer && !errors.ContainsKey("remedyScope") && !errors.ContainsKey("replacementDurationMonths")
            && remedies.Contains(RemedyScopes.Replacement) != (input.ReplacementDurationMonths is not null))
            errors["remedyScope"] = [input.ReplacementDurationMonths is null
                ? "REPLACEMENT needs replacementDurationMonths and replacement-eligible faults; omit REPLACEMENT to grant no free replacement."
                : "A replacement period needs REPLACEMENT in the remedy scope."];
        if (errors.Count > 0) return (null, OperationResult<PolicyView>.Fail(WarrantyErrorCodes.ValidationFailed, "One or more fields are invalid.", errors));
        return (new ValidPolicy(category!, input.ProductId, provider!, providerName, input.DurationMonths!.Value, startRule!, conditions, exclusions, evidence,
            string.Join(",", remedies), source, faults, input.ReplacementDurationMonths, input.ReplacementDurationMonths is null ? null : replacementConditions,
            input.ReplacementDurationMonths is null ? null : replacementExclusions), null);
    }

    /// <summary>The installed-asset type of a tracked equipment product (SOLAR_PANEL → PANEL), null for anything else.</summary>
    private async Task<string?> ProductScopeAsync(Guid productId, CancellationToken cancellationToken)
        => AssetScopeOf(await data.GetProductTypeAsync(productId, cancellationToken));

    public static string? AssetScopeOf(string? productType) => productType is null ? null : Catalog.Constants.ProductTypes.Normalize(productType) switch
    {
        Catalog.Constants.ProductTypes.SolarPanel => FaultScopes.Panel,
        Catalog.Constants.ProductTypes.Inverter => FaultScopes.Inverter,
        Catalog.Constants.ProductTypes.Battery => FaultScopes.Battery,
        Catalog.Constants.ProductTypes.Meter => FaultScopes.Meter,
        _ => null,
    };

    private static void Apply(WarrantyPolicy policy, ValidPolicy valid, DateTimeOffset now)
    {
        policy.Category = valid.Category;
        policy.ProductId = valid.ProductId;
        policy.PolicyKey = WarrantyPolicy.KeyFor(valid.Category, valid.ProductId);
        policy.Provider = valid.Provider;
        policy.ProviderName = valid.ProviderName;
        policy.DurationMonths = valid.DurationMonths;
        policy.StartRule = valid.StartRule;
        policy.Conditions = valid.Conditions;
        policy.Exclusions = valid.Exclusions;
        policy.RequiredEvidence = valid.RequiredEvidence;
        policy.RemedyScope = valid.RemedyScope;
        policy.SourceReference = valid.SourceReference;
        // Created or edited now: the independent replacement model (legacy versions stay as they are; active versions are immutable).
        policy.ReplacementTermsModel = ReplacementTermsModels.Independent;
        policy.ReplacementDurationMonths = valid.ReplacementDurationMonths;
        policy.ReplacementConditions = valid.ReplacementConditions;
        policy.ReplacementExclusions = valid.ReplacementExclusions;
        policy.UpdatedAt = now;
    }

    private async Task<OperationResult<bool>> RunAsync(Func<CancellationToken, Task<OperationResult<bool>>> change, CancellationToken cancellationToken)
    {
        try
        {
            return await data.ExecuteInTransactionAsync<OperationResult<bool>>(async token =>
            {
                var result = await change(token);
                if (!result.Succeeded) return (result, false);
                await data.SaveChangesAsync(token);
                return (result, true);
            }, cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            return OperationResult<bool>.Fail(WarrantyErrorCodes.StaleRevision, "The data was changed meanwhile. Reload and try again.");
        }
    }

    private async Task<IReadOnlyList<PolicyView>> ViewsAsync(IReadOnlyList<WarrantyPolicy> policies, CancellationToken cancellationToken)
    {
        if (policies.Count == 0) return [];
        var links = await data.ListPolicyFaultsAsync(policies.Select(p => p.Id).ToList(), false, cancellationToken);
        var faults = (await data.ListFaultsAsync(links.Select(l => l.FaultId).Distinct().ToList(), cancellationToken)).ToDictionary(f => f.Id);
        return policies.Select(p => new PolicyView(p.Id, p.PolicyKey, p.Version, p.Category, p.ProductId, p.Provider, p.ProviderName, p.DurationMonths, p.StartRule,
            p.Conditions, p.Exclusions, p.RequiredEvidence, FaultScopes.Parse(p.RemedyScope), p.SourceReference, p.Status,
            links.Where(l => l.PolicyId == p.Id && faults.ContainsKey(l.FaultId)).Select(l => faults[l.FaultId])
                .Select(f => links.First(l => l.PolicyId == p.Id && l.FaultId == f.Id) is var link
                    ? new PolicyFaultView(f.Id, f.Code, f.Name, f.Description, link.Treatment, f.IsActive, link.ReplacementEligible) : null!)
                .OrderBy(f => f.Code, StringComparer.Ordinal).ToList(),
            Local(p.CreatedAt), Local(p.UpdatedAt), LocalOrNull(p.ActivatedAt), LocalOrNull(p.RetiredAt), p.Revision, p.ReplacementDurationMonths,
            p.ReplacementConditions, p.ReplacementExclusions, p.ReplacementTermsModel)).ToList();
    }

    private FaultView View(DiagnosticFault f) => new(f.Id, f.Code, f.Name, f.Description, f.Scopes, f.DiagnosticConditions, f.IsActive, f.Revision,
        Local(f.CreatedAt), Local(f.UpdatedAt));

    private DateTimeOffset Local(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, calendar.TimeZone);
    private DateTimeOffset? LocalOrNull(DateTimeOffset? instant) => instant is { } value ? Local(value) : null;

    private static string? Optional(Dictionary<string, string[]> errors, string field, string? value, int max)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.Length > max) errors[field] = [$"At most {max} characters."];
        return trimmed;
    }

    private static string? Text(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > max ? null : trimmed;
    }
}
