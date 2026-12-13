using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.EndToEnd;

/// <summary>
/// End-to-end journeys of serial registration and off-site warranty (2026-12-08), HANDLER-DRIVEN: every step runs the production handlers in order on
/// one SQLite database with the fixed business clock (the HTTP contracts are covered by OffSiteRepairEndpointsTests, the PostgreSQL guarantees by
/// PostgresOffSiteRepairTests). Data is SYNTHETIC.
/// </summary>
public sealed class OffSiteWarrantyE2ETests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task E2E1_bulk_serial_registration_persists_each_device_and_the_customer_sees_every_serial()
    {
        await using var ctx = Create();
        var installation = ctx.Installation;
        var (paid, project, tech, _) = await InstallationTests.ScheduledAsync(installation);
        await InstallationTests.StartAsync(installation, project.ProjectId, tech);
        await InstallationTests.AddCompletionEvidenceAsync(installation, project.ProjectId, tech);
        var (panel, inverter) = await InstallationLotRegistrationTests.ContractedAsync(installation, project.ContractId);
        var installs = installation.Installations();

        // Mixed, incremental: two individual panels, a range of 8, then the last 2 in a range; the inverter from an explicit list: all 13 contracted units.
        Assert.True((await installs.RegisterAssetsAsync(tech, project.ProjectId, [InstallationLotRegistrationTests.Serialised(panel, "PANEL", "JK000001")], None)).Succeeded);
        Assert.True((await installs.RegisterAssetsAsync(tech, project.ProjectId, [InstallationLotRegistrationTests.Serialised(panel, "PANEL", "JK000002")], None)).Succeeded);
        Assert.True((await installs.RegisterSerialBatchAsync(tech, project.ProjectId,
            new SerialBatchInput("PANEL", panel.Id, panel.Brand, panel.Model!, null, new SerialRangeInput("JK", "000003", "000010")), None, "e2e-batch-0001")).Succeeded);
        Assert.True((await installs.RegisterSerialBatchAsync(tech, project.ProjectId,
            new SerialBatchInput("PANEL", panel.Id, panel.Brand, panel.Model!, null, new SerialRangeInput("JK", "000011", "000012")), None, "e2e-batch-0002")).Succeeded);
        // The 13th panel is refused individually too (one authorized quantity for every method).
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded,
            (await installs.RegisterAssetsAsync(tech, project.ProjectId, [InstallationLotRegistrationTests.Serialised(panel, "PANEL", "JK000013")], None)).ErrorCode);
        Assert.True((await installs.RegisterSerialBatchAsync(tech, project.ProjectId,
            new SerialBatchInput("INVERTER", inverter.Id, inverter.Brand, inverter.Model!, ["HW-INV-0001"], null), None)).Succeeded);
        Assert.Equal(InstallationErrorCodes.AssetQuantityExceeded, (await installs.RegisterSerialBatchAsync(tech, project.ProjectId,
            new SerialBatchInput("PANEL", panel.Id, panel.Brand, panel.Model!, ["JK000013"], null), None)).ErrorCode);

        Assert.True((await installs.ReportCompletionAsync(tech, project.ProjectId, "13 devices installed", null, None)).Succeeded);
        var accepted = await InternalAcceptance.AcceptAsync(installation, project.ProjectId, paid.ManagerId);
        Assert.True(accepted.Succeeded, accepted.Message);

        // The customer's equipment list: every physical device with its serial; the contract itself never lists serials.
        var warranty = (await ctx.Customer().GetWarrantyAsync(paid.CustomerId, project.ProjectId, None)).Value!;
        Assert.Equal(13, warranty.Assets.Count);
        Assert.Equal(Enumerable.Range(1, 12).Select(i => $"JK{i:000000}"), warranty.Assets.Where(a => a.AssetType == "PANEL").Select(a => a.SerialNumber).Order());
        Assert.Contains(warranty.Assets, a => a.SerialNumber == "HW-INV-0001");
        var handover = (await installs.GetHandoverAsync(paid.CustomerId, false, project.ProjectId, None)).Value!;
        Assert.Equal(13, handover.Assets.Sum(a => a.Quantity));
    }

    [Fact]
    public async Task E2E2_manufacturer_warranty_round_trip_returns_the_same_device_and_the_customer_accepts()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);   // incident, inspection, warranty decision, repair visit started
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);   // pickup with photos, customer acknowledgment
        Assert.Equal(OffSiteLabels.UnderWarranty, (await ctx.Customer().GetWarrantyAsync(o.H.CustomerId, o.H.ProjectId, None)).Value!
            .Assets.Single(a => a.AssetId == o.Devices[0].Id).OffSiteLabel);

        ctx.Clock.Now = Later(12).ToUniversalTime();
        Assert.True((await ctx.Pickups().UpdateTrackingAsync(o.H.AdminId, receipt.ReceiptId, new OffSiteTrackingInput("JKO-RMA-7781", Later(20), receipt.Revision), None)).Succeeded);
        ctx.Clock.Now = Later(18).ToUniversalTime();
        Assert.True((await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, receipt.Items[0].PickupItemId, new OffSiteOutcomeInput("REPAIRED", null, "Repaired under warranty"), None)).Succeeded);

        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        Assert.True((await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, receipt.Items[0].PickupItemId,
            await OffSiteRepairTests.ReturnAsync(ctx, o, o.Devices[0].SerialNumber!), None)).Succeeded);
        Assert.True((await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "Reinstalled",
            [new ItemResultInput(o.ItemIds[0], "Reinstalled and tested", null)], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(o.H.CustomerId, o.RequestId, true, null, null, None)).Succeeded);

        var request = (await ctx.Customer().GetAsync(o.H.CustomerId, o.RequestId, None)).Value!;
        Assert.Equal(ServiceRequestStatuses.Completed, request.Status);
        var item = request.EquipmentPickups!.Single().Items.Single();
        Assert.Equal((PickupItemStatuses.Returned, o.Devices[0].SerialNumber), (item.Status, item.ReturnedSerialNumber));
        Assert.Null((await ctx.Customer().GetWarrantyAsync(o.H.CustomerId, o.H.ProjectId, None)).Value!.Assets.Single(a => a.AssetId == o.Devices[0].Id).OffSiteStatus);
    }

    [Fact]
    public async Task E2E3_manufacturer_replacement_is_approved_verified_installed_and_the_original_history_is_kept()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);
        ctx.Clock.Now = Later(18).ToUniversalTime();
        // 2026-12-14: the manufacturer could not repair it; the backend decides the free replacement at that failure, then the Manager registers the device.
        await OffSiteRepairTests.NotRepairedAsync(ctx, o.H.ManagerId, receipt.Items[0].PickupItemId);
        var evidence = await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence);
        Assert.True((await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, receipt.Items[0].PickupItemId,
            new ReplacementApprovalInput("Jinko", "Tiger Neo", "JK777001", "550 W, same frame", "Manufacturer swapped the defective panel", evidence), None)).Succeeded);

        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        Assert.True((await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, receipt.Items[0].PickupItemId,
            await OffSiteRepairTests.ReturnAsync(ctx, o, "JK777001"), None)).Succeeded);
        Assert.True((await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "Replacement installed",
            [new ItemResultInput(o.ItemIds[0], "Manufacturer replacement installed", null)], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(o.H.CustomerId, o.RequestId, true, null, null, None)).Succeeded);

        var assets = await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == o.H.ProjectId).ToListAsync();
        var original = assets.Single(a => a.Id == o.Devices[0].Id);
        var replacement = assets.Single(a => a.SerialNumber == "JK777001");
        Assert.Equal((InstalledAssetStatuses.Replaced, o.Devices[0].SerialNumber), (original.Status, original.SerialNumber));
        Assert.Equal((InstalledAssetStatuses.Active, (Guid?)original.Id), (replacement.Status, replacement.ReplacesAssetId));
        // One active device per position: the panel count of the roof is unchanged.
        Assert.Equal(12, assets.Count(a => a.AssetType == AssetTypes.Panel && a.Status == InstalledAssetStatuses.Active));
        var stored = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync();
        Assert.Equal((o.Devices[0].SerialNumber, "JK777001", (Guid?)o.H.ManagerId, (Guid?)replacement.Id),
            (stored.OriginalSerialNumber, stored.ReplacementSerialNumber, stored.ReplacementApprovedByUserId, stored.ReplacementAssetId));
    }

    [Fact]
    public async Task E2E4_an_unauthorized_substitute_is_rejected_and_the_original_device_and_incident_stay_consistent()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, deviceCount: 2);
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);
        ctx.Clock.Now = Later(18).ToUniversalTime();
        Assert.True((await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, receipt.Items[0].PickupItemId, new OffSiteOutcomeInput("REPAIRED", null, null), None)).Succeeded);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var assetsBefore = await ctx.Db.InstalledAssets.AsNoTracking().OrderBy(a => a.Id).Select(a => new { a.Id, a.SerialNumber, a.Status }).ToListAsync();

        // A different device (an unregistered one, then a registered neighbour) is offered as the returned device.
        Assert.Equal(AfterSalesErrorCodes.SerialMismatch, (await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, receipt.Items[0].PickupItemId,
            await OffSiteRepairTests.ReturnAsync(ctx, o, "JK999999"), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.SerialMismatch, (await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, receipt.Items[0].PickupItemId,
            await OffSiteRepairTests.ReturnAsync(ctx, o, o.Devices[1].SerialNumber!), None)).ErrorCode);
        // Nothing can be completed around it.
        Assert.Equal(AfterSalesErrorCodes.EquipmentOffSite, (await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "done",
            [new ItemResultInput(o.ItemIds[0], "done", null)], [], null, None)).ErrorCode);

        Assert.Equal(assetsBefore.Select(a => (a.Id, a.SerialNumber, a.Status)),
            (await ctx.Db.InstalledAssets.AsNoTracking().OrderBy(a => a.Id).Select(a => new { a.Id, a.SerialNumber, a.Status }).ToListAsync()).Select(a => (a.Id, a.SerialNumber, a.Status)));
        Assert.Equal(PickupItemStatuses.UnderRepair, (await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(ServiceRequestStatuses.InProgress, (await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == o.RequestId)).Status);
        Assert.Equal(2, await ctx.Db.AfterSalesEvents.CountAsync(e => e.EventType == "EQUIPMENT_RETURN_SERIAL_MISMATCH"));

        // The real device is then verified normally.
        Assert.True((await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, receipt.Items[0].PickupItemId,
            await OffSiteRepairTests.ReturnAsync(ctx, o, o.Devices[0].SerialNumber!), None)).Succeeded);
    }

    [Fact]
    public async Task E2E5_after_hours_repair_is_authorized_checked_for_conflicts_and_completed_through_the_existing_workflow()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        // The incident is received at night (no business-hours restriction on reporting).
        ctx.Clock.Now = Later(2, 23).ToUniversalTime();
        var request = await ctx.FaultAsync(h, "No power after a storm at night", h.InverterId);
        var other = await ctx.FaultAsync(h, "Monitoring offline");
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), new DiagnosedItemInput(h.InverterId, "Inverter AC fuse", "Fuse blown", "AC fuse"));
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.InstallationWarranty));

        // Night repair: refused without the Manager's exception, accepted with it.
        var revision = (await ctx.Manager().GetAsync(request.RequestId, None)).Value!.Revision;
        var night = new ScheduleVisitInput(h.TechnicianId, Later(5, 21), Later(5, 21).AddHours(4), "Hospital backup power, approved by the Manager", revision);
        Assert.Equal(AfterSalesErrorCodes.TechnicianConflict, (await ctx.Manager().ScheduleVisitAsync(h.AdminId, request.RequestId, night, None)).ErrorCode);
        var scheduled = await ctx.Manager().ScheduleVisitAsync(h.AdminId, request.RequestId, night with { AfterHoursAuthorized = true }, None);
        Assert.True(scheduled.Succeeded, scheduled.Message);
        var visitId = scheduled.Value!.Visits.Single(v => VisitStatuses.IsOpen(v.Status)).VisitId;

        // The same technician cannot be booked for another overlapping night visit.
        var otherRevision = (await ctx.Manager().GetAsync(other.RequestId, None)).Value!.Revision;
        Assert.Equal(AfterSalesErrorCodes.TechnicianConflict, (await ctx.Manager().ScheduleVisitAsync(h.AdminId, other.RequestId,
            new ScheduleVisitInput(h.TechnicianId, Later(5, 23), Later(6, 2), "Same night", otherRevision, AfterHoursAuthorized: true), None)).ErrorCode);

        // Existing repair and completion workflow, across midnight.
        Assert.True((await ctx.Technician().RespondAsync(h.TechnicianId, visitId, true, null, None)).Succeeded);
        ctx.Clock.Now = Later(5, 21).ToUniversalTime();
        Assert.True((await ctx.Technician().StartAsync(h.TechnicianId, visitId, None)).Succeeded);
        Assert.True((await ctx.Technician().AddEvidenceAsync(h.TechnicianId, visitId,
            await ctx.Installation.VerifiedFileAsync(h.TechnicianId, FilePurposes.ServiceEvidence), "fuse", None)).Succeeded);
        ctx.Clock.Now = Later(6, 0).AddMinutes(30).ToUniversalTime();
        Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, visitId, "Fuse replaced after midnight",
            [new ItemResultInput(items[0], "AC fuse replaced", "AC fuse")], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(h.CustomerId, request.RequestId, true, null, null, None)).Succeeded);
        var done = (await ctx.Manager().GetAsync(request.RequestId, None)).Value!;
        Assert.Equal(ServiceRequestStatuses.Completed, done.Status);
        Assert.Equal("Hospital backup power, approved by the Manager", done.Visits.Single(v => v.VisitId == visitId).AfterHoursReason);
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync());   // no night fee or surcharge is invented
    }

    [Fact]
    public async Task E2E_B_maintenance_visit_lists_the_registered_devices_and_the_technician_compares_a_physical_serial()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var request = (await ctx.Customer().RequestOneTimeMaintenanceAsync(h.CustomerId, h.ProjectId, Later(10), "Yearly clean", None)).Value!;
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(10));

        var equipment = (await ctx.Technician().GetAsync(h.TechnicianId, visit, None)).Value!.Assets;
        Assert.Equal(13, equipment.Count);
        var physical = equipment.First(a => a.AssetType == AssetTypes.Panel).SerialNumber!;
        Assert.Equal(SerialCheckResults.Match, (await ctx.Pickups().CheckSerialAsync(h.TechnicianId, visit, new SerialCheckInput(physical, null), None)).Value!.Result);

        // The existing maintenance workflow continues: nothing to repair, the customer confirms, the request completes.
        Assert.True((await ctx.Technician().ReportInspectionAsync(h.TechnicianId, visit, "Cleaned and checked all 12 panels", true, [], false, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(h.CustomerId, request.RequestId, true, null, null, None)).Succeeded);
        Assert.Equal(ServiceRequestStatuses.Completed, (await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == request.RequestId)).Status);
    }

    [Fact]
    public async Task E2E_C_a_device_identified_from_a_count_based_lot_goes_off_site_without_changing_the_quantity()
    {
        await using var ctx = Create();
        var (h, lot) = await LotReplacementTests.HandedOverWithLotAsync(ctx);
        var request = await ctx.FaultAsync(h, "One panel cracked", lot);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), new DiagnosedItemInput(lot, "One cracked panel", "Glass crack", null));
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.InstallationWarranty));
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(6));
        Task<Guid> Photo() => ctx.Installation.VerifiedFileAsync(h.TechnicianId, FilePurposes.ServiceEvidence);

        var device = (await ctx.Pickups().IdentifyDeviceAsync(h.TechnicianId, visit, new DeviceIdentificationInput(lot, "JK000025", await Photo(), await Photo()), None)).Value!.Device;
        var receipt = (await ctx.Pickups().CreateAsync(h.TechnicianId, visit,
            OffSiteRepairTests.Pickup(new PickupItemInput(device.AssetId, items[0], "Cracked", "Crack", await Photo(), await Photo())), None)).Value!;
        Assert.True((await ctx.Pickups().AcknowledgeAsync(h.CustomerId, receipt.ReceiptId, "OK", None)).Succeeded);

        var panels = await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == h.ProjectId && a.AssetType == AssetTypes.Panel).ToListAsync();
        Assert.Equal((12, 11), (panels.Sum(a => a.Quantity), panels.Single(a => a.Id == lot).Quantity));
        var warranty = (await ctx.Customer().GetWarrantyAsync(h.CustomerId, h.ProjectId, None)).Value!;
        Assert.Equal(OffSiteLabels.UnderWarranty, warranty.Assets.Single(a => a.SerialNumber == "JK000025").OffSiteLabel);
    }

    [Fact]
    public async Task E2E_E_an_unrepairable_device_entitled_to_a_free_replacement_is_replaced_continuing_its_warranty_without_a_customer_decision()
    {
        await using var ctx = Create();
        var (h, lot) = await LotReplacementTests.HandedOverWithLotAsync(ctx);   // panels: 144-month catalog warranty, started at acceptance
        var request = await ctx.FaultAsync(h, "Panel dead", lot);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3), new DiagnosedItemInput(lot, "Dead panel", "No output", null));
        await ctx.DecideAsync(h, request.RequestId, (items[0], ItemCoverages.ManufacturerWarranty));
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(6));
        Task<Guid> Photo(Guid who) => ctx.Installation.VerifiedFileAsync(who, FilePurposes.ServiceEvidence);
        var device = (await ctx.Pickups().IdentifyDeviceAsync(h.TechnicianId, visit,
            new DeviceIdentificationInput(lot, "JK000077", await Photo(h.TechnicianId), await Photo(h.TechnicianId)), None)).Value!.Device;
        var receipt = (await ctx.Pickups().CreateAsync(h.TechnicianId, visit,
            OffSiteRepairTests.Pickup(new PickupItemInput(device.AssetId, items[0], "Intact", "No output", await Photo(h.TechnicianId), await Photo(h.TechnicianId))), None)).Value!;
        Assert.True((await ctx.Pickups().AcknowledgeAsync(h.CustomerId, receipt.ReceiptId, "OK", None)).Succeeded);
        Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, visit, "Taken to the manufacturer", [], [], null, None)).Succeeded);

        // The manufacturer cannot repair it: the backend decides the free replacement at that failure (2026-12-14: no Manager approval of the entitlement) and
        // informs the customer; the Manager records the actual replacement device, then the customer books the return.
        ctx.Clock.Now = Later(20).ToUniversalTime();
        var item = receipt.Items.Single().PickupItemId;
        Assert.True((await ctx.Pickups().RecordOutcomeAsync(h.ManagerId, item,
            new OffSiteOutcomeInput("NOT_REPAIRED", null, "Cells dead", await Photo(h.ManagerId), "Retained by the manufacturer under RMA"), None)).Succeeded);
        Assert.Contains(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == h.CustomerId).Select(n => n.Type).ToListAsync(),
            t => t == "FREE_REPLACEMENT_ENTITLED");
        Assert.Equal("WARRANTY", (await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == item)).ReplacementFunding);
        Assert.True((await ctx.Pickups().ApproveReplacementAsync(h.ManagerId, item, new ReplacementApprovalInput("Jinko", "Tiger Neo", "JK900077", "550 W",
            "Manufacturer replacement for an unrepairable panel", await Photo(h.ManagerId)), None)).Succeeded);

        if ((await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == item)).ReturnReadyAt is null)
            Assert.True((await ctx.Pickups().MarkReadyForReturnAsync(h.ManagerId, item, None)).Succeeded);
        Assert.True((await ctx.Pickups().BookReturnAsync(h.CustomerId, request.RequestId, new ReturnBookingInput(null, Later(30), null), None)).Succeeded);
        var reinstall = await ctx.VisitStartedAsync(h, request.RequestId, Later(30));
        Assert.True((await ctx.Pickups().VerifyReturnAsync(h.TechnicianId, reinstall, item, new ReturnVerificationInput("JK900077", await Photo(h.TechnicianId),
            await Photo(h.TechnicianId), "Installed"), None)).Succeeded);
        Assert.True((await ctx.Technician().ReportWorkAsync(h.TechnicianId, reinstall, "Replacement installed",
            [new ItemResultInput(items[0], "replacement installed", null)], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(h.CustomerId, request.RequestId, true, null, null, None)).Succeeded);

        var original = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == device.AssetId);
        var replacement = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.SerialNumber == "JK900077");
        Assert.Equal((InstalledAssetStatuses.Replaced, "JK000077"), (original.Status, original.SerialNumber));
        Assert.Equal((original.WarrantyStartsAt, original.WarrantyEndsAt), (replacement.WarrantyStartsAt, replacement.WarrantyEndsAt));   // remaining warranty continues
        Assert.NotNull(replacement.WarrantyEndsAt);
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync());   // no customer quotation, payment or debt
        Assert.Equal(ServiceRequestStatuses.Completed, (await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == request.RequestId)).Status);
    }
}
