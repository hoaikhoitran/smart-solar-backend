using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Owner rules of 2026-12-08 on equipment after the installation: identifying one device of a count-based lot (quantity kept), automatic replacement
/// handling when an off-site repair fails (no customer decision, no charge), replacements that continue the original warranty, staff serial lookup and the
/// technician's on-site serial check. Handler + SQLite (PostgreSQL concurrency in PostgresOffSiteRepairTests). Data is SYNTHETIC.
/// </summary>
public sealed class EquipmentLifecycleTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<Guid> PhotoAsync(AfterSalesTestContext ctx, Guid uploader) => await ctx.Installation.VerifiedFileAsync(uploader, FilePurposes.ServiceEvidence);

    private static async Task<DeviceIdentificationInput> IdentifyInputAsync(AfterSalesTestContext ctx, Guid technician, Guid lot, string serial)
        => new(lot, serial, await PhotoAsync(ctx, technician), await PhotoAsync(ctx, technician));

    /// <summary>A handed-over installation whose 12 panels are one count-based lot (144-month catalog warranty) and a fault on that lot, inspection started.</summary>
    private static async Task<(HandedOver H, Guid LotId, Guid RequestId, Guid VisitId)> LotVisitAsync(AfterSalesTestContext ctx)
    {
        var (h, lot) = await LotReplacementTests.HandedOverWithLotAsync(ctx);
        var request = await ctx.FaultAsync(h, "One panel of the roof is cracked", lot);
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(3));
        return (h, lot, request.RequestId, visit);
    }

    // ================================================================== identification of a device from a count-based lot

    [Fact]
    public async Task One_device_is_identified_from_a_lot_without_changing_the_quantity_warranty_or_coverage_units()
    {
        await using var ctx = Create();
        var (h, lot, requestId, visit) = await LotVisitAsync(ctx);
        var before = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot);
        // A per-panel term holds the 12 units of the lot.
        var term = await ctx.ActiveTermAsync(h, await ctx.PackageAsync(h.AdminId, ServicePackageKinds.Maintenance));
        ctx.Db.ServiceCoverageAllocations.Add(new ServiceCoverageAllocation
        {
            Id = Guid.NewGuid(), SubscriptionId = term.Id, ContractId = h.ContractId, InstalledAssetId = lot, Kind = ServicePackageKinds.Maintenance, UnitCount = 12,
            CreatedAt = ctx.Clock.GetUtcNow(),
        });
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();

        var identified = await ctx.Pickups().IdentifyDeviceAsync(h.TechnicianId, visit, await IdentifyInputAsync(ctx, h.TechnicianId, lot, " jk000025 "), None);

        Assert.True(identified.Succeeded, identified.Message);
        var device = identified.Value!.Device;
        Assert.Equal(("JK000025", 1, before.Manufacturer, before.Model), (device.SerialNumber, device.Quantity, device.Manufacturer, device.Model));
        Assert.Equal((before.WarrantyMonths, before.WarrantyStartsAt, before.WarrantyEndsAt), (device.WarrantyMonths, device.WarrantyStartsAt, device.WarrantyEndsAt));
        Assert.Equal(11, identified.Value.RemainingLot!.Quantity);
        var panels = await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel).ToListAsync();
        Assert.Equal(12, panels.Sum(a => a.Quantity));                                // 11 unidentified + 1 identified, never a 13th panel
        var stored = panels.Single(a => a.SerialNumber == "JK000025");
        Assert.Equal((before.RegisteredAt, before.ProductId, (Guid?)null), (stored.RegisteredAt, stored.ProductId, stored.ServiceRequestId));
        // The same physical panel keeps its coverage: 11 units on the lot, 1 on the identified panel (nothing gained or lost).
        var allocations = await ctx.Db.ServiceCoverageAllocations.AsNoTracking().Where(a => a.SubscriptionId == term.Id).ToListAsync();
        Assert.Equal((11, 1), (allocations.Single(a => a.InstalledAssetId == lot).UnitCount, allocations.Single(a => a.InstalledAssetId == stored.Id).UnitCount));
        // Evidence and audit.
        Assert.Equal(2, await ctx.Db.ServiceEvidence.CountAsync(e => e.RequestId == requestId && e.Caption!.StartsWith("identified device JK000025")));
        Assert.Single(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectId == lot && e.EventType == "DEVICE_IDENTIFIED_FROM_LOT").ToListAsync());
    }

    [Fact]
    public async Task Every_unit_of_a_lot_can_be_identified_the_last_one_in_place_and_never_beyond_the_lot()
    {
        await using var ctx = Create();
        var (h, lot, _, visit) = await LotVisitAsync(ctx);
        for (var i = 1; i <= 12; i++)
            Assert.True((await ctx.Pickups().IdentifyDeviceAsync(h.TechnicianId, visit, await IdentifyInputAsync(ctx, h.TechnicianId, lot, $"JK-ID-{i:00}"), None)).Succeeded, $"unit {i}");

        var panels = await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel).ToListAsync();
        Assert.Equal((12, 12), (panels.Count, panels.Sum(a => a.Quantity)));
        Assert.Equal("JK-ID-12", panels.Single(a => a.Id == lot).SerialNumber);    // the last unit was identified in place
        // Nothing left to identify: the row now has its serial.
        Assert.Equal(AfterSalesErrorCodes.LotIdentificationInvalid,
            (await ctx.Pickups().IdentifyDeviceAsync(h.TechnicianId, visit, await IdentifyInputAsync(ctx, h.TechnicianId, lot, "JK-ID-13"), None)).ErrorCode);
    }

    [Fact]
    public async Task Identification_refuses_duplicates_missing_evidence_wrong_rows_other_technicians_and_visits_not_started()
    {
        await using var ctx = Create();
        var (h, lot, requestId, visit) = await LotVisitAsync(ctx);
        var pickups = ctx.Pickups();
        Assert.True((await pickups.IdentifyDeviceAsync(h.TechnicianId, visit, await IdentifyInputAsync(ctx, h.TechnicianId, lot, "JK-DUP"), None)).Succeeded);

        Assert.Equal(AfterSalesErrorCodes.DuplicateSerial,
            (await pickups.IdentifyDeviceAsync(h.TechnicianId, visit, await IdentifyInputAsync(ctx, h.TechnicianId, lot, "jk-dup"), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.EvidenceRequired,
            (await pickups.IdentifyDeviceAsync(h.TechnicianId, visit, new DeviceIdentificationInput(lot, "JK-NOPHOTO", await PhotoAsync(ctx, h.TechnicianId), null), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed,
            (await pickups.IdentifyDeviceAsync(h.TechnicianId, visit, await IdentifyInputAsync(ctx, h.TechnicianId, lot, "  "), None)).ErrorCode);
        // A serialised device (the inverter) and an unknown row are not lots of this installation.
        Assert.Equal(AfterSalesErrorCodes.LotIdentificationInvalid,
            (await pickups.IdentifyDeviceAsync(h.TechnicianId, visit, await IdentifyInputAsync(ctx, h.TechnicianId, h.InverterId, "JK-X1"), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.LotIdentificationInvalid,
            (await pickups.IdentifyDeviceAsync(h.TechnicianId, visit, await IdentifyInputAsync(ctx, h.TechnicianId, Guid.NewGuid(), "JK-X2"), None)).ErrorCode);
        // Another technician (own photos) sees no visit.
        var stranger = await ctx.Installation.Scheduling.SeedTechnicianAsync("Stranger", SchedulingTestContext.BinhTan);
        Assert.Equal(AfterSalesErrorCodes.VisitNotFound,
            (await pickups.IdentifyDeviceAsync(stranger.Id, visit, await IdentifyInputAsync(ctx, stranger.Id, lot, "JK-X3"), None)).ErrorCode);
        // Rolled back: only the first identification exists; the lot holds the other 11 units.
        Assert.Equal(11, (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == lot)).Quantity);
        Assert.Equal(2, await ctx.Db.ServiceEvidence.CountAsync(e => e.RequestId == requestId && e.Caption!.StartsWith("identified device")));
    }

    [Fact]
    public async Task A_device_identified_from_a_diagnosed_lot_can_be_picked_up_for_off_site_warranty()
    {
        await using var ctx = Create();
        var (h, lot) = await LotReplacementTests.HandedOverWithLotAsync(ctx);
        var request = await ctx.FaultAsync(h, "Cracked panel", lot);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), new DiagnosedItemInput(lot, "One cracked panel", "Glass crack", null));
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.InstallationWarranty));
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(6));
        var device = (await ctx.Pickups().IdentifyDeviceAsync(h.TechnicianId, visit, await IdentifyInputAsync(ctx, h.TechnicianId, lot, "JK000025"), None)).Value!.Device;

        var created = await ctx.Pickups().CreateAsync(h.TechnicianId, visit, OffSiteRepairTests.Pickup(new PickupItemInput(device.AssetId, items[0], "Cracked glass", "Crack",
            await PhotoAsync(ctx, h.TechnicianId), await PhotoAsync(ctx, h.TechnicianId))), None);

        Assert.True(created.Succeeded, created.Message);
        Assert.Equal(("JK000025", PickupPurposes.Warranty), (created.Value!.Items.Single().OriginalSerialNumber, created.Value.Purpose));
        // The lot itself (no device identity) still cannot be picked up.
        Assert.Equal(AfterSalesErrorCodes.AssetNotSerialised, (await ctx.Pickups().CreateAsync(h.TechnicianId, visit, OffSiteRepairTests.Pickup(new PickupItemInput(lot, items[0],
            "x", "x", await PhotoAsync(ctx, h.TechnicianId), await PhotoAsync(ctx, h.TechnicianId))), None)).ErrorCode);
    }

    // ================================================================== automatic replacement after an unsuccessful repair

    private static async Task<OffSiteOutcomeInput> NotRepairedAsync(AfterSalesTestContext ctx, Guid manager)
        => new("NOT_REPAIRED", null, "Manufacturer test bench: cells dead", await PhotoAsync(ctx, manager), "Retained by the manufacturer under RMA-881");

    [Fact]
    public async Task Not_repaired_waits_for_the_eligible_replacement_device_without_a_customer_step_or_a_charge_and_is_recorded_once()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);
        var item = receipt.Items.Single().PickupItemId;
        ctx.Clock.Now = Later(15).ToUniversalTime();
        var pickups = ctx.Pickups();

        Assert.Equal(AfterSalesErrorCodes.EvidenceRequired,
            (await pickups.RecordOutcomeAsync(o.H.ManagerId, item, new OffSiteOutcomeInput("NOT_REPAIRED", null, null, null, "kept"), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await pickups.RecordOutcomeAsync(o.H.ManagerId, item,
            new OffSiteOutcomeInput("NOT_REPAIRED", null, null, await PhotoAsync(ctx, o.H.ManagerId), " "), None)).ErrorCode);
        Assert.Equal(FileErrorCodes.NotOwned, (await pickups.RecordOutcomeAsync(o.H.ManagerId, item,
            new OffSiteOutcomeInput("NOT_REPAIRED", null, null, await PhotoAsync(ctx, o.H.TechnicianId), "kept"), None)).ErrorCode);

        var started = await pickups.RecordOutcomeAsync(o.H.ManagerId, item, await NotRepairedAsync(ctx, o.H.ManagerId), None);

        Assert.True(started.Succeeded, started.Message);
        var view = started.Value!.Items.Single();
        Assert.Equal((OffSiteRepairOutcomes.NotRepaired, PickupItemStatuses.UnderRepair, ReplacementBlockers.AwaitingReplacementDevice),
            (view.RepairOutcome, view.Status, view.ReplacementBlocker));
        // 2026-12-12: no automatic replacement. The free replacement is re-evaluated on its own terms (eligible here: the previous remedy-scope rule of
        // this installation warranty) and waits for the Manager to record the actual device; nothing is started or charged before that.
        Assert.Null(view.ReplacementRequiredAt);
        Assert.Equal("Retained by the manufacturer under RMA-881", view.OriginalDisposition);
        // 2026-12-14: the entitlement is decided by the backend when the failure is recorded (WARRANTY funding, no Manager approval of it). The customer is
        // informed of the free replacement; nothing to choose, nothing to pay: no quotation, payment, Sales task or decision request.
        Assert.Equal("WARRANTY", (await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync()).ReplacementFunding);
        Assert.Single(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == o.H.CustomerId && n.Type == "FREE_REPLACEMENT_ENTITLED").ToListAsync());
        Assert.Empty(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == o.H.CustomerId && n.Type == "EQUIPMENT_NOT_REPAIRED").ToListAsync());
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync());
        Assert.Equal(0, await ctx.Db.PaymentAttemptItems.CountAsync());
        Assert.Empty(await ctx.Tasks().ListOpenAsync(None));
        // Repeating the decision changes nothing (idempotent).
        Assert.True((await pickups.RecordOutcomeAsync(o.H.ManagerId, item, await NotRepairedAsync(ctx, o.H.ManagerId), None)).Succeeded);
        Assert.Single(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.EventType == "OFF_SITE_REPAIR_FAILED").ToListAsync());
        Assert.Single(await ctx.Db.ServiceEvidence.AsNoTracking().Where(e => e.Caption!.StartsWith("repair failed")).ToListAsync());
        // The broken device is not returned, the outcome cannot be turned into REPAIRED, and its return cannot be booked yet.
        Assert.Equal(AfterSalesErrorCodes.InvalidState,
            (await pickups.RecordOutcomeAsync(o.H.ManagerId, item, new OffSiteOutcomeInput("REPAIRED", null, null), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ReturnNotReady,
            (await pickups.BookReturnAsync(o.H.CustomerId, o.RequestId, new ReturnBookingInput(null, Later(20), null), None)).ErrorCode);

        // The Manager approves the actual replacement device (free: eligible) before it reaches SmartSolar: not ready for return yet, so its return cannot be booked.
        Assert.True((await pickups.ApproveReplacementAsync(o.H.ManagerId, item, new ReplacementApprovalInput("Jinko", "Tiger Neo", "JK-RPL-01", "550 W",
            "Manufacturer swap after failed repair", await PhotoAsync(ctx, o.H.ManagerId), ReadyForReturn: false), None)).Succeeded);
        Assert.Null((await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync()).ReturnReadyAt);
        Assert.Equal(AfterSalesErrorCodes.ReturnNotReady,
            (await pickups.BookReturnAsync(o.H.CustomerId, o.RequestId, new ReturnBookingInput(null, Later(20), null), None)).ErrorCode);
        // The replacement arrives: the Manager marks it ready; the customer is told to book the installation of the REPLACEMENT device, once.
        var readyAt = ctx.Clock.GetUtcNow();
        Assert.True((await pickups.MarkReadyForReturnAsync(o.H.ManagerId, item, None)).Succeeded);
        Assert.Equal(readyAt, (await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync()).ReturnReadyAt);
        var readyNotice = Assert.Single(await ctx.Db.AfterSalesNotifications.AsNoTracking()
            .Where(n => n.RecipientUserId == o.H.CustomerId && n.Type == EquipmentPickupHandlers.ReturnReadyNotification).ToListAsync());
        Assert.Contains("thiết bị thay thế JK-RPL-01 đã sẵn sàng", readyNotice.Message);
        // Marking it again is an idempotent no-op: success, same ready time, no second event or notification.
        ctx.Clock.Now = ctx.Clock.Now.AddMinutes(5);
        Assert.True((await pickups.MarkReadyForReturnAsync(o.H.ManagerId, item, None)).Succeeded);
        Assert.Equal(readyAt, (await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync()).ReturnReadyAt);
        Assert.Single(await ctx.Db.AfterSalesNotifications.AsNoTracking()
            .Where(n => n.RecipientUserId == o.H.CustomerId && n.Type == EquipmentPickupHandlers.ReturnReadyNotification).ToListAsync());
        Assert.Single(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.EventType == "EQUIPMENT_READY_FOR_RETURN").ToListAsync());
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        Assert.Equal(AfterSalesErrorCodes.EquipmentOffSite, (await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "done?",
            [new ItemResultInput(o.ItemIds[0], "done", null)], [], null, None)).ErrorCode);
        Assert.True((await pickups.VerifyReturnAsync(o.H.TechnicianId, visit, item, await OffSiteRepairTests.ReturnAsync(ctx, o, "JK-RPL-01"), None)).Succeeded);
        Assert.True((await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "Replacement installed",
            [new ItemResultInput(o.ItemIds[0], "replaced", null)], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(o.H.CustomerId, o.RequestId, true, null, null, None)).Succeeded);
        var final = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync();
        Assert.Equal((PickupItemStatuses.Replaced, OffSiteRepairOutcomes.ReplacedByManufacturer, "Retained by the manufacturer under RMA-881"),
            (final.Status, final.RepairOutcome, final.OriginalDisposition));
        Assert.Equal("WARRANTY", final.ReplacementFunding);
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync());
    }

    [Fact]
    public async Task A_successful_repair_starts_no_replacement()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);
        ctx.Clock.Now = Later(15).ToUniversalTime();

        var repaired = (await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, receipt.Items.Single().PickupItemId, new OffSiteOutcomeInput("REPAIRED", null, null), None)).Value!;

        var item = repaired.Items.Single();
        Assert.Equal(((DateTimeOffset?)null, (string?)null), (item.ReplacementRequiredAt, item.ReplacementBlocker));
        Assert.Empty(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.EventType == "REPLACEMENT_INITIATED").ToListAsync());
    }

    [Fact]
    public async Task A_failed_chargeable_repair_starts_internal_handling_but_is_never_replaced_or_charged_without_a_defined_funding()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, ItemCoverages.Chargeable);
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);
        var item = receipt.Items.Single().PickupItemId;
        ctx.Clock.Now = Later(15).ToUniversalTime();
        var quotationsBefore = await ctx.Db.ServiceQuotations.CountAsync();

        var started = (await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, item, await NotRepairedAsync(ctx, o.H.ManagerId), None)).Value!;
        // 2026-12-12: a failed chargeable repair is not entitled to a free replacement; a Manager resolves it (chargeable replacement or unrepaired return).
        Assert.Equal(ReplacementBlockers.ResolutionRequired, started.Items.Single().ReplacementBlocker);
        var failed = await ctx.Db.AfterSalesEvents.AsNoTracking().SingleAsync(e => e.EventType == "OFF_SITE_REPAIR_FAILED");
        Assert.Contains($"item coverage {ItemCoverages.Chargeable}", failed.Detail);

        var refused = await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item, new ReplacementApprovalInput("Jinko", "T", "JK-CHG-1", "550 W", "swap",
            await PhotoAsync(ctx, o.H.ManagerId)), None);
        Assert.Equal(SmartSolar.Modules.Warranty.WarrantyErrorCodes.ReplacementNotEligible, refused.ErrorCode);   // never free without eligibility
        Assert.Equal(PickupItemStatuses.UnderRepair, (await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(quotationsBefore, await ctx.Db.ServiceQuotations.CountAsync());        // no new quotation, price or charge invented
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, (await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == o.RequestId)).Status);
    }

    // ================================================================== warranty continuation

    [Fact]
    public async Task Replacements_continue_the_original_warranty_and_repeated_replacements_never_extend_it()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var inverter = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == h.InverterId);
        Assert.NotNull(inverter.WarrantyEndsAt);   // dated at the customer's acceptance

        var current = inverter.Id;
        for (var round = 1; round <= 2; round++)
        {
            var request = await ctx.FaultAsync(h, $"Inverter dead ({round})", current);
            var items = await ctx.InspectedAsync(h, request.RequestId, Later(10 * round), new DiagnosedItemInput(current, "Inverter", "Board failure", "inverter"));
            await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.ManufacturerWarranty));
            var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(10 * round + 3));
            Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, visit, "Inverter replaced", [new ItemResultInput(items[0], "replaced", null)],
                [new ReplacementInput(current, "Huawei", "SUN2000", $"HW-RPL-{round}", "5 kW")], null, None)).Succeeded);
            Assert.True((await ctx.Customer().DecideCompletionAsync(h.CustomerId, request.RequestId, true, null, null, None)).Succeeded);
            var replacement = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.SerialNumber == $"HW-RPL-{round}");
            // Same start and end as the original device, whenever the replacement happens; not a new full period.
            Assert.Equal((inverter.WarrantyMonths, inverter.WarrantySource, inverter.WarrantyStartsAt, inverter.WarrantyEndsAt),
                (replacement.WarrantyMonths, replacement.WarrantySource, replacement.WarrantyStartsAt, replacement.WarrantyEndsAt));
            Assert.Equal((InstalledAssetStatuses.Active, (Guid?)current), (replacement.Status, replacement.ReplacesAssetId));
            current = replacement.Id;
        }
        // The original stays as history with its own serial and dates.
        var original = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == h.InverterId);
        Assert.Equal((inverter.SerialNumber, InstalledAssetStatuses.Replaced, inverter.WarrantyEndsAt), (original.SerialNumber, original.Status, original.WarrantyEndsAt));
    }

    [Fact]
    public async Task The_warranty_starts_at_the_customers_acceptance_not_at_registration_or_payment_and_unknown_stays_unknown()
    {
        await using var ctx = Create();
        var installation = ctx.Installation;
        var (paid, project, tech, _) = await SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.ScheduledAsync(installation);
        await SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.StartAsync(installation, project.ProjectId, tech);
        await SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.AddCompletionEvidenceAsync(installation, project.ProjectId, tech);
        Assert.True((await SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.RegisterPanelAndInverterAsync(installation, project.ProjectId, tech)).Succeeded);
        // Paid (deposit and more) and registered: no start yet.
        Assert.All(await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == project.ProjectId).ToListAsync(), a => Assert.Null(a.WarrantyStartsAt));
        Assert.True((await installation.Installations().ReportCompletionAsync(tech, project.ProjectId, "Done", null, None)).Succeeded);
        Assert.All(await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == project.ProjectId).ToListAsync(), a => Assert.Null(a.WarrantyStartsAt));

        installation.Clock.Now = installation.Clock.GetUtcNow().AddDays(2);
        var accepted = await InternalAcceptance.AcceptAsync(installation, project.ProjectId, paid.ManagerId);
        Assert.True(accepted.Succeeded, accepted.Message);

        var assets = await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == project.ProjectId).ToListAsync();
        var handover = accepted.Value!.HandoverAt!.Value.ToUniversalTime();
        var dated = assets.Single(a => a.AssetType == AssetTypes.Inverter);
        Assert.Equal((handover, AfterSalesRules.AddMonths(handover, dated.WarrantyMonths!.Value, installation.Scheduling.Calendar.TimeZone)),
            (dated.WarrantyStartsAt!.Value, dated.WarrantyEndsAt!.Value));
        // Panels without a catalog warranty keep an unknown warranty (nothing invented).
        Assert.All(assets.Where(a => a.AssetType == AssetTypes.Panel), a => Assert.Equal(((int?)null, (DateTimeOffset?)null), (a.WarrantyMonths, a.WarrantyStartsAt)));
    }

    // ================================================================== serial visibility and on-site checks

    [Fact]
    public async Task Staff_lookup_finds_every_device_of_an_installation_in_one_page_by_any_context_with_lineage_and_off_site_state()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        await OffSiteRepairTests.PickedUpAsync(ctx, o);
        var lookup = ctx.Equipment();
        var page = new PageRequest(1, 100);

        var byProject = (await lookup.PageAsync(new EquipmentFilter(null, null, null, o.H.ProjectId, null, null, null), page, None)).Value!;
        Assert.Equal(13, byProject.TotalItems);
        Assert.Equal(13, byProject.Items.Count);
        var device = byProject.Items.Single(i => i.AssetId == o.Devices[0].Id);
        Assert.Equal((o.Devices[0].SerialNumber, o.H.ContractId, o.H.CustomerId, PickupItemStatuses.UnderRepair),
            (device.SerialNumber, device.ContractId, device.CustomerUserId, device.OffSiteStatus));
        Assert.NotNull(device.ProductName);
        Assert.Equal(o.H.HandoverAt, device.HandoverAt!.Value);
        // The same devices by contract, by customer and by the after-sales request; one serial by part of it.
        Assert.Equal(13, (await lookup.PageAsync(new EquipmentFilter(null, null, o.H.ContractId, null, null, null, null), page, None)).Value!.TotalItems);
        Assert.Equal(13, (await lookup.PageAsync(new EquipmentFilter(null, o.H.CustomerId, null, null, null, null, null), page, None)).Value!.TotalItems);
        Assert.Equal(13, (await lookup.PageAsync(new EquipmentFilter(null, null, null, null, null, o.RequestId, null), page, None)).Value!.TotalItems);
        var bySerial = (await lookup.PageAsync(new EquipmentFilter(o.Devices[0].SerialNumber![^8..].ToLowerInvariant(), null, null, null, null, null, null), page, None)).Value!;
        Assert.Equal(o.Devices[0].Id, Assert.Single(bySerial.Items).AssetId);
        // Paging and filters.
        var first = (await lookup.PageAsync(new EquipmentFilter(null, null, null, o.H.ProjectId, null, null, "panel"), new PageRequest(1, 5), None)).Value!;
        Assert.Equal((12, 5, 3), (first.TotalItems, first.Items.Count, first.TotalPages));
        // Never an unrestricted export, and the input is validated.
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await lookup.PageAsync(new EquipmentFilter(null, null, null, null, null, null, null), page, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await lookup.PageAsync(new EquipmentFilter("JK", null, null, null, null, null, null), page, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await lookup.PageAsync(new EquipmentFilter(null, null, null, o.H.ProjectId, null, null, "ROOF"), page, None)).ErrorCode);
        // An unknown request or another project matches nothing (installations are never mixed).
        Assert.Equal(0, (await lookup.PageAsync(new EquipmentFilter(null, null, null, null, null, Guid.NewGuid(), null), page, None)).Value!.TotalItems);
        Assert.Equal(0, (await lookup.PageAsync(new EquipmentFilter(null, null, null, Guid.NewGuid(), null, null, null), page, None)).Value!.TotalItems);
    }

    [Fact]
    public async Task Lookup_shows_original_and_replacement_lineage()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var request = await ctx.FaultAsync(h, "Inverter dead", h.InverterId);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), new DiagnosedItemInput(h.InverterId, "Inverter", "dead", null));
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.InstallationWarranty));
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(6));
        Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, visit, "swap", [new ItemResultInput(items[0], "replaced", null)],
            [new ReplacementInput(h.InverterId, "Huawei", "SUN2000", "HW-LINE-2", "5 kW")], null, None)).Succeeded);

        var rows = (await ctx.Equipment().PageAsync(new EquipmentFilter(null, null, null, h.ProjectId, null, null, "INVERTER"), new PageRequest(1, 20), None)).Value!.Items;

        var original = rows.Single(r => r.AssetId == h.InverterId);
        var replacement = rows.Single(r => r.SerialNumber == "HW-LINE-2");
        Assert.Equal((replacement.AssetId, (Guid?)null), (original.ReplacedByAssetId, original.ReplacesAssetId));
        Assert.Equal(((Guid?)h.InverterId, InstalledAssetStatuses.PendingAcceptance, (Guid?)request.RequestId),
            (replacement.ReplacesAssetId, replacement.Status, replacement.ServiceRequestId));
    }

    [Fact]
    public async Task The_technician_sees_every_registered_device_of_the_visit_and_checks_a_physical_serial_against_it()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var request = (await ctx.Customer().RequestOneTimeMaintenanceAsync(h.CustomerId, h.ProjectId, Later(10), "Yearly clean", None)).Value!;
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(10));
        var panel = await ctx.Db.InstalledAssets.AsNoTracking().FirstAsync(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel);

        // The whole equipment list comes with the visit (one request, no serial to ask the customer for).
        var view = (await ctx.Technician().GetAsync(h.TechnicianId, visit, None)).Value!;
        Assert.Equal(13, view.Assets.Count);
        Assert.Contains(view.Assets, a => a.SerialNumber == panel.SerialNumber);

        var match = (await ctx.Pickups().CheckSerialAsync(h.TechnicianId, visit, new SerialCheckInput(panel.SerialNumber!.ToLowerInvariant(), null), None)).Value!;
        Assert.Equal((SerialCheckResults.Match, panel.Id), (match.Result, match.Asset!.AssetId));
        var unknown = (await ctx.Pickups().CheckSerialAsync(h.TechnicianId, visit, new SerialCheckInput("NO-SUCH-SERIAL", null), None)).Value!;
        Assert.Equal((SerialCheckResults.NotRegistered, (SmartSolar.Modules.AfterSales.AssetView?)null), (unknown.Result, unknown.Asset));
        var mismatch = Assert.Single(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.EventType == "SERIAL_CHECK_MISMATCH").ToListAsync());
        Assert.Contains("NO-SUCH-SERIAL: NOT_REGISTERED", mismatch.Detail);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await ctx.Pickups().CheckSerialAsync(h.TechnicianId, visit, new SerialCheckInput(" ", null), None)).ErrorCode);
        var stranger = await ctx.Installation.Scheduling.SeedTechnicianAsync("Stranger", SchedulingTestContext.BinhTan);
        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await ctx.Pickups().CheckSerialAsync(stranger.Id, visit, new SerialCheckInput(panel.SerialNumber, null), None)).ErrorCode);
        // Checking changes nothing on the equipment.
        Assert.Equal(panel.SerialNumber, (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == panel.Id)).SerialNumber);
    }

    [Fact]
    public async Task A_serial_registered_on_another_installation_is_reported_without_revealing_it()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        ctx.Clock.Now = SchedulingTestContext.DefaultNow.ToUniversalTime();
        var other = await ctx.HandOverAsync(await SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.PaidContractAsync(ctx.Installation), h.AdminId);
        var foreign = await ctx.Db.InstalledAssets.AsNoTracking().FirstAsync(a => a.ProjectId == other.ProjectId && a.AssetType == AssetTypes.Panel);
        var request = await ctx.FaultAsync(h, "Check");
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(3));

        var check = (await ctx.Pickups().CheckSerialAsync(h.TechnicianId, visit, new SerialCheckInput(foreign.SerialNumber, null), None)).Value!;

        Assert.Equal((SerialCheckResults.OtherInstallation, (SmartSolar.Modules.AfterSales.AssetView?)null), (check.Result, check.Asset));
        Assert.Contains("OTHER_INSTALLATION", (await ctx.Db.AfterSalesEvents.AsNoTracking().SingleAsync(e => e.EventType == "SERIAL_CHECK_MISMATCH")).Detail);
        // The staff lookup by this installation never lists the other installation's device.
        Assert.DoesNotContain((await ctx.Equipment().PageAsync(new EquipmentFilter(null, null, null, h.ProjectId, null, null, null), new PageRequest(1, 100), None)).Value!.Items,
            r => r.AssetId == foreign.Id);
    }
}

