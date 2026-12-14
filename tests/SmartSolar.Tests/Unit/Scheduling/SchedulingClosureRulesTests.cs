using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Scheduling.Constants;
using SmartSolar.Modules.Scheduling.Dispatch;
using SmartSolar.Modules.Scheduling.PreSurveyAppointments;
using SmartSolar.Modules.Scheduling.Zones;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.SchedulingTestContext;

namespace SmartSolar.Tests.Unit.Scheduling;

/// <summary>
/// Flow 1 scenarios that complete the Normal / Abnormal / Boundary coverage of the booking, dispatch, rescheduling, assignment and operational-zone
/// rules (2026-12-14 unit-test expansion). Each test name carries its scenario kind: <c>_N_</c> normal, <c>_A_</c> abnormal, <c>_B_</c> boundary.
/// SQLite + fixed clock; data is SYNTHETIC.
/// </summary>
public sealed class SchedulingClosureRulesTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    // ------------------------------------------------------------------ dispatch candidates

    [Fact]
    public async Task CandidatesAsync_A_an_unknown_request_a_past_start_or_a_start_beyond_the_booking_horizon_lists_nobody()
    {
        await using var ctx = Create();
        await ctx.SeedStaffAsync("Dispatch manager", RoleCodes.Manager);
        var request = await ctx.SeedSurveyRequestAsync(null, "Uncovered customer", communeCode: BenThanh);
        var created = await ctx.Dispatch().CreateAsync(new CreateDispatchRequestCommand(request.Customer.Id, request.Request.Id,
            [new PreferredWindowInput(At(8), At(17))], "Please call first"), None);
        Assert.True(created.Succeeded, created.Message);

        Assert.Equal(DispatchErrorCodes.DispatchRequestNotFound, (await ctx.Dispatch().CandidatesAsync(Guid.NewGuid(), At(9), None)).ErrorCode);
        Assert.Equal(SchedulingErrorCodes.InvalidBookingTime,
            (await ctx.Dispatch().CandidatesAsync(created.Value!.DispatchRequestId, ctx.Clock.GetUtcNow().AddHours(-1), None)).ErrorCode);   // in the past
        Assert.Equal(SchedulingErrorCodes.InvalidBookingTime,
            (await ctx.Dispatch().CandidatesAsync(created.Value.DispatchRequestId, ctx.Clock.GetUtcNow().AddDays(400), None)).ErrorCode);   // beyond the horizon
    }

    // ------------------------------------------------------------------ customer reschedule lead time

    [Fact]
    public async Task Reschedule_B_exactly_the_change_lead_before_the_start_is_too_late_and_one_minute_earlier_is_allowed()
    {
        await using var ctx = Create();
        await ctx.SeedTechnicianAsync("Tech", BinhTan);
        var request = await ctx.SeedSurveyRequestAsync(BinhTan);
        await ctx.BookAsync(request, At(13));
        var lead = (await ctx.Eligibility().PolicyAsync(None)).CustomerChangeLeadMinutes;

        ctx.Clock.Now = At(13).AddMinutes(-lead).ToUniversalTime();                         // exactly the lead: refused
        var refused = await ctx.Reschedule().HandleAsync(new RescheduleSurveyAppointmentCommand(request.Customer.Id, request.Request.Id, At(15), null), None);
        Assert.Equal(SchedulingErrorCodes.InvalidBookingState, refused.ErrorCode);
        Assert.Equal(At(13), (await ctx.ActiveAppointmentAsync(request.Request.Id)).StartsAt);

        ctx.Clock.Now = At(13).AddMinutes(-lead - 1).ToUniversalTime();                    // one minute before the cut-off: allowed
        var moved = await ctx.Reschedule().HandleAsync(new RescheduleSurveyAppointmentCommand(request.Customer.Id, request.Request.Id, At(15), null), None);
        Assert.True(moved.Succeeded, moved.Message);
        Assert.Equal(At(15).ToUniversalTime(), (await ctx.ActiveAppointmentAsync(request.Request.Id)).StartsAt.ToUniversalTime());
    }

    // ------------------------------------------------------------------ staff assignment

    [Fact]
    public async Task AssignTechnician_B_a_reason_longer_than_500_characters_is_stored_cut_to_exactly_500()
    {
        await using var ctx = Create();
        var tech = await ctx.SeedTechnicianAsync("Tech", BinhTan);
        var request = await ctx.SeedSurveyRequestAsync(BinhTan);
        var appointment = await ctx.BookAsync(request, At(9));
        var owner = await ctx.ClaimAsync(request);
        var reason = "  " + new string('r', 499) + "Xtail" + "  ";                         // 504 characters once trimmed

        var assigned = await ctx.Assign().HandleAsync(new AssignTechnicianCommand(owner.Id, request.Request.Id, tech.Id, reason, appointment.Revision), None);

        Assert.True(assigned.Succeeded, assigned.Message);
        var stored = await ctx.AppointmentAsync(appointment.Id);
        Assert.Equal(500, stored.AssignmentReason!.Length);
        Assert.Equal(new string('r', 499) + "X", stored.AssignmentReason);
        Assert.Equal((AppointmentStatuses.Assigned, tech.Id), (stored.Status, stored.AssignedTechnicianUserId!.Value));
    }

    // ------------------------------------------------------------------ operational zones

    [Fact]
    public async Task CreateZone_B_the_shortest_and_the_longest_valid_codes_are_created_normalized()
    {
        await using var ctx = Create();
        var admin = await ctx.ZoneAdminIdAsync();
        var longest = "Z" + new string('9', ZoneCodeFormat.MaxLength - 1);

        var shortest = await ctx.Zones().CreateAsync(new CreateZoneCommand(admin, " q1 ", "Quận 1", true, true, null), None);
        var widest = await ctx.Zones().CreateAsync(new CreateZoneCommand(admin, longest.ToLowerInvariant(), "Longest code", false, false, null), None);

        Assert.True(shortest.Succeeded, shortest.Message);
        Assert.Equal("Q1", shortest.Value!.Code);
        Assert.True(widest.Succeeded, widest.Message);
        Assert.Equal((longest, false, false), (widest.Value!.Code, widest.Value.IsActive, widest.Value.IsServiceable));
        Assert.True(new CreateZoneCommandValidator().Validate(new CreateZoneCommand(admin, "Q1", "x", true, true, null)).IsValid);
        Assert.True(new CreateZoneCommandValidator().Validate(new CreateZoneCommand(admin, longest, "x", true, true, null)).IsValid);
        Assert.False(new CreateZoneCommandValidator().Validate(new CreateZoneCommand(admin, longest + "9", "x", true, true, null)).IsValid);
    }

    [Fact]
    public async Task UpdateZone_B_deactivation_is_allowed_as_soon_as_the_last_blocking_appointment_is_cancelled()
    {
        await using var ctx = Create();
        await ctx.SeedTechnicianAsync("Tech", BinhTan);
        var request = await ctx.SeedSurveyRequestAsync(BinhTan);
        var appointment = await ctx.BookAsync(request, At(9));
        var zone = await ctx.EnsureZoneAsync("Z-BINH-TAN");
        var admin = await ctx.ZoneAdminIdAsync();

        Assert.Equal(SchedulingErrorCodes.ZoneInUse,
            (await ctx.Zones().UpdateAsync(new UpdateZoneCommand(admin, zone.Id, zone.Name, false, null, null, zone.Revision), None)).ErrorCode);
        Assert.True((await ctx.Cancel().HandleAsync(new CancelSurveyAppointmentCommand(appointment.BookedByUserId, appointment.SurveyRequestId!.Value, null), None)).Succeeded);

        var deactivated = await ctx.Zones().UpdateAsync(new UpdateZoneCommand(admin, zone.Id, zone.Name, false, null, null, zone.Revision), None);

        Assert.True(deactivated.Succeeded, deactivated.Message);
        Assert.Equal((false, zone.Revision + 1), (deactivated.Value!.IsActive, deactivated.Value.Revision));
        Assert.False((await ctx.Db.OperationalZones.AsNoTracking().SingleAsync(z => z.Id == zone.Id)).IsActive);
    }
}
