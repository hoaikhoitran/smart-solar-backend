using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Api.Controllers;
using SmartSolar.Modules.Catalog.Constants;
using SmartSolar.Modules.Catalog.Entities;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Quotations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationLotRegistrationTests;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Actual material consumption and idempotent asset registration (2026-12-01), handler level on the production handlers (SQLite). The contract is
/// fixed-price: material differences are displayed, never approved, charged or refunded. PostgreSQL races are in
/// <c>PostgresInstallationMaterialAndIdempotencyTests</c>, the HTTP contract in <c>InstallationMaterialEndpointsTests</c>. Data is SYNTHETIC.
/// </summary>
public sealed class InstallationMaterialConsumptionTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    internal sealed record Materials(InstallationWorkflowTestContext Ctx, Paid Paid, Guid ProjectId, Guid Tech, Guid Other, Product Panel, Product Inverter,
        Product Cable, Product Connector, Product Mounting, Product Labor) : IAsyncDisposable
    {
        public InstallationHandlers Installs => Ctx.Installations();
        public ValueTask DisposeAsync() => Ctx.DisposeAsync();
    }

    /// <summary>
    /// A legacy PAID contract (12 panels + 1 inverter) IN_PROGRESS whose signed quotation also lists 30 m of DC cable, 24 MC4 connectors, 12 mounting sets
    /// and one labor job (synthetic lines on the signed quotation), with exactly the contracted panels and inverter registered.
    /// </summary>
    internal static async Task<Materials> StartedAsync(InstallationWorkflowTestContext? on = null, bool registerEquipment = true)
    {
        var ctx = on ?? InstallationWorkflowTestContext.Create();
        var (paid, project, tech, other) = await ScheduledAsync(ctx);
        await StartAsync(ctx, project.ProjectId, tech);
        await AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        var (panel, inverter) = await ContractedAsync(ctx, project.ContractId);
        var w = await WithMaterialLinesAsync(ctx, paid, project.ProjectId, project.ContractId, tech, other, panel, inverter);
        if (registerEquipment)
            // Owner rule 2026-12-08: the installed panels are registered with their serials (a count-only lot cannot be completed); one range of 12.
            Assert.True((await ctx.Installations().RegisterSerialBatchAsync(tech, project.ProjectId, new SerialBatchInput("PANEL", panel.Id, panel.Brand, panel.Model ?? "Model",
                null, new SerialRangeInput($"MAT{Guid.NewGuid():N}"[..12], "01", "12")), None)).Succeeded
                && (await ctx.Installations().RegisterAssetsAsync(tech, project.ProjectId, [Serialised(inverter, "INVERTER", $"MAT-INV-{Guid.NewGuid():N}"[..20])], None)).Succeeded);
        return w;
    }

    private static async Task<Materials> WithMaterialLinesAsync(InstallationWorkflowTestContext ctx, Paid paid, Guid projectId, Guid contractId, Guid tech, Guid other,
        Product panel, Product inverter)
    {
        var cable = await InstallationAssetCorrectionTests.ProductAsync(ctx, "CABLE", "Cadivi", unit: "m", warranty: null);
        var connector = await InstallationAssetCorrectionTests.ProductAsync(ctx, "CONNECTOR", "Staubli", warranty: null);
        var mounting = await InstallationAssetCorrectionTests.ProductAsync(ctx, "MOUNTING", "Rail", unit: "set", warranty: null);
        var labor = await InstallationAssetCorrectionTests.ProductAsync(ctx, ProductTypes.InstallationLabor, "Crew", unit: "JOB", warranty: null);
        var quotationId = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).QuotationId;
        var number = 200;
        QuotationLine Line(Product p, decimal quantity) => new()
        {
            Id = Guid.NewGuid(), QuotationId = quotationId, LineNumber = number++, ProductId = p.Id, Name = p.Name, Unit = p.Unit, Quantity = quantity, UnitPrice = 1m, LineTotal = quantity,
        };
        ctx.Db.QuotationLines.AddRange(Line(cable, 30m), Line(connector, 24m), Line(mounting, 12m), Line(labor, 1m));
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        return new Materials(ctx, paid, projectId, tech, other, panel, inverter, cable, connector, mounting, labor);
    }

    private static async Task<int> RevisionAsync(InstallationWorkflowTestContext ctx, Guid projectId)
        => (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Revision;

    private static async Task<OperationResult<ContractedEquipmentView>> RecordAsync(Materials m, Guid productId, decimal? quantity, int? revision = null, Guid? technician = null,
        string? note = null)
        => await m.Installs.RecordMaterialAsync(technician ?? m.Tech, m.ProjectId,
            new MaterialUsageInput(revision ?? await RevisionAsync(m.Ctx, m.ProjectId), productId, quantity, note), None);

    private static async Task<OperationResult<ContractedEquipmentView>> CorrectAsync(Materials m, Guid usageId, decimal? quantity, string? reason = "Measured the rest of the roll",
        int? revision = null, Guid? technician = null)
        => await m.Installs.CorrectMaterialAsync(technician ?? m.Tech, m.ProjectId, usageId,
            new MaterialCorrectionInput(revision ?? await RevisionAsync(m.Ctx, m.ProjectId), quantity, reason), None);

    private static async Task<OperationResult<ContractedEquipmentView>> RemoveAsync(Materials m, Guid usageId, string? reason = "Entered on the wrong product",
        int? revision = null, Guid? technician = null)
        => await m.Installs.RemoveMaterialAsync(technician ?? m.Tech, m.ProjectId, usageId, revision ?? await RevisionAsync(m.Ctx, m.ProjectId), reason, None);

    private static ContractedEquipmentItemView Item(ContractedEquipmentView view, Product product) => Assert.Single(view.Items, i => i.ProductId == product.Id);

    private static string Keys<T>(OperationResult<T> r) => string.Join(",", JsonSerializer.Deserialize<Dictionary<string, string[]>>(JsonSerializer.Serialize(r.Details))!.Keys);

    private static async Task<string> LinesAsync(InstallationWorkflowTestContext ctx)
        => JsonSerializer.Serialize(await ctx.Db.QuotationLines.AsNoTracking().OrderBy(l => l.QuotationId).ThenBy(l => l.LineNumber).ToListAsync());

    // ================================================================== A. material consumption

    [Fact]
    public async Task Actual_material_use_above_below_and_zero_is_recorded_exactly_shown_as_a_difference_and_changes_no_money_or_approval()
    {
        await using var m = await StartedAsync();
        var money = await InstallationAssetCorrectionTests.MoneySnapshotAsync(m.Ctx, m.Paid.ContractId);
        var lines = await LinesAsync(m.Ctx);

        var before = (await m.Installs.GetContractedEquipmentForTechnicianAsync(m.Tech, m.ProjectId, None)).Value!;
        var unrecorded = Item(before, m.Cable);
        Assert.Equal((ProductTrackingKinds.Material, 30m, "m", (decimal?)null, (decimal?)null, (Guid?)null, 30m, 0m),
            (unrecorded.TrackingKind, unrecorded.ContractedQuantity, unrecorded.Unit, unrecorded.ActualQuantity, unrecorded.QuantityDifference, unrecorded.MaterialUsageId,
             unrecorded.RemainingQuantity, unrecorded.ExcessQuantity));
        Assert.DoesNotContain(before.Items, i => i.ProductId == m.Labor.Id);                       // services are never materials
        Assert.Contains(before.ExcludedLines, e => e.Reason == ExcludedLineReasons.Service && e.Name == m.Labor.Name);
        Assert.Equal(EquipmentComparisonStatuses.Matches, before.Comparison.Status);

        // 35 m used for 30 m contracted: +5 m, no approval, no charge.
        var over = await RecordAsync(m, m.Cable.Id, 35m, note: "Longer route around the chimney");
        Assert.True(over.Succeeded, over.Message);
        var cable = Item(over.Value!, m.Cable);
        Assert.Equal(((decimal?)35m, (decimal?)5m, 0m, 5m), (cable.ActualQuantity, cable.QuantityDifference, cable.RemainingQuantity, cable.ExcessQuantity));
        Assert.Equal(EquipmentComparisonStatuses.Matches, over.Value!.Comparison.Status);
        Assert.NotNull(cable.MaterialUsageId);

        // Corrected to 25.5 m: −4.5 m, the decimal is kept exactly.
        var under = await CorrectAsync(m, cable.MaterialUsageId!.Value, 25.5m, "Measured the remaining roll: 4.5 m left");
        Assert.True(under.Succeeded, under.Message);
        cable = Item(under.Value!, m.Cable);
        Assert.Equal(((decimal?)25.5m, (decimal?)-4.5m, 4.5m, 0m), (cable.ActualQuantity, cable.QuantityDifference, cable.RemainingQuantity, cable.ExcessQuantity));
        Assert.Equal(25.5m, (await m.Ctx.Db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.ProductId == m.Cable.Id)).Quantity);

        // 0 connectors used is a record (difference −24); the mounting material stays "not recorded" (null), which is not the same.
        var zero = await RecordAsync(m, m.Connector.Id, 0m);
        Assert.True(zero.Succeeded, zero.Message);
        Assert.Equal(((decimal?)0m, (decimal?)-24m), (Item(zero.Value!, m.Connector).ActualQuantity, Item(zero.Value!, m.Connector).QuantityDifference));
        Assert.Equal(((decimal?)null, (Guid?)null), (Item(zero.Value!, m.Mounting).ActualQuantity, Item(zero.Value!, m.Mounting).MaterialUsageId));

        // Fixed price: nothing financial or contractual moved; no approval to give; the completion needs no material record.
        Assert.Equal(money, await InstallationAssetCorrectionTests.MoneySnapshotAsync(m.Ctx, m.Paid.ContractId));
        Assert.Equal(lines, await LinesAsync(m.Ctx));
        Assert.Equal(InstallationErrorCodes.NoSubstitution,
            (await m.Installs.ApproveSubstitutionAsync(m.Paid.ManagerId, m.ProjectId, await RevisionAsync(m.Ctx, m.ProjectId), "not needed", None)).ErrorCode);
        Assert.Empty(await m.Ctx.Db.EquipmentSubstitutions.AsNoTracking().Where(s => s.ProjectId == m.ProjectId).ToListAsync());
        var events = await m.Ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == m.ProjectId).ToListAsync();
        Assert.Equal(2, events.Count(e => e.EventType == InstallationEventTypes.MaterialRecorded));
        var corrected = Assert.Single(events, e => e.EventType == InstallationEventTypes.MaterialCorrected);
        Assert.Contains("quantity: 35 → 25.5 m", corrected.Detail);
        Assert.Contains("reason: Measured the remaining roll: 4.5 m left", corrected.Detail);
        Assert.Equal(m.Tech, corrected.ActorUserId);
        Assert.Contains("actual 35 m (contracted 30 m); note: Longer route around the chimney", events.Single(e => e.EventType == InstallationEventTypes.MaterialRecorded
            && e.Detail!.Contains(m.Cable.Id.ToString())).Detail);
        Assert.True((await m.Installs.ReportCompletionAsync(m.Tech, m.ProjectId, "Installed; cable 25.5 m.", null, None)).Succeeded);
    }

    [Fact]
    public async Task Invalid_material_records_are_refused_with_stable_codes_and_write_nothing()
    {
        await using var m = await StartedAsync();
        var revision = await RevisionAsync(m.Ctx, m.ProjectId);

        foreach (var bad in new decimal?[] { -1m, 1.2345m, InstallationLimits.MaxMaterialQuantity + 1m, null })
        {
            var r = await RecordAsync(m, m.Cable.Id, bad);
            Assert.Equal((InstallationErrorCodes.MaterialQuantityInvalid, "quantity"), (r.ErrorCode, Keys(r)));
            Assert.Equal(400, OperationResultControllerBase.StatusFor(r.ErrorCode!));
        }
        Assert.True((await RecordAsync(m, m.Cable.Id, 30.125m)).Succeeded);                         // three decimals are the precision of quotation quantities
        foreach (var product in new[] { m.Labor.Id, m.Panel.Id, m.Inverter.Id, Guid.NewGuid() })
        {
            var r = await RecordAsync(m, product, 1m);
            Assert.Equal((InstallationErrorCodes.MaterialProductInvalid, "productId"), (r.ErrorCode, Keys(r)));
            Assert.Equal(400, OperationResultControllerBase.StatusFor(r.ErrorCode!));
        }
        var deleted = await InstallationAssetCorrectionTests.ProductAsync(m.Ctx, "CABLE", "Old", unit: "m", warranty: null, deleted: true);
        Assert.Equal(InstallationErrorCodes.MaterialProductInvalid, (await RecordAsync(m, deleted.Id, 1m)).ErrorCode);   // uncontracted + deleted
        var noRevision = await m.Installs.RecordMaterialAsync(m.Tech, m.ProjectId, new MaterialUsageInput(null, m.Connector.Id, 1m, null), None);
        Assert.Equal((CommonErrorCodes.ValidationFailed, "revision"), (noRevision.ErrorCode, Keys(noRevision)));
        var noProduct = await m.Installs.RecordMaterialAsync(m.Tech, m.ProjectId, new MaterialUsageInput(await RevisionAsync(m.Ctx, m.ProjectId), null, 1m, null), None);
        Assert.Equal(InstallationErrorCodes.MaterialProductInvalid, noProduct.ErrorCode);
        var longNote = await RecordAsync(m, m.Connector.Id, 1m, note: new string('n', InstallationLimits.MaxCorrectionReasonLength + 1));
        Assert.Equal((CommonErrorCodes.ValidationFailed, "note"), (longNote.ErrorCode, Keys(longNote)));

        // One record per product: a second one is a conflict naming the record to correct.
        var usage = await m.Ctx.Db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.ProductId == m.Cable.Id);
        var twice = await RecordAsync(m, m.Cable.Id, 31m);
        Assert.Equal(InstallationErrorCodes.MaterialAlreadyRecorded, twice.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(twice.ErrorCode!));
        Assert.Contains($"\"materialUsageId\":\"{usage.Id}\"", JsonSerializer.Serialize(twice.Details));

        // Corrections: reason, unchanged value, stale revision, unknown record.
        Assert.Equal(InstallationErrorCodes.ReasonRequired, (await CorrectAsync(m, usage.Id, 31m, reason: " ")).ErrorCode);
        Assert.Equal(InstallationErrorCodes.MaterialUnchanged, (await CorrectAsync(m, usage.Id, 30.125m)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.MaterialQuantityInvalid, (await CorrectAsync(m, usage.Id, -0.5m)).ErrorCode);
        var stale = await CorrectAsync(m, usage.Id, 31m, revision: revision);
        Assert.Equal(InstallationErrorCodes.StaleRevision, stale.ErrorCode);
        var missing = await CorrectAsync(m, Guid.NewGuid(), 31m);
        Assert.Equal(InstallationErrorCodes.MaterialNotFound, missing.ErrorCode);
        Assert.Equal(404, OperationResultControllerBase.StatusFor(missing.ErrorCode!));
        Assert.Equal(InstallationErrorCodes.MaterialNotFound, (await RemoveAsync(m, Guid.NewGuid())).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ReasonRequired, (await RemoveAsync(m, usage.Id, reason: null)).ErrorCode);

        Assert.Equal(1, await m.Ctx.Db.InstallationMaterialUsages.CountAsync(u => u.ProjectId == m.ProjectId));
        Assert.Equal(30.125m, (await m.Ctx.Db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.Id == usage.Id)).Quantity);
        Assert.Equal(1, await m.Ctx.Db.InstallationEvents.CountAsync(e => e.ProjectId == m.ProjectId && e.EventType.StartsWith("MATERIAL_")));
    }

    [Fact]
    public async Task An_additional_uncontracted_material_is_recorded_with_its_catalog_unit_and_a_mistaken_record_is_removed_back_to_unrecorded()
    {
        await using var m = await StartedAsync();
        var tape = await InstallationAssetCorrectionTests.ProductAsync(m.Ctx, "ACCESSORY", "3M", unit: "roll", warranty: null);

        var recorded = await RecordAsync(m, tape.Id, 2m);
        Assert.True(recorded.Succeeded, recorded.Message);
        var extra = Assert.Single(recorded.Value!.UncontractedMaterials!);
        Assert.Equal((tape.Id, "roll", 2m, "ACCESSORY"), (extra.ProductId, extra.Unit, extra.ActualQuantity, extra.ProductType));
        Assert.False((await m.Ctx.Db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.Id == extra.MaterialUsageId)).Contracted);

        // A contracted material whose catalog product was deleted since signing can still be recorded (the signed line names it).
        await m.Ctx.Db.Products.Where(p => p.Id == m.Mounting.Id).ExecuteUpdateAsync(u => u.SetProperty(p => p.DeletedAt, m.Ctx.Clock.GetUtcNow()));
        var mounting = await RecordAsync(m, m.Mounting.Id, 12m);
        Assert.True(mounting.Succeeded, mounting.Message);
        Assert.Equal((false, (decimal?)0m), (Item(mounting.Value!, m.Mounting).InCatalog, Item(mounting.Value!, m.Mounting).QuantityDifference));

        var revision = await RevisionAsync(m.Ctx, m.ProjectId);
        var removed = await RemoveAsync(m, extra.MaterialUsageId, "Tape belongs to the next site");
        Assert.True(removed.Succeeded, removed.Message);
        Assert.Empty(removed.Value!.UncontractedMaterials!);
        Assert.Equal(revision + 1, removed.Value.Revision);
        var audit = await m.Ctx.Db.InstallationEvents.AsNoTracking().SingleAsync(e => e.EventType == InstallationEventTypes.MaterialRemoved);
        foreach (var part in new[] { $"material {extra.MaterialUsageId}", $"product {tape.Id}", "was: 2 roll (uncontracted)", $"recordedBy={m.Tech}", "reason: Tape belongs to the next site" })
            Assert.Contains(part, audit.Detail);
        // Removing it again: 404 with the current revision, 409 with the old one.
        Assert.Equal(InstallationErrorCodes.MaterialNotFound, (await RemoveAsync(m, extra.MaterialUsageId)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.StaleRevision, (await RemoveAsync(m, extra.MaterialUsageId, revision: revision)).ErrorCode);
        // Recorded again later (after the removal the product is unrecorded, so a new record is allowed).
        Assert.True((await RecordAsync(m, tape.Id, 1m)).Succeeded);
    }

    [Fact]
    public async Task Only_the_accepted_responsible_technician_records_materials_and_only_on_records_of_the_same_project()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        var (paid, project, tech, other) = await ScheduledAsync(ctx);
        ctx.Clock.Now = SchedulingTestContext.DefaultNow.ToUniversalTime();
        var (_, project2, tech2, _) = await ScheduledAsync(ctx);
        await StartAsync(ctx, project.ProjectId, tech);
        await StartAsync(ctx, project2.ProjectId, tech2);
        var (panel, inverter) = await ContractedAsync(ctx, project.ContractId);
        await using var m = await WithMaterialLinesAsync(ctx, paid, project.ProjectId, project.ContractId, tech, other, panel, inverter);
        var foreignProject = new Materials(ctx, paid, project2.ProjectId, tech2, other, panel, inverter, m.Cable, m.Connector, m.Mounting, m.Labor);
        var foreign = await RecordAsync(foreignProject, m.Cable.Id, 5m);   // project 2 records the cable as an uncontracted material
        Assert.True(foreign.Succeeded, foreign.Message);
        var foreignUsage = foreign.Value!.UncontractedMaterials!.Single().MaterialUsageId;
        Assert.True((await RecordAsync(m, m.Cable.Id, 30m)).Succeeded);
        var mine = await ctx.Db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.ProjectId == m.ProjectId);

        foreach (var stranger in new[] { other, paid.CustomerId, paid.ManagerId, tech2 })
        {
            Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await RecordAsync(m, m.Connector.Id, 1m, technician: stranger)).ErrorCode);
            Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await CorrectAsync(m, mine.Id, 31m, technician: stranger)).ErrorCode);
            Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await RemoveAsync(m, mine.Id, technician: stranger)).ErrorCode);
            Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await m.Installs.GetContractedEquipmentForTechnicianAsync(stranger, m.ProjectId, None)).ErrorCode);
        }
        // Another project's record through this project: 404 without disclosure, nothing changed.
        Assert.Equal(InstallationErrorCodes.MaterialNotFound, (await CorrectAsync(m, foreignUsage, 1m)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.MaterialNotFound, (await RemoveAsync(m, foreignUsage)).ErrorCode);
        Assert.Equal(5m, (await ctx.Db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.Id == foreignUsage)).Quantity);
        // Staff read the same comparison, never write it.
        var staff = (await m.Installs.GetContractedEquipmentForManagerAsync(m.ProjectId, None)).Value!;
        Assert.Equal((false, CommonErrorCodes.Forbidden, (decimal?)30m), (staff.CanModifyAssets, staff.ModifyBlockedReason, Item(staff, m.Cable).ActualQuantity));
    }

    [Fact]
    public async Task Materials_freeze_with_the_completion_report_reopen_in_an_authorized_rework_and_are_final_after_the_handover()
    {
        await using var m = await StartedAsync();
        Assert.True((await RecordAsync(m, m.Cable.Id, 35m)).Succeeded);
        var usage = await m.Ctx.Db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.ProjectId == m.ProjectId);
        Assert.True((await m.Installs.ReportCompletionAsync(m.Tech, m.ProjectId, "Round 1", null, None)).Succeeded);

        Assert.Equal(InstallationErrorCodes.InvalidState, (await RecordAsync(m, m.Connector.Id, 24m)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.InvalidState, (await CorrectAsync(m, usage.Id, 30m)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.InvalidState, (await RemoveAsync(m, usage.Id)).ErrorCode);

        Assert.True((await InternalAcceptance.ReworkAsync(m.Ctx, m.ProjectId, "Cable route must change", m.Paid.ManagerId)).Succeeded);
        Assert.Equal(InstallationErrorCodes.ReworkScheduleRequired, (await CorrectAsync(m, usage.Id, 30m)).ErrorCode);
        await ReworkScheduledAsync(m.Ctx, m.ProjectId, m.Tech, m.Paid.ManagerId);
        var corrected = await CorrectAsync(m, usage.Id, 32.75m, "Re-routed the string cable");
        Assert.True(corrected.Succeeded, corrected.Message);
        Assert.Equal((decimal?)2.75m, Item(corrected.Value!, m.Cable).QuantityDifference);
        Assert.Equal(InstallationErrorCodes.EvidenceRequired, (await m.Installs.ReportCompletionAsync(m.Tech, m.ProjectId, "Round 2", null, None)).ErrorCode);
        await AddCompletionEvidenceAsync(m.Ctx, m.ProjectId, m.Tech);
        Assert.True((await m.Installs.ReportCompletionAsync(m.Tech, m.ProjectId, "Round 2", null, None)).Succeeded);
        Assert.True((await InternalAcceptance.AcceptAsync(m.Ctx, m.ProjectId, m.Paid.ManagerId)).Succeeded);

        // Handed over: the technician's assignment is closed (404, as for assets); the record and the money stay as they were.
        var money = await InstallationAssetCorrectionTests.MoneySnapshotAsync(m.Ctx, m.Paid.ContractId);
        var revision = await RevisionAsync(m.Ctx, m.ProjectId);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await CorrectAsync(m, usage.Id, 30m, revision: revision)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await RemoveAsync(m, usage.Id, revision: revision)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await RecordAsync(m, m.Connector.Id, 1m, revision: revision)).ErrorCode);
        Assert.Equal(32.75m, (await m.Ctx.Db.InstallationMaterialUsages.AsNoTracking().SingleAsync(u => u.Id == usage.Id)).Quantity);
        Assert.Equal(money, await InstallationAssetCorrectionTests.MoneySnapshotAsync(m.Ctx, m.Paid.ContractId));
        var readOnly = (await m.Installs.GetContractedEquipmentForTechnicianAsync(m.Tech, m.ProjectId, None)).Value!;
        Assert.Equal((false, (decimal?)32.75m), (readOnly.CanModifyAssets, Item(readOnly, m.Cable).ActualQuantity));
    }

    [Fact]
    public async Task Materials_cannot_be_recorded_before_the_installation_starts()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        var (paid, project, tech, other) = await ScheduledAsync(ctx);
        var (panel, inverter) = await ContractedAsync(ctx, project.ContractId);
        await using var m = await WithMaterialLinesAsync(ctx, paid, project.ProjectId, project.ContractId, tech, other, panel, inverter);
        Assert.Equal(InstallationErrorCodes.InvalidState, (await RecordAsync(m, m.Cable.Id, 1m)).ErrorCode);
        Assert.Empty(await ctx.Db.InstallationMaterialUsages.AsNoTracking().ToListAsync());
    }

    // ================================================================== D. registration idempotency

    [Fact]
    public async Task The_same_idempotency_key_replays_an_equivalent_registration_without_creating_assets()
    {
        await using var m = await StartedAsync(registerEquipment: false);
        var key = Guid.NewGuid().ToString();
        AssetInput[] entries = [Lot(m.Panel, "PANEL", 12, "Roof"), Serialised(m.Inverter, "INVERTER", "IDEM-INV-01")];

        var first = await m.Installs.RegisterAssetsAsync(m.Tech, m.ProjectId, entries, None, key);
        Assert.True(first.Succeeded, first.Message);
        var revision = first.Value!.Revision;

        // The response was lost; the client retries the same request (here typed with other case / spacing: equivalent once normalised).
        AssetInput[] retyped = [Lot(m.Panel, "panel", 12, " Roof ") with { Manufacturer = $" {m.Panel.Brand.ToLowerInvariant()} " }, Serialised(m.Inverter, "INVERTER", "idem-inv-01")];
        var replay = await m.Installs.RegisterAssetsAsync(m.Tech, m.ProjectId, retyped, None, key);
        Assert.True(replay.Succeeded, replay.Message);
        Assert.Equal(revision, replay.Value!.Revision);                                            // nothing was written
        Assert.Equal(2, replay.Value.Assets.Count);
        Assert.Equal(2, await m.Ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == m.ProjectId));
        Assert.Single(await m.Ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == m.ProjectId && e.EventType == InstallationEventTypes.AssetsRegistered).ToListAsync());
        var stored = await m.Ctx.Db.InstallationRequestKeys.AsNoTracking().SingleAsync();
        Assert.Equal((m.Tech, m.ProjectId, InstallationRequestOperations.RegisterAssets, key, revision), (stored.ActorUserId, stored.ProjectId, stored.Operation, stored.Key, stored.ResultRevision));

        // The same key for a different request is a conflict; nothing is added.
        var different = await m.Installs.RegisterAssetsAsync(m.Tech, m.ProjectId, [Lot(m.Panel, "PANEL", 3)], None, key);
        Assert.Equal(InstallationErrorCodes.IdempotencyKeyReused, different.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(different.ErrorCode!));
        Assert.Equal(2, await m.Ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == m.ProjectId));

        // A replay still answers after the report froze the assets (the original registration did succeed). Owner serial rule 2026-12-08: the lot is
        // replaced by the 12 panels' serials before the report (12 serialised panels + the inverter).
        await SerialiseLotsAsync(m.Ctx, m.ProjectId, m.Tech);
        Assert.True((await m.Installs.ReportCompletionAsync(m.Tech, m.ProjectId, "Done", null, None)).Succeeded);
        var late = await m.Installs.RegisterAssetsAsync(m.Tech, m.ProjectId, entries, None, key);
        Assert.True(late.Succeeded, late.Message);
        Assert.Equal(InstallationStatuses.PendingCustomerAcceptance, late.Value!.Status);
        Assert.Equal(13, await m.Ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == m.ProjectId));
    }

    [Fact]
    public async Task Different_keys_and_requests_without_a_key_keep_registering_legitimate_identical_lots()
    {
        await using var m = await StartedAsync(registerEquipment: false);
        // 5 + 5 + 1 + 1 = the 12 contracted panels (the authorized quantity, owner rule 2026-12-08), in identical legitimate lots.
        Assert.True((await m.Installs.RegisterAssetsAsync(m.Tech, m.ProjectId, [Lot(m.Panel, "PANEL", 5)], None, "key-roof-a-0001")).Succeeded);
        Assert.True((await m.Installs.RegisterAssetsAsync(m.Tech, m.ProjectId, [Lot(m.Panel, "PANEL", 5)], None, "key-roof-b-0002")).Succeeded);
        Assert.True((await m.Installs.RegisterAssetsAsync(m.Tech, m.ProjectId, [Serialised(m.Inverter, "INVERTER", "NOKEY-INV")], None)).Succeeded);
        Assert.True((await m.Installs.RegisterAssetsAsync(m.Tech, m.ProjectId, [Lot(m.Panel, "PANEL", 1)], None)).Succeeded);
        Assert.True((await m.Installs.RegisterAssetsAsync(m.Tech, m.ProjectId, [Lot(m.Panel, "PANEL", 1)], None)).Succeeded);   // no key: unchanged behaviour
        Assert.Equal(12, await m.Ctx.Db.InstalledAssets.Where(a => a.ProjectId == m.ProjectId && a.AssetType == "PANEL").SumAsync(a => a.Quantity));
        Assert.Equal(2, await m.Ctx.Db.InstallationRequestKeys.CountAsync());
    }

    [Fact]
    public async Task A_failed_or_rolled_back_registration_leaves_its_key_free_and_keys_are_scoped_to_the_technician_and_project()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        var (paid, project, tech, other) = await ScheduledAsync(ctx);
        var (panel, inverter) = await ContractedAsync(ctx, project.ContractId);
        const string key = "retry-after-failure-01";

        // Before the start the state machine refuses: rolled back, the key is not stored.
        Assert.Equal(InstallationErrorCodes.InvalidState, (await ctx.Installations().RegisterAssetsAsync(tech, project.ProjectId, [Lot(panel, "PANEL", 12)], None, key)).ErrorCode);
        await StartAsync(ctx, project.ProjectId, tech);
        // A duplicate serial fails the whole batch: nothing stored, the key stays free.
        Assert.True((await ctx.Installations().RegisterAssetsAsync(tech, project.ProjectId, [Serialised(inverter, "INVERTER", "TAKEN-SERIAL")], None)).Succeeded);
        Assert.Equal(InstallationErrorCodes.DuplicateSerial,
            (await ctx.Installations().RegisterAssetsAsync(tech, project.ProjectId, [Lot(panel, "PANEL", 12), Serialised(inverter, "INVERTER", "TAKEN-SERIAL")], None, key)).ErrorCode);
        Assert.Empty(await ctx.Db.InstallationRequestKeys.AsNoTracking().ToListAsync());
        var retried = await ctx.Installations().RegisterAssetsAsync(tech, project.ProjectId, [Lot(panel, "PANEL", 12)], None, key);
        Assert.True(retried.Succeeded, retried.Message);
        Assert.Equal(12, await ctx.Db.InstalledAssets.Where(a => a.ProjectId == project.ProjectId && a.AssetType == "PANEL").SumAsync(a => a.Quantity));

        // Invalid key formats are refused before anything else.
        foreach (var bad in new[] { "", "short", "has space here", "emoji-🙂-key", new string('k', InstallationLimits.MaxIdempotencyKeyLength + 1) })
        {
            var r = await ctx.Installations().RegisterAssetsAsync(tech, project.ProjectId, [Lot(panel, "PANEL", 1)], None, bad);
            Assert.Equal(InstallationErrorCodes.IdempotencyKeyInvalid, r.ErrorCode);
            Assert.Equal(400, OperationResultControllerBase.StatusFor(r.ErrorCode!));
        }
        // Another technician cannot use (or probe) the project at all.
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await ctx.Installations().RegisterAssetsAsync(other, project.ProjectId, [Lot(panel, "PANEL", 12)], None, key)).ErrorCode);
        await ctx.DisposeAsync();
    }

    // ================================================================== E2E: fixed-price contract with materials from the quotation cart

    [Theory]
    [InlineData("35", "5")]
    [InlineData("25.5", "-4.5")]
    public async Task E2E_a_contract_with_cable_from_the_technician_cart_records_actual_use_and_keeps_the_30_70_amounts(string actualText, string differenceText)
    {
        var actual = decimal.Parse(actualText, System.Globalization.CultureInfo.InvariantCulture);
        var difference = decimal.Parse(differenceText, System.Globalization.CultureInfo.InvariantCulture);
        var ctx = InstallationWorkflowTestContext.Create();
        await using var _ = ctx;
        ctx.Clock.Now = SchedulingTestContext.DefaultNow.ToUniversalTime();
        var cart = await SimplifiedFlowFixture.DraftAsync(ctx);
        var cable = await InstallationAssetCorrectionTests.ProductAsync(ctx, "CABLE", "Cadivi", unit: "m", warranty: null);
        var view = cart.Quotation;
        foreach (var (product, quantity) in new[] { (cart.Catalog.Panel.Id, 2m), (cart.Catalog.Inverter.Id, 1m), (cart.Catalog.Labor.Id, 1m), (cart.Catalog.Transport.Id, 1m), (cable.Id, 30m) })
        {
            var added = await ctx.Quotations().AddCartLineAsync(cart.TechnicianId, view.QuotationId, view.Revision, product, quantity, None);
            Assert.True(added.Succeeded, added.Message);
            view = added.Value!;
        }
        var issued = await ctx.Quotations().IssueCartAsync(cart.TechnicianId, view.QuotationId, view.Revision, None);
        Assert.True(issued.Succeeded, issued.Message + " " + JsonSerializer.Serialize(issued.Details));
        await ctx.EnsureInstallationWarrantyOptionAsync();
        var manager = await ctx.Scheduling.SeedStaffAsync("Manager", SmartSolar.Modules.Identity.Constants.RoleCodes.Manager);
        var agreed = await ctx.QuotationsWithPaymentPlan().RecordOnSiteDecisionAsync(cart.TechnicianId, view.QuotationId,
            new OnSiteDecisionInput(OnSiteDecisions.Agreed, issued.Value!.Revision, "Agreed with 30 m of cable"), None);
        Assert.True(agreed.Succeeded, agreed.Message);
        var flow = new PaymentPlanFlow.Agreed(cart with { Quotation = agreed.Value! }, manager, agreed.Value!.ContractId!.Value);

        await PaymentPlanFlow.SignedAsync(ctx, flow);   // Business V4: both signatures before the deposit
        await PaymentPlanFlow.PayCashAsync(ctx, flow, 1);
        Assert.True((await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None)).Succeeded);
        var projectId = (await ctx.Schedules().GetForCustomerAsync(flow.CustomerId, flow.ContractId, None)).Value!.First().ProjectId!.Value;
        await SatisfyPrerequisitesAsync(ctx, projectId, manager.Id);
        Assert.True((await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.SafeSite)).Succeeded);
        await AddCompletionEvidenceAsync(ctx, projectId, flow.TechnicianId);
        var contractBefore = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        var installmentsBefore = await ctx.Db.ContractInstallments.AsNoTracking().Where(i => i.ContractId == flow.ContractId).OrderBy(i => i.Sequence).Select(i => i.Amount).ToListAsync();

        // Contracted equipment from the cart: panels/inverter as equipment, cable as material, labor/transport excluded.
        var contracted = (await ctx.Installations().GetContractedEquipmentForTechnicianAsync(flow.TechnicianId, projectId, None)).Value!;
        Assert.Equal(ProductTrackingKinds.Material, Item(contracted, cable).TrackingKind);
        Assert.Equal(2, contracted.ExcludedLines.Count(e => e.Reason == ExcludedLineReasons.Service));
        var registered = await ctx.Installations().RegisterAssetsAsync(flow.TechnicianId, projectId,
            [new AssetInput("PANEL", cart.Catalog.Panel.Id, "Jinko", "Tiger Neo", null, "ROOF", null, 2), new AssetInput("INVERTER", cart.Catalog.Inverter.Id, "Huawei", "SUN2000", "E2E-MAT-INV", null, null)],
            None, Guid.NewGuid().ToString());
        Assert.True(registered.Succeeded, registered.Message);
        Assert.Equal(EquipmentComparisonStatuses.Matches, registered.Value!.Equipment!.Status);
        var recorded = await ctx.Installations().RecordMaterialAsync(flow.TechnicianId, projectId, new MaterialUsageInput(registered.Value.Revision, cable.Id, actual, null), None);
        Assert.True(recorded.Succeeded, recorded.Message);
        Assert.Equal(((decimal?)actual, (decimal?)difference), (Item(recorded.Value!, cable).ActualQuantity, Item(recorded.Value!, cable).QuantityDifference));
        Assert.Equal(EquipmentComparisonStatuses.Matches, recorded.Value!.Comparison.Status);

        await CompleteWithSerialsAsync(ctx, projectId, flow.TechnicianId, flow.Manager.Id, "Installed.");   // owner serial rule 2026-12-08
        await PaymentPlanFlow.AcceptAsync(ctx, flow, projectId);
        await PaymentPlanFlow.PayCashAsync(ctx, flow, 2);
        ctx.Db.ChangeTracker.Clear();

        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        var installments = await ctx.Db.ContractInstallments.AsNoTracking().Where(i => i.ContractId == flow.ContractId).OrderBy(i => i.Sequence).ToListAsync();
        Assert.Equal((ContractStatuses.Paid, contractBefore.TotalAmount), (contract.Status, contract.TotalAmount));   // fixed price: no repricing
        Assert.Equal(installmentsBefore, installments.Select(i => i.Amount).ToList());
        Assert.Equal(contract.TotalAmount, installments.Sum(i => i.Amount));                                           // deposit + balance = total
        Assert.All(installments, i => Assert.Equal(i.Amount, i.PaidAmount));
        Assert.Empty(await ctx.Db.RefundRecords.AsNoTracking().ToListAsync());
    }
}
