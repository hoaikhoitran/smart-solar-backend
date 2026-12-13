using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Off-site warranty and repair (2026-12-08): pickup receipts of registered serialised devices during an authorized repair visit, the customer's
/// acknowledgment, the off-site state (UNDER_REPAIR on the receipt item, label from the item's coverage), the Manager's outcome or manufacturer
/// replacement, serial verification at reinstallation (anti-substitution) and the guards that keep the request from closing while a device is away.
/// Handler + SQLite (the PostgreSQL guarantees are in PostgresOffSiteRepairTests). Data is SYNTHETIC.
/// </summary>
public sealed class OffSiteRepairTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    internal sealed record OffSite(HandedOver H, Guid RequestId, Guid VisitId, IReadOnlyList<Guid> ItemIds, IReadOnlyList<InstalledAsset> Devices);

    /// <summary>The handed-over installation's serialised panels (12) and inverter (1).</summary>
    internal static async Task<List<InstalledAsset>> DevicesAsync(AfterSalesTestContext ctx, HandedOver h)
        => await ctx.Db.InstalledAssets.AsNoTracking().Where(a => a.ProjectId == h.ProjectId).OrderBy(a => a.AssetType).ThenBy(a => a.SerialNumber).ToListAsync();

    /// <summary>
    /// A fault diagnosed on <paramref name="deviceCount"/> panels (one item each), decided with <paramref name="coverage"/> (chargeable: quotation accepted
    /// and paid), and a started repair visit on day 6.
    /// </summary>
    internal static async Task<OffSite> RepairVisitAsync(AfterSalesTestContext ctx, string coverage = ItemCoverages.InstallationWarranty, int deviceCount = 1,
        HandedOver? handedOver = null)
    {
        var h = handedOver ?? await ctx.HandedOverAsync();
        var panels = (await DevicesAsync(ctx, h)).Where(a => a.AssetType == AssetTypes.Panel).Take(deviceCount).ToList();
        var request = await ctx.FaultAsync(h, "Panels show hot spots", panels[0].Id);
        var items = await ctx.InspectedAsync(h, request.RequestId, Later(3),
            panels.Select((p, i) => new DiagnosedItemInput(p.Id, $"Panel {i + 1} hot spot", "Cell damage; needs the manufacturer's test bench", null)).ToArray());
        await ctx.DecideAsync(h, request.RequestId, items.Select(i => (i, coverage)).ToArray());
        if (ItemCoverages.NeedsQuotation(coverage))
        {
            await ctx.ClaimQuotationTaskAsync(h, request.RequestId);
            var quotation = await ctx.IssueAsync(h, request.RequestId, items.Select(i => new QuotationLineInput(i, null, 500_000, 200_000)).ToArray());
            Assert.True((await ctx.Quotations().AcceptAsync(h.CustomerId, quotation.QuotationId, None)).Succeeded);
            await ctx.PayAsync((await ctx.Quotations().CheckoutAsync(h.CustomerId, quotation.QuotationId, None)).Value!);
        }
        var visit = await ctx.VisitStartedAsync(h, request.RequestId, Later(6));
        // Items are listed in the order they were diagnosed, which follows the panel order.
        var ordered = (await ctx.Data().ListItemsAsync(request.RequestId, false, None)).OrderBy(i => i.Description).Select(i => i.Id).ToList();
        return new OffSite(h, request.RequestId, visit, ordered, panels);
    }

    internal static async Task<PickupItemInput> ItemAsync(AfterSalesTestContext ctx, OffSite o, int index)
        => new(o.Devices[index].Id, o.ItemIds[index], "Glass intact, frame scratched", "Hot spot on cells 3-4",
            await ctx.Installation.VerifiedFileAsync(o.H.TechnicianId, FilePurposes.ServiceEvidence),
            await ctx.Installation.VerifiedFileAsync(o.H.TechnicianId, FilePurposes.ServiceEvidence));

    internal static CreatePickupInput Pickup(params PickupItemInput[] items)
        => new(RepairDestinations.Manufacturer, "Jinko Solar Vietnam service center", null, "Customer present", true, items);

    /// <summary>Pickup of the first <paramref name="count"/> devices, acknowledged by the customer, and the pickup visit closed (request READY_FOR_WORK).</summary>
    /// <summary>The Manager records the failed repair (evidence + the original's disposition); the backend decides the free-replacement entitlement.</summary>
    internal static async Task NotRepairedAsync(AfterSalesTestContext ctx, Guid managerUserId, Guid pickupItemId)
    {
        var failed = await ctx.Pickups().RecordOutcomeAsync(managerUserId, pickupItemId, new OffSiteOutcomeInput("NOT_REPAIRED", null, "Manufacturer test bench: cells dead",
            await ctx.Installation.VerifiedFileAsync(managerUserId, FilePurposes.ServiceEvidence), "Retained by the manufacturer"), None);
        Assert.True(failed.Succeeded, failed.Message);
    }

    internal static async Task<PickupReceiptView> PickedUpAsync(AfterSalesTestContext ctx, OffSite o, int count = 1)
    {
        var items = new List<PickupItemInput>();
        for (var i = 0; i < count; i++) items.Add(await ItemAsync(ctx, o, i));
        var created = await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, Pickup([.. items]), None);
        Assert.True(created.Succeeded, created.Message + " " + System.Text.Json.JsonSerializer.Serialize(created.Details));
        var acknowledged = await ctx.Pickups().AcknowledgeAsync(o.H.CustomerId, created.Value!.ReceiptId, "Handed over to the technician", None);
        Assert.True(acknowledged.Succeeded, acknowledged.Message);
        var closed = await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, o.VisitId, "Devices taken to the manufacturer", [], [], null, None);
        Assert.True(closed.Succeeded, closed.Message);
        return acknowledged.Value!;
    }

    /// <summary>A second repair visit (day <paramref name="day"/>) for reinstallation, started on site.</summary>
    /// <summary>
    /// The reinstallation visit. Since 2026-12-12 a visit whose only work is returning off-site devices is never scheduled automatically: the customer
    /// first books the return of the ready devices (preferred time = the visit), then the dispatcher schedules it and the technician starts it.
    /// </summary>
    internal static async Task<Guid> ReinstallationVisitAsync(AfterSalesTestContext ctx, OffSite o, int day = 20)
    {
        var booked = await ctx.Pickups().BookReturnAsync(o.H.CustomerId, o.RequestId, new ReturnBookingInput(null, Later(day), null), None);
        Assert.True(booked.Succeeded || booked.ErrorCode == AfterSalesErrorCodes.ReturnAlreadyBooked, booked.ErrorCode + " " + booked.Message);
        return await ctx.VisitStartedAsync(o.H, o.RequestId, Later(day));
    }

    internal static async Task<ReturnVerificationInput> ReturnAsync(AfterSalesTestContext ctx, OffSite o, string serial)
        => new(serial, await ctx.Installation.VerifiedFileAsync(o.H.TechnicianId, FilePurposes.ServiceEvidence),
            await ctx.Installation.VerifiedFileAsync(o.H.TechnicianId, FilePurposes.ServiceEvidence), "Tested OK on site");

    private static async Task<ServiceRequest> RequestAsync(AfterSalesTestContext ctx, Guid requestId)
        => await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == requestId);

    // ================================================================== normal flow

    [Fact]
    public async Task Warranty_device_goes_off_site_comes_back_with_its_serial_and_the_request_completes()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx);
        var device = o.Devices[0];

        // Created: pending until the customer acknowledges; the device is not off site yet.
        var created = await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(await ItemAsync(ctx, o, 0)), None);
        Assert.True(created.Succeeded, created.Message);
        var receipt = created.Value!;
        Assert.StartsWith("EP-", receipt.ReceiptNumber);
        Assert.Equal((PickupReceiptStatuses.PendingAcknowledgement, PickupPurposes.Warranty, RepairDestinations.Manufacturer),
            (receipt.Status, receipt.Purpose, receipt.DestinationType));
        Assert.Equal((o.H.CustomerId, o.H.ProjectId, o.H.TechnicianId, 1), (receipt.CustomerUserId, receipt.ProjectId, receipt.TechnicianUserId, receipt.ItemCount));
        var item = Assert.Single(receipt.Items);
        Assert.Equal((device.Id, device.SerialNumber, PickupItemStatuses.UnderRepair, (string?)null), (item.AssetId, item.OriginalSerialNumber, item.Status, item.Label));
        Assert.Equal(2, (await ctx.Db.ServiceEvidence.AsNoTracking().Where(e => e.Caption!.StartsWith("pickup ")).ToListAsync()).Count);

        // The visit cannot close while the receipt waits for the customer.
        Assert.Equal(AfterSalesErrorCodes.PickupAcknowledgementRequired,
            (await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, o.VisitId, "taken", [], [], null, None)).ErrorCode);

        var acknowledged = await ctx.Pickups().AcknowledgeAsync(o.H.CustomerId, receipt.ReceiptId, "OK", None);
        Assert.Equal(PickupReceiptStatuses.Confirmed, acknowledged.Value!.Status);
        Assert.Equal(OffSiteLabels.UnderWarranty, acknowledged.Value.Items.Single().Label);
        Assert.True((await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, o.VisitId, "taken", [], [], null, None)).Succeeded);
        // The authorized work is not done: the request waits for the reinstallation, nothing else changed.
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, (await RequestAsync(ctx, o.RequestId)).Status);
        var warranty = (await ctx.Customer().GetWarrantyAsync(o.H.CustomerId, o.H.ProjectId, None)).Value!;
        var asset = warranty.Assets.Single(a => a.AssetId == device.Id);
        Assert.Equal((device.SerialNumber, InstalledAssetStatuses.Active, PickupItemStatuses.UnderRepair, OffSiteLabels.UnderWarranty),
            (asset.SerialNumber, asset.Status, asset.OffSiteStatus, asset.OffSiteLabel));
        Assert.All(warranty.Assets.Where(a => a.AssetId != device.Id), a => Assert.Null(a.OffSiteStatus));

        // Back from the manufacturer, reinstalled with the same serial (typed in another case), then the existing work report and acceptance.
        ctx.Clock.Now = Later(18).ToUniversalTime();
        var outcome = await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, item.PickupItemId, new OffSiteOutcomeInput("repaired", null, "Cells replaced under warranty"), None);
        Assert.True(outcome.Succeeded, outcome.Message);
        var second = await ReinstallationVisitAsync(ctx, o);
        var returned = await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, second, item.PickupItemId, await ReturnAsync(ctx, o, device.SerialNumber!.ToLowerInvariant()), None);
        Assert.True(returned.Succeeded, returned.Message);
        var back = returned.Value!.Items.Single();
        Assert.Equal((PickupItemStatuses.Returned, OffSiteRepairOutcomes.Repaired, (string?)null), (back.Status, back.RepairOutcome, back.Label));
        Assert.NotNull(back.ReinstalledAt);
        Assert.True((await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, second, "Panel reinstalled and tested",
            [new ItemResultInput(o.ItemIds[0], "Reinstalled after manufacturer repair", null)], [], null, None)).Succeeded);
        Assert.Equal(ServiceRequestStatuses.PendingCustomerAcceptance, (await RequestAsync(ctx, o.RequestId)).Status);
        Assert.True((await ctx.Customer().DecideCompletionAsync(o.H.CustomerId, o.RequestId, true, null, null, None)).Succeeded);
        Assert.Equal(ServiceRequestStatuses.Completed, (await RequestAsync(ctx, o.RequestId)).Status);

        // History: every step attributed; the original asset never changed.
        var history = await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectId == o.RequestId).Select(e => e.EventType).ToListAsync();
        Assert.Contains("EQUIPMENT_PICKUP_CREATED", history);
        Assert.Contains("EQUIPMENT_PICKUP_ACKNOWLEDGED", history);
        Assert.Contains("OFF_SITE_OUTCOME_RECORDED", history);
        Assert.Contains("EQUIPMENT_RETURN_VERIFIED", history);
        var stored = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == device.Id);
        Assert.Equal((device.SerialNumber, InstalledAssetStatuses.Active, device.WarrantyMonths), (stored.SerialNumber, stored.Status, stored.WarrantyMonths));
        Assert.Equal(0, await ctx.Db.ServiceQuotations.CountAsync());   // free warranty work: nothing was charged
    }

    [Fact]
    public async Task A_chargeable_repair_can_go_off_site_after_payment_and_is_labelled_as_a_repair()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx, ItemCoverages.Chargeable);

        var receipt = await PickedUpAsync(ctx, o);

        Assert.Equal(PickupPurposes.Repair, receipt.Purpose);
        Assert.Equal((OffSiteLabels.UnderRepair, ItemCoverages.Chargeable), (receipt.Items.Single().Label, receipt.Items.Single().Coverage));
        // Location never changes the money: exactly the one quotation that was accepted and paid before the pickup.
        var quotation = await ctx.Db.ServiceQuotations.AsNoTracking().SingleAsync();
        Assert.Equal(QuotationStatuses.Paid, quotation.Status);
    }

    [Fact]
    public async Task A_receipt_lists_only_the_affected_devices_and_they_can_return_one_by_one()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx, deviceCount: 2);
        var receipt = await PickedUpAsync(ctx, o, count: 2);
        Assert.Equal(2, receipt.ItemCount);
        Assert.Equal(o.Devices.Take(2).Select(d => d.SerialNumber).Order(), receipt.Items.Select(i => i.OriginalSerialNumber).Order());
        var (first, second) = (receipt.Items.Single(i => i.AssetId == o.Devices[0].Id), receipt.Items.Single(i => i.AssetId == o.Devices[1].Id));

        // First device back and reinstalled; the second is still away.
        ctx.Clock.Now = Later(15).ToUniversalTime();
        Assert.True((await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, first.PickupItemId, new OffSiteOutcomeInput("REPAIRED", null, null), None)).Succeeded);
        var visit = await ReinstallationVisitAsync(ctx, o);
        Assert.True((await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, first.PickupItemId, await ReturnAsync(ctx, o, o.Devices[0].SerialNumber!), None)).Succeeded);
        // The item of the device still away cannot be reported as done; the returned one can.
        Assert.Equal(AfterSalesErrorCodes.EquipmentOffSite, (await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "partial",
            [new ItemResultInput(o.ItemIds[1], "done", null)], [], null, None)).ErrorCode);
        Assert.True((await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "First panel reinstalled",
            [new ItemResultInput(o.ItemIds[0], "reinstalled", null)], [], null, None)).Succeeded);
        // Not complete: the other authorized item is open.
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, (await RequestAsync(ctx, o.RequestId)).Status);
        var view = (await ctx.Customer().GetAsync(o.H.CustomerId, o.RequestId, None)).Value!;
        Assert.Equal([PickupItemStatuses.Returned, PickupItemStatuses.UnderRepair],
            view.EquipmentPickups!.Single().Items.OrderBy(i => i.AssetId == o.Devices[1].Id).Select(i => i.Status).ToArray());

        // Second device back: only then the request reaches the customer's acceptance.
        ctx.Clock.Now = Later(25).ToUniversalTime();
        Assert.True((await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, second.PickupItemId, new OffSiteOutcomeInput("REPAIRED", null, null), None)).Succeeded);
        var last = await ReinstallationVisitAsync(ctx, o, 30);
        Assert.True((await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, last, second.PickupItemId, await ReturnAsync(ctx, o, o.Devices[1].SerialNumber!), None)).Succeeded);
        Assert.True((await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, last, "Second panel reinstalled",
            [new ItemResultInput(o.ItemIds[1], "reinstalled", null)], [], null, None)).Succeeded);
        Assert.Equal(ServiceRequestStatuses.PendingCustomerAcceptance, (await RequestAsync(ctx, o.RequestId)).Status);
    }

    // ================================================================== pickup validation and authorization

    [Fact]
    public async Task Pickup_requires_authorized_work_registered_serialised_devices_of_the_installation_and_both_photos()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx);
        var pickups = ctx.Pickups();
        var valid = await ItemAsync(ctx, o, 0);

        Assert.Equal(AfterSalesErrorCodes.EvidenceRequired,
            (await pickups.CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid with { SerialLabelPhotoFileId = null }), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed,
            (await pickups.CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid) with { TechnicianAcknowledged = false }, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed,
            (await pickups.CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid) with { DestinationType = "WAREHOUSE" }, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed,
            (await pickups.CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid with { ReportedFault = " " }), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed,
            (await pickups.CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid with { SerialLabelPhotoFileId = valid.EquipmentPhotoFileId }), None)).ErrorCode);
        // A device of the installation that the diagnosed item does not name, and a device of nobody's installation.
        Assert.Equal(AfterSalesErrorCodes.InvalidState,
            (await pickups.CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid with { AssetId = o.H.InverterId }), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ItemNotFound,
            (await pickups.CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid with { ServiceItemId = Guid.NewGuid() }), None)).ErrorCode);
        // A photo uploaded by someone else is refused by the shared file rules.
        var foreign = await ctx.Installation.VerifiedFileAsync(o.H.CustomerId, FilePurposes.ServiceEvidence);
        Assert.Equal(FileErrorCodes.NotOwned, (await pickups.CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid with { EquipmentPhotoFileId = foreign }), None)).ErrorCode);
        // Another technician (with their own photos) sees no visit.
        var stranger = await ctx.Installation.Scheduling.SeedTechnicianAsync("Stranger", SchedulingTestContext.BinhTan);
        var strangerPhotos = valid with
        {
            EquipmentPhotoFileId = await ctx.Installation.VerifiedFileAsync(stranger.Id, FilePurposes.ServiceEvidence),
            SerialLabelPhotoFileId = await ctx.Installation.VerifiedFileAsync(stranger.Id, FilePurposes.ServiceEvidence),
        };
        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await pickups.CreateAsync(stranger.Id, o.VisitId, Pickup(strangerPhotos), None)).ErrorCode);

        Assert.Equal(0, await ctx.Db.EquipmentPickupReceipts.CountAsync());
        Assert.True((await pickups.CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid), None)).Succeeded);
    }

    [Fact]
    public async Task A_device_of_another_installation_or_a_lot_without_serial_cannot_be_picked_up()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        // Another customer's installation (a second handed-over project), built on the fixture's original timeline.
        ctx.Clock.Now = SchedulingTestContext.DefaultNow.ToUniversalTime();
        var other = await ctx.HandOverAsync(await SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.PaidContractAsync(ctx.Installation), h.AdminId);
        var o = await RepairVisitAsync(ctx, handedOver: h);
        var valid = await ItemAsync(ctx, o, 0);
        var foreignDevice = (await DevicesAsync(ctx, other)).First(a => a.AssetType == AssetTypes.Panel);
        // (An item that names no device is refused before the asset is looked at, "workmanship work"; the diagnosed item keeps its device here.)
        Assert.Equal(AfterSalesErrorCodes.AssetNotFound,
            (await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid with { AssetId = foreignDevice.Id }), None)).ErrorCode);

        // A lot confirmed by count has no device identity.
        var lot = new InstalledAsset
        {
            Id = Guid.NewGuid(), ProjectId = o.H.ProjectId, AssetType = AssetTypes.Panel, ProductId = o.Devices[0].ProductId, Manufacturer = "LOT MAKER", Model = "L",
            SerialNumber = null, Quantity = 4, RegisteredByUserId = o.H.TechnicianId, RegisteredAt = ctx.Clock.GetUtcNow(),
        };
        ctx.Db.InstalledAssets.Add(lot);
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        // The diagnosed item names that lot (otherwise "not the device diagnosed in this item" is refused first).
        await ctx.Db.ServiceItems.Where(i => i.Id == o.ItemIds[0]).ExecuteUpdateAsync(s => s.SetProperty(i => i.AssetId, (Guid?)lot.Id));
        Assert.Equal(AfterSalesErrorCodes.AssetNotSerialised,
            (await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(valid with { AssetId = lot.Id }), None)).ErrorCode);
    }

    [Fact]
    public async Task Pickup_waits_for_authorization_and_happens_only_during_a_started_repair_visit()
    {
        await using var ctx = Create();
        var h = await ctx.HandedOverAsync();
        var panel = (await DevicesAsync(ctx, h)).First(a => a.AssetType == AssetTypes.Panel);
        var request = await ctx.FaultAsync(h, "Hot spot", panel.Id);
        var inspection = await ctx.VisitStartedAsync(h, request.RequestId, Later(3));
        var photo = await ctx.Installation.VerifiedFileAsync(h.TechnicianId, FilePurposes.ServiceEvidence);
        var label = await ctx.Installation.VerifiedFileAsync(h.TechnicianId, FilePurposes.ServiceEvidence);
        Assert.True((await ctx.Technician().ReportInspectionAsync(h.TechnicianId, inspection, "Hot spot confirmed", false,
            [new DiagnosedItemInput(panel.Id, "Hot spot", "Cell damage", null)], stayOnSite: true, None)).Succeeded);
        var itemId = (await ctx.Data().ListItemsAsync(request.RequestId, false, None)).Single().Id;

        // During the inspection (not a repair visit) and before any coverage decision: refused.
        var input = Pickup(new PickupItemInput(panel.Id, itemId, "ok", "hot spot", photo, label));
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().CreateAsync(h.TechnicianId, inspection, input, None)).ErrorCode);
        Assert.Equal(0, await ctx.Db.EquipmentPickupReceipts.CountAsync());
    }

    [Fact]
    public async Task The_same_device_cannot_be_in_two_active_pickups_and_a_withdrawn_receipt_frees_it()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx);
        var first = await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(await ItemAsync(ctx, o, 0)), None);
        Assert.True(first.Succeeded);

        var again = await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(await ItemAsync(ctx, o, 0)), None);
        Assert.Equal(AfterSalesErrorCodes.EquipmentAlreadyOffSite, again.ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ReasonRequired, (await ctx.Pickups().CancelAsync(o.H.TechnicianId, o.VisitId, first.Value!.ReceiptId, " ", None)).ErrorCode);
        var cancelled = await ctx.Pickups().CancelAsync(o.H.TechnicianId, o.VisitId, first.Value!.ReceiptId, "Customer prefers an on-site attempt", None);
        Assert.Equal((PickupReceiptStatuses.Cancelled, PickupItemStatuses.Cancelled), (cancelled.Value!.Status, cancelled.Value.Items.Single().Status));
        // A cancelled receipt cannot be acknowledged; the device can be picked up again.
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().AcknowledgeAsync(o.H.CustomerId, first.Value.ReceiptId, null, None)).ErrorCode);
        Assert.True((await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(await ItemAsync(ctx, o, 0)), None)).Succeeded);
        Assert.Equal(2, await ctx.Db.EquipmentPickupReceipts.CountAsync());   // the withdrawn receipt is kept
    }

    [Fact]
    public async Task Only_the_requests_customer_sees_and_acknowledges_a_receipt_and_only_once()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx);
        var created = (await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, Pickup(await ItemAsync(ctx, o, 0)), None)).Value!;
        var stranger = await ctx.Installation.Scheduling.Inner.SeedUserAsync("Other customer");

        Assert.Equal(AfterSalesErrorCodes.PickupReceiptNotFound, (await ctx.Pickups().AcknowledgeAsync(stranger.Id, created.ReceiptId, null, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PickupReceiptNotFound, (await ctx.Pickups().GetForCustomerAsync(stranger.Id, created.ReceiptId, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.RequestNotFound, (await ctx.Pickups().ListForCustomerAsync(stranger.Id, o.RequestId, None)).ErrorCode);
        Assert.True((await ctx.Pickups().AcknowledgeAsync(o.H.CustomerId, created.ReceiptId, "ok", None)).Succeeded);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().AcknowledgeAsync(o.H.CustomerId, created.ReceiptId, "again", None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().CancelAsync(o.H.TechnicianId, o.VisitId, created.ReceiptId, "too late", None)).ErrorCode);
        var mine = (await ctx.Pickups().GetForCustomerAsync(o.H.CustomerId, created.ReceiptId, None)).Value!;
        Assert.Equal(PickupReceiptStatuses.Confirmed, mine.Status);
        Assert.Null(mine.Items.Single().Replacement);
    }

    [Fact]
    public async Task A_confirmed_receipt_keeps_its_pickup_facts_and_the_device_identity_cannot_be_edited_while_away()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx);
        var receipt = await PickedUpAsync(ctx, o);
        var before = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync();

        // A Manager data correction of the device is refused while it is off site (no bypass of the serial verification by editing the asset).
        var correction = await ctx.Manager().CorrectAssetAsync(o.H.ManagerId, o.Devices[0].Id, new AssetCorrection(null, null, "OTHER-SERIAL", null, null, "typo"), None);
        Assert.Equal(AfterSalesErrorCodes.EquipmentOffSite, correction.ErrorCode);
        // Tracking adds facts; the pickup facts stay.
        var tracked = await ctx.Pickups().UpdateTrackingAsync(o.H.AdminId, receipt.ReceiptId, new OffSiteTrackingInput("RMA-2026-0042", Later(30), receipt.Revision), None);
        Assert.True(tracked.Succeeded, tracked.Message);
        Assert.Equal(AfterSalesErrorCodes.StaleRevision,
            (await ctx.Pickups().UpdateTrackingAsync(o.H.AdminId, receipt.ReceiptId, new OffSiteTrackingInput("RMA-X", null, receipt.Revision), None)).ErrorCode);
        var after = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync();
        Assert.Equal((before.OriginalSerialNumber, before.OriginalManufacturer, before.PhysicalCondition, before.EquipmentPhotoEvidenceId),
            (after.OriginalSerialNumber, after.OriginalManufacturer, after.PhysicalCondition, after.EquipmentPhotoEvidenceId));
        var stored = await ctx.Db.EquipmentPickupReceipts.AsNoTracking().SingleAsync();
        Assert.Equal(("RMA-2026-0042", receipt.PickedUpAt.ToUniversalTime()), (stored.ManufacturerReference, stored.PickedUpAt));
    }

    // ================================================================== completion guards

    [Fact]
    public async Task A_request_with_a_device_away_cannot_be_completed_cancelled_or_stopped()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx);
        await PickedUpAsync(ctx, o);

        Assert.Equal(AfterSalesErrorCodes.EquipmentOffSite, (await ctx.Manager().StopWorkAsync(o.H.ManagerId, o.RequestId, "customer moved", None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.EquipmentOffSite, (await ctx.Customer().CancelAsync(o.H.CustomerId, o.RequestId, "changed my mind", None)).ErrorCode);
        // Before the Manager records that the device is back (2026-12-12): the customer cannot book its return, so no return visit exists either.
        Assert.Equal(AfterSalesErrorCodes.ReturnNotReady,
            (await ctx.Pickups().BookReturnAsync(o.H.CustomerId, o.RequestId, new ReturnBookingInput(null, Later(20), null), None)).ErrorCode);
        Assert.Equal(ServiceRequestStatuses.ReadyForWork, (await RequestAsync(ctx, o.RequestId)).Status);
    }

    // ================================================================== anti-substitution and replacement

    [Fact]
    public async Task An_unexplained_serial_mismatch_is_refused_audited_and_changes_nothing()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx, deviceCount: 2);
        var receipt = await PickedUpAsync(ctx, o);   // only the first panel left the site
        var item = receipt.Items.Single();
        ctx.Clock.Now = Later(15).ToUniversalTime();
        Assert.True((await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, item.PickupItemId, new OffSiteOutcomeInput("REPAIRED", null, null), None)).Succeeded);
        var visit = await ReinstallationVisitAsync(ctx, o);
        var revision = (await RequestAsync(ctx, o.RequestId)).Revision;

        // The serial of the neighbouring panel (registered on the same roof) is not the device that was taken.
        var mismatch = await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, item.PickupItemId, await ReturnAsync(ctx, o, o.Devices[1].SerialNumber!), None);

        Assert.Equal(AfterSalesErrorCodes.SerialMismatch, mismatch.ErrorCode);
        var stored = await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync();
        Assert.Equal((PickupItemStatuses.UnderRepair, (string?)null, (DateTimeOffset?)null), (stored.Status, stored.ReturnedSerialNumber, stored.ReinstalledAt));
        Assert.Equal(revision, (await RequestAsync(ctx, o.RequestId)).Revision);
        var audit = await ctx.Db.AfterSalesEvents.AsNoTracking().SingleAsync(e => e.EventType == "EQUIPMENT_RETURN_SERIAL_MISMATCH");
        Assert.Contains(o.Devices[1].SerialNumber!, audit.Detail);
        Assert.Equal(o.H.TechnicianId, audit.ActorUserId);
        Assert.Equal(2, await ctx.Db.InstalledAssets.CountAsync(a => a.Id == o.Devices[0].Id || a.Id == o.Devices[1].Id));
    }

    [Fact]
    public async Task A_free_replacement_after_a_failed_repair_is_registered_by_a_manager_with_evidence_and_keeps_the_original_as_history()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx);
        var receipt = await PickedUpAsync(ctx, o);
        var item = receipt.Items.Single();
        var original = o.Devices[0];
        var neighbour = (await DevicesAsync(ctx, o.H)).First(a => a.AssetType == AssetTypes.Panel && a.Id != original.Id);
        ctx.Clock.Now = Later(15).ToUniversalTime();
        var evidence = await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence);
        var approval = new ReplacementApprovalInput("Jinko", "Tiger Neo", "jk900001", "550 W mono, same frame", "Manufacturer RMA: cell defect", evidence);

        // 2026-12-14: the free replacement is the backend's decision at the failed repair, so a device cannot be registered before NOT_REPAIRED is recorded.
        Assert.Equal(SmartSolar.Modules.Warranty.WarrantyErrorCodes.ReplacementNotEligible,
            (await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item.PickupItemId, approval, None)).ErrorCode);
        await NotRepairedAsync(ctx, o.H.ManagerId, item.PickupItemId);

        // Required facts and the evidence's uploader; the free replacement is the original's catalog product (another model typed is refused).
        Assert.Equal(AfterSalesErrorCodes.EvidenceRequired, (await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item.PickupItemId, approval with { EvidenceFileId = null }, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ReplacementProductIncompatible,
            (await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item.PickupItemId, approval with { Model = "Tiger Neo 550" }, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item.PickupItemId, approval with { SerialNumber = "" }, None)).ErrorCode);
        // Business V3: only a Manager approves; another Manager cannot use evidence they did not upload.
        Assert.Equal(AfterSalesErrorCodes.RoleNotAuthorized, (await ctx.Pickups().ApproveReplacementAsync(o.H.TechnicianId, item.PickupItemId, approval, None)).ErrorCode);
        var otherManager = await ctx.Installation.Scheduling.SeedStaffAsync("Other manager", SmartSolar.Modules.Identity.Constants.RoleCodes.Manager);
        Assert.Equal(FileErrorCodes.NotOwned, (await ctx.Pickups().ApproveReplacementAsync(otherManager.Id, item.PickupItemId, approval, None)).ErrorCode);
        // A serial already registered (another device of this roof) or the original itself is refused.
        Assert.Equal(AfterSalesErrorCodes.DuplicateSerial, (await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item.PickupItemId,
            approval with { Manufacturer = neighbour.Manufacturer, SerialNumber = neighbour.SerialNumber }, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item.PickupItemId,
            approval with { Manufacturer = original.Manufacturer, SerialNumber = original.SerialNumber }, None)).ErrorCode);

        var approved = await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item.PickupItemId, approval, None);
        Assert.True(approved.Succeeded, approved.Message);
        var replacement = approved.Value!.Items.Single().Replacement!;
        Assert.Equal(("JINKO", "JK900001", o.H.ManagerId), (replacement.Manufacturer, replacement.SerialNumber, replacement.ApprovedByUserId));
        Assert.Equal(OffSiteRepairOutcomes.ReplacedByManufacturer, approved.Value.Items.Single().RepairOutcome);
        // Final for the device: no second approval, no other outcome.
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, item.PickupItemId,
            approval with { SerialNumber = "JK900002", EvidenceFileId = await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence) }, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.InvalidState,
            (await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, item.PickupItemId, new OffSiteOutcomeInput("REPAIRED", null, null), None)).ErrorCode);
        // The customer's view hides the approving staff member.
        Assert.Null((await ctx.Pickups().GetForCustomerAsync(o.H.CustomerId, receipt.ReceiptId, None)).Value!.Items.Single().Replacement!.ApprovedByUserId);

        // On site: the original serial is now a mismatch, the approved replacement is accepted.
        var visit = await ReinstallationVisitAsync(ctx, o);
        Assert.Equal(AfterSalesErrorCodes.SerialMismatch,
            (await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, item.PickupItemId, await ReturnAsync(ctx, o, original.SerialNumber!), None)).ErrorCode);
        var verified = await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, item.PickupItemId, await ReturnAsync(ctx, o, "JK900001"), None);
        Assert.True(verified.Succeeded, verified.Message);
        var replaced = verified.Value!.Items.Single();
        Assert.Equal(PickupItemStatuses.Replaced, replaced.Status);
        var newAsset = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == replaced.ReplacementAssetId);
        Assert.Equal(("JK900001", InstalledAssetStatuses.PendingAcceptance, (Guid?)original.Id, (Guid?)o.RequestId),
            (newAsset.SerialNumber, newAsset.Status, newAsset.ReplacesAssetId, newAsset.ServiceRequestId));
        Assert.Null(newAsset.WarrantyMonths);   // the warranty is never restarted or invented

        Assert.True((await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, visit, "Replacement installed",
            [new ItemResultInput(o.ItemIds[0], "manufacturer replacement installed", null)], [], null, None)).Succeeded);
        Assert.True((await ctx.Customer().DecideCompletionAsync(o.H.CustomerId, o.RequestId, true, null, null, None)).Succeeded);
        // Acceptance activates the replacement; the original stays, serial unchanged, as REPLACED history.
        var oldRow = await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == original.Id);
        Assert.Equal((original.SerialNumber, InstalledAssetStatuses.Replaced), (oldRow.SerialNumber, oldRow.Status));
        Assert.Equal(InstalledAssetStatuses.Active, (await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == newAsset.Id)).Status);
        Assert.Contains(await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.SubjectId == original.Id).Select(e => e.EventType).ToListAsync(),
            t => t == "MANUFACTURER_REPLACEMENT_APPROVED");
    }

    [Fact]
    public async Task The_same_replacement_serial_cannot_be_approved_for_two_devices()
    {
        await using var ctx = Create();
        var o = await RepairVisitAsync(ctx, deviceCount: 2);
        var receipt = await PickedUpAsync(ctx, o, count: 2);
        ctx.Clock.Now = Later(15).ToUniversalTime();
        var first = receipt.Items[0];
        var second = receipt.Items[1];
        await NotRepairedAsync(ctx, o.H.ManagerId, first.PickupItemId);
        await NotRepairedAsync(ctx, o.H.ManagerId, second.PickupItemId);
        Assert.True((await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, first.PickupItemId, new ReplacementApprovalInput("Jinko", "Tiger Neo", "R-1", "550 W", "RMA",
            await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence)), None)).Succeeded);

        var conflict = await ctx.Pickups().ApproveReplacementAsync(o.H.ManagerId, second.PickupItemId, new ReplacementApprovalInput("JINKO", "Tiger Neo", "r-1", "550 W", "RMA",
            await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence)), None);
        Assert.Equal(AfterSalesErrorCodes.DuplicateSerial, conflict.ErrorCode);
        Assert.Null((await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == second.PickupItemId)).ReplacementSerialNumber);
    }
}
