using Microsoft.EntityFrameworkCore;

namespace SmartSolar.Tests.TestSupport;

/// <summary>
/// The database shape of a contract signed before catalog equipment was required (2026-12-14): its accepted quotation has only custom (free-text) lines,
/// so there is no signed catalog equipment to validate an installation against. Written directly; the application no longer creates such a contract.
/// </summary>
public static class HistoricalContract
{
    public static async Task WithoutCatalogEquipmentAsync(InstallationWorkflowTestContext ctx, Guid contractId)
    {
        var quotationId = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).QuotationId;
        foreach (var line in await ctx.Db.QuotationLines.Where(l => l.QuotationId == quotationId && l.ProductId != null).ToListAsync())
        {
            line.ProductId = null;
            line.Sku = null;
        }
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
    }
}
