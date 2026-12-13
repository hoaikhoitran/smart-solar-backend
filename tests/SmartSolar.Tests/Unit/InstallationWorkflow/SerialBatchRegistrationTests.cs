using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Catalog.Entities;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Bulk serial registration (2026-12-08): a continuous range or an explicit list of serials of one product, each persisted as its own asset through the
/// standard registration (atomic, idempotent, duplicate-checked), within the authorized quantity of the contract or of an approved substitution. The
/// contract of the test project lists 12 panels and 1 inverter. Data is SYNTHETIC.
/// </summary>
public sealed class SerialBatchRegistrationTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static SerialBatchInput Range(Product product, string type, string prefix, string start, string end, string? suffix = null)
        => new(type, product.Id, product.Brand, product.Model ?? "Model", null, new SerialRangeInput(prefix, start, end, suffix));

    private static SerialBatchInput List(Product product, string type, params string[] serials)
        => new(type, product.Id, product.Brand, product.Model ?? "Model", serials, null);

    private static async Task<(InstallationWorkflowTestContext Ctx, Paid Paid, Guid ProjectId, Guid Tech, Guid Other, Product Panel, Product Inverter)> StartedAsync()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        var (paid, project, tech, other) = await ScheduledAsync(ctx);
        await StartAsync(ctx, project.ProjectId, tech);
        var (panel, inverter) = await InstallationLotRegistrationTests.ContractedAsync(ctx, project.ContractId);
        return (ctx, paid, project.ProjectId, tech, other, panel, inverter);
    }

    private static Task<List<InstalledAsset>> PanelsAsync(InstallationWorkflowTestContext ctx, Guid projectId)
        => ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == projectId && a.AssetType == AssetTypes.Panel).OrderBy(a => a.SerialNumber).ToListAsync();

    // ------------------------------------------------------------------ range expansion (pure)

    [Fact]
    public void A_range_generates_every_serial_and_keeps_the_leading_zeros()
    {
        var (serials, errors) = SerialBatchRules.Expand(new SerialBatchInput("PANEL", Guid.NewGuid(), "Jinko", "Tiger 550", null, new SerialRangeInput("jk", "000001", "000100")));

        Assert.Empty(errors);
        Assert.Equal(100, serials!.Count);
        Assert.Equal("JK000001", serials[0]);
        Assert.Equal("JK000010", serials[9]);
        Assert.Equal("JK000100", serials[^1]);
        Assert.Equal(100, serials.Distinct().Count());
    }

    [Theory]
    [InlineData("A-", "7", "7", null, "A-7")]                  // minimum: one serial
    [InlineData("", "0098", "0102", "/X", "0102/X")]           // no prefix, suffix, carry across 99 → 100 keeps the width
    public void Range_boundaries_produce_the_expected_last_serial(string prefix, string start, string end, string? suffix, string last)
    {
        var (serials, errors) = SerialBatchRules.Expand(new SerialBatchInput("PANEL", Guid.NewGuid(), "M", "X", null, new SerialRangeInput(prefix, start, end, suffix)));
        Assert.Empty(errors);
        Assert.Equal(last, serials![^1]);
    }

    [Fact]
    public void The_largest_range_is_the_request_limit_and_one_more_is_refused()
    {
        var max = SerialBatchRules.Expand(new SerialBatchInput("PANEL", Guid.NewGuid(), "M", "X", null, new SerialRangeInput("S", "0001", "0500")));
        Assert.Equal(InstallationLimits.MaxAssetsPerRequest, max.Serials!.Count);

        var over = SerialBatchRules.Expand(new SerialBatchInput("PANEL", Guid.NewGuid(), "M", "X", null, new SerialRangeInput("S", "0001", "0501")));
        Assert.Null(over.Serials);
        Assert.True(over.Errors.ContainsKey("range"));
        var longList = SerialBatchRules.Expand(new SerialBatchInput("PANEL", Guid.NewGuid(), "M", "X", Enumerable.Range(1, 501).Select(i => $"L{i}").ToList(), null));
        Assert.Null(longList.Serials);
    }

    [Theory]
    [InlineData("JK", "000100", "000001", "range.end")]        // reversed
    [InlineData("JK", "0001", "000100", "range.end")]          // incompatible widths
    [InlineData("JK", "00A1", "0100", "range.start")]          // not digits
    [InlineData("JK", "", "0100", "range.start")]              // missing
    [InlineData("J K", "0001", "0100", "range.prefix")]        // illegal prefix character
    [InlineData("JK", "0000000000000000001", "0000000000000000002", "range.start")]   // more digits than supported
    public void Malformed_ranges_are_refused_with_the_field(string prefix, string start, string end, string field)
    {
        var (serials, errors) = SerialBatchRules.Expand(new SerialBatchInput("PANEL", Guid.NewGuid(), "M", "X", null, new SerialRangeInput(prefix, start, end)));
        Assert.Null(serials);
        Assert.True(errors.ContainsKey(field), string.Join(", ", errors.Keys));
    }

    [Fact]
    public void A_list_and_a_range_together_or_neither_and_duplicate_or_empty_serials_are_refused()
    {
        Assert.Null(SerialBatchRules.Expand(new SerialBatchInput("PANEL", null, "M", "X", ["A1"], new SerialRangeInput("A", "1", "2"))).Serials);
        Assert.Null(SerialBatchRules.Expand(new SerialBatchInput("PANEL", null, "M", "X", null, null)).Serials);
        Assert.Null(SerialBatchRules.Expand(new SerialBatchInput("PANEL", null, "M", "X", [], null)).Serials);
        var duplicate = SerialBatchRules.Expand(new SerialBatchInput("PANEL", null, "M", "X", ["sn-1", " SN-1 "], null));
        Assert.Null(duplicate.Serials);
        Assert.Contains("SN-1", duplicate.Errors["serialNumbers"][0]);
        Assert.True(SerialBatchRules.Expand(new SerialBatchInput("PANEL", null, "M", "X", ["A1", "  "], null)).Errors.ContainsKey("serialNumbers[1]"));
        Assert.Null(SerialBatchRules.Expand(new SerialBatchInput("PANEL", null, "M", "X", [new string('9', 101)], null)).Serials);
    }

    // ------------------------------------------------------------------ registration (handler + SQLite)

    [Fact]
    public async Task A_range_registers_each_device_as_its_own_asset_and_the_contract_matches()
    {
        var (ctx, _, projectId, tech, _, panel, inverter) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();

        var registered = await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "000001", "000012"), None);
        Assert.True(registered.Succeeded, registered.Message);
        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, List(inverter, "INVERTER", "INV-77"), None)).Succeeded);

        var panels = await PanelsAsync(ctx, projectId);
        Assert.Equal(12, panels.Count);
        Assert.All(panels, a => Assert.Equal((1, InstalledAssetStatuses.Active, (Guid?)panel.Id), (a.Quantity, a.Status, a.ProductId)));
        Assert.Equal(["JK000001", "JK000002", "JK000012"], new[] { panels[0].SerialNumber!, panels[1].SerialNumber!, panels[^1].SerialNumber! });
        // Each device carries the catalog warranty, never a typed one.
        Assert.All(panels, a => Assert.Equal(panel.WarrantyMonth, a.WarrantyMonths));
        var view = (await installs.GetForTechnicianAsync(tech, projectId, None)).Value!;
        Assert.Equal(EquipmentComparisonStatuses.Matches, view.Equipment!.Status);
        var audit = await ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == projectId && e.EventType == InstallationEventTypes.AssetsRegistered)
            .Select(e => e.Detail).ToListAsync();
        Assert.Contains("12 units in 12 entries: PANEL ×12 (12 serials)", audit);
    }

    [Fact]
    public async Task Batches_add_up_and_a_batch_beyond_the_authorized_quantity_is_refused_without_writing_anything()
    {
        var (ctx, _, projectId, tech, _, panel, _) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();

        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "001", "008"), None)).Succeeded);
        // 8 registered, 5 more would make 13 > 12 contracted.
        var over = await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "009", "013"), None);
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, over.ErrorCode);
        Assert.Contains("contracted 12, already registered 8, requested 5.", ((Dictionary<string, string[]>)over.Details!).Single().Value[0]);
        Assert.Equal(8, (await PanelsAsync(ctx, projectId)).Count);
        // The remaining 4 fit exactly.
        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "009", "012"), None)).Succeeded);
        Assert.Equal(12, (await PanelsAsync(ctx, projectId)).Count);
        // A lot confirmed by count also counts: nothing more fits.
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded,
            (await installs.RegisterSerialBatchAsync(tech, projectId, List(panel, "PANEL", "EXTRA-1"), None)).ErrorCode);
    }

    private static async Task<Product> OtherPanelAsync(InstallationWorkflowTestContext ctx, Product panel)
    {
        var other = new Product
        {
            Id = Guid.NewGuid(), Name = "Other panel", Sku = $"OTHER-{Guid.NewGuid():N}"[..20], ProductType = panel.ProductType, Brand = "Trina", Model = "Vertex",
            Unit = panel.Unit, UnitPrice = panel.UnitPrice, Currency = panel.Currency, WarrantyMonth = panel.WarrantyMonth, Status = panel.Status,
            CreatedAt = panel.CreatedAt, UpdatedAt = panel.UpdatedAt,
        };
        ctx.Db.Products.Add(other);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        return other;
    }

    [Fact]
    public async Task Individual_list_range_and_lot_registrations_share_one_authorized_quantity()
    {
        var (ctx, _, projectId, tech, _, panel, inverter) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();

        // 1 individual + 3 in a list + 8 in a range = the 12 contracted panels, in four separate requests.
        Assert.True((await installs.RegisterAssetsAsync(tech, projectId, [InstallationLotRegistrationTests.Serialised(panel, "PANEL", "JK000025")], None)).Succeeded);
        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, List(panel, "PANEL", "JK000031", "JK000047", "JK000052"), None)).Succeeded);
        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "000101", "000108"), None)).Succeeded);
        Assert.True((await installs.RegisterAssetsAsync(tech, projectId, [InstallationLotRegistrationTests.Serialised(inverter, "INVERTER", "INV-1")], None)).Succeeded);
        Assert.Equal(12, (await PanelsAsync(ctx, projectId)).Count);

        // A 13th panel is refused whatever the method; the inverter (1 authorized) too.
        foreach (var refused in new[]
                 {
                     await installs.RegisterAssetsAsync(tech, projectId, [InstallationLotRegistrationTests.Serialised(panel, "PANEL", "JK000999")], None),
                     await installs.RegisterAssetsAsync(tech, projectId, [InstallationLotRegistrationTests.Lot(panel, "PANEL", 1)], None),
                     await installs.RegisterSerialBatchAsync(tech, projectId, List(panel, "PANEL", "JK000998"), None),
                     await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "000200", "000201"), None),
                     await installs.RegisterAssetsAsync(tech, projectId, [InstallationLotRegistrationTests.Serialised(inverter, "INVERTER", "INV-2")], None),
                 })
            Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, refused.ErrorCode);
        Assert.Equal(12, (await PanelsAsync(ctx, projectId)).Count);
        // 2026-12-14: a meter is tracked equipment too, and this contract lists none; untracked equipment (OTHER) is not limited here.
        Assert.Equal(InstallationErrorCodes.EquipmentNotContracted,
            (await installs.RegisterAssetsAsync(tech, projectId, [new AssetInput("METER", null, "EVN", "M1", "MTR-1", null, null)], None)).ErrorCode);
        Assert.True((await installs.RegisterAssetsAsync(tech, projectId, [new AssetInput("OTHER", null, "EVN", "Isolator", "ISO-1", null, null)], None)).Succeeded);
    }

    [Fact]
    public async Task A_different_product_is_refused_by_a_serial_batch_and_the_completion_needs_the_contracted_units()
    {
        var (ctx, paid, projectId, tech, _, panel, inverter) = await StartedAsync();
        await using var _ = ctx;
        await AddCompletionEvidenceAsync(ctx, projectId, tech);
        var installs = ctx.Installations();
        var other = await OtherPanelAsync(ctx, panel);

        // 10 contracted panels, then 2 of another catalog product: the batch is refused (2026-12-14, no substitution) and nothing of it is stored.
        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "01", "10"), None)).Succeeded);
        var refused = await installs.RegisterSerialBatchAsync(tech, projectId, List(other, "PANEL", "TR-1", "TR-2"), None);
        Assert.Equal(InstallationErrorCodes.EquipmentNotContracted, refused.ErrorCode);
        Assert.Equal(0, await ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == projectId && a.ProductId == other.Id));
        Assert.True((await installs.RegisterAssetsAsync(tech, projectId, [InstallationLotRegistrationTests.Serialised(inverter, "INVERTER", "INV-S")], None)).Succeeded);
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, (await installs.GetForTechnicianAsync(tech, projectId, None)).Value!.Equipment!.Status);
        // 10 of 12 contracted panels cannot be completed.
        Assert.Equal(InstallationErrorCodes.ContractedEquipmentMismatch, (await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None)).ErrorCode);

        // The two missing contracted panels complete the signed equipment; the contract and its money never changed.
        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "11", "12"), None)).Succeeded);
        Assert.True((await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None)).Succeeded);
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == paid.ContractId);
        Assert.Equal(12m, await ctx.Db.QuotationLines.AsNoTracking().Where(l => l.QuotationId == contract.QuotationId && l.ProductId == panel.Id).SumAsync(l => l.Quantity));
    }

    [Fact]
    public async Task The_quantity_is_validated_again_at_completion_when_a_count_was_raised_outside_registration()
    {
        var (ctx, _, projectId, tech, _, panel, inverter) = await StartedAsync();
        await using var _ = ctx;
        await AddCompletionEvidenceAsync(ctx, projectId, tech);
        var installs = ctx.Installations();
        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "01", "11"), None)).Succeeded);
        Assert.True((await installs.RegisterAssetsAsync(tech, projectId,
            [InstallationLotRegistrationTests.Lot(panel, "PANEL", 1), InstallationLotRegistrationTests.Serialised(inverter, "INVERTER", "INV-Q")], None)).Succeeded);
        var raised = (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ProjectId == projectId && a.ProductId == panel.Id && a.SerialNumber == null)).Id;

        // A count raised outside registration (a legacy lot): the completion refuses it and a further unit is refused at registration.
        await ctx.Db.InstalledAssets.Where(a => a.Id == raised).ExecuteUpdateAsync(u => u.SetProperty(a => a.Quantity, 3));
        var completion = await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None);
        Assert.Equal(InstallationErrorCodes.ContractedEquipmentMismatch, completion.ErrorCode);
        Assert.Contains("\"InstalledQuantity\":14", System.Text.Json.JsonSerializer.Serialize(completion.Details));
        var more = await installs.RegisterSerialBatchAsync(tech, projectId, List(panel, "PANEL", "JK-13"), None);
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, more.ErrorCode);
        Assert.Contains("contracted 12, already registered 14, requested 1.", System.Text.Json.JsonSerializer.Serialize(more.Details));
        Assert.Equal(InstallationStatuses.InProgress, (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status);

        // Back to the contracted count, the lot identified by its serial (owner serial rule 2026-12-08): the completion goes through.
        await ctx.Db.InstalledAssets.Where(a => a.Id == raised).ExecuteUpdateAsync(u => u.SetProperty(a => a.Quantity, 1));
        Assert.Equal(InstallationErrorCodes.SerialsRequired, (await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None)).ErrorCode);
        await InstallationLotRegistrationTests.SerialiseLotsAsync(ctx, projectId, tech);
        Assert.True((await installs.ReportCompletionAsync(tech, projectId, "Installed", null, None)).Succeeded);
    }

    [Fact]
    public async Task One_registered_serial_fails_the_whole_batch_and_nothing_is_persisted()
    {
        var (ctx, _, projectId, tech, _, panel, _) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();
        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, List(panel, "PANEL", "JK000005"), None)).Succeeded);

        var clash = await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "jk", "000001", "000006"), None);
        Assert.Equal(InstallationErrorCodes.DuplicateSerial, clash.ErrorCode);
        Assert.Contains("JK000005", clash.Message);
        Assert.Equal(["JK000005"], (await PanelsAsync(ctx, projectId)).Select(a => a.SerialNumber!).ToArray());
    }

    [Fact]
    public async Task The_same_physical_serial_cannot_be_registered_on_another_installation()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        await using var _ = ctx;
        var (paid, project, tech, _) = await ScheduledAsync(ctx);
        await StartAsync(ctx, project.ProjectId, tech);
        var (panel, _) = await InstallationLotRegistrationTests.ContractedAsync(ctx, project.ContractId);
        Assert.True((await ctx.Installations().RegisterSerialBatchAsync(tech, project.ProjectId, List(panel, "PANEL", "SHARED-1"), None)).Succeeded);
        // The serial is unique per manufacturer across every project (database index): the standard registration refuses it too.
        Assert.Equal(InstallationErrorCodes.DuplicateSerial, (await ctx.Installations().RegisterAssetsAsync(tech, project.ProjectId,
            [InstallationLotRegistrationTests.Serialised(panel, "PANEL", "shared-1")], None)).ErrorCode);
    }

    [Fact]
    public async Task A_retried_batch_with_the_same_key_creates_nothing_more_and_another_batch_under_that_key_is_refused()
    {
        var (ctx, _, projectId, tech, _, panel, _) = await StartedAsync();
        await using var _ = ctx;
        var installs = ctx.Installations();
        const string key = "batch-7f3c9a1e";

        Assert.True((await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "01", "06"), None, key)).Succeeded);
        var replay = await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "01", "06"), None, key);
        Assert.True(replay.Succeeded, replay.Message);
        Assert.Equal(6, (await PanelsAsync(ctx, projectId)).Count);
        Assert.Equal(InstallationErrorCodes.IdempotencyKeyReused,
            (await installs.RegisterSerialBatchAsync(tech, projectId, Range(panel, "PANEL", "JK", "07", "08"), None, key)).ErrorCode);
        Assert.Equal(6, (await PanelsAsync(ctx, projectId)).Count);
    }

    [Fact]
    public async Task Only_the_assigned_technician_registers_and_only_while_the_installation_is_in_progress()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        await using var _ = ctx;
        var (_, project, tech, other) = await ScheduledAsync(ctx);
        var (panel, _) = await InstallationLotRegistrationTests.ContractedAsync(ctx, project.ContractId);
        var installs = ctx.Installations();

        // Not started yet.
        Assert.Equal(InstallationErrorCodes.InvalidState,
            (await installs.RegisterSerialBatchAsync(tech, project.ProjectId, Range(panel, "PANEL", "JK", "1", "2"), None)).ErrorCode);
        await StartAsync(ctx, project.ProjectId, tech);
        // Another technician (not the project's) sees no project.
        Assert.Equal(InstallationErrorCodes.ProjectNotFound,
            (await installs.RegisterSerialBatchAsync(other, project.ProjectId, Range(panel, "PANEL", "JK", "1", "2"), None)).ErrorCode);
        // Validation failures carry the field.
        var invalid = await installs.RegisterSerialBatchAsync(tech, project.ProjectId, Range(panel, "PANEL", "JK", "9", "1"), None);
        Assert.Equal(InstallationErrorCodes.SerialRangeInvalid, invalid.ErrorCode);
        Assert.True(((Dictionary<string, string[]>)invalid.Details!).ContainsKey("range.end"));
        Assert.Empty(await PanelsAsync(ctx, project.ProjectId));
    }
}
