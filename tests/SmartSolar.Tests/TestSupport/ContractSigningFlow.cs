using Microsoft.EntityFrameworkCore;
using SmartSolar.Infrastructure.Persistence.Warranty;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Tests.TestSupport;

/// <summary>
/// Business V4 contract signing on the production handlers (2026-12-12): the technician finalizes the 30/70 draft, the customer signs it in the app, the
/// Manager (an Admin-authorized company signatory) reviews and countersigns it — the contract is SIGNED and the 30 % deposit becomes payable. The
/// preconditions a real contract meets are set up here as an Admin / technician would: an active warranty policy for every equipment line and the
/// installation workmanship, the survey's mandatory technical assessment, the Manager's signatory authorization. Synthetic fixture values.
/// </summary>
public static class ContractSigningFlow
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>Policies, survey assessment and the Manager's signatory authorization (idempotent).</summary>
    public static async Task PrepareAsync(InstallationWorkflowTestContext ctx, Guid contractId, Guid managerUserId)
    {
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        var admin = await ctx.Db.UserRoles.AsNoTracking().Where(r => r.Role.Code == RoleCodes.Admin).Select(r => (Guid?)r.UserId).FirstOrDefaultAsync()
                    ?? (await ctx.Scheduling.SeedStaffAsync("Admin of the signing fixture", RoleCodes.Admin)).Id;
        await SeedPoliciesAsync(ctx, contract.QuotationId, admin);
        await CompleteSurveyAssessmentAsync(ctx, contract.SurveyRequestId);
        await IdentityAsync(ctx, contractId);
        if (!await ctx.Db.ContractSignatories.AsNoTracking().AnyAsync(s => s.UserId == managerUserId && s.RevokedAt == null))
        {
            var authorized = await ctx.ContractSigning().AuthorizeSignatoryAsync(admin, new SignatoryInput(managerUserId, "Giám đốc kỹ thuật (fixture)", "UQ-TEST-01"), None);
            Assert.True(authorized.Succeeded, authorized.ErrorCode + " " + authorized.Message);
        }
    }

    /// <summary>Synthetic personal identification number (12 digits, a leading zero kept) required before finalization (2026-12-13).</summary>
    public const string SyntheticIdentityNumber = "001099012345";

    /// <summary>Supplements the customer's identity number unless one is present (direct row update before finalization, like the other fixture steps).</summary>
    public static async Task IdentityAsync(InstallationWorkflowTestContext ctx, Guid contractId, string number = SyntheticIdentityNumber)
    {
        var contract = await ctx.Db.CustomerContracts.SingleAsync(c => c.Id == contractId);
        if (ContractCustomerIdentity.IdentityNumber(contract.SupplementJson) is null)
        {
            var supplement = contract.SupplementJson is null ? new System.Text.Json.Nodes.JsonObject()
                : (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(contract.SupplementJson)!;
            supplement[ContractCustomerIdentity.IdentityNumberKey] = number;
            contract.SupplementJson = supplement.ToJsonString();
            await ctx.Db.SaveChangesAsync();
        }
        ctx.Db.ChangeTracker.Clear();
    }

    /// <summary>An ACTIVE manufacturer policy for every warranty-relevant product of the quotation and the installation workmanship policy.</summary>
    public static async Task SeedPoliciesAsync(InstallationWorkflowTestContext ctx, Guid quotationId, Guid adminUserId)
    {
        var now = ctx.Clock.GetUtcNow();
        var lines = await new WarrantyUnitOfWork(ctx.Db).ListScheduleLinesAsync(quotationId, None);
        var wanted = lines.Where(l => l.ProductId is not null && WarrantyCatalogHandlers.AssetScopeOf(l.ProductType) is not null)
            .Select(l => (Key: WarrantyPolicy.KeyFor(WarrantyCategories.Manufacturer, l.ProductId), Category: WarrantyCategories.Manufacturer, l.ProductId))
            .Append((Key: WarrantyCategories.InstallationWorkmanship, Category: WarrantyCategories.InstallationWorkmanship, ProductId: (Guid?)null))
            .DistinctBy(p => p.Key).ToList();
        var existing = await ctx.Db.WarrantyPolicies.AsNoTracking().Where(p => p.Status == WarrantyPolicyStatuses.Active).Select(p => p.PolicyKey).ToListAsync();
        foreach (var p in wanted.Where(p => !existing.Contains(p.Key)))
            ctx.Db.WarrantyPolicies.Add(new WarrantyPolicy
            {
                Id = Guid.NewGuid(), PolicyKey = p.Key, Version = 1, Category = p.Category, ProductId = p.ProductId,
                Provider = p.Category == WarrantyCategories.Manufacturer ? WarrantyProviders.Manufacturer : WarrantyProviders.SmartSolar,
                ProviderName = p.Category == WarrantyCategories.Manufacturer ? "Fixture Manufacturer" : "SmartSolar", DurationMonths = p.Category == WarrantyCategories.Manufacturer ? 120 : 24,
                StartRule = WarrantyStartRules.InstallationAcceptance, RemedyScope = $"{RemedyScopes.Repair},{RemedyScopes.Replacement}", Conditions = "Fixture conditions",
                Status = WarrantyPolicyStatuses.Active, CreatedByUserId = adminUserId, CreatedAt = now, UpdatedAt = now, ActivatedByUserId = adminUserId, ActivatedAt = now,
                Revision = 1,
            });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
    }

    /// <summary>The survey's mandatory technical assessment (feasible, suitable structure and electrical connection, usable area).</summary>
    public static async Task CompleteSurveyAssessmentAsync(InstallationWorkflowTestContext ctx, Guid surveyRequestId)
    {
        foreach (var report in await ctx.Db.OnSiteSurveyReports.Where(r => r.SurveyRequestId == surveyRequestId).ToListAsync())
        {
            report.InstallationFeasibility = "FEASIBLE";
            report.StructuralSuitability = "SUITABLE";
            report.ElectricalSuitability = "SUITABLE";
            report.FireSafetySuitability ??= "SUITABLE";
            report.UsableAreaM2 ??= 40m;
        }
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
    }

    /// <summary>Technician: finalizes the draft for signing (asserts success).</summary>
    public static async Task<ContractTechnicalReviewView> FinalizeAsync(InstallationWorkflowTestContext ctx, Guid technicianUserId, Guid contractId)
    {
        var revision = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).Revision;
        var finalized = await ctx.ContractReviews().SubmitAsync(technicianUserId, contractId, revision, None);
        Assert.True(finalized.Succeeded, finalized.ErrorCode + " " + finalized.Message);
        return finalized.Value!;
    }

    /// <summary>Customer: signs exactly the package they read (hash + finalized revision) with a fresh verified signature image.</summary>
    public static async Task<OperationResult<SigningPackageView>> TryCustomerSignAsync(InstallationWorkflowTestContext ctx, Guid customerUserId, Guid contractId)
    {
        var package = (await ctx.ContractSigning().CustomerPackageAsync(customerUserId, contractId, None)).Value!;
        if (package.DocumentHash is null && package.Blockers.Count > 0)
            return OperationResult<SigningPackageView>.Fail(ContractSigningErrorCodes.NotReady, "blocked: " + string.Join(", ", package.Blockers), new { blockers = package.Blockers });
        var image = await ctx.VerifiedFileAsync(customerUserId, FilePurposes.ContractSignature, "png");
        return await ctx.ContractSigning().SignAsCustomerAsync(customerUserId, contractId,
            new SignContractInput(package.DocumentHash, package.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image), None);
    }

    /// <summary>Manager: countersigns the package they reviewed with a fresh verified signature image.</summary>
    public static async Task<OperationResult<SigningPackageView>> TryManagerCountersignAsync(InstallationWorkflowTestContext ctx, Guid managerUserId, Guid contractId)
    {
        var package = (await ctx.ContractSigning().StaffPackageAsync(managerUserId, contractId, None)).Value!;
        var image = await ctx.VerifiedFileAsync(managerUserId, FilePurposes.ContractSignature, "png");
        return await ctx.ContractSigning().SignAsCompanyAsync(managerUserId, contractId,
            new SignContractInput(package.DocumentHash, package.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image), None);
    }

    /// <summary>Finalized, signed by the customer, countersigned by the Manager: SIGNED, the deposit is payable. Returns the Manager's package.</summary>
    public static async Task<SigningPackageView> SignedAsync(InstallationWorkflowTestContext ctx, Guid technicianUserId, Guid customerUserId, Guid managerUserId, Guid contractId)
    {
        await PrepareAsync(ctx, contractId, managerUserId);
        await FinalizeAsync(ctx, technicianUserId, contractId);
        var customer = await TryCustomerSignAsync(ctx, customerUserId, contractId);
        Assert.True(customer.Succeeded, customer.ErrorCode + " " + customer.Message);
        var company = await TryManagerCountersignAsync(ctx, managerUserId, contractId);
        Assert.True(company.Succeeded, company.ErrorCode + " " + company.Message);
        return company.Value!;
    }
}
