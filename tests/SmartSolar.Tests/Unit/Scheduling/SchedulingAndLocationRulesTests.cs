using SmartSolar.Modules.AdministrativeUnits;
using SmartSolar.Modules.Scheduling.Domain;
using SmartSolar.Modules.Scheduling.Options;
using SmartSolar.Modules.Scheduling.PreSurveyAppointments;
using SmartSolar.Modules.SolarSimulation.Geometry;

namespace SmartSolar.Tests.Unit.Scheduling;

/// <summary>
/// Pure rules of Flow 1 (pre-survey and survey booking) not covered elsewhere: working days, times and periods, the booking range and bookable starts,
/// technician eligibility for one day and for a multi-day span (unavailable technician, conflicts, daily limit), the administrative code format check, the
/// contact phone shape and the compass convention of the solar simulation. Normal (N), abnormal (A) and boundary (B) scenarios per function.
/// </summary>
public sealed class SchedulingAndLocationRulesTests
{
    private static readonly WorkingCalendar Calendar = new(new SchedulingOptions());   // Asia/Ho_Chi_Minh, 08:00-12:00,13:00-17:00, every day
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 1, 0, 0, TimeSpan.Zero);   // 08:00 local

    // ================================================================== WorkingCalendar: days, times, periods

    [Theory]
    [InlineData("MON,TUE,WED", "Monday,Tuesday,Wednesday")]   // N
    [InlineData(" mon , SUN ,, ", "Monday,Sunday")]           // B: case, spaces, empty entries
    [InlineData("MON,MON", "Monday")]                          // B: duplicates collapse
    public void ParseDays_reads_the_working_days(string days, string expected)
        => Assert.Equal(expected, string.Join(",", WorkingCalendar.ParseDays(days).OrderBy(d => ((int)d + 6) % 7)));

    [Theory]
    [InlineData("MON,XYZ")]   // A: unknown day
    [InlineData("")]          // A: no day
    [InlineData(" , ")]       // A: only separators
    public void ParseDays_A_refuses_unknown_or_missing_days(string days)
        => Assert.Throws<FormatException>(() => WorkingCalendar.ParseDays(days));

    [Theory]
    [InlineData("08:30", 8, 30)]    // N
    [InlineData(" 23:59 ", 23, 59)] // B: last minute of the day, trimmed
    [InlineData("00:00", 0, 0)]     // B: midnight
    public void ParseTime_reads_local_HH_mm(string value, int hour, int minute)
        => Assert.Equal(new TimeOnly(hour, minute), WorkingCalendar.ParseTime(value, "Scheduling:OvertimeHoldUntil"));

    [Theory]
    [InlineData("8:30")]    // A: one-digit hour
    [InlineData("24:00")]   // A: out of range
    [InlineData("")]        // A
    public void ParseTime_A_names_the_setting_when_the_value_is_invalid(string value)
        => Assert.Contains("'Scheduling:OvertimeHoldUntil'", Assert.Throws<FormatException>(() => WorkingCalendar.ParseTime(value, "Scheduling:OvertimeHoldUntil")).Message);

    [Fact]
    public void ParsePeriods_N_B_periods_are_ordered_and_adjacent_periods_are_allowed()
    {
        Assert.Equal([(new TimeOnly(8, 0), new TimeOnly(12, 0)), (new TimeOnly(13, 0), new TimeOnly(17, 0))], WorkingCalendar.ParsePeriods("13:00-17:00, 08:00-12:00"));
        Assert.Equal(2, WorkingCalendar.ParsePeriods("08:00-12:00,12:00-13:00").Count);   // B: touching, not overlapping
    }

    [Fact]
    public void EnsureNoOverlap_N_B_accepts_ordered_touching_or_single_periods_and_A_refuses_an_overlap()
    {
        WorkingCalendar.EnsureNoOverlap([(new TimeOnly(8, 0), new TimeOnly(12, 0)), (new TimeOnly(12, 0), new TimeOnly(17, 0))]);
        WorkingCalendar.EnsureNoOverlap([(new TimeOnly(8, 0), new TimeOnly(17, 0))]);
        WorkingCalendar.EnsureNoOverlap([]);
        Assert.Equal("Working periods must not overlap.", Assert.Throws<FormatException>(() =>
            WorkingCalendar.EnsureNoOverlap([(new TimeOnly(8, 0), new TimeOnly(12, 0)), (new TimeOnly(11, 59), new TimeOnly(13, 0))])).Message);
    }

    [Theory]
    [InlineData("08:00-12:00,13:00-17:00", 2)]   // N: the default working hours
    [InlineData("07:30-19:00", 1)]               // N: one long period
    [InlineData("00:00-23:59", 1)]               // B: the whole day
    public void ParsePeriods_reads_each_working_period(string hours, int count)
        => Assert.Equal(count, WorkingCalendar.ParsePeriods(hours).Count);

    // ================================================================== EffectiveBusy.Of (early completion and overtime)

    [Theory]
    [InlineData(null, 0, 90)]       // N: not finished — the booked interval
    [InlineData(60, 0, 60)]         // N: finished early — busy until the finish
    [InlineData(150, 0, 150)]       // A: overran — busy until the actual finish
    [InlineData(0, 0, 0)]           // B: finished exactly at the start — no busy time
    [InlineData(-30, -30, -30)]     // A: finished before the start — collapses to the finish instant
    public void EffectiveBusy_is_the_booked_interval_shortened_or_extended_by_the_actual_finish(int? finishedAfter, int expectedStart, int expectedEnd)
    {
        var (startsAt, endsAt) = EffectiveBusy.Of(Start, End, finishedAfter is { } m ? Start.AddMinutes(m) : null);
        Assert.Equal((Start.AddMinutes(expectedStart), Start.AddMinutes(expectedEnd)), (startsAt, endsAt));
    }

    // ================================================================== VietnameseText.Normalize (location search)

    [Theory]
    [InlineData("Phường Bến Thành", "phuong ben thanh")]      // N
    [InlineData("  ĐẮK   LẮK  ", "dak lak")]                    // B: đ, upper case, repeated spaces
    [InlineData("", "")]                                       // B: empty
    [InlineData(null, "")]                                     // A: missing
    [InlineData("\t\n ", "")]                                   // A: whitespace only
    public void VietnameseText_is_compared_without_diacritics_case_or_extra_spaces(string? value, string expected)
        => Assert.Equal(expected, VietnameseText.Normalize(value));

    // ================================================================== WorkingCalendar: booking range and bookable starts

    [Theory]
    [InlineData(30, 29)]   // N: today + 29 days
    [InlineData(1, 0)]     // B: today only
    [InlineData(0, 0)]     // A: a zero horizon still allows today
    [InlineData(-5, 0)]    // A: a negative horizon is treated as one day
    public void BookingRange_starts_today_and_spans_the_horizon(int horizonDays, int lastOffset)
    {
        var (first, last) = Calendar.BookingRange(Now, new BookingLimits(horizonDays, 0));
        Assert.Equal((new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 14).AddDays(lastOffset)), (first, last));
    }

    [Theory]
    [InlineData(60, 0, true)]            // N: an hour ahead
    [InlineData(-30, 0, false)]          // A: in the past
    [InlineData(0, 0, false)]            // B: exactly now
    [InlineData(120, 120, false)]        // B: exactly the minimum lead
    [InlineData(121, 120, true)]         // B: one minute past the lead
    [InlineData(29 * 24 * 60, 0, true)]  // B: the last day of the horizon
    [InlineData(30 * 24 * 60, 0, false)] // A: the day after the horizon
    public void IsBookableStart_requires_a_future_start_after_the_lead_inside_the_horizon(int minutesAhead, int leadMinutes, bool expected)
        => Assert.Equal(expected, Calendar.IsBookableStart(Now.AddMinutes(minutesAhead), Now, new BookingLimits(30, leadMinutes)));

    [Fact]
    public void BookableWindows_N_tomorrow_offers_every_default_slot()
        => Assert.Equal(12, Calendar.BookableWindows(new DateOnly(2026, 12, 15), Now, new BookingLimits(30, 0)).Count);

    [Fact]
    public void CandidateWindows_A_a_day_that_is_not_a_working_day_has_no_slot()
    {
        var mondaysOnly = new WorkingCalendar(new SchedulingOptions { WorkingDays = "MON" });
        Assert.Empty(mondaysOnly.CandidateWindows(new DateOnly(2026, 10, 20)));   // a Tuesday
        Assert.Equal(12, mondaysOnly.CandidateWindows(new DateOnly(2026, 10, 19)).Count);   // the Monday before
    }

    [Theory]
    [InlineData(2026, 10, 20, 8, 0, "2026-10-20T01:00:00Z")]    // N
    [InlineData(2026, 10, 20, 0, 0, "2026-10-19T17:00:00Z")]    // B: local midnight is the previous UTC day
    [InlineData(2026, 12, 31, 23, 59, "2026-12-31T16:59:00Z")]  // B: last minute of the year
    public void ToUtc_converts_business_local_time(int y, int m, int d, int h, int min, string expectedUtc)
        => Assert.Equal(DateTimeOffset.Parse(expectedUtc, System.Globalization.CultureInfo.InvariantCulture), Calendar.ToUtc(new DateOnly(y, m, d), new TimeOnly(h, min)));

    // ================================================================== EligibilityRules.Check (one day)

    private static readonly Guid ZoneA = Guid.NewGuid();
    private static readonly Guid ZoneB = Guid.NewGuid();
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 2, 0, 0, TimeSpan.Zero);   // 09:00 local
    private static readonly DateTimeOffset End = Start.AddMinutes(90);

    private static TechnicianDayState Day(IReadOnlyList<ScheduledStop>? stops = null, IReadOnlyList<BlockedPeriod>? blocked = null, bool active = true, bool role = true,
        bool scheduling = true, int? maxPerDay = null, IReadOnlyList<WorkingInterval>? intervals = null)
        => new(Guid.NewGuid(), "Kỹ thuật viên", stops ?? [], blocked ?? [], maxPerDay, null, intervals ?? [new WorkingInterval(Start.AddHours(-1), Start.AddHours(8))],
            active, role, scheduling, new HashSet<Guid> { ZoneA });

    private static ScheduledStop Stop(DateTimeOffset start, DateTimeOffset end, Guid? id = null) => new(id ?? Guid.NewGuid(), start, end);

    private static EligibilityRequest Request(IReadOnlySet<Guid>? ignore = null, IReadOnlyCollection<Guid>? zones = null)
        => new(Start, End, zones ?? [ZoneA], ignore);

    [Fact]
    public void Check_N_a_free_active_technician_of_the_zone_is_eligible()
        => Assert.Null(EligibilityRules.Check(Day([Stop(Start.AddHours(3), Start.AddHours(4))]), Request(), 3, TimeSpan.Zero));

    public static TheoryData<string, string> Ineligible => new()
    {
        { "inactive_account", EligibilityReasons.TechnicianInactive },
        { "no_technician_role", EligibilityReasons.TechnicianInactive },
        { "scheduling_disabled", EligibilityReasons.SchedulingDisabled },
        { "other_zone", EligibilityReasons.OutsideZone },
        { "outside_working_hours", EligibilityReasons.OutsideWorkingHours },
        { "on_leave", EligibilityReasons.OnLeave },
        { "overlapping_appointment", EligibilityReasons.ScheduleConflict },
        { "daily_limit_reached", EligibilityReasons.DailyLimitReached },
    };

    [Theory]
    [MemberData(nameof(Ineligible))]
    public void Check_A_an_unavailable_technician_is_refused_with_the_first_failing_reason(string scenario, string reason)
    {
        var day = scenario switch
        {
            "inactive_account" => Day(active: false),
            "no_technician_role" => Day(role: false),
            "scheduling_disabled" => Day(scheduling: false),
            "outside_working_hours" => Day(intervals: [new WorkingInterval(Start.AddHours(-3), Start.AddMinutes(60))]),
            "on_leave" => Day(blocked: [new BlockedPeriod(Start.AddMinutes(30), Start.AddHours(5))]),
            "overlapping_appointment" => Day([Stop(Start.AddMinutes(-30), Start.AddMinutes(30))]),
            "daily_limit_reached" => Day([Stop(Start.AddHours(3), Start.AddHours(4)), Stop(Start.AddHours(5), Start.AddHours(6))], maxPerDay: 2),
            _ => Day(),
        };
        Assert.Equal(reason, EligibilityRules.Check(day, Request(zones: scenario == "other_zone" ? [ZoneB] : null), 3, TimeSpan.Zero));
    }

    [Fact]
    public void Check_B_touching_appointments_the_buffer_the_daily_limit_edge_and_an_ignored_commitment()
    {
        var before = Stop(Start.AddMinutes(-90), Start);   // ends exactly when the request starts
        Assert.Null(EligibilityRules.Check(Day([before]), Request(), 3, TimeSpan.Zero));
        Assert.Equal(EligibilityReasons.ScheduleConflict, EligibilityRules.Check(Day([before]), Request(), 3, TimeSpan.FromMinutes(15)));
        Assert.Null(EligibilityRules.Check(Day([Stop(Start.AddHours(3), Start.AddHours(4))], maxPerDay: 2), Request(), 3, TimeSpan.Zero));   // one below the limit
        var moving = Guid.NewGuid();
        Assert.Null(EligibilityRules.Check(Day([Stop(Start, End, moving)]), Request(ignore: new HashSet<Guid> { moving }), 3, TimeSpan.Zero));   // rescheduling itself
    }

    [Theory]
    [InlineData(0, 0, false)]     // B: touching, no buffer
    [InlineData(0, 15, true)]     // A: touching inside the buffer
    [InlineData(20, 15, false)]   // N: a 20-minute gap beyond a 15-minute buffer
    [InlineData(-1, 0, true)]     // A: one minute of overlap
    public void Conflicts_compares_stops_with_the_travel_buffer(int gapMinutes, int bufferMinutes, bool expected)
        => Assert.Equal(expected, EligibilityRules.Conflicts(Stop(Start.AddMinutes(-60 - gapMinutes), Start.AddMinutes(-gapMinutes)), Start, End, TimeSpan.FromMinutes(bufferMinutes)));

    // ================================================================== EligibilityRules.CheckSpan (multi-day installation)

    private static TechnicianDayState SpanDay(DateTimeOffset date8Local, IReadOnlyList<BlockedPeriod>? blocked = null, IReadOnlyList<ScheduledStop>? stops = null)
        => new(Guid.NewGuid(), "Kỹ thuật viên", stops ?? [], blocked ?? [], null, null, [new WorkingInterval(date8Local, date8Local.AddHours(9))], true, true, true,
            new HashSet<Guid> { ZoneA });

    private static readonly DateTimeOffset Day1 = new(2026, 12, 15, 1, 0, 0, TimeSpan.Zero);   // 08:00 local
    private static readonly DateTimeOffset Day2 = Day1.AddDays(1);

    [Fact]
    public void CheckSpan_N_a_two_day_installation_inside_both_working_days_is_eligible()
        => Assert.Null(EligibilityRules.CheckSpan([SpanDay(Day1), SpanDay(Day2)], new EligibilityRequest(Day1.AddHours(4), Day2.AddHours(5), [ZoneA]), TimeSpan.Zero));

    [Fact]
    public void CheckSpan_A_no_day_another_zone_leave_on_the_second_day_and_an_existing_job_are_refused()
    {
        var request = new EligibilityRequest(Day1.AddHours(4), Day2.AddHours(5), [ZoneA]);
        Assert.Equal(EligibilityReasons.TechnicianInactive, EligibilityRules.CheckSpan([], request, TimeSpan.Zero));
        Assert.Equal(EligibilityReasons.OutsideZone, EligibilityRules.CheckSpan([SpanDay(Day1), SpanDay(Day2)], request with { AcceptableZoneIds = [ZoneB] }, TimeSpan.Zero));
        Assert.Equal(EligibilityReasons.OnLeave,
            EligibilityRules.CheckSpan([SpanDay(Day1), SpanDay(Day2, blocked: [new BlockedPeriod(Day2.AddHours(1), Day2.AddHours(2))])], request, TimeSpan.Zero));
        Assert.Equal(EligibilityReasons.ScheduleConflict,
            EligibilityRules.CheckSpan([SpanDay(Day1), SpanDay(Day2, stops: [Stop(Day2.AddHours(1), Day2.AddHours(2))])], request, TimeSpan.Zero));
    }

    [Fact]
    public void CheckSpan_B_starting_at_the_first_day_end_or_ending_at_the_last_day_start_is_outside_working_hours()
    {
        Assert.Equal(EligibilityReasons.OutsideWorkingHours,
            EligibilityRules.CheckSpan([SpanDay(Day1), SpanDay(Day2)], new EligibilityRequest(Day1.AddHours(9), Day2.AddHours(5), [ZoneA]), TimeSpan.Zero));
        Assert.Equal(EligibilityReasons.OutsideWorkingHours,
            EligibilityRules.CheckSpan([SpanDay(Day1), SpanDay(Day2)], new EligibilityRequest(Day1.AddHours(4), Day2, [ZoneA]), TimeSpan.Zero));
        Assert.Null(EligibilityRules.CheckSpan([SpanDay(Day1), SpanDay(Day2)], new EligibilityRequest(Day1, Day2.AddHours(9), [ZoneA]), TimeSpan.Zero));   // the full envelope
    }

    // ================================================================== AdministrativeLocationRules.CheckFormat

    [Theory]
    [InlineData("79", "26740", true, null)]                // N
    [InlineData(null, null, false, null)]                  // B: nothing given and nothing required
    [InlineData("79", null, false, null)]                  // B: a province alone when the commune is optional
    [InlineData(null, "26740", false, "provinceCode")]     // A: a commune without its province
    [InlineData("7", "26740", true, "provinceCode")]       // A: one digit
    [InlineData("079", "26740", true, "provinceCode")]     // A: three digits
    [InlineData("79", null, true, "communeCode")]          // A: commune required
    [InlineData("79", "2674", true, "communeCode")]        // A: four digits
    [InlineData("79", "2674A", true, "communeCode")]       // A: not digits
    public void CheckFormat_validates_official_province_and_commune_codes(string? province, string? commune, bool communeRequired, string? field)
        => Assert.Equal(field, AdministrativeLocationRules.CheckFormat(province, commune, communeRequired)?.Field);

    // ================================================================== DirectSurveyBookingHandler.IsPhone

    [Theory]
    [InlineData("0901234567", true)]          // N
    [InlineData("+84 901 234 567", true)]     // N: international format with spaces
    [InlineData("028.3822.1234", true)]       // N: dotted landline
    [InlineData("1234 5678", true)]           // B: 8 digits
    [InlineData("123-4567", false)]           // B: 7 digits
    [InlineData("1234567890123456", false)]   // B: 16 digits
    [InlineData("09012345x7", false)]         // A: a letter
    [InlineData("phone", false)]              // A
    [InlineData("   ", false)]                // A: blank
    public void IsPhone_accepts_8_to_15_digit_contact_numbers(string value, bool expected)
        => Assert.Equal(expected, DirectSurveyBookingHandler.IsPhone(value));

    // ================================================================== AzimuthConvention

    [Theory]
    [InlineData(180, 180)]      // N: south
    [InlineData(0, 0)]          // B
    [InlineData(360, 0)]        // B: a full turn is north
    [InlineData(720, 0)]        // A: out of range, two turns
    [InlineData(370, 10)]       // A: out of range
    [InlineData(-90, 270)]      // A: negative
    public void NormalizeCompass_maps_any_angle_into_0_to_360(double degrees, double expected)
        => Assert.Equal(expected, AzimuthConvention.NormalizeCompass(degrees), 9);

    [Theory]
    [InlineData(350, 10, 20)]   // N: across north
    [InlineData(0, 180, 180)]   // B: opposite
    [InlineData(10, 10, 0)]     // B: equal
    [InlineData(-10, 370, 20)]  // A: out-of-range inputs
    public void Difference_is_the_smallest_angle_between_two_bearings(double a, double b, double expected)
        => Assert.Equal(expected, AzimuthConvention.Difference(a, b), 9);

    [Theory]
    [InlineData(180, 0)]     // N: south-facing is PVGIS aspect 0
    [InlineData(90, -90)]    // N: east
    [InlineData(0, -180)]    // B: north
    [InlineData(-90, 90)]    // A: negative compass input (west)
    public void ToPvgisAspect_converts_compass_degrees_to_the_PVGIS_convention(double compass, double aspect)
        => Assert.Equal(aspect, AzimuthConvention.ToPvgisAspect(compass), 9);
}
