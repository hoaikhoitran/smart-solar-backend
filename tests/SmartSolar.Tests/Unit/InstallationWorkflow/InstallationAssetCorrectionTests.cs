using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Api.Controllers;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Catalog.Constants;
using SmartSolar.Modules.Catalog.Entities;
using SmartSolar.Modules.Catalog.Enums;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Quotations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationLotRegistrationTests;
using static SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Installation equipment management (2026-11-30): the contracted equipment read from the signed quotation version, and the responsible technician's
/// correction and removal of installation assets registered by mistake — validation, state freeze, project revision, the signed-equipment rule (2026-12-14: no
/// substitution; a historical approval is history only and is superseded when the compared sets change), audit, and the
/// contract / payment / package invariants. Handler level on the production handlers (SQLite); the PostgreSQL races are in
/// <c>PostgresInstallationAssetCorrectionTests</c>, the HTTP contract in <c>InstallationAssetEndpointsTests</c>. Data is SYNTHETIC.
/// </summary>
public sealed class InstallationAssetCorrectionTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Why = "Typed the wrong count on site";

    private sealed record Started(InstallationWorkflowTestContext Ctx, Paid Paid, Guid ProjectId, Guid Tech, Guid Other, Product Panel, Product Inverter) : IAsyncDisposable
    {
        public InstallationHandlers Installs => Ctx.Installations();
        public ValueTask DisposeAsync() => Ctx.DisposeAsync();
    }

    /// <summary>A legacy PAID contract (12 panels + 1 inverter) whose project is IN_PROGRESS with one evidence photo and no asset yet.</summary>
    private static async Task<Started> StartedAsync(InstallationWorkflowTestContext? on = null)
    {
        var ctx = on ?? InstallationWorkflowTestContext.Create();
        var (paid, project, tech, other) = await ScheduledAsync(ctx);
        await StartAsync(ctx, project.ProjectId, tech);
        await AddCompletionEvidenceAsync(ctx, project.ProjectId, tech);
        var (panel, inverter) = await ContractedAsync(ctx, project.ContractId);
        return new Started(ctx, paid, project.ProjectId, tech, other, panel, inverter);
    }

    private static async Task<int> RevisionAsync(InstallationWorkflowTestContext ctx, Guid projectId)
        => (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Revision;

    private static async Task<OperationResult<InstallationTechnicianView>> CorrectAsync(Started s, Guid assetId, AssetInput input, string? reason = Why, int? revision = null,
        Guid? technician = null)
        => await s.Installs.UpdateAssetAsync(technician ?? s.Tech, s.ProjectId, assetId,
            new AssetCorrectionInput(revision ?? await RevisionAsync(s.Ctx, s.ProjectId), input, reason), None);

    private static async Task<OperationResult<InstallationTechnicianView>> RemoveAsync(Started s, Guid assetId, string? reason = "Registered twice by mistake",
        int? revision = null, Guid? technician = null)
        => await s.Installs.RemoveAssetAsync(technician ?? s.Tech, s.ProjectId, assetId, revision ?? await RevisionAsync(s.Ctx, s.ProjectId), reason, None);

    private static async Task<InstallationTechnicianView> RegisterAsync(Started s, params AssetInput[] assets)
    {
        var registered = await s.Installs.RegisterAssetsAsync(s.Tech, s.ProjectId, assets, None);
        Assert.True(registered.Succeeded, registered.Message + " " + JsonSerializer.Serialize(registered.Details));
        return registered.Value!;
    }

    /// <summary>
    /// Registrations beyond the authorized quantity made before the owner's quantity rule (2026-12-08), which the API now refuses: stored directly, the way such
    /// legacy rows exist in a database, so the corrections that fix them stay tested. The registration API's refusal of the same entries is asserted first.
    /// </summary>
    internal static Task<InstallationTechnicianView> LegacyOverRegisteredAsync(InstallationWorkflowTestContext ctx, Guid projectId, Guid technician,
        params AssetInput[] assets)
        => LegacyRegisteredAsync(ctx, projectId, technician, InstallationErrorCodes.AssetQuantityExceeded, "the 2026-12-08 quantity rule", assets);

    /// <summary>
    /// Registrations of a product the signed contract does not list, made before the signed-equipment rule (2026-12-14), which the API now refuses with
    /// <see cref="InstallationErrorCodes.EquipmentNotContracted"/>: stored directly (the refusal is asserted first), so the corrections that repair them stay tested.
    /// </summary>
    internal static Task<InstallationTechnicianView> LegacyUncontractedAsync(InstallationWorkflowTestContext ctx, Guid projectId, Guid technician,
        params AssetInput[] assets)
        => LegacyRegisteredAsync(ctx, projectId, technician, InstallationErrorCodes.EquipmentNotContracted, "the 2026-12-14 signed-equipment rule", assets);

    private static async Task<InstallationTechnicianView> LegacyRegisteredAsync(InstallationWorkflowTestContext ctx, Guid projectId, Guid technician,
        string refusedToday, string rule, AssetInput[] assets)
    {
        Assert.Equal(refusedToday, (await ctx.Installations().RegisterAssetsAsync(technician, projectId, assets, None)).ErrorCode);
        var products = await ctx.Db.Products.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.WarrantyMonth);
        foreach (var a in assets)
        {
            var months = a.ProductId is { } id ? products[id] : null;
            ctx.Db.InstalledAssets.Add(new InstalledAsset
            {
                Id = Guid.NewGuid(), ProjectId = projectId, AssetType = a.AssetType.Trim().ToUpperInvariant(), ProductId = a.ProductId,
                Manufacturer = a.Manufacturer.Trim().ToUpperInvariant(), Model = a.Model.Trim(), SerialNumber = a.IsLot ? null : a.SerialNumber!.Trim().ToUpperInvariant(),
                Quantity = a.Units, PositionCode = a.PositionCode, RegisteredByUserId = technician, RegisteredAt = ctx.Clock.GetUtcNow(),
                WarrantyMonths = months, WarrantySource = months is null ? null : EquipmentWarrantySources.CatalogProduct,
            });
        }
        // The legacy registration was audited like any registration.
        ctx.Db.InstallationEvents.Add(new InstallationEvent
        {
            Id = Guid.NewGuid(), ProjectId = projectId, EventType = InstallationEventTypes.AssetsRegistered, ActorUserId = technician,
            Detail = $"{assets.Sum(a => a.Units)} units in {assets.Length} entries (registered before {rule})", CreatedAt = ctx.Clock.GetUtcNow(),
        });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        return (await ctx.Installations().GetForTechnicianAsync(technician, projectId, None)).Value!;
    }

    private static Guid PanelLot(InstallationTechnicianView view, int quantity) => view.Assets.Single(a => a.AssetType == "PANEL" && a.Quantity == quantity && a.SerialNumber is null).AssetId;

    internal static async Task<Product> ProductAsync(InstallationWorkflowTestContext ctx, string type, string brand, string unit = "pcs", int? warranty = 60, bool deleted = false)
    {
        var now = ctx.Clock.GetUtcNow();
        var product = new Product
        {
            Id = Guid.NewGuid(), Sku = $"T-{Guid.NewGuid():N}"[..20], ProductType = type, Name = $"{brand} {type.ToLowerInvariant()}", Brand = brand, Model = $"{brand}-X",
            Unit = unit, UnitPrice = 1_000m, Currency = "VND", WarrantyMonth = warranty, Status = ProductStatus.Active, CreatedAt = now, UpdatedAt = now,
            DeletedAt = deleted ? now : null,
        };
        ctx.Db.Products.Add(product);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        return product;
    }

    private static readonly JsonSerializerOptions SnapshotJson = new() { ReferenceHandler = ReferenceHandler.IgnoreCycles };

    /// <summary>Every money row of the contract, serialised: contract, installments, payment attempts, unapplied money.</summary>
    internal static async Task<string> MoneySnapshotAsync(InstallationWorkflowTestContext ctx, Guid contractId)
    {
        ctx.Db.ChangeTracker.Clear();
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        var installments = await ctx.Db.ContractInstallments.AsNoTracking().Where(i => i.ContractId == contractId).OrderBy(i => i.Sequence).ToListAsync();
        var attempts = (await ctx.Db.PaymentAttempts.AsNoTracking().ToListAsync()).OrderBy(a => a.Id).ToList();
        var unapplied = (await ctx.Db.UnappliedPayments.AsNoTracking().ToListAsync()).OrderBy(r => r.Id).ToList();
        return JsonSerializer.Serialize(new { contract, installments, attempts, unapplied }, SnapshotJson);
    }

    // ================================================================== A. contracted equipment

    [Fact]
    public async Task Contracted_equipment_comes_from_the_signed_quotation_version_keeps_matched_rows_and_never_registers_anything()
    {
        await using var s = await StartedAsync();
        var ctx = s.Ctx;
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == s.Paid.ContractId);
        var signed = await ctx.Db.Quotations.AsNoTracking().SingleAsync(q => q.Id == contract.QuotationId);

        // A newer DRAFT version of the same request with other quantities must be ignored: the contract names its version.
        var newer = await ctx.Db.Quotations.AsNoTracking().SingleAsync(q => q.Id == contract.QuotationId);
        newer.Id = Guid.NewGuid();
        newer.Version = signed.Version + 1;
        newer.PreviousQuotationId = signed.Id;
        newer.Status = SmartSolar.Modules.Quotations.QuotationStatuses.Draft;
        newer.DocumentFileId = null;
        ctx.Db.Quotations.Add(newer);
        ctx.Db.QuotationLines.Add(new QuotationLine
        {
            Id = Guid.NewGuid(), QuotationId = newer.Id, LineNumber = 1, ProductId = s.Panel.Id, Name = "Panel", Unit = "pcs", Quantity = 40m, UnitPrice = 1m, LineTotal = 40m,
        });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        var before = await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Tech, s.ProjectId, None);
        Assert.True(before.Succeeded, before.Message);
        Assert.Equal((contract.QuotationId, signed.Version, signed.QuoteNumber, contract.ContractNumber),
            (before.Value!.QuotationId, before.Value.QuotationVersion, before.Value.QuoteNumber, before.Value.ContractNumber));
        Assert.True(before.Value.CanModifyAssets);
        Assert.Null(before.Value.ModifyBlockedReason);
        var panelRow = Assert.Single(before.Value.Items, i => i.ProductId == s.Panel.Id);
        Assert.Equal((12m, 0, 12m, 0m, "PANEL", true, true), (panelRow.ContractedQuantity, panelRow.InstalledQuantity, panelRow.RemainingQuantity, panelRow.ExcessQuantity,
            panelRow.AssetType, panelRow.Registrable, panelRow.ApprovalRelevant));
        Assert.Equal(s.Panel.WarrantyMonth, panelRow.WarrantyMonths);
        Assert.Equal(0, await ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == s.ProjectId));   // loading never creates an installed asset

        // 10 panels by count + the inverter: the panel shows 2 remaining, the inverter stays listed as matched.
        await RegisterAsync(s, Lot(s.Panel, "PANEL", 10), Serialised(s.Inverter, "INVERTER", "CE-INV-01"));
        var view = (await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Tech, s.ProjectId, None)).Value!;
        var panel = Assert.Single(view.Items, i => i.ProductId == s.Panel.Id);
        var inverter = Assert.Single(view.Items, i => i.ProductId == s.Inverter.Id);
        Assert.Equal((10, 2m, 0m), (panel.InstalledQuantity, panel.RemainingQuantity, panel.ExcessQuantity));
        Assert.Equal((1m, 1, 0m, 0m), (inverter.ContractedQuantity, inverter.InstalledQuantity, inverter.RemainingQuantity, inverter.ExcessQuantity));
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, view.Comparison.Status);
        Assert.Empty(view.Uncontracted);
        Assert.Equal(await RevisionAsync(ctx, s.ProjectId), view.Revision);

        // Others: another technician and the customer see nothing (404 without disclosure).
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Other, s.ProjectId, None)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Paid.CustomerId, s.ProjectId, None)).ErrorCode);
    }

    [Fact]
    public async Task Physical_materials_keep_decimal_quantities_services_and_free_text_lines_are_excluded_and_deleted_products_stay_visible()
    {
        await using var s = await StartedAsync();
        var ctx = s.Ctx;
        var quotationId = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == s.Paid.ContractId)).QuotationId;
        var battery = await ProductAsync(ctx, "BATTERY", "BYD", warranty: 120);
        var cable = await ProductAsync(ctx, "CABLE", "Cadivi", unit: "m", warranty: null);
        var mounting = await ProductAsync(ctx, "MOUNTING", "Rail", deleted: true);
        var labor = await ProductAsync(ctx, "INSTALLATION_LABOR", "Crew", unit: "JOB", warranty: null);
        var line = 100;
        QuotationLine Line(Guid? productId, string name, string unit, decimal quantity) => new()
        {
            Id = Guid.NewGuid(), QuotationId = quotationId, LineNumber = line++, ProductId = productId, Name = name, Unit = unit, Quantity = quantity, UnitPrice = 1m, LineTotal = quantity,
        };
        ctx.Db.QuotationLines.AddRange(Line(battery.Id, "Battery 5 kWh", "pcs", 2m), Line(cable.Id, "DC cable 6 mm²", "m", 25.5m), Line(mounting.Id, "Rail set", "set", 4m),
            Line(labor.Id, "Installation labor", "JOB", 1m), Line(null, "Site cleaning (free text)", "lot", 1m));
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        // 2026-12-14: batteries are signed equipment too — 3 batteries for 2 contracted are refused; exactly the contracted panels, inverter and batteries register.
        var tooMany = await s.Installs.RegisterAssetsAsync(s.Tech, s.ProjectId, [new AssetInput("BATTERY", battery.Id, "BYD", "BYD-X", null, null, null, 3)], None);
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, tooMany.ErrorCode);
        Assert.Contains("Battery 5 kWh: contracted 2, already registered 0, requested 3.", JsonSerializer.Serialize(tooMany.Details));
        await RegisterAsync(s, Lot(s.Panel, "PANEL", 12), Serialised(s.Inverter, "INVERTER", "CE-INV-02"),
            new AssetInput("BATTERY", battery.Id, "BYD", "BYD-X", null, null, null, 2));
        var view = (await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Tech, s.ProjectId, None)).Value!;

        var b = Assert.Single(view.Items, i => i.ProductId == battery.Id);
        Assert.Equal(("BATTERY", 2m, 2, 0m, 0m, 120, true, true), (b.AssetType, b.ContractedQuantity, b.InstalledQuantity, b.RemainingQuantity, b.ExcessQuantity, b.WarrantyMonths,
            b.Registrable, b.ApprovalRelevant));
        var c = Assert.Single(view.Items, i => i.ProductId == cable.Id);
        // Cable and mounting are MATERIAL types: their actual use is recorded as consumption (decimal), not as installed assets; unrecorded = null.
        Assert.Equal((25.5m, "m", 25.5m, ProductTrackingKinds.Material, false, ContractedEquipmentLimitations.RecordedAsMaterial, (decimal?)null, (decimal?)null),
            (c.ContractedQuantity, c.Unit, c.RemainingQuantity, c.TrackingKind, c.Registrable, c.RegistrationLimitation, c.ActualQuantity, c.QuantityDifference));
        var m = Assert.Single(view.Items, i => i.ProductId == mounting.Id);
        Assert.Equal((false, false, ProductTrackingKinds.Material, 4m, (int?)null),
            (m.InCatalog, m.Registrable, m.TrackingKind, m.ContractedQuantity, m.WarrantyMonths));
        Assert.Equal((ProductTrackingKinds.Equipment, (decimal?)2m, (decimal?)0m), (b.TrackingKind, b.ActualQuantity, b.QuantityDifference));
        Assert.DoesNotContain(view.Items, i => i.ProductId == labor.Id);
        Assert.Equal(new[] { ExcludedLineReasons.Service, ExcludedLineReasons.NoCatalogProduct },
            view.ExcludedLines.Where(e => e.LineNumber >= 100).OrderBy(e => e.LineNumber).Select(e => e.Reason));
        // The panel/inverter comparison view is not widened to batteries or materials (they are checked by the signed-equipment rule): still a match.
        Assert.Equal(EquipmentComparisonStatuses.Matches, view.Comparison.Status);
        Assert.Equal(EquipmentComparisonStatuses.Matches, (await s.Installs.GetForTechnicianAsync(s.Tech, s.ProjectId, None)).Value!.Equipment!.Status);
    }

    // ================================================================== C. correction

    [Fact]
    public async Task Correcting_15_registered_panels_to_12_leaves_one_12_unit_lot_matches_the_contract_and_audits_old_and_new_values()
    {
        await using var s = await StartedAsync();
        var registered = await LegacyOverRegisteredAsync(s.Ctx, s.ProjectId, s.Tech, Lot(s.Panel, "PANEL", 15, "Roof A"), Serialised(s.Inverter, "INVERTER", "FIX-INV-01"));
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, registered.Equipment!.Status);
        Assert.Equal(3m, (await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Tech, s.ProjectId, None)).Value!.Items.Single(i => i.ProductId == s.Panel.Id).ExcessQuantity);
        var lotId = PanelLot(registered, 15);
        var revision = await RevisionAsync(s.Ctx, s.ProjectId);
        var money = await MoneySnapshotAsync(s.Ctx, s.Paid.ContractId);

        var corrected = await CorrectAsync(s, lotId, Lot(s.Panel, "PANEL", 12, "Roof A"), "Counted 15 instead of 12");

        Assert.True(corrected.Succeeded, corrected.Message);
        Assert.Equal(EquipmentComparisonStatuses.Matches, corrected.Value!.Equipment!.Status);
        Assert.Equal(revision + 1, corrected.Value.Revision);
        var lot = Assert.Single(corrected.Value.Assets, a => a.AssetType == "PANEL");
        Assert.Equal((lotId, 12), (lot.AssetId, lot.Quantity));                     // the same row, not an extra 12-unit row
        Assert.Equal(2, await s.Ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == s.ProjectId));
        var audit = Assert.Single(await s.Ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == s.ProjectId && e.EventType == InstallationEventTypes.AssetCorrected).ToListAsync());
        Assert.Equal(s.Tech, audit.ActorUserId);
        Assert.Contains($"asset {lotId}", audit.Detail);
        Assert.Contains($"rev {revision}→{revision + 1}", audit.Detail);
        Assert.Contains("quantity: 15 → 12", audit.Detail);
        Assert.Contains("reason: Counted 15 instead of 12", audit.Detail);
        Assert.DoesNotContain("positionCode", audit.Detail);                              // unchanged fields are not listed
        // The correction alone resolves the difference (no approval exists); the completion proceeds; no money row changed.
        Assert.False(await s.Ctx.Db.EquipmentSubstitutions.AnyAsync(x => x.ProjectId == s.ProjectId));
        Assert.Equal(money, await MoneySnapshotAsync(s.Ctx, s.Paid.ContractId));
        await CompleteWithSerialsAsync(s.Ctx, s.ProjectId, s.Tech, s.Paid.ManagerId, "12 panels and the inverter installed.");   // owner serial rule 2026-12-08
    }

    [Fact]
    public async Task Correcting_the_product_identity_takes_the_new_products_catalog_warranty_and_resolves_a_wrong_product_entry()
    {
        await using var s = await StartedAsync();
        var otherPanel = await ProductAsync(s.Ctx, "SOLAR_PANEL", "Longi", warranty: 144);
        var registered = await LegacyUncontractedAsync(s.Ctx, s.ProjectId, s.Tech, Lot(otherPanel, "PANEL", 12), Serialised(s.Inverter, "INVERTER", "PID-INV-01"));
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, registered.Equipment!.Status);
        Assert.Equal(144, registered.Assets.Single(a => a.AssetType == "PANEL").WarrantyMonths);

        var corrected = await CorrectAsync(s, PanelLot(registered, 12), Lot(s.Panel, "PANEL", 12), "Selected the wrong panel model");

        Assert.True(corrected.Succeeded, corrected.Message);
        Assert.Equal(EquipmentComparisonStatuses.Matches, corrected.Value!.Equipment!.Status);
        var stored = await s.Ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.ProjectId == s.ProjectId && a.AssetType == "PANEL");
        Assert.Equal((s.Panel.Id, s.Panel.WarrantyMonth, s.Panel.WarrantyMonth is null ? null : EquipmentWarrantySources.CatalogProduct, s.Panel.Brand.ToUpperInvariant()),
            (stored.ProductId, stored.WarrantyMonths, stored.WarrantySource, stored.Manufacturer));
        var audit = (await s.Ctx.Db.InstallationEvents.AsNoTracking().SingleAsync(e => e.ProjectId == s.ProjectId && e.EventType == InstallationEventTypes.AssetCorrected)).Detail!;
        Assert.Contains($"productId: {otherPanel.Id} → {s.Panel.Id}", audit);
        Assert.Contains("warrantyMonths: 144 → ", audit);
    }

    [Fact]
    public async Task Serial_numbers_keep_their_uniqueness_without_a_false_duplicate_on_the_same_asset()
    {
        await using var s = await StartedAsync();
        var registered = await RegisterAsync(s, Lot(s.Panel, "PANEL", 10), Serialised(s.Panel, "PANEL", "SER-A"), Serialised(s.Panel, "PANEL", "SER-B"),
            Serialised(s.Inverter, "INVERTER", "SER-INV"));
        var a = registered.Assets.Single(x => x.SerialNumber == "SER-A").AssetId;

        var samePosition = await CorrectAsync(s, a, Serialised(s.Panel, "PANEL", "ser-a") with { PositionCode = "R1-C4" }, "Position noted wrongly");
        Assert.True(samePosition.Succeeded, samePosition.Message);                           // its own serial (any case) is not a duplicate
        Assert.Equal("R1-C4", samePosition.Value!.Assets.Single(x => x.AssetId == a).PositionCode);

        var taken = await CorrectAsync(s, a, Serialised(s.Panel, "PANEL", "SER-B"), "Swapped labels");
        Assert.Equal(InstallationErrorCodes.DuplicateSerial, taken.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(taken.ErrorCode!));
        Assert.Equal("SER-A", (await s.Ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(x => x.Id == a)).SerialNumber);

        // A serialised row can become a lot and back (no serial invented); the comparison counts units.
        var asLot = await CorrectAsync(s, a, Lot(s.Panel, "PANEL", 1), "No serial label on this panel");
        Assert.True(asLot.Succeeded, asLot.Message);
        Assert.Null(asLot.Value!.Assets.Single(x => x.AssetId == a).SerialNumber);
        Assert.Equal(EquipmentComparisonStatuses.Matches, asLot.Value.Equipment!.Status);
    }

    [Fact]
    public async Task Invalid_corrections_are_refused_with_the_registration_codes_and_nothing_changes()
    {
        await using var s = await StartedAsync();
        var registered = await RegisterAsync(s, Lot(s.Panel, "PANEL", 12), Serialised(s.Inverter, "INVERTER", "VAL-INV"));
        var lot = PanelLot(registered, 12);
        var revision = await RevisionAsync(s.Ctx, s.ProjectId);
        static string Keys<T>(OperationResult<T> r) => string.Join(",", JsonSerializer.Deserialize<Dictionary<string, string[]>>(JsonSerializer.Serialize(r.Details))!.Keys);

        var zero = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 0));
        var negative = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", -3));
        var tooMany = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", InstallationLimits.MaxLotQuantity + 1));
        foreach (var invalid in new[] { zero, negative, tooMany })
        {
            Assert.Equal(InstallationErrorCodes.AssetQuantityInvalid, invalid.ErrorCode);
            Assert.Equal(400, OperationResultControllerBase.StatusFor(invalid.ErrorCode!));
            Assert.Equal("quantity", Keys(invalid));
        }
        var wrongKind = await CorrectAsync(s, lot, Lot(s.Inverter, "PANEL", 12));
        Assert.Equal(InstallationErrorCodes.AssetProductInvalid, wrongKind.ErrorCode);
        Assert.Equal("productId", Keys(wrongKind));
        var unknown = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 12) with { ProductId = Guid.NewGuid() });
        Assert.Equal(InstallationErrorCodes.AssetProductInvalid, unknown.ErrorCode);
        var typedWarranty = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 11) with { WarrantyMonths = (s.Panel.WarrantyMonth ?? 0) + 1 });
        Assert.Equal(InstallationErrorCodes.AssetProductInvalid, typedWarranty.ErrorCode);
        Assert.Equal("warrantyMonths", Keys(typedWarranty));
        var badType = await CorrectAsync(s, lot, Lot(s.Panel, "SPACESHIP", 12));
        Assert.Equal(CommonErrorCodes.ValidationFailed, badType.ErrorCode);
        var noRevision = await s.Installs.UpdateAssetAsync(s.Tech, s.ProjectId, lot, new AssetCorrectionInput(null, Lot(s.Panel, "PANEL", 11), Why), None);
        Assert.Equal((CommonErrorCodes.ValidationFailed, "revision"), (noRevision.ErrorCode, Keys(noRevision)));
        Assert.Equal(InstallationErrorCodes.ReasonRequired, (await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 11), reason: "  ")).ErrorCode);
        var longReason = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 11), reason: new string('x', InstallationLimits.MaxCorrectionReasonLength + 1));
        Assert.Equal((CommonErrorCodes.ValidationFailed, "reason"), (longReason.ErrorCode, Keys(longReason)));
        // A valid catalog panel the signed contract does not list: refused (no substitution, 2026-12-14).
        var uncontracted = await CorrectAsync(s, lot, Lot(await ProductAsync(s.Ctx, "SOLAR_PANEL", "Longi"), "PANEL", 12));
        Assert.Equal((InstallationErrorCodes.EquipmentNotContracted, "productId"), (uncontracted.ErrorCode, Keys(uncontracted)));
        Assert.Equal(409, OperationResultControllerBase.StatusFor(uncontracted.ErrorCode!));
        var unchanged = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 12));
        Assert.Equal(InstallationErrorCodes.AssetUnchanged, unchanged.ErrorCode);
        Assert.Equal(409, OperationResultControllerBase.StatusFor(unchanged.ErrorCode!));

        // A stale revision is a conflict naming the current one; an unknown asset id is 404.
        var stale = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 11), revision: revision - 1);
        Assert.Equal(InstallationErrorCodes.StaleRevision, stale.ErrorCode);
        Assert.Contains($"\"currentRevision\":{revision}", JsonSerializer.Serialize(stale.Details));
        var missing = await CorrectAsync(s, Guid.NewGuid(), Lot(s.Panel, "PANEL", 11));
        Assert.Equal(InstallationErrorCodes.AssetNotFound, missing.ErrorCode);
        Assert.Equal(404, OperationResultControllerBase.StatusFor(missing.ErrorCode!));

        Assert.Equal(revision, await RevisionAsync(s.Ctx, s.ProjectId));
        Assert.Equal(12, (await s.Ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot)).Quantity);
        Assert.Empty(await s.Ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == s.ProjectId
            && (e.EventType == InstallationEventTypes.AssetCorrected || e.EventType == InstallationEventTypes.AssetRemoved)).ToListAsync());
    }

    [Fact]
    public async Task Only_the_accepted_responsible_technician_corrects_and_only_assets_of_the_same_project()
    {
        // Two projects in one database, each with its own technician: both scheduled first, then started.
        var ctx = InstallationWorkflowTestContext.Create();
        var (paid, project, tech, other) = await ScheduledAsync(ctx);
        ctx.Clock.Now = SchedulingTestContext.DefaultNow.ToUniversalTime();   // the second survey is booked on the fixture day as well
        var (_, project2, tech2, _) = await ScheduledAsync(ctx);
        await StartAsync(ctx, project.ProjectId, tech);
        await StartAsync(ctx, project2.ProjectId, tech2);
        var (panel, inverter) = await ContractedAsync(ctx, project.ContractId);
        await using var s = new Started(ctx, paid, project.ProjectId, tech, other, panel, inverter);
        var registered = await RegisterAsync(s, Lot(s.Panel, "PANEL", 12), Serialised(s.Inverter, "INVERTER", "AUTH-INV-1"));
        var lot = PanelLot(registered, 12);
        var (panel2, _) = await ContractedAsync(ctx, project2.ContractId);
        var foreign = (await ctx.Installations().RegisterAssetsAsync(tech2, project2.ProjectId, [Lot(panel2, "PANEL", 12)], None)).Value!.Assets.Single().AssetId;

        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 11), technician: s.Other)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 11), technician: s.Paid.CustomerId)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 11), technician: s.Paid.ManagerId)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await RemoveAsync(s, lot, technician: tech2)).ErrorCode);
        // The project's own technician cannot reach another project's asset through this project (no disclosure: 404).
        Assert.Equal(InstallationErrorCodes.AssetNotFound, (await CorrectAsync(s, foreign, Lot(panel2, "PANEL", 1))).ErrorCode);
        Assert.Equal(InstallationErrorCodes.AssetNotFound, (await RemoveAsync(s, foreign)).ErrorCode);
        Assert.Equal(12, (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == foreign)).Quantity);
        Assert.Equal(12, (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot)).Quantity);
    }

    [Fact]
    public async Task After_sales_lineage_and_non_active_rows_are_protected_from_installation_corrections()
    {
        await using var s = await StartedAsync();
        var registered = await RegisterAsync(s, Lot(s.Panel, "PANEL", 11), Serialised(s.Panel, "PANEL", "PROT-OLD"), Serialised(s.Inverter, "INVERTER", "PROT-INV"));
        var old = registered.Assets.Single(a => a.SerialNumber == "PROT-OLD").AssetId;
        var lot = PanelLot(registered, 11);
        // Synthetic after-sales shapes: a replacement row naming the old one, and a REPLACED row.
        var replacement = new InstalledAsset
        {
            Id = Guid.NewGuid(), ProjectId = s.ProjectId, AssetType = "PANEL", ProductId = s.Panel.Id, Manufacturer = "JINKO", Model = "R", SerialNumber = "PROT-NEW", Quantity = 1,
            RegisteredByUserId = s.Tech, RegisteredAt = s.Ctx.Clock.GetUtcNow(), ReplacesAssetId = old, Status = InstalledAssetStatuses.PendingAcceptance,
        };
        s.Ctx.Db.InstalledAssets.Add(replacement);
        await s.Ctx.Db.SaveChangesAsync();
        await s.Ctx.Db.InstalledAssets.Where(a => a.Id == lot).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, InstalledAssetStatuses.Replaced));
        s.Ctx.Db.ChangeTracker.Clear();

        foreach (var id in new[] { old, replacement.Id, lot })
        {
            Assert.Equal(InstallationErrorCodes.AssetProtected, (await CorrectAsync(s, id, Serialised(s.Panel, "PANEL", $"P-{id:N}"[..12]))).ErrorCode);
            Assert.Equal(InstallationErrorCodes.AssetProtected, (await RemoveAsync(s, id)).ErrorCode);
        }
        Assert.Equal(409, OperationResultControllerBase.StatusFor(InstallationErrorCodes.AssetProtected));
        Assert.Equal(4, await s.Ctx.Db.InstalledAssets.CountAsync(a => a.ProjectId == s.ProjectId));
    }

    // ================================================================== D. removal

    [Fact]
    public async Task Removing_a_lot_registered_twice_recounts_the_units_keeps_the_before_image_and_a_second_removal_is_refused()
    {
        await using var s = await StartedAsync();
        var registered = await LegacyOverRegisteredAsync(s.Ctx, s.ProjectId, s.Tech, Lot(s.Panel, "PANEL", 12, "Roof A"), Serialised(s.Inverter, "INVERTER", "RM-INV-01"),
            Lot(s.Panel, "PANEL", 3, "Roof B"));
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, registered.Equipment!.Status);
        var extra = PanelLot(registered, 3);
        var revision = await RevisionAsync(s.Ctx, s.ProjectId);

        var removed = await RemoveAsync(s, extra, "Registered the roof B lot twice");

        Assert.True(removed.Succeeded, removed.Message);
        Assert.Equal(EquipmentComparisonStatuses.Matches, removed.Value!.Equipment!.Status);
        Assert.DoesNotContain(removed.Value.Assets, a => a.AssetId == extra);
        Assert.Equal(12, removed.Value.Assets.Where(a => a.AssetType == "PANEL").Sum(a => a.Quantity));
        Assert.Null(await s.Ctx.Db.InstalledAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == extra));
        var audit = Assert.Single(await s.Ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == s.ProjectId && e.EventType == InstallationEventTypes.AssetRemoved).ToListAsync());
        Assert.Equal(s.Tech, audit.ActorUserId);
        foreach (var part in new[] { $"asset {extra}", $"rev {revision}→{revision + 1}", "assetType=PANEL", $"productId={s.Panel.Id}", "quantity=3", "positionCode=Roof B",
                     "serialNumber=∅", $"registeredBy={s.Tech}", "reason: Registered the roof B lot twice" })
            Assert.Contains(part, audit.Detail);
        // The registration event stays: the history shows what was registered, then removed.
        Assert.Single(await s.Ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == s.ProjectId && e.EventType == InstallationEventTypes.AssetsRegistered).ToListAsync());
        var staffEvents = (await s.Installs.GetForManagerAsync(s.ProjectId, None)).Value!.Events.Select(e => e.EventType).ToList();
        Assert.Contains(InstallationEventTypes.AssetRemoved, staffEvents);

        // Again with the old revision: stale; with the current one: the asset no longer exists. Nothing else changes.
        Assert.Equal(InstallationErrorCodes.StaleRevision, (await RemoveAsync(s, extra, revision: revision)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.AssetNotFound, (await RemoveAsync(s, extra)).ErrorCode);
        Assert.Single(await s.Ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == s.ProjectId && e.EventType == InstallationEventTypes.AssetRemoved).ToListAsync());
        await CompleteWithSerialsAsync(s.Ctx, s.ProjectId, s.Tech, s.Paid.ManagerId, "Done.");   // owner serial rule 2026-12-08
    }

    [Fact]
    public async Task A_wrong_serialised_product_is_removed_and_the_correct_one_registered_with_the_history_kept()
    {
        await using var s = await StartedAsync();
        var wrongInverter = await ProductAsync(s.Ctx, "INVERTER", "Sungrow", warranty: 60);
        var registered = await LegacyUncontractedAsync(s.Ctx, s.ProjectId, s.Tech, Lot(s.Panel, "PANEL", 12), Serialised(wrongInverter, "INVERTER", "E2E3-INV"));
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, registered.Equipment!.Status);

        Assert.Equal(InstallationErrorCodes.ReasonRequired, (await RemoveAsync(s, registered.Assets.Single(a => a.AssetType == "INVERTER").AssetId, reason: null)).ErrorCode);
        var noRevision = await s.Installs.RemoveAssetAsync(s.Tech, s.ProjectId, registered.Assets.Single(a => a.AssetType == "INVERTER").AssetId, null, "x", None);
        Assert.Equal(CommonErrorCodes.ValidationFailed, noRevision.ErrorCode);
        var removed = await RemoveAsync(s, registered.Assets.Single(a => a.AssetType == "INVERTER").AssetId, "Scanned the warehouse inverter by mistake");
        Assert.True(removed.Succeeded, removed.Message);
        // The serial is free again (the row is gone; the audit keeps it), so the right device or the same label can be registered.
        var fixedUp = await RegisterAsync(s, Serialised(s.Inverter, "INVERTER", "E2E3-INV"));
        Assert.Equal(EquipmentComparisonStatuses.Matches, fixedUp.Equipment!.Status);
        Assert.Contains("serialNumber=E2E3-INV", (await s.Ctx.Db.InstallationEvents.AsNoTracking()
            .SingleAsync(e => e.ProjectId == s.ProjectId && e.EventType == InstallationEventTypes.AssetRemoved)).Detail);
    }

    // ================================================================== E/F. approval staleness, freeze, rework

    [Fact]
    public async Task A_historical_approval_authorizes_nothing_and_is_superseded_only_when_the_panel_inverter_comparison_changes()
    {
        await using var s = await StartedAsync();
        var registered = await RegisterAsync(s, Lot(s.Panel, "PANEL", 11, "Roof A"), Serialised(s.Inverter, "INVERTER", "APR-INV"));
        var lot = PanelLot(registered, 11);
        var approvalId = (await HistoricalSubstitution.SeedAsync(s.Ctx, s.ProjectId, s.Paid.ManagerId, registered.Equipment!.Fingerprint, "Panel broke in transport")).Id;

        // Same product, type and units (only the position/model text): the fingerprint is the same, the historical record stays as it was. It never
        // authorized the difference: the open installation is still a contract mismatch and the completion is refused.
        var cosmetic = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 11, "Roof A-east") with { Model = "Tiger Neo" }, "Wrong position label");
        Assert.True(cosmetic.Succeeded, cosmetic.Message);
        Assert.Equal((EquipmentComparisonStatuses.Mismatch, "Panel broke in transport"), (cosmetic.Value!.Equipment!.Status, cosmetic.Value.Equipment.ManagerApproval!.Reason));
        Assert.Equal(EquipmentSubstitutionStatuses.InternallyApproved, (await s.Ctx.Db.EquipmentSubstitutions.AsNoTracking().SingleAsync(x => x.Id == approvalId)).Status);
        Assert.DoesNotContain("superseded", (await s.Ctx.Db.InstallationEvents.AsNoTracking().SingleAsync(e => e.EventType == InstallationEventTypes.AssetCorrected)).Detail);
        Assert.Equal(InstallationErrorCodes.ContractedEquipmentMismatch, (await s.Installs.ReportCompletionAsync(s.Tech, s.ProjectId, "Done", null, None)).ErrorCode);

        // 11 → 10 units: the compared sets changed; the historical record is superseded (kept, audited) and the view no longer shows it as current.
        var fewer = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 10, "Roof A-east"), "Counted again: 10");
        Assert.True(fewer.Succeeded, fewer.Message);
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, fewer.Value!.Equipment!.Status);
        Assert.Null(fewer.Value.Equipment.ManagerApproval);
        var stale = await s.Ctx.Db.EquipmentSubstitutions.AsNoTracking().SingleAsync(x => x.Id == approvalId);
        Assert.Equal(EquipmentSubstitutionStatuses.Superseded, stale.Status);
        Assert.NotNull(stale.SupersededAt);
        Assert.Single(await s.Ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.EventType == InstallationEventTypes.AssetCorrected).ToListAsync(),
            e => e.Detail!.Contains($"approval {approvalId} superseded"));
        var history = (await s.Installs.GetForManagerAsync(s.ProjectId, None)).Value!.Equipment!.History!;
        Assert.Equal(EquipmentSubstitutionStatuses.Superseded, Assert.Single(history).Status);

        // Only the contracted quantity lets the completion through: the lot is corrected to 12, then replaced by serials (owner serial rule 2026-12-08).
        Assert.True((await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 12, "Roof A-east"), "The two panels arrived")).Succeeded);
        await CompleteWithSerialsAsync(s.Ctx, s.ProjectId, s.Tech, s.Paid.ManagerId, "Done with 12 panels");
        Assert.Single((await s.Installs.GetForManagerAsync(s.ProjectId, None)).Value!.Equipment!.History!);   // no new approval was ever created
    }

    [Fact]
    public async Task A_legacy_uncontracted_product_cannot_be_kept_by_a_correction_and_the_contract_stays_immutable()
    {
        await using var s = await StartedAsync();
        var productB = await ProductAsync(s.Ctx, "SOLAR_PANEL", "Trina", warranty: 120);
        var registered = await LegacyUncontractedAsync(s.Ctx, s.ProjectId, s.Tech, Lot(productB, "PANEL", 13), Serialised(s.Inverter, "INVERTER", "SUB-INV"));
        var lines = JsonSerializer.Serialize(await s.Ctx.Db.QuotationLines.AsNoTracking().OrderBy(l => l.LineNumber).ToListAsync());
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, registered.Equipment!.Status);
        var differences = registered.Equipment.Differences;
        Assert.Contains(differences, d => d.ProductId == s.Panel.Id && d.ContractedQuantity == 12m && d.InstalledQuantity == 0);
        Assert.Contains(differences, d => d.ProductId == productB.Id && d.ContractedQuantity == 0m && d.InstalledQuantity == 13);
        var view = (await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Tech, s.ProjectId, None)).Value!;
        Assert.Equal(13, Assert.Single(view.Uncontracted).InstalledQuantity);
        Assert.Equal(12m, view.Items.Single(i => i.ProductId == s.Panel.Id).RemainingQuantity);
        Assert.Equal(InstallationErrorCodes.ContractedEquipmentMismatch, (await s.Installs.ReportCompletionAsync(s.Tech, s.ProjectId, "Done", null, None)).ErrorCode);

        // Corrected to 12 of product B: still not the contracted product → refused, nothing changes.
        var lot = PanelLot(registered, 13);
        var keptB = await CorrectAsync(s, lot, Lot(productB, "PANEL", 12), "13 was a typo");
        Assert.Equal(InstallationErrorCodes.EquipmentNotContracted, keptB.ErrorCode);
        Assert.Equal(13, (await s.Ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot)).Quantity);

        // Corrected to the 12 contracted panels: the contract matches and the installation completes; the signed quotation was never changed.
        var corrected = await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 12), "Installed the contracted panels");
        Assert.True(corrected.Succeeded, corrected.Message);
        Assert.Equal(EquipmentComparisonStatuses.Matches, corrected.Value!.Equipment!.Status);
        await CompleteWithSerialsAsync(s.Ctx, s.ProjectId, s.Tech, s.Paid.ManagerId, "Installed the contracted panels");   // owner serial rule 2026-12-08
        Assert.Equal(lines, JsonSerializer.Serialize(await s.Ctx.Db.QuotationLines.AsNoTracking().OrderBy(l => l.LineNumber).ToListAsync()));
        Assert.False(await s.Ctx.Db.EquipmentSubstitutions.AnyAsync(x => x.ProjectId == s.ProjectId));
    }

    [Fact]
    public async Task Completion_freezes_the_assets_rework_reopens_them_with_a_new_round_and_the_handover_locks_them_for_good()
    {
        await using var s = await StartedAsync();
        // Owner serial rule 2026-12-08: the 12 contracted panels are registered with their serials (a lot can no longer be completed).
        Assert.True((await s.Installs.RegisterSerialBatchAsync(s.Tech, s.ProjectId,
            new SerialBatchInput("PANEL", s.Panel.Id, s.Panel.Brand, s.Panel.Model ?? "Model", null, new SerialRangeInput("RW-PNL-", "01", "12")), None)).Succeeded);
        var registered = await RegisterAsync(s, Serialised(s.Inverter, "INVERTER", "RW-INV"));
        var lot = registered.Assets.Where(a => a.AssetType == "PANEL").OrderBy(a => a.SerialNumber).First().AssetId;   // one installed panel
        Assert.True((await s.Installs.ReportCompletionAsync(s.Tech, s.ProjectId, "Round 1", null, None)).Succeeded);

        // Waiting for the acceptance: frozen (409 INVALID_STATE), the contracted view says why.
        Assert.Equal(InstallationErrorCodes.InvalidState, (await CorrectAsync(s, lot, Serialised(s.Panel, "PANEL", "RW-PNL-01") with { PositionCode = "Row 1" })).ErrorCode);
        Assert.Equal(InstallationErrorCodes.InvalidState, (await RemoveAsync(s, lot)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.InvalidState, (await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Tech, s.ProjectId, None)).Value!.ModifyBlockedReason);

        // Returned to rework: the reported assignment's time was released, so a new schedule is needed first, then corrections reopen.
        Assert.True((await InternalAcceptance.ReworkAsync(s.Ctx, s.ProjectId, "Panel RW-PNL-01 is labelled with the wrong row", s.Paid.ManagerId)).Succeeded);
        Assert.Equal(InstallationErrorCodes.ReworkScheduleRequired,
            (await CorrectAsync(s, lot, Serialised(s.Panel, "PANEL", "RW-PNL-01") with { PositionCode = "Row 1" })).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ReworkScheduleRequired,
            (await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Tech, s.ProjectId, None)).Value!.ModifyBlockedReason);
        await ReworkScheduledAsync(s.Ctx, s.ProjectId, s.Tech, s.Paid.ManagerId);
        // Corrections reopen; the equipment still matches the signed contract.
        var corrected = await CorrectAsync(s, lot, Serialised(s.Panel, "PANEL", "RW-PNL-01") with { PositionCode = "Row 1" }, "Position label");
        Assert.True(corrected.Succeeded, corrected.Message);
        Assert.Equal(EquipmentComparisonStatuses.Matches, corrected.Value!.Equipment!.Status);
        Assert.False(await s.Ctx.Db.EquipmentSubstitutions.AnyAsync(x => x.ProjectId == s.ProjectId));

        // The new round needs its own evidence; the earlier round and its decision stay.
        Assert.Equal(InstallationErrorCodes.EvidenceRequired, (await s.Installs.ReportCompletionAsync(s.Tech, s.ProjectId, "Round 2", null, None)).ErrorCode);
        await AddCompletionEvidenceAsync(s.Ctx, s.ProjectId, s.Tech);
        Assert.True((await s.Installs.ReportCompletionAsync(s.Tech, s.ProjectId, "Round 2", null, None)).Succeeded);
        var accepted = await InternalAcceptance.AcceptAsync(s.Ctx, s.ProjectId, s.Paid.ManagerId);
        Assert.True(accepted.Succeeded, accepted.Message);
        Assert.Equal(new[] { AcceptanceDecisions.ReworkRequested, AcceptanceDecisions.Accepted }, accepted.Value!.Acceptances.OrderBy(a => a.Round).Select(a => a.Decision));
        // Handed over: the installation API never changes the inventory again (after-sales replacement is the path). The technician's assignment is
        // COMPLETED, so every technician mutation answers as the existing registration does: 404 (the project stays readable, not writable).
        var money = await MoneySnapshotAsync(s.Ctx, s.Paid.ContractId);
        var before = JsonSerializer.Serialize(await s.Ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == s.ProjectId).OrderBy(a => a.Id).ToListAsync());
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await CorrectAsync(s, lot, Lot(s.Panel, "PANEL", 11))).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await RemoveAsync(s, lot)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await s.Installs.RegisterAssetsAsync(s.Tech, s.ProjectId, [Lot(s.Panel, "PANEL", 1)], None)).ErrorCode);
        var readOnly = (await s.Installs.GetContractedEquipmentForTechnicianAsync(s.Tech, s.ProjectId, None)).Value!;
        Assert.Equal((false, InstallationErrorCodes.InvalidState, InstallationStatuses.Completed), (readOnly.CanModifyAssets, readOnly.ModifyBlockedReason, readOnly.ProjectStatus));
        Assert.Equal(before, JsonSerializer.Serialize(await s.Ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == s.ProjectId).OrderBy(a => a.Id).ToListAsync()));
        Assert.Equal(money, await MoneySnapshotAsync(s.Ctx, s.Paid.ContractId));
        var handover = (await s.Installs.GetHandoverAsync(s.Paid.CustomerId, false, s.ProjectId, None)).Value!;
        Assert.Equal(12, handover.Assets.Where(a => a.AssetType == "PANEL").Sum(a => a.Quantity));
    }

    [Fact]
    public async Task Corrections_are_refused_before_the_start_and_for_a_cancelled_project()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        await using var _ = ctx;
        var (paid, project, tech, _) = await ScheduledAsync(ctx);
        var installs = ctx.Installations();
        var view = (await installs.GetContractedEquipmentForTechnicianAsync(tech, project.ProjectId, None)).Value!;
        Assert.False(view.CanModifyAssets);
        Assert.Equal(InstallationErrorCodes.InvalidState, view.ModifyBlockedReason);
        var revision = await RevisionAsync(ctx, project.ProjectId);
        Assert.Equal(InstallationErrorCodes.InvalidState,
            (await installs.RemoveAssetAsync(tech, project.ProjectId, Guid.NewGuid(), revision, "nothing to remove", None)).ErrorCode);
        Assert.True((await installs.CancelAsync(paid.ManagerId, project.ProjectId, revision, "Customer withdrew", None)).Succeeded);
        // Cancelled: the technician no longer holds the project.
        Assert.Equal(InstallationErrorCodes.ProjectNotFound,
            (await installs.RemoveAssetAsync(tech, project.ProjectId, Guid.NewGuid(), revision + 1, "nothing to remove", None)).ErrorCode);
    }

    [Fact]
    public async Task A_long_audit_detail_continues_in_further_rows_instead_of_being_cut()
    {
        await using var s = await StartedAsync();
        var registered = await RegisterAsync(s, Lot(s.Panel, "PANEL", 12), Serialised(s.Inverter, "INVERTER", "LONG-INV"));
        var inverter = registered.Assets.Single(a => a.AssetType == "INVERTER").AssetId;
        var longText = new string('M', 100);
        var corrected = await CorrectAsync(s, inverter, new AssetInput("INVERTER", s.Inverter.Id, new string('H', 100), longText, new string('S', 100), new string('P', 50), null),
            new string('r', InstallationLimits.MaxCorrectionReasonLength));
        Assert.True(corrected.Succeeded, corrected.Message);
        var rows = await s.Ctx.Db.InstallationEvents.AsNoTracking().Where(e => e.ProjectId == s.ProjectId && e.EventType == InstallationEventTypes.AssetCorrected)
            .ToListAsync();
        Assert.True(rows.Count >= 2);
        Assert.All(rows, r => Assert.True(r.Detail!.Length <= 500));
        var joined = string.Concat(rows.OrderBy(r => r.Detail).Select(r => r.Detail![(r.Detail.IndexOf(']') + 2)..]));
        Assert.Contains(longText, joined.Replace(" ", ""));
        Assert.EndsWith(new string('r', 20), joined);
    }

    // ================================================================== E2E-07. per-panel package on the corrected count

    [Fact]
    public async Task E2E_a_per_panel_package_is_provisioned_on_the_corrected_panel_count_with_no_money_change()
    {
        var (w, flow) = await PerPanelServicePackageTests.AgreedBundleAsync();
        await using var _ = w.After;
        var ctx = w.Ctx;
        await PaymentPlanFlow.SignedAsync(ctx, flow);   // Business V4: both signatures before the deposit
        await PaymentPlanFlow.PayCashAsync(ctx, flow, 1);
        Assert.True((await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None)).Succeeded);
        var projectId = (await ctx.Schedules().GetForCustomerAsync(flow.CustomerId, flow.ContractId, None)).Value!.First().ProjectId!.Value;
        await SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        Assert.True((await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None)).Succeeded);
        await AddCompletionEvidenceAsync(ctx, projectId, flow.TechnicianId);
        var panel = w.Cart.Catalog.Panel.Id;
        var registered = await LegacyOverRegisteredAsync(ctx, projectId, flow.TechnicianId,
            new AssetInput("PANEL", panel, "Jinko", "Tiger Neo", null, "ROOF", null, 13), new AssetInput("INVERTER", w.Cart.Catalog.Inverter.Id, "Huawei", "SUN2000", "PKG-INV-1", null, null));
        Assert.Equal(EquipmentComparisonStatuses.Mismatch, registered.Equipment!.Status);
        var money = await MoneySnapshotAsync(ctx, flow.ContractId);
        var lot = registered.Assets.Single(a => a.AssetType == "PANEL").AssetId;
        var revision = (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Revision;

        var corrected = await ctx.Installations().UpdateAssetAsync(flow.TechnicianId, projectId, lot,
            new AssetCorrectionInput(revision, new AssetInput("PANEL", panel, "Jinko", "Tiger Neo", null, "ROOF", null, 10), "Typed 13 instead of 10"), None);
        Assert.True(corrected.Succeeded, corrected.Message);
        Assert.Equal(EquipmentComparisonStatuses.Matches, corrected.Value!.Equipment!.Status);
        Assert.Equal(money, await MoneySnapshotAsync(ctx, flow.ContractId));                  // no payment, refund or amount changed by the correction

        // Owner serial rule 2026-12-08: the corrected lot of 10 is replaced by the 10 panels' serials before the completion.
        await CompleteWithSerialsAsync(ctx, projectId, flow.TechnicianId, flow.Manager.Id, "10 panels and the inverter.");
        await PaymentPlanFlow.AcceptAsync(ctx, flow, projectId);
        await PaymentPlanFlow.PayCashAsync(ctx, flow, 2);
        ctx.Db.ChangeTracker.Clear();

        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        var installments = await ctx.Db.ContractInstallments.AsNoTracking().Where(i => i.ContractId == flow.ContractId).OrderBy(i => i.Sequence).ToListAsync();
        Assert.Equal((ContractStatuses.Paid, 57_000_000m), (contract.Status, contract.TotalAmount));
        Assert.Equal(contract.TotalAmount, installments.Sum(i => i.Amount));                   // deposit + balance = contract total
        Assert.Equal((17_100_000m, 39_900_000m), (installments[0].PaidAmount!.Value, installments[1].PaidAmount!.Value));
        var commitment = await ctx.Db.ContractServicePackages.AsNoTracking().SingleAsync(c => c.ContractId == flow.ContractId);
        Assert.Equal(ContractServicePackageStatuses.Provisioned, commitment.Status);
        var allocations = await ctx.Db.ServiceCoverageAllocations.AsNoTracking().ToListAsync();
        Assert.Equal((10, 10), (allocations.Count, allocations.Sum(a => a.UnitCount)));          // coverage = the corrected 10 units (one per serial panel), never the 13 typed

        // The covered panels are history of the package now: the handover closed the technician's assignment (404) and their allocations protect them.
        var final = (await ctx.Db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Revision;
        var coveredPanel = allocations[0].InstalledAssetId;
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await ctx.Installations().RemoveAssetAsync(flow.TechnicianId, projectId, coveredPanel, final, "x", None)).ErrorCode);
        Assert.Equal(10, await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == projectId && a.AssetType == "PANEL").SumAsync(a => a.Quantity));
    }

    // ------------------------------------------------------------------ 2026-12-14 unit-test expansion (scenario kind in the name: _N_ / _A_ / _B_)

    [Fact]
    public async Task RemoveAsset_N_the_responsible_technician_removes_a_registered_inverter_with_a_reason_and_the_removal_is_audited()
    {
        await using var s = await StartedAsync();
        var registered = await RegisterAsync(s, Lot(s.Panel, "PANEL", 12), Serialised(s.Inverter, "INVERTER", "RMN-INV-01"));
        var inverter = registered.Assets.Single(a => a.AssetType == "INVERTER").AssetId;
        var revision = await RevisionAsync(s.Ctx, s.ProjectId);

        var removed = await s.Installs.RemoveAssetAsync(s.Tech, s.ProjectId, inverter, revision, "Label scanned from the spare unit", None);

        Assert.True(removed.Succeeded, removed.Message);
        Assert.DoesNotContain(removed.Value!.Assets, a => a.AssetId == inverter);
        Assert.Null(await s.Ctx.Db.InstalledAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == inverter));
        Assert.Equal(revision + 1, await RevisionAsync(s.Ctx, s.ProjectId));
        var audit = Assert.Single(await s.Ctx.Db.InstallationEvents.AsNoTracking()
            .Where(e => e.ProjectId == s.ProjectId && e.EventType == InstallationEventTypes.AssetRemoved).ToListAsync());
        Assert.Equal(s.Tech, audit.ActorUserId);
        Assert.Contains("reason: Label scanned from the spare unit", audit.Detail);
        Assert.Contains("serialNumber=RMN-INV-01", audit.Detail);
    }

    [Fact]
    public async Task UpdateAsset_B_a_correction_reason_of_exactly_the_maximum_length_is_accepted_and_one_more_character_is_refused()
    {
        await using var s = await StartedAsync();
        var registered = await RegisterAsync(s, Lot(s.Panel, "PANEL", 12, "Roof A"), Serialised(s.Inverter, "INVERTER", "UPB-INV-01"));
        var lot = PanelLot(registered, 12);
        var longest = new string('r', InstallationLimits.MaxCorrectionReasonLength - 1) + "E";
        var revision = await RevisionAsync(s.Ctx, s.ProjectId);

        var tooLong = await s.Installs.UpdateAssetAsync(s.Tech, s.ProjectId, lot, new AssetCorrectionInput(revision, Lot(s.Panel, "PANEL", 12, "Roof C"), longest + "x"), None);
        Assert.Equal(CommonErrorCodes.ValidationFailed, tooLong.ErrorCode);
        Assert.Equal(revision, await RevisionAsync(s.Ctx, s.ProjectId));                     // nothing changed

        var corrected = await s.Installs.UpdateAssetAsync(s.Tech, s.ProjectId, lot, new AssetCorrectionInput(revision, Lot(s.Panel, "PANEL", 12, "Roof C"), "  " + longest + "  "), None);

        Assert.True(corrected.Succeeded, corrected.Message);
        Assert.Equal("Roof C", (await s.Ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot)).PositionCode);
        Assert.Equal(revision + 1, await RevisionAsync(s.Ctx, s.ProjectId));
    }

    [Fact]
    public async Task RemoveAsset_B_a_removal_reason_of_exactly_the_maximum_length_is_accepted_and_one_more_character_is_refused()
    {
        await using var s = await StartedAsync();
        var registered = await RegisterAsync(s, Lot(s.Panel, "PANEL", 12), Serialised(s.Inverter, "INVERTER", "RMB-INV-01"));
        var inverter = registered.Assets.Single(a => a.AssetType == "INVERTER").AssetId;
        var revision = await RevisionAsync(s.Ctx, s.ProjectId);
        var longest = new string('m', InstallationLimits.MaxCorrectionReasonLength - 1) + "E";

        var tooLong = await s.Installs.RemoveAssetAsync(s.Tech, s.ProjectId, inverter, revision, longest + "x", None);
        Assert.Equal(CommonErrorCodes.ValidationFailed, tooLong.ErrorCode);
        Assert.NotNull(await s.Ctx.Db.InstalledAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == inverter));
        var removed = await s.Installs.RemoveAssetAsync(s.Tech, s.ProjectId, inverter, revision, longest, None);

        Assert.True(removed.Succeeded, removed.Message);
        Assert.Null(await s.Ctx.Db.InstalledAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == inverter));
        Assert.Equal(revision + 1, await RevisionAsync(s.Ctx, s.ProjectId));
    }
}
