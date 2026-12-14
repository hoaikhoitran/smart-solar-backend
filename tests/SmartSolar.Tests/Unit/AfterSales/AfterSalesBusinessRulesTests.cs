using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Pure rules of Flow 3 (warranty and repair) and Flow 4 (service packages) not covered by <see cref="AfterSalesRulesTests"/>: package month and disaster
/// lists, whole-VND rounding, booking lead time, disaster support for abnormal amounts, a protection term that has not started, the request status of
/// quoted / empty / decided item sets, and the remedies a repair method requires. Normal (N), abnormal (A) and boundary (B) scenarios per function.
/// </summary>
public sealed class AfterSalesBusinessRulesTests
{
    private static DateTimeOffset Local(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.FromHours(7));

    // ================================================================== AfterSalesRules.ParseMonths / ParseList

    [Theory]
    [InlineData("6,12", "6,12")]          // N
    [InlineData(" 6 , 12 ,, ", "6,12")]   // B: spaces and empty entries
    [InlineData("", "")]                  // B: empty = no visit month
    [InlineData(null, "")]                // B
    public void ParseMonths_reads_the_maintenance_visit_months(string? csv, string expected)
        => Assert.Equal(expected, string.Join(",", AfterSalesRules.ParseMonths(csv)));

    [Theory]
    [InlineData("6,x")]    // A: not a number
    [InlineData("6;12")]   // A: wrong separator
    public void ParseMonths_A_refuses_anything_that_is_not_a_month_list(string csv)
        => Assert.Throws<FormatException>(() => AfterSalesRules.ParseMonths(csv));

    [Theory]
    [InlineData("STORM,FLOOD", "STORM|FLOOD")]           // N
    [InlineData(" STORM , ,FLOOD ", "STORM|FLOOD")]      // B: trimmed, empty entries dropped
    [InlineData("   ", "")]                              // A: blank
    [InlineData(null, "")]                               // A: none
    public void ParseList_reads_the_covered_disaster_types(string? csv, string expected)
        => Assert.Equal(expected, string.Join("|", AfterSalesRules.ParseList(csv)));

    // ================================================================== AfterSalesRules.RoundDownVnd / DisasterSupport / RespectsLead

    [Theory]
    [InlineData(7_000_000.0, 7_000_000.0)]   // N
    [InlineData(332_999.99, 332_999.0)]      // B: never rounded up
    [InlineData(0.999, 0.0)]                 // B
    public void RoundDownVnd_keeps_whole_VND_never_above_the_share(double amount, double expected)
        => Assert.Equal((decimal)expected, AfterSalesRules.RoundDownVnd((decimal)amount));

    [Theory]
    [InlineData(-1_000_000, 70, 5_000_000, 9_000_000)]   // A: a negative eligible amount never yields negative support
    [InlineData(10_000_000, 0, 5_000_000, 9_000_000)]    // B: 0 % coverage
    [InlineData(10_000_000, 70, -1, 9_000_000)]          // A: an over-consumed incident limit
    public void DisasterSupport_A_B_abnormal_amounts_and_limits_give_no_support(double eligible, double percent, double incident, double term)
        => Assert.Equal(0m, AfterSalesRules.DisasterSupport((decimal)eligible, (decimal)percent, (decimal)incident, (decimal)term));

    [Theory]
    [InlineData(8 * 24 * 60, 7, true)]        // N: more than the lead
    [InlineData(7 * 24 * 60, 7, true)]        // B: exactly the lead
    [InlineData(7 * 24 * 60 - 1, 7, false)]   // B: one minute short
    [InlineData(-60, 7, false)]               // A: in the past
    [InlineData(0, 0, true)]                  // B: no lead time
    public void RespectsLead_requires_the_booking_to_start_at_least_the_lead_days_ahead(int minutesAhead, int leadDays, bool expected)
    {
        var now = Local(2026, 12, 14, 9);
        Assert.Equal(expected, AfterSalesRules.RespectsLead(now.AddMinutes(minutesAhead), now, leadDays));
    }

    // ================================================================== AfterSalesRules.DisasterIneligibility (term not started)

    [Fact]
    public void DisasterIneligibility_N_a_covered_storm_inside_a_running_term_is_eligible()
    {
        var term = new ServiceSubscription
        {
            PackageName = "Storm shield", CoveredDisasterTypes = "STORM,FLOOD", CoverageStartsAt = Local(2026, 10, 8), EndsAt = Local(2027, 10, 1),
        };
        Assert.Null(AfterSalesRules.DisasterIneligibility(term, DisasterTypes.Flood, Local(2027, 3, 15, 14), Local(2027, 3, 16, 9)));
    }

    [Fact]
    public void DisasterIneligibility_A_a_term_without_coverage_start_or_end_covers_nothing()
    {
        var unpaid = new ServiceSubscription { PackageName = "Storm shield", CoveredDisasterTypes = "STORM", StartsAt = null, CoverageStartsAt = null, EndsAt = null };
        var noEnd = new ServiceSubscription { PackageName = "Storm shield", CoveredDisasterTypes = "STORM", CoverageStartsAt = Local(2026, 10, 8), EndsAt = null };

        Assert.Equal("The protection term has not started.", AfterSalesRules.DisasterIneligibility(unpaid, DisasterTypes.Storm, Local(2026, 11, 1), Local(2026, 11, 2)));
        Assert.Equal("The protection term has not started.", AfterSalesRules.DisasterIneligibility(noEnd, DisasterTypes.Storm, Local(2026, 11, 1), Local(2026, 11, 2)));
    }

