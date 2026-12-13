using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Installations;

namespace SmartSolar.Tests.TestSupport;

/// <summary>
/// A substitution approval recorded before post-signing substitution was removed (2026-12-14), written directly: the application can no longer create
/// one. It is audit history only and never authorizes a difference from the signed contract (owner decision, Option B).
/// </summary>
public static class HistoricalSubstitution
{
    public static async Task<EquipmentSubstitution> SeedAsync(InstallationWorkflowTestContext ctx, Guid projectId, Guid managerUserId, string fingerprint,
        string reason = "Approved before 2026-12-14", string status = EquipmentSubstitutionStatuses.InternallyApproved)
    {
        var project = await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
        var quotationId = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == project.ContractId)).QuotationId;
        var at = ctx.Clock.Now.AddDays(-1);
        var record = new EquipmentSubstitution
        {
            Id = Guid.NewGuid(), ProjectId = projectId, ContractId = project.ContractId, QuotationId = quotationId, Fingerprint = fingerprint, Status = status,
            ManagerUserId = managerUserId, ManagerReason = reason, ManagerApprovedAt = at, CreatedAt = at, UpdatedAt = at,
        };
        ctx.Db.EquipmentSubstitutions.Add(record);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        return record;
    }
}
