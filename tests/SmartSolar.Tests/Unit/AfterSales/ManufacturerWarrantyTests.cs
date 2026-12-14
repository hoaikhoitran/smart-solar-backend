using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// M-4 / D-06, updated for the owner's warranty policy of 2026-12-08: manufacturer warranty is its own coverage category. SmartSolar-managed equipment
/// warranties start at the customer's acceptance of the installation for the catalog duration; a device without a verified, dated warranty is never
/// covered by a guess. Equipment warranty facts are snapshotted per item; installation-warranty decisions are unchanged. SQLite check constraints here
/// (the PostgreSQL schema is covered by the migration tests).
/// </summary>
public sealed class ManufacturerWarrantyTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static DiagnosedItemInput Item(string description, Guid? assetId = null) => new(assetId, description, $"{description}: diagnosis", null);

    [Fact]
    public async Task Manufacturer_warranty_is_decided_free_for_a_dated_catalog_warranty_and_refused_for_an_unknown_one()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var panel = await ctx.Db.InstalledAssets.AsNoTracking().FirstAsync(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel);
        var request = await ctx.FaultAsync(h);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), Item("Inverter fan", h.InverterId), Item("Panel hot spot", panel.Id));

        // Warranty start = the customer's acceptance (handover); end = start + the catalog months. The panel product has no warranty: nothing is invented.
        var inverter = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == h.InverterId);
        var end = AfterSalesRules.AddMonths(h.HandoverAt, 120, ctx.Installation.Scheduling.Calendar.TimeZone);
        Assert.Equal(((int?)120, EquipmentWarrantySources.CatalogProduct, (DateTimeOffset?)h.HandoverAt.ToUniversalTime(), (DateTimeOffset?)end),
            (inverter.WarrantyMonths, inverter.WarrantySource, inverter.WarrantyStartsAt, inverter.WarrantyEndsAt));
        Assert.Equal(((int?)null, (string?)null, (DateTimeOffset?)null), (panel.WarrantyMonths, panel.WarrantySource, panel.WarrantyEndsAt));

        // No dated warranty on the panel: refused, nothing changes.
        var refused = await ctx.Manager().DecideCoverageAsync(h.ManagerId, request.RequestId,
            [new CoverageDecision(items[1], ItemCoverages.ManufacturerWarranty, "Panel within the manufacturer term?")], None);
        Assert.Equal(AfterSalesErrorCodes.WarrantySourceUnverified, refused.ErrorCode);
        Assert.Equal(409, SmartSolar.Api.Controllers.OperationResultControllerBase.StatusFor(refused.ErrorCode!));
        var untouched = await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == items[1]);
        Assert.Equal((ItemCoverages.Pending, ItemStatuses.Open), (untouched.Coverage, untouched.Status));

        // The inverter's dated warranty covers the fault: free (authorized at once, no quotation), with the warranty facts snapshotted on the item.
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.ManufacturerWarranty), (items[1], ItemCoverages.Chargeable));
        var decided = await ctx.Db.ServiceItems.AsNoTracking().Where(i => i.RequestId == request.RequestId).ToListAsync();
        var fan = decided.Single(i => i.Id == items[0]);
        var hotSpot = decided.Single(i => i.Id == items[1]);
        Assert.Equal((ItemCoverages.ManufacturerWarranty, ItemStatuses.Authorized, (int?)120, EquipmentWarrantySources.CatalogProduct, (DateTimeOffset?)end),
            (fan.Coverage, fan.Status, fan.EquipmentWarrantyMonths, fan.EquipmentWarrantySource, fan.EquipmentWarrantyEndsAt));
        Assert.Equal((ItemCoverages.Chargeable, (int?)null, (string?)null), (hotSpot.Coverage, hotSpot.EquipmentWarrantyMonths, hotSpot.EquipmentWarrantySource));
        Assert.DoesNotContain(await ctx.Db.ServiceQuotations.AsNoTracking().Where(q => q.RequestId == request.RequestId).ToListAsync(),
            q => q.LinesJson.Contains(items[0].ToString()));
    }

    [Fact]
    public async Task A_fault_reported_after_the_manufacturer_warranty_ended_is_not_covered_by_it()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        // Boundary: the fault is reported exactly when the inverter's warranty ends (the end itself is no longer covered).
        var end = h.HandoverAt.ToUniversalTime().AddDays(1);
        await ctx.Db.InstalledAssets.Where(a => a.Id == h.InverterId).ExecuteUpdateAsync(s => s.SetProperty(a => a.WarrantyEndsAt, end));
        ctx.Clock.Now = end;
        var request = await ctx.FaultAsync(h);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(30), Item("Inverter fan", h.InverterId));

        var refused = await ctx.Manager().DecideCoverageAsync(h.ManagerId, request.RequestId,
            [new CoverageDecision(items[0], ItemCoverages.ManufacturerWarranty, "within term?")], None);

        Assert.Equal(AfterSalesErrorCodes.InvalidState, refused.ErrorCode);
        Assert.Contains("had ended", refused.Message);
    }

    [Fact]
    public async Task The_database_refuses_manufacturer_coverage_without_a_computed_end_and_a_duration_without_its_source()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var panel = await ctx.Db.InstalledAssets.AsNoTracking().FirstAsync(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel);
        var request = await ctx.FaultAsync(h);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), Item("Inverter fan", h.InverterId));

        await Assert.ThrowsAnyAsync<Exception>(() => ctx.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE service_item SET coverage = 'MANUFACTURER_WARRANTY' WHERE id = {items[0]}"));
        await Assert.ThrowsAnyAsync<Exception>(() => ctx.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE service_item SET equipment_warranty_source = 'TECHNICIAN' WHERE id = {items[0]}"));
        await Assert.ThrowsAnyAsync<Exception>(() => ctx.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE installed_asset SET warranty_source = NULL WHERE id = {h.InverterId}"));
        // An end without a start and a duration (the panel has neither) is refused.
        await Assert.ThrowsAnyAsync<Exception>(() => ctx.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE installed_asset SET warranty_ends_at = '2036-01-01T00:00:00+00:00' WHERE id = {panel.Id}"));
        // Where an end date exists, the category itself is a valid stored value.
        Assert.Equal(1, await ctx.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE service_item SET coverage = 'MANUFACTURER_WARRANTY', equipment_warranty_ends_at = '2036-01-01T00:00:00+00:00' WHERE id = {items[0]}"));
        Assert.Equal(1, await ctx.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE installed_asset SET warranty_source = 'LEGACY_UNVERIFIED' WHERE id = {h.InverterId}"));
    }

    [Fact]
    public async Task A_verified_activation_date_dates_a_legacy_asset_once_and_an_accepted_installation_needs_none()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var manager = ctx.Manager();
        var document = await ctx.Installation.VerifiedFileAsync(h.ManagerId, SmartSolar.Modules.Files.FilePurposes.ProjectDocument, "pdf");
        var activatedAt = h.HandoverAt.AddDays(-1);

        // Accepted under the 2026-12-08 policy: already dated at the customer's acceptance, a second date is refused.
        Assert.Equal(AfterSalesErrorCodes.WarrantyActivationRecorded,
            (await manager.RecordWarrantyActivationAsync(h.ManagerId, h.InverterId, activatedAt, document, "invoice", None)).ErrorCode);

        // A legacy asset (accepted before the policy, so without dates) can still get its verified activation date once.
        await ctx.Db.InstalledAssets.Where(a => a.Id == h.InverterId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.WarrantyStartsAt, (DateTimeOffset?)null).SetProperty(a => a.WarrantyEndsAt, (DateTimeOffset?)null));
        Assert.Equal(AfterSalesErrorCodes.ReasonRequired, (await manager.RecordWarrantyActivationAsync(h.ManagerId, h.InverterId, activatedAt, document, " ", None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed,
            (await manager.RecordWarrantyActivationAsync(h.ManagerId, h.InverterId, ctx.Clock.GetUtcNow().AddDays(1), document, "invoice", None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await manager.RecordWarrantyActivationAsync(h.ManagerId, h.InverterId, activatedAt, null, "invoice", None)).ErrorCode);
        // A panel whose catalog product has no warranty, and a legacy (unverified) duration, never get dates.
        var panel = await ctx.Db.InstalledAssets.AsNoTracking().FirstAsync(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel);
        Assert.Equal(AfterSalesErrorCodes.WarrantySourceUnverified, (await manager.RecordWarrantyActivationAsync(h.ManagerId, panel.Id, activatedAt, document, "invoice", None)).ErrorCode);

        var recorded = (await manager.RecordWarrantyActivationAsync(h.ManagerId, h.InverterId, activatedAt, document, "Manufacturer activation certificate #A-77", None)).Value!;
        Assert.Equal((activatedAt.ToUniversalTime(), AfterSalesRules.AddMonths(activatedAt, 120, ctx.Installation.Scheduling.Calendar.TimeZone)),
            (recorded.WarrantyStartsAt!.Value, recorded.WarrantyEndsAt!.Value));
        Assert.Equal(AfterSalesErrorCodes.WarrantyActivationRecorded,
            (await manager.RecordWarrantyActivationAsync(h.ManagerId, h.InverterId, activatedAt.AddDays(-30), document, "different date", None)).ErrorCode);
        Assert.Single(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectId == h.InverterId && e.EventType == "WARRANTY_ACTIVATION_RECORDED").ToListAsync());

        // The coverage snapshot carries the verified end, and the dated warranty is now decidable.
        var request = await ctx.FaultAsync(h);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), Item("Inverter fan", h.InverterId));
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.ManufacturerWarranty));
        Assert.Equal(recorded.WarrantyEndsAt, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == items[0])).EquipmentWarrantyEndsAt);

        // A legacy duration (backfilled LEGACY_UNVERIFIED) is refused too.
        await ctx.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE installed_asset SET warranty_months = 60, warranty_source = 'LEGACY_UNVERIFIED' WHERE id = {panel.Id}");
        Assert.Equal(AfterSalesErrorCodes.WarrantySourceUnverified, (await manager.RecordWarrantyActivationAsync(h.ManagerId, panel.Id, activatedAt, document, "invoice", None)).ErrorCode);
    }

    // ================================================================== automatic warranty eligibility: WarrantyEligibilityEngine, pure

    /// <summary>
    /// Automatic manufacturer-warranty eligibility from the signed snapshot (2026-12-14): the classified fault against the snapshot's fault list, the incident
    /// date inside the warranty period and the objectively available evidence decide; no CONDITIONS / EXCLUSIONS / EVIDENCE confirmation is awaited (the
    /// snapshot states conditions, exclusions and required evidence in every row). Only a recorded NEGATIVE fact is applied; nothing is assumed confirmed.
    /// </summary>
    [Theory]
    [InlineData("covered", "ELIGIBLE", "FAULT_COVERED")]   // N
    [InlineData("excluded", "NOT_ELIGIBLE", "FAULT_EXCLUDED")]   // A
    [InlineData("not_listed", "NOT_ELIGIBLE", "FAULT_NOT_COVERED")]   // A
    [InlineData("expired", "NOT_ELIGIBLE", "WARRANTY_EXPIRED")]   // B
    [InlineData("last_minute_before_end", "ELIGIBLE", "FAULT_COVERED")]   // B: [start, end) — the last minute is still covered
    [InlineData("start_unknown", "REQUIRES_REVIEW", "WARRANTY_START_NOT_DETERMINED")]   // A
    [InlineData("no_visit_evidence", "REQUIRES_REVIEW", "REQUIRED_EVIDENCE_MISSING")]   // A
    [InlineData("exclusion_recorded", "NOT_ELIGIBLE", "EXCLUSION_ESTABLISHED")]   // A
    [InlineData("conditions_not_met_recorded", "NOT_ELIGIBLE", "CONDITIONS_NOT_MET")]   // A
    public void Manufacturer_warranty_eligibility_is_automatic_from_the_snapshot_fault_period_and_evidence(string scenario, string expected, string reason)
    {
        var contractId = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 1, 10, 3, 0, 0, TimeSpan.Zero);
        var fault = new SmartSolar.Modules.Warranty.DiagnosticFault { Id = Guid.NewGuid(), Code = "PNL-HOTSPOT", Name = "Hot spot", AppliesTo = "PANEL", IsActive = true };
        var listed = scenario == "not_listed" ? Guid.NewGuid() : fault.Id;
        var snapshot = new SmartSolar.Modules.Warranty.ContractWarrantyItem
        {
            Id = Guid.NewGuid(), ContractId = contractId, LineKey = "LINE:1", Name = "Panel", Category = SmartSolar.Modules.Warranty.WarrantyCategories.Manufacturer,
            Status = SmartSolar.Modules.Warranty.ContractWarrantyItemStatuses.Snapshotted, DurationMonths = 120, RemedyScope = "REPAIR,REPLACEMENT",
            Conditions = "Tem bảo hành nguyên vẹn", Exclusions = "Va đập, thiên tai", RequiredEvidence = "Ảnh thiết bị và tem serial",
            FaultsJson = System.Text.Json.JsonSerializer.Serialize(new[] { new SmartSolar.Modules.Warranty.SnapshotFault(listed, fault.Code, fault.Name, null,
                scenario == "excluded" ? SmartSolar.Modules.Warranty.FaultTreatments.Excluded : SmartSolar.Modules.Warranty.FaultTreatments.Covered) },
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
        };
        var asset = new SmartSolar.Modules.Warranty.EligibilityAsset(Guid.NewGuid(), AssetTypes.Panel, InstalledAssetStatuses.Active, "SN-1",
            scenario == "start_unknown" ? null : start, scenario == "start_unknown" ? null : start.AddYears(10), snapshot.Id);
        var incident = scenario switch { "expired" => start.AddYears(10), "last_minute_before_end" => start.AddYears(10).AddMinutes(-1), _ => start.AddYears(2) };   // the exact end is already outside [start, end)
        var negative = scenario switch
        {
            "exclusion_recorded" => new SmartSolar.Modules.Warranty.PolicyFactConfirmation(SmartSolar.Modules.Warranty.EvaluatedWarrantyTypes.Manufacturer, snapshot.Id,
                SmartSolar.Modules.Warranty.PolicyFacts.Exclusions, SmartSolar.Modules.Warranty.PolicyFacts.Applies),
            "conditions_not_met_recorded" => new SmartSolar.Modules.Warranty.PolicyFactConfirmation(SmartSolar.Modules.Warranty.EvaluatedWarrantyTypes.Manufacturer,
                snapshot.Id, SmartSolar.Modules.Warranty.PolicyFacts.Conditions, SmartSolar.Modules.Warranty.PolicyFacts.NotSatisfied),
            _ => null,
        };

        var evaluation = SmartSolar.Modules.Warranty.WarrantyEligibilityEngine.Evaluate(new SmartSolar.Modules.Warranty.EligibilityInput(fault, asset, incident,
            scenario != "no_visit_evidence", snapshot, null, null, null, false, [], [], null, negative is null ? [] : [negative]), start.AddYears(3));

        var manufacturer = Assert.Single(evaluation.Candidates, c => c.WarrantyType == SmartSolar.Modules.Warranty.EvaluatedWarrantyTypes.Manufacturer);
        Assert.Equal(expected, manufacturer.Result);
        Assert.Contains(reason, manufacturer.ReasonCodes);
        Assert.DoesNotContain(manufacturer.ReasonCodes, r => r.EndsWith("_UNCONFIRMED", StringComparison.Ordinal));   // never a confirmation gate
        Assert.Null(manufacturer.ConditionsSatisfied is true ? "fabricated" : null);                              // nothing is assumed confirmed
        if (expected == "ELIGIBLE") Assert.Empty(manufacturer.MissingConditions);
    }

    // ================================================================== free replacement (INDEPENDENT model): ReplacementEligibilityEngine, pure

    /// <summary>
    /// The contractual free-replacement decision, evaluated purely and automatically from the frozen snapshot (2026-12-14: no confirmation is awaited):
    /// N = inside the agreed period with a replacement-eligible fault and visit evidence, without any recorded fact; B = the period is [warranty start,
    /// start + months), so the exact end is already expired and the minute before the start is not started; A = no agreed period (null duration), a covered
    /// but not replacement-eligible fault, a recorded NOT_PRODUCT_DEFECT (a negative fact is applied), no visit evidence at all (genuinely missing data),
    /// and a legacy device without snapshot (previous remedy-scope rule, never an invented period).
    /// </summary>
    [Theory]
    [InlineData("within", "ELIGIBLE", "WITHIN_REPLACEMENT_PERIOD")]   // N
    [InlineData("at_end", "NOT_ELIGIBLE", "REPLACEMENT_PERIOD_EXPIRED")]   // B
    [InlineData("before_start", "NOT_ELIGIBLE", "REPLACEMENT_PERIOD_NOT_STARTED")]   // B
    [InlineData("no_duration", "NOT_ELIGIBLE", "NO_REPLACEMENT_ENTITLEMENT")]   // A
    [InlineData("fault_not_eligible", "NOT_ELIGIBLE", "FAULT_NOT_REPLACEMENT_ELIGIBLE")]   // A
    [InlineData("not_product_defect", "NOT_ELIGIBLE", "NOT_PRODUCT_DEFECT")]   // A
    [InlineData("no_visit_evidence", "REQUIRES_REVIEW", "REQUIRED_EVIDENCE_MISSING")]   // A
    [InlineData("legacy_no_snapshot", "REQUIRES_REVIEW", "LEGACY_DEVICE_WITHOUT_SNAPSHOT")]   // A
    public void Free_replacement_is_decided_automatically_by_the_agreed_period_fault_and_evidence(string scenario, string expected, string reason)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        var contractId = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 1, 10, 3, 0, 0, TimeSpan.Zero);
        var fault = new SmartSolar.Modules.Warranty.DiagnosticFault { Id = Guid.NewGuid(), Code = "PNL-CELL", Name = "Cell failure", AppliesTo = "PANEL", IsActive = true };
        var snapshot = new SmartSolar.Modules.Warranty.ContractWarrantyItem
        {
            Id = Guid.NewGuid(), ContractId = contractId, LineKey = "LINE:1", Name = "Panel", Category = SmartSolar.Modules.Warranty.WarrantyCategories.Manufacturer,
            Status = SmartSolar.Modules.Warranty.ContractWarrantyItemStatuses.Snapshotted, ReplacementTermsModel = SmartSolar.Modules.Warranty.ReplacementTermsModels.Independent,
            ReplacementDurationMonths = scenario == "no_duration" ? null : 24, DurationMonths = 120,
            FaultsJson = System.Text.Json.JsonSerializer.Serialize(new[] { new SmartSolar.Modules.Warranty.SnapshotFault(fault.Id, fault.Code, fault.Name, null,
                SmartSolar.Modules.Warranty.FaultTreatments.Covered, scenario != "fault_not_eligible") }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
        };
        var legacy = scenario == "legacy_no_snapshot";
        var asset = new SmartSolar.Modules.Warranty.EligibilityAsset(Guid.NewGuid(), AssetTypes.Panel, InstalledAssetStatuses.Active, "SN-1", start, start.AddYears(10),
            legacy ? null : snapshot.Id);
        var end = legacy ? null : SmartSolar.Modules.Warranty.ContractWarrantySchedule.ReplacementEndsAt(snapshot, start, zone);
        var incident = scenario switch
        {
            "at_end" => end!.Value,
            "before_start" => start.AddMinutes(-1),
            _ => (end ?? start.AddMonths(24)).AddDays(-1),
        };
        // Nothing is confirmed by anyone; only a recorded negative fact (here NOT_PRODUCT_DEFECT) is applied.
        var confirmations = scenario != "not_product_defect" ? Array.Empty<SmartSolar.Modules.Warranty.PolicyFactConfirmation>() : new[]
        {
            new SmartSolar.Modules.Warranty.PolicyFactConfirmation(SmartSolar.Modules.Warranty.EvaluatedWarrantyTypes.Manufacturer, snapshot.Id,
                SmartSolar.Modules.Warranty.PolicyFacts.DefectCause, SmartSolar.Modules.Warranty.PolicyFacts.NotProductDefect),
        };

        var result = SmartSolar.Modules.Warranty.ReplacementEligibilityEngine.Evaluate(new SmartSolar.Modules.Warranty.ReplacementEvaluationInput(fault, true, contractId, asset,
            legacy ? null : snapshot, end, incident, scenario != "no_visit_evidence", confirmations), start.AddMonths(30));

        Assert.Equal(expected, result.Result);
        Assert.Contains(reason, result.ReasonCodes);
        Assert.Equal(legacy ? SmartSolar.Modules.Warranty.ReplacementBases.LegacyRemedyScope : SmartSolar.Modules.Warranty.ReplacementBases.Independent, result.Basis);
        if (scenario == "within") Assert.Equal(new DateTimeOffset(2028, 1, 10, 3, 0, 0, TimeSpan.Zero), result.ReplacementEndsAt);   // 24 months from the warranty start
        if (scenario is "no_duration" or "legacy_no_snapshot") Assert.Null(result.ReplacementEndsAt);   // never an invented period
    }
}
