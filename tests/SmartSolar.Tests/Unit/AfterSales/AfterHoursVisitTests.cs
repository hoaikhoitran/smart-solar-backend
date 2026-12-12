using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.Scheduling.PreSurveyAppointments;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// After-hours visits (2026-12-08) through the existing visit scheduling: outside the technician's working hours only with an explicit Manager
/// authorization and reason; every other rule still applies (account, scheduling flag, zone, leave, other commitments and buffer), intervals across
/// midnight are checked on both local days, times are stored in UTC and shown in Asia/Ho_Chi_Minh, and nothing is priced differently.
/// </summary>
public sealed class AfterHoursVisitTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(HandedOver H, ServiceRequestView Request)> FaultAsync(AfterSalesTestContext ctx, HandedOver? h = null)
    {
        h ??= await ctx.HandedOverAsync();
        return (h, await ctx.FaultAsync(h, "Inverter tripped at night"));
    }

    private static ScheduleVisitInput Night(HandedOver h, ServiceRequestView request, int day, bool authorized, string? reason = "Customer without power overnight",
        int startHour = 22, int hours = 3)
        => new(h.TechnicianId, Later(day, startHour), Later(day, startHour).AddHours(hours), reason, request.Revision, AfterHoursAuthorized: authorized);

    [Fact]
    public async Task A_night_visit_across_midnight_is_scheduled_only_with_an_authorization_and_keeps_its_reason()
    {
        await using var ctx = Create();
        var (h, request) = await FaultAsync(ctx);

        var refused = await ctx.Manager().ScheduleVisitAsync(h.AdminId, request.RequestId, Night(h, request, 6, authorized: false, reason: null), None);
        Assert.Equal(AfterSalesErrorCodes.TechnicianConflict, refused.ErrorCode);
        Assert.Contains(EligibilityReasons.OutsideWorkingHours, System.Text.Json.JsonSerializer.Serialize(refused.Details));
        Assert.Equal(AfterSalesErrorCodes.ReasonRequired,
            (await ctx.Manager().ScheduleVisitAsync(h.AdminId, request.RequestId, Night(h, request, 6, authorized: true, reason: " "), None)).ErrorCode);

        var scheduled = await ctx.Manager().ScheduleVisitAsync(h.AdminId, request.RequestId, Night(h, request, 6, authorized: true), None);

        Assert.True(scheduled.Succeeded, scheduled.Message + " " + System.Text.Json.JsonSerializer.Serialize(scheduled.Details));
        var visit = scheduled.Value!.Visits.Single();
        Assert.Equal("Customer without power overnight", visit.AfterHoursReason);
        // Stored in UTC, shown in local time: 22:00 → 01:00 the next local day.
        Assert.Equal((22, 1, TimeSpan.FromHours(7)), (visit.StartsAt.Hour, visit.EndsAt.Hour, visit.StartsAt.Offset));
        Assert.Equal(visit.StartsAt.Date.AddDays(1), visit.EndsAt.Date);
        var stored = await ctx.Db.ServiceVisits.AsNoTracking().SingleAsync();
        Assert.Equal(TimeSpan.Zero, stored.StartsAt.Offset);
        // The exception is an audit event of the request naming the visit (no column on service_visit).
        var authorization = await ctx.Db.AfterSalesEvents.AsNoTracking().SingleAsync(e => e.EventType == AfterHoursRules.EventType);
        Assert.Equal(($"{stored.Id:D} Customer without power overnight", (Guid?)h.AdminId), (authorization.Detail, authorization.ActorUserId));   // Business V3: the Admin schedules
        Assert.Equal(Later(6, 22).ToUniversalTime(), stored.StartsAt);
        // The technician interval uses the same exclusion-protected table as every commitment; the history names the exception.
        Assert.Single(await ctx.Db.InstallationAssignments.AsNoTracking().Where(a => a.ServiceVisitId == stored.Id).ToListAsync());
        var history = (await ctx.Manager().GetAsync(request.RequestId, None)).Value!.History!;
        Assert.Contains(history, e => e.EventType == "VISIT_SCHEDULED" && e.Detail!.Contains("after-hours authorized: Customer without power overnight"));
        // The technician still answers the assignment.
        Assert.True((await ctx.Technician().RespondAsync(h.TechnicianId, stored.Id, true, null, None)).Succeeded);
    }

    [Fact]
    public async Task An_authorization_does_not_override_other_commitments_leave_or_the_duration_bound()
    {
        await using var ctx = Create();
        var (h, first) = await FaultAsync(ctx);
        var (_, second) = await FaultAsync(ctx, h);
        Assert.True((await ctx.Manager().ScheduleVisitAsync(h.AdminId, first.RequestId, Night(h, first, 6, authorized: true), None)).Succeeded);

        // Overlapping the first night visit of the same technician (its buffer included).
        var overlap = await ctx.Manager().ScheduleVisitAsync(h.AdminId, second.RequestId, Night(h, second, 6, authorized: true, startHour: 23, hours: 2), None);
        Assert.Equal(AfterSalesErrorCodes.TechnicianConflict, overlap.ErrorCode);
        Assert.Contains(EligibilityReasons.ScheduleConflict, System.Text.Json.JsonSerializer.Serialize(overlap.Details));

        // Leave covering the night of day 8.
        var admin = await ctx.Installation.Scheduling.Inner.SeedUserAsync("Scheduler admin");
        var leave = await ctx.Installation.Scheduling.Admin().AddUnavailablePeriodAsync(
            new AddUnavailablePeriodCommand(admin.Id, h.TechnicianId, Later(8, 20), Later(9, 6), "Night off"), None);
        Assert.True(leave.Succeeded, leave.Message);
        var onLeave = await ctx.Manager().ScheduleVisitAsync(h.AdminId, second.RequestId, Night(h, second, 8, authorized: true), None);
        Assert.Equal(AfterSalesErrorCodes.TechnicianConflict, onLeave.ErrorCode);
        Assert.Contains(EligibilityReasons.OnLeave, System.Text.Json.JsonSerializer.Serialize(onLeave.Details));

        // The existing scheduling interval rule bounds it (installation.maxAssignmentDays = 14 local days by default): no separate night-time limit.
        var tooLong = await ctx.Manager().ScheduleVisitAsync(h.AdminId, second.RequestId, Night(h, second, 10, authorized: true, hours: 24 * 15), None);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, tooLong.ErrorCode);
        Assert.Contains("at most 14 local days", tooLong.Message);

        // An inactive technician account stays ineligible at night too.
        await ctx.Db.TechnicianProfiles.Where(p => p.UserId == h.TechnicianId).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsSchedulingActive, false));
        var disabled = await ctx.Manager().ScheduleVisitAsync(h.AdminId, second.RequestId, Night(h, second, 12, authorized: true), None);
        Assert.Equal(AfterSalesErrorCodes.TechnicianConflict, disabled.ErrorCode);
        Assert.Contains(EligibilityReasons.SchedulingDisabled, System.Text.Json.JsonSerializer.Serialize(disabled.Details));
        Assert.Single(await ctx.Db.ServiceVisits.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task An_unneeded_authorization_inside_working_hours_changes_nothing()
    {
        await using var ctx = Create();
        var (h, request) = await FaultAsync(ctx);

        var scheduled = await ctx.Manager().ScheduleVisitAsync(h.AdminId, request.RequestId,
            new ScheduleVisitInput(h.TechnicianId, Later(6, 9), Later(6, 11), "Preferred slot", request.Revision, AfterHoursAuthorized: true), None);

        Assert.True(scheduled.Succeeded, scheduled.Message);
        Assert.Null(scheduled.Value!.Visits.Single().AfterHoursReason);
        Assert.DoesNotContain(scheduled.Value.History ?? [], e => e.Detail?.Contains("after-hours") == true);
    }
}