    [Fact]
    public void DisasterIneligibility_B_the_last_minute_of_the_term_is_covered_and_its_end_is_not()
    {
        var term = new ServiceSubscription
        {
            PackageName = "Storm shield", CoveredDisasterTypes = "STORM", CoverageStartsAt = Local(2026, 10, 8), EndsAt = Local(2027, 10, 1),
        };

        Assert.Null(AfterSalesRules.DisasterIneligibility(term, DisasterTypes.Storm, Local(2027, 9, 30, 23, 59), Local(2027, 9, 30, 23, 59)));
        Assert.Contains("submitted after the protection term ended",
            AfterSalesRules.DisasterIneligibility(term, DisasterTypes.Storm, Local(2027, 9, 30, 23, 59), Local(2027, 10, 1)));
    }

    // ================================================================== AfterSalesWorkflow.NextStatus

    private static ServiceItem Item(string coverage, string status) => new() { Coverage = coverage, Status = status };

    [Fact]
    public void NextStatus_N_a_quoted_item_waits_for_the_customer()
        => Assert.Equal(ServiceRequestStatuses.AwaitingCustomer,
            AfterSalesWorkflow.NextStatus([Item(ItemCoverages.Chargeable, ItemStatuses.Quoted), Item(ItemCoverages.ManufacturerWarranty, ItemStatuses.Done)]));

    [Fact]
    public void NextStatus_A_a_missing_coverage_decision_takes_precedence_over_a_waiting_quotation_and_authorized_work()
        => Assert.Equal(ServiceRequestStatuses.AwaitingDecision, AfterSalesWorkflow.NextStatus(
            [Item(ItemCoverages.Chargeable, ItemStatuses.Quoted), Item(ItemCoverages.InstallationWarranty, ItemStatuses.Authorized), Item(ItemCoverages.Pending, ItemStatuses.Open)]));

    [Fact]
    public void NextStatus_B_no_items_and_a_decided_item_already_done_go_to_acceptance_not_cancellation()
    {
        Assert.Equal(ServiceRequestStatuses.PendingCustomerAcceptance, AfterSalesWorkflow.NextStatus([]));
        Assert.Equal(ServiceRequestStatuses.PendingCustomerAcceptance, AfterSalesWorkflow.NextStatus([Item(ItemCoverages.Pending, ItemStatuses.Done)]));
        Assert.Equal(ServiceRequestStatuses.PendingCustomerAcceptance,
            AfterSalesWorkflow.NextStatus([Item(ItemCoverages.Chargeable, ItemStatuses.Declined), Item(ItemCoverages.ManufacturerWarranty, ItemStatuses.Done)]));
    }

    // ================================================================== ServicePackageHandlers.SaveWarrantyOptionAsync (Admin warranty options)

    [Theory]
    [InlineData("UNKNOWN_KIND", 60, true, true)]   // A: unknown warranty kind
    [InlineData("INSTALLATION", 0, true, false)]   // B: below one month
    [InlineData("INSTALLATION", 241, true, false)] // B: above 240 months
    [InlineData("INSTALLATION", 60, false, true)]  // A: an inactive option cannot be the default
    public async Task SaveWarrantyOptionAsync_refuses_invalid_options_without_saving_anything(string kind, int months, bool active, bool isDefault)
    {
        await using var ctx = SmartSolar.Tests.TestSupport.AfterSalesTestContext.Create();
        var admin = await ctx.Installation.Scheduling.Inner.SeedUserAsync("Admin");

        var result = await ctx.Packages().SaveWarrantyOptionAsync(admin.Id, kind, months, active, isDefault, CancellationToken.None);

        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, result.ErrorCode);
        Assert.Empty(await ctx.Packages().ListWarrantyOptionsAsync(WarrantyOptionKinds.Installation, CancellationToken.None));
    }

    // ================================================================== WarrantyDiagnosisService.RequiredRemedies

    [Theory]
    [InlineData("ON_SITE", null, "REPAIR,LABOR")]                               // N
    [InlineData("ON_SITE", "Diode", "REPAIR,LABOR,PARTS")]                      // N: parts needed
    [InlineData("OFF_SITE", null, "REPAIR,LABOR,TRANSPORT")]                    // N: factory repair includes transport
    [InlineData("OFF_SITE", "Board", "REPAIR,LABOR,TRANSPORT,PARTS")]           // N
    [InlineData("REPLACEMENT", "Panel", "REPLACEMENT,LABOR")]                   // N: a replacement never adds parts
    [InlineData("ON_SITE", "   ", "REPAIR,LABOR")]                              // B: blank parts are no parts
    [InlineData(null, "Diode", "")]                                             // A: no method chosen
    [InlineData("REMOTE", null, "")]                                            // A: unknown method
    public void RequiredRemedies_are_the_remedies_the_covering_warranty_must_include(string? method, string? parts, string expected)
        => Assert.Equal(expected, string.Join(",", WarrantyDiagnosisService.RequiredRemedies(method, new ServiceItem { RequiredParts = parts })));
}
