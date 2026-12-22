using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Flow 3 off-site warranty and repair scenarios that complete the Normal / Abnormal / Boundary coverage (2026-12-14 unit-test expansion): the failed
/// repair of a device not entitled to a free replacement — the unrepaired return authorized by a Manager, marked ready, booked by the customer, verified by
/// serial and acknowledged by the customer — the paid replacement bought through a NEW contract at the return visit, the serial check and the outcome
/// window. Test names carry the scenario kind (<c>_N_</c>, <c>_A_</c>, <c>_B_</c>) of the function their prefix names. Production handlers wired as in
/// production (diagnosis service injected) on SQLite with a fixed clock; data is SYNTHETIC.
/// </summary>
public sealed class OffSiteReturnClosureTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>A paid (chargeable) repair taken off site and recorded NOT_REPAIRED on day 15: not entitled to a free replacement.</summary>
    private static async Task<(OffSiteRepairTests.OffSite O, Guid Item)> FailedChargeableRepairAsync(AfterSalesTestContext ctx)
    {
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, ItemCoverages.Chargeable);
        var item = (await OffSiteRepairTests.PickedUpAsync(ctx, o)).Items.Single().PickupItemId;
        ctx.Clock.Now = Later(15).ToUniversalTime();
        await OffSiteRepairTests.NotRepairedAsync(ctx, o.H.ManagerId, item);
        return (o, item);
    }

    /// <summary>The failed device's unrepaired return authorized by the Manager (it is then ready to be booked).</summary>
    internal static async Task<(OffSiteRepairTests.OffSite O, Guid Item)> UnrepairedReturnAuthorizedAsync(AfterSalesTestContext ctx)
    {
        var (o, item) = await FailedChargeableRepairAsync(ctx);
        var authorized = await ctx.Pickups().AuthorizeUnrepairedReturnAsync(o.H.ManagerId, item, "Customer keeps the original panel", None);
        Assert.True(authorized.Succeeded, authorized.Message);
        return (o, item);
    }

    /// <summary>The authorized unrepaired device handed back at the started return visit (original serial verified).</summary>
    private static async Task<(OffSiteRepairTests.OffSite O, Guid Item, Guid Visit)> ReturnedUnrepairedAsync(AfterSalesTestContext ctx)
    {
        var (o, item) = await UnrepairedReturnAuthorizedAsync(ctx);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var verified = await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, item, await OffSiteRepairTests.ReturnAsync(ctx, o, o.Devices[0].SerialNumber!), None);
        Assert.True(verified.Succeeded, verified.Message);
        return (o, item, visit);
    }

    private static async Task<EquipmentPickupItem> PickupItemAsync(AfterSalesTestContext ctx, Guid id)
        => await ctx.Db.EquipmentPickupItems.AsNoTracking().SingleAsync(i => i.Id == id);

    private static async Task<int> EventsAsync(AfterSalesTestContext ctx, string type)
        => await ctx.Db.AfterSalesEvents.AsNoTracking().CountAsync(e => e.EventType == type);

    // ================================================================== AuthorizeUnrepairedReturnAsync

    [Fact]
    public async Task AuthorizeUnrepairedReturn_N_the_manager_authorizes_the_return_of_a_failed_device_and_it_is_ready_for_booking()
    {
        await using var ctx = Create();
        var (o, item) = await FailedChargeableRepairAsync(ctx);

        var authorized = await ctx.Pickups().AuthorizeUnrepairedReturnAsync(o.H.ManagerId, item, "  Customer keeps the original panel  ", None);

        Assert.True(authorized.Succeeded, authorized.Message);
        var stored = await PickupItemAsync(ctx, item);
        Assert.Equal((ctx.Clock.GetUtcNow(), o.H.ManagerId, "Customer keeps the original panel"),
            (stored.UnrepairedReturnAuthorizedAt!.Value, stored.UnrepairedReturnAuthorizedByUserId!.Value, stored.UnrepairedReturnReason));
        Assert.Equal((ctx.Clock.GetUtcNow(), (string?)null, (string?)null), (stored.ReturnReadyAt!.Value, stored.ReplacementSerialNumber, stored.ReplacementFunding));
        Assert.Contains(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == o.H.CustomerId).Select(n => n.Type).ToListAsync(),
            t => t == "UNREPAIRED_RETURN_AUTHORIZED");
        Assert.Equal(1, await EventsAsync(ctx, "UNREPAIRED_RETURN_AUTHORIZED"));
    }

    [Fact]
    public async Task AuthorizeUnrepairedReturn_A_a_device_without_a_failed_repair_a_missing_reason_or_a_non_manager_is_refused()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, ItemCoverages.Chargeable);
        var item = (await OffSiteRepairTests.PickedUpAsync(ctx, o)).Items.Single().PickupItemId;

        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().AuthorizeUnrepairedReturnAsync(o.H.ManagerId, item, "No outcome yet", None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ReasonRequired, (await ctx.Pickups().AuthorizeUnrepairedReturnAsync(o.H.ManagerId, item, "   ", None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.RoleNotAuthorized, (await ctx.Pickups().AuthorizeUnrepairedReturnAsync(o.H.TechnicianId, item, "Not my decision", None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PickupItemNotFound, (await ctx.Pickups().AuthorizeUnrepairedReturnAsync(o.H.ManagerId, Guid.NewGuid(), "Unknown", None)).ErrorCode);
        Assert.Null((await PickupItemAsync(ctx, item)).UnrepairedReturnAuthorizedAt);
    }

    [Fact]
    public async Task AuthorizeUnrepairedReturn_B_a_reason_longer_than_1000_characters_is_kept_to_1000_and_a_repeat_changes_nothing()
    {
        await using var ctx = Create();
        var (o, item) = await FailedChargeableRepairAsync(ctx);
        var reason = new string('r', 999) + "E" + "overflow";

        Assert.True((await ctx.Pickups().AuthorizeUnrepairedReturnAsync(o.H.ManagerId, item, reason, None)).Succeeded);
        var first = await PickupItemAsync(ctx, item);
        ctx.Clock.Now = ctx.Clock.Now.AddMinutes(5);
        var again = await ctx.Pickups().AuthorizeUnrepairedReturnAsync(o.H.ManagerId, item, "Another reason", None);

        Assert.True(again.Succeeded, again.Message);
        var stored = await PickupItemAsync(ctx, item);
        Assert.Equal(1000, stored.UnrepairedReturnReason!.Length);
        Assert.EndsWith("E", stored.UnrepairedReturnReason);
        Assert.Equal((first.UnrepairedReturnAuthorizedAt, first.ReturnReadyAt), (stored.UnrepairedReturnAuthorizedAt, stored.ReturnReadyAt));
        Assert.Equal(1, await EventsAsync(ctx, "UNREPAIRED_RETURN_AUTHORIZED"));
    }

    // ================================================================== MarkReadyForReturnAsync

    [Fact]
    public async Task MarkReadyForReturn_A_a_device_without_a_decided_outcome_or_a_non_manager_cannot_be_marked_ready()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var item = (await OffSiteRepairTests.PickedUpAsync(ctx, o)).Items.Single().PickupItemId;

        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().MarkReadyForReturnAsync(o.H.ManagerId, item, None)).ErrorCode);   // no outcome yet
        Assert.Equal(AfterSalesErrorCodes.RoleNotAuthorized, (await ctx.Pickups().MarkReadyForReturnAsync(o.H.CustomerId, item, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PickupItemNotFound, (await ctx.Pickups().MarkReadyForReturnAsync(o.H.ManagerId, Guid.NewGuid(), None)).ErrorCode);
        Assert.Null((await PickupItemAsync(ctx, item)).ReturnReadyAt);
        Assert.Equal(0, await EventsAsync(ctx, "EQUIPMENT_READY_FOR_RETURN"));
    }

    [Fact]
    public async Task MarkReadyForReturn_B_a_device_already_ready_after_the_unrepaired_return_is_not_marked_or_notified_again()
    {
        await using var ctx = Create();
        var (o, item) = await UnrepairedReturnAuthorizedAsync(ctx);
        var readyAt = (await PickupItemAsync(ctx, item)).ReturnReadyAt;
        Assert.NotNull(readyAt);
        ctx.Clock.Now = ctx.Clock.Now.AddHours(1);

        var marked = await ctx.Pickups().MarkReadyForReturnAsync(o.H.ManagerId, item, None);

        Assert.True(marked.Succeeded, marked.Message);
        Assert.Equal(readyAt, (await PickupItemAsync(ctx, item)).ReturnReadyAt);
        Assert.Equal(0, await EventsAsync(ctx, "EQUIPMENT_READY_FOR_RETURN"));
        Assert.Empty(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.Type == EquipmentPickupHandlers.ReturnReadyNotification).ToListAsync());
    }

    // ================================================================== BookReturnAsync

    [Fact]
    public async Task BookReturn_N_the_customer_books_the_return_of_a_ready_device_and_the_dispatchers_are_asked_to_schedule_it()
    {
        await using var ctx = Create();
        var (o, item) = await UnrepairedReturnAuthorizedAsync(ctx);

        var booked = await ctx.Pickups().BookReturnAsync(o.H.CustomerId, o.RequestId, new ReturnBookingInput(null, Later(20), "Afternoon is fine"), None);

        Assert.True(booked.Succeeded, booked.Message);
        var stored = await PickupItemAsync(ctx, item);
        Assert.Equal((ctx.Clock.GetUtcNow(), Later(20).ToUniversalTime()), (stored.ReturnBookedAt!.Value, stored.ReturnPreferredStartsAt!.Value));
        Assert.NotNull(stored.ReturnBookingId);
        Assert.Equal(Later(20).ToUniversalTime(), (await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == o.RequestId)).PreferredStartsAt!.Value.ToUniversalTime());
        Assert.Equal(1, await EventsAsync(ctx, "EQUIPMENT_RETURN_BOOKED"));
        Assert.Contains(await ctx.Db.AfterSalesNotifications.AsNoTracking().Where(n => n.RecipientUserId == o.H.AdminId).Select(n => n.Type).ToListAsync(),
            t => t == "EQUIPMENT_RETURN_BOOKED");
    }

    [Fact]
    public async Task BookReturn_B_a_preferred_time_of_exactly_now_is_refused_and_one_minute_later_is_booked()
    {
        await using var ctx = Create();
        var (o, item) = await UnrepairedReturnAuthorizedAsync(ctx);
        var now = ctx.Clock.GetUtcNow();

        Assert.Equal(AfterSalesErrorCodes.ValidationFailed,
            (await ctx.Pickups().BookReturnAsync(o.H.CustomerId, o.RequestId, new ReturnBookingInput(null, now, null), None)).ErrorCode);
        Assert.Null((await PickupItemAsync(ctx, item)).ReturnBookedAt);
        var booked = await ctx.Pickups().BookReturnAsync(o.H.CustomerId, o.RequestId, new ReturnBookingInput([item], now.AddMinutes(1), null), None);

        Assert.True(booked.Succeeded, booked.Message);
        Assert.Equal(now.AddMinutes(1), (await PickupItemAsync(ctx, item)).ReturnPreferredStartsAt);
    }

    // ================================================================== AcknowledgeReturnAsync / AllUnrepairedReturnsAcknowledgedAsync

    [Fact]
    public async Task AcknowledgeReturn_N_the_customer_confirms_receiving_the_device_handed_back_unrepaired()
    {
        await using var ctx = Create();
        var (o, item, _) = await ReturnedUnrepairedAsync(ctx);
        Assert.Equal(PickupItemStatuses.Returned, (await PickupItemAsync(ctx, item)).Status);

        var acknowledged = await ctx.Pickups().AcknowledgeReturnAsync(o.H.CustomerId, item, "Received the original panel", None);

        Assert.True(acknowledged.Succeeded, acknowledged.Message);
        var stored = await PickupItemAsync(ctx, item);
        Assert.Equal((ctx.Clock.GetUtcNow(), "Received the original panel"), (stored.ReturnAcknowledgedAt!.Value, stored.ReturnAcknowledgementNote));
        Assert.Equal(1, await EventsAsync(ctx, "EQUIPMENT_RETURN_ACKNOWLEDGED"));
    }

    [Fact]
    public async Task AcknowledgeReturn_A_a_device_still_off_site_or_another_customers_device_cannot_be_acknowledged()
    {
        await using var ctx = Create();
        var (o, item) = await UnrepairedReturnAuthorizedAsync(ctx);
        var stranger = (await ctx.Installation.Scheduling.Inner.SeedUserAsync("Another customer")).Id;

        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().AcknowledgeReturnAsync(o.H.CustomerId, item, null, None)).ErrorCode);   // not handed back yet
        Assert.Equal(AfterSalesErrorCodes.PickupItemNotFound, (await ctx.Pickups().AcknowledgeReturnAsync(stranger, item, null, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.PickupItemNotFound, (await ctx.Pickups().AcknowledgeReturnAsync(o.H.CustomerId, Guid.NewGuid(), null, None)).ErrorCode);
        Assert.Null((await PickupItemAsync(ctx, item)).ReturnAcknowledgedAt);
    }

    [Fact]
    public async Task AcknowledgeReturn_B_a_note_longer_than_500_characters_is_kept_to_500_and_a_second_acknowledgement_changes_nothing()
    {
        await using var ctx = Create();
        var (o, item, _) = await ReturnedUnrepairedAsync(ctx);

        Assert.True((await ctx.Pickups().AcknowledgeReturnAsync(o.H.CustomerId, item, new string('n', 499) + "E" + "-cut", None)).Succeeded);
        var first = await PickupItemAsync(ctx, item);
        ctx.Clock.Now = ctx.Clock.Now.AddMinutes(10);
        var again = await ctx.Pickups().AcknowledgeReturnAsync(o.H.CustomerId, item, "second", None);

        Assert.True(again.Succeeded, again.Message);
        var stored = await PickupItemAsync(ctx, item);
        Assert.Equal((500, first.ReturnAcknowledgedAt), (stored.ReturnAcknowledgementNote!.Length, stored.ReturnAcknowledgedAt));
        Assert.EndsWith("E", stored.ReturnAcknowledgementNote);
        Assert.Equal(1, await EventsAsync(ctx, "EQUIPMENT_RETURN_ACKNOWLEDGED"));
    }

    [Fact]
    public async Task AllUnrepairedReturnsAcknowledged_N_every_unrepaired_device_confirmed_by_the_customer_is_acknowledged()
    {
        await using var ctx = Create();
        var (o, item, _) = await ReturnedUnrepairedAsync(ctx);
        Assert.True((await ctx.Pickups().AcknowledgeReturnAsync(o.H.CustomerId, item, null, None)).Succeeded);

        Assert.True(await ctx.Pickups().AllUnrepairedReturnsAcknowledgedAsync(o.RequestId, null, None));
    }

    [Fact]
    public async Task AllUnrepairedReturns_A_a_device_handed_back_unrepaired_without_the_customers_confirmation_keeps_the_request_open()
    {
        await using var ctx = Create();
        var (o, _, _) = await ReturnedUnrepairedAsync(ctx);

        Assert.False(await ctx.Pickups().AllUnrepairedReturnsAcknowledgedAsync(o.RequestId, null, None));
        Assert.False(await ctx.Pickups().AllUnrepairedReturnsAcknowledgedAsync(o.RequestId, Guid.NewGuid(), None));   // another item's confirmation does not count
    }

    [Fact]
    public async Task AllUnrepairedReturnsAcknowledged_B_the_device_being_confirmed_counts_and_a_request_without_returned_devices_has_nothing_pending()
    {
        await using var ctx = Create();
        var (o, item) = await UnrepairedReturnAuthorizedAsync(ctx);
        Assert.True(await ctx.Pickups().AllUnrepairedReturnsAcknowledgedAsync(o.RequestId, null, None));       // still off site: nothing handed back yet

        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        Assert.True((await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, item, await OffSiteRepairTests.ReturnAsync(ctx, o, o.Devices[0].SerialNumber!), None)).Succeeded);

        Assert.True(await ctx.Pickups().AllUnrepairedReturnsAcknowledgedAsync(o.RequestId, item, None));       // the confirmation being recorded now
    }

    // ================================================================== StartReplacementPurchaseAsync (paid replacement through a new contract)

    [Fact]
    public async Task StartReplacementPurchase_N_at_the_return_visit_the_technician_opens_a_new_purchase_with_the_reused_survey_and_the_original_contract_is_unchanged()
    {
        await using var ctx = Create();
        var (o, item) = await UnrepairedReturnAuthorizedAsync(ctx);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var contractBefore = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == o.H.ContractId);

        var started = await ctx.Pickups().StartReplacementPurchaseAsync(o.H.TechnicianId, visit, item, [], None);

        Assert.True(started.Succeeded, started.Message);
        var purchase = started.Value!;
        Assert.True(purchase.Created);
        var survey = await ctx.Db.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == purchase.SurveyRequestId);
        Assert.Equal((SmartSolar.Modules.PreSurvey.Entities.SurveyRequestSources.ReplacementPurchase, (Guid?)o.RequestId, (Guid?)item),
            (survey.Source, survey.OriginServiceRequestId, survey.OriginPickupItemId));
        // 2026-12-21: no survey appointment — the purchase's survey reuses the original installation's survey and the request is completed at once.
        Assert.Null(purchase.AppointmentId);
        Assert.False(await ctx.Db.TechnicianAppointments.AnyAsync(a => a.SurveyRequestId == purchase.SurveyRequestId));
        Assert.Equal(SmartSolar.Modules.PreSurvey.Enums.SurveyRequestStatus.Completed, survey.Status);
        Assert.Equal(purchase.SurveyReportId, (await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == survey.Id)).Id);
        var contractAfter = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == o.H.ContractId);
        Assert.Equal((contractBefore.Status, contractBefore.TotalAmount, contractBefore.Revision), (contractAfter.Status, contractAfter.TotalAmount, contractAfter.Revision));
        Assert.Equal(o.H.ContractId, purchase.OriginalContractId);
    }

    [Fact]
    public async Task StartReplacementPurchase_A_an_unknown_device_or_another_technician_cannot_open_a_purchase()
    {
        await using var ctx = Create();
        var (o, item) = await UnrepairedReturnAuthorizedAsync(ctx);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var other = (await ctx.Installation.Scheduling.SeedTechnicianAsync("Other technician", SchedulingTestContext.BinhTan)).Id;

        Assert.Equal(AfterSalesErrorCodes.PickupItemNotFound, (await ctx.Pickups().StartReplacementPurchaseAsync(o.H.TechnicianId, visit, Guid.NewGuid(), [], None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await ctx.Pickups().StartReplacementPurchaseAsync(other, visit, item, [], None)).ErrorCode);
        Assert.Empty(await ctx.Db.SurveyRequests.AsNoTracking().Where(s => s.OriginPickupItemId == item).ToListAsync());
    }

    [Fact]
    public async Task StartReplacementPurchase_B_a_second_request_returns_the_open_purchase_instead_of_opening_another()
    {
        await using var ctx = Create();
        var (o, item) = await UnrepairedReturnAuthorizedAsync(ctx);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var first = (await ctx.Pickups().StartReplacementPurchaseAsync(o.H.TechnicianId, visit, item, [], None)).Value!;

        var again = await ctx.Pickups().StartReplacementPurchaseAsync(o.H.TechnicianId, visit, item, [], None);

        Assert.True(again.Succeeded, again.Message);
        Assert.Equal((false, first.SurveyRequestId), (again.Value!.Created, again.Value.SurveyRequestId));
        Assert.Single(await ctx.Db.SurveyRequests.AsNoTracking().Where(s => s.OriginPickupItemId == item).ToListAsync());
        Assert.Equal(1, await EventsAsync(ctx, "REPLACEMENT_PURCHASE_STARTED") / 2);   // one request event + one asset event
    }

    // ================================================================== CheckSerialAsync / RecordOutcomeAsync / VerifyReturnAsync / pickup receipt

    [Fact]
    public async Task CheckSerial_A_an_unknown_serial_is_reported_and_recorded_as_a_mismatch_and_a_blank_serial_or_another_technician_is_refused()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);

        var unknown = await ctx.Pickups().CheckSerialAsync(o.H.TechnicianId, o.VisitId, new SerialCheckInput("not-a-real-serial", null), None);

        Assert.Equal((SerialCheckResults.NotRegistered, "NOT-A-REAL-SERIAL"), (unknown.Value!.Result, unknown.Value.SerialNumber));
        Assert.Null(unknown.Value.Asset);
        Assert.Equal(1, await EventsAsync(ctx, "SERIAL_CHECK_MISMATCH"));
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await ctx.Pickups().CheckSerialAsync(o.H.TechnicianId, o.VisitId, new SerialCheckInput("  ", null), None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await ctx.Pickups().CheckSerialAsync(o.H.CustomerId, o.VisitId, new SerialCheckInput("X", null), None)).ErrorCode);
        Assert.Equal(1, await EventsAsync(ctx, "SERIAL_CHECK_MISMATCH"));
    }

    [Fact]
    public async Task CheckSerial_B_a_serial_typed_in_lower_case_with_spaces_is_the_registered_device_of_this_installation()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var device = o.Devices[0];

        var checkedSerial = await ctx.Pickups().CheckSerialAsync(o.H.TechnicianId, o.VisitId, new SerialCheckInput("  " + device.SerialNumber!.ToLowerInvariant() + "  ", null), None);

        Assert.True(checkedSerial.Succeeded, checkedSerial.Message);
        Assert.Equal((SerialCheckResults.Match, device.SerialNumber!.ToUpperInvariant(), device.Id),
            (checkedSerial.Value!.Result, checkedSerial.Value.SerialNumber, checkedSerial.Value.Asset!.AssetId));
        Assert.Equal(0, await EventsAsync(ctx, "SERIAL_CHECK_MISMATCH"));
    }

    [Fact]
    public async Task RecordOutcome_B_the_device_may_be_back_exactly_now_but_not_one_minute_in_the_future()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var item = (await OffSiteRepairTests.PickedUpAsync(ctx, o)).Items.Single().PickupItemId;
        ctx.Clock.Now = Later(18).ToUniversalTime();
        var now = ctx.Clock.GetUtcNow();

        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, item,
            new OffSiteOutcomeInput("REPAIRED", now.AddMinutes(1), "Back tomorrow?"), None)).ErrorCode);
        Assert.Null((await PickupItemAsync(ctx, item)).RepairOutcome);
        var recorded = await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, item, new OffSiteOutcomeInput("REPAIRED", now, "Back from the manufacturer"), None);

        Assert.True(recorded.Succeeded, recorded.Message);
        var stored = await PickupItemAsync(ctx, item);
        Assert.Equal((OffSiteRepairOutcomes.Repaired, now), (stored.RepairOutcome, stored.ReceivedBackAt!.Value));
    }

    [Fact]
    public async Task VerifyReturn_B_the_original_serial_typed_with_spaces_and_another_case_is_accepted()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var item = (await OffSiteRepairTests.PickedUpAsync(ctx, o)).Items.Single().PickupItemId;
        ctx.Clock.Now = Later(18).ToUniversalTime();
        Assert.True((await ctx.Pickups().RecordOutcomeAsync(o.H.ManagerId, item, new OffSiteOutcomeInput("REPAIRED", null, "Cells replaced"), None)).Succeeded);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var typed = " " + o.Devices[0].SerialNumber!.ToLowerInvariant() + "  ";

        var returned = await ctx.Pickups().VerifyReturnAsync(o.H.TechnicianId, visit, item, await OffSiteRepairTests.ReturnAsync(ctx, o, typed), None);

        Assert.True(returned.Succeeded, returned.Message);
        Assert.Equal(PickupItemStatuses.Returned, (await PickupItemAsync(ctx, item)).Status);
        Assert.Equal(0, await EventsAsync(ctx, "EQUIPMENT_RETURN_SERIAL_MISMATCH"));
    }

    [Fact]
    public async Task CreatePickup_B_a_device_condition_of_exactly_500_characters_is_kept_whole_and_a_longer_one_is_cut_to_500()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx, deviceCount: 2);
        var exact = new string('c', 499) + "E";
        var first = await OffSiteRepairTests.ItemAsync(ctx, o, 0) with { PhysicalCondition = exact };
        var second = await OffSiteRepairTests.ItemAsync(ctx, o, 1) with { PhysicalCondition = exact + "-cut" };

        var created = await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, OffSiteRepairTests.Pickup(first, second), None);

        Assert.True(created.Succeeded, created.Message);
        var stored = await ctx.Db.EquipmentPickupItems.AsNoTracking().OrderBy(i => i.OriginalSerialNumber).ToListAsync();
        Assert.Equal(2, stored.Count);
        Assert.All(stored, i => Assert.Equal(exact, i.PhysicalCondition));
    }

    [Fact]
    public async Task AcknowledgePickup_B_a_note_longer_than_500_characters_is_kept_to_500_and_a_second_acknowledgement_is_refused()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var created = await ctx.Pickups().CreateAsync(o.H.TechnicianId, o.VisitId, OffSiteRepairTests.Pickup(await OffSiteRepairTests.ItemAsync(ctx, o, 0)), None);
        var receiptId = created.Value!.ReceiptId;

        var acknowledged = await ctx.Pickups().AcknowledgeAsync(o.H.CustomerId, receiptId, new string('a', 499) + "E" + "-cut", None);

        Assert.True(acknowledged.Succeeded, acknowledged.Message);
        var receipt = await ctx.Db.EquipmentPickupReceipts.AsNoTracking().SingleAsync(r => r.Id == receiptId);
        Assert.Equal((PickupReceiptStatuses.Confirmed, 500), (receipt.Status, receipt.CustomerAcknowledgementNote!.Length));
        Assert.EndsWith("E", receipt.CustomerAcknowledgementNote);
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().AcknowledgeAsync(o.H.CustomerId, receiptId, "again", None)).ErrorCode);
    }

    [Fact]
    public async Task CheckSerial_N_the_exact_serial_of_a_device_of_this_installation_is_a_match_and_records_no_mismatch()
    {
        await using var ctx = Create();
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var device = o.Devices[0];

        var checkedSerial = await ctx.Pickups().CheckSerialAsync(o.H.TechnicianId, o.VisitId, new SerialCheckInput(device.SerialNumber, device.Manufacturer), None);

        Assert.True(checkedSerial.Succeeded, checkedSerial.Message);
        Assert.Equal((SerialCheckResults.Match, device.Id), (checkedSerial.Value!.Result, checkedSerial.Value.Asset!.AssetId));
        Assert.Equal(0, await EventsAsync(ctx, "SERIAL_CHECK_MISMATCH"));
    }
}
