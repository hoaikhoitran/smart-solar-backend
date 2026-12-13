using System.Net;
using System.Net.Http.Json;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Scheduling.Constants;
using SmartSolar.Tests.Integration.Catalog;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using static SmartSolar.Tests.TestSupport.FeatureEndpointTestSupport;

namespace SmartSolar.Tests.Integration.AfterSales;

/// <summary>
/// HTTP contracts of the owner rules of 2026-12-08 through the real API pipeline: staff serial lookup (Sales / Manager / Admin read-only, paged, filtered),
/// customer ownership, the technician's identification and serial-check routes, automatic replacement after NOT_REPAIRED, and the protection of working
/// schedules (Technicians cannot change them; a Manager's change never invalidates an authorized after-hours visit). Fixture data comes from the production
/// handlers on the API's database.
/// </summary>
public sealed class EquipmentVisibilityEndpointsTests
{
    private static readonly Dictionary<string, string?> Limits = new()
    {
        ["RateLimiting:InstallationWrite:PermitLimit"] = "1000", ["RateLimiting:InstallationRead:PermitLimit"] = "1000",
        ["RateLimiting:InstallationScheduling:PermitLimit"] = "1000", ["RateLimiting:SchedulingWrite:PermitLimit"] = "1000",
        ["RateLimiting:QuotationWrite:PermitLimit"] = "1000", ["RateLimiting:PaymentCreate:PermitLimit"] = "1000", ["RateLimiting:PaymentStatus:PermitLimit"] = "1000",
        ["Payments:ReconciliationWorkerEnabled"] = "false", ["Installation:ScheduleWorkerEnabled"] = "false", ["AfterSales:WorkerEnabled"] = "false",
    };

    private static AuthApiFactory Factory() => Enabled(new FakeStorageObjectVerifier(), new FakeRagServiceClient(), Limits);

    [Fact]
    public async Task Staff_read_serials_by_installation_with_paging_and_filters_and_nobody_else_can()
    {
        using var factory = Factory();
        _ = factory.Services;
        await using var ctx = AfterSalesTestContext.CreateOn(factory.CreateDbContext());
        var h = await ctx.HandedOverAsync();
        var route = $"/api/staff/equipment?projectId={h.ProjectId}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer).GetAsync(route)).StatusCode);
        // Staff read access (owner decision 2026-12-08): Technician, Sales, Manager and Admin — not only through assigned visits.
        foreach (var role in new[] { RoleCodes.Technician, RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin })
        {
            var page = await DataOf(await CatalogEndpointsTests.ClientFor(factory, role).GetAsync(route));
            Assert.Equal(13, page.GetProperty("totalItems").GetInt32());
            Assert.Contains(page.GetProperty("items").EnumerateArray(), i => i.GetProperty("assetId").GetGuid() == h.InverterId
                && i.GetProperty("serialNumber").GetString() is { Length: > 0 } && i.GetProperty("warrantyEndsAt").ValueKind == System.Text.Json.JsonValueKind.String);
        }
        var sales = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales);
        var paged = await DataOf(await sales.GetAsync($"{route}&assetType=PANEL&page=2&pageSize=5"));
        Assert.Equal((12, 5, 3, 2), (paged.GetProperty("totalItems").GetInt32(), paged.GetProperty("items").GetArrayLength(), paged.GetProperty("totalPages").GetInt32(),
            paged.GetProperty("page").GetInt32()));
        await AssertFailureAsync(await sales.GetAsync("/api/staff/equipment"), HttpStatusCode.BadRequest, AfterSalesErrorCodes.ValidationFailed);
        await AssertFailureAsync(await sales.GetAsync($"{route}&pageSize=101"), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        // Read access grants no write: Sales cannot correct or replace equipment, and a technician reading another installation cannot change it.
        var reader = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"/api/manager/after-sales/assets/{h.InverterId}", new { serialNumber = "HACK-2", reason = "x" })).StatusCode);
        await AssertFailureAsync(await reader.PostAsJsonAsync($"/api/technicians/me/installation-projects/{h.ProjectId}/assets/serial-batch",
            new { assetType = "METER", serialNumbers = new[] { "HACK-3" }, manufacturer = "X", model = "Y" }), HttpStatusCode.NotFound, "INSTALLATION_PROJECT_NOT_FOUND");
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync($"/api/manager/after-sales/assets/{h.InverterId}",
            new { serialNumber = "HACK-1", reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync($"/api/manager/after-sales/pickup-items/{Guid.NewGuid()}/replacement", new { })).StatusCode);
    }

    [Fact]
    public async Task Customers_read_only_their_own_equipment_and_technicians_check_serials_on_their_own_visits()
    {
        using var factory = Factory();
        _ = factory.Services;
        await using var ctx = AfterSalesTestContext.CreateOn(factory.CreateDbContext());
        var h = await ctx.HandedOverAsync();
        var customer = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer, h.CustomerId);
        var warranty = await DataOf(await customer.GetAsync($"/api/customers/me/after-sales/installations/{h.ProjectId}/warranty"));
        Assert.Equal(13, warranty.GetProperty("assets").GetArrayLength());
        var stranger = await ctx.Installation.Scheduling.Inner.SeedUserAsync("Another customer");
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer, stranger.Id).GetAsync(
            $"/api/customers/me/after-sales/installations/{h.ProjectId}/warranty"), HttpStatusCode.NotFound, AfterSalesErrorCodes.ProjectNotFound);

        var fault = await ctx.FaultAsync(h, "Check panels");
        var visit = await ctx.VisitStartedAsync(h, fault.RequestId, AfterSalesTestContext.Later(3));
        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, h.TechnicianId);
        var visitView = await DataOf(await technician.GetAsync($"/api/technicians/me/after-sales/visits/{visit}"));
        var serial = visitView.GetProperty("assets").EnumerateArray().First(a => a.GetProperty("assetType").GetString() == "PANEL").GetProperty("serialNumber").GetString();
        var check = await DataOf(await technician.PostAsJsonAsync($"/api/technicians/me/after-sales/visits/{visit}/serial-checks", new { serialNumber = serial }));
        Assert.Equal(SerialCheckResults.Match, check.GetProperty("result").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync($"/api/technicians/me/after-sales/visits/{visit}/serial-checks", new { serialNumber = serial })).StatusCode);
        // Identification route: validation error for a serialised device (not a lot).
        await AssertFailureAsync(await technician.PostAsJsonAsync($"/api/technicians/me/after-sales/visits/{visit}/device-identifications", new
        {
            lotAssetId = h.InverterId, serialNumber = "X-1",
            devicePhotoFileId = await ctx.Installation.VerifiedFileAsync(h.TechnicianId, FilePurposes.ServiceEvidence),
            serialLabelPhotoFileId = await ctx.Installation.VerifiedFileAsync(h.TechnicianId, FilePurposes.ServiceEvidence),
        }), HttpStatusCode.Conflict, AfterSalesErrorCodes.LotIdentificationInvalid);
    }

    [Fact]
    public async Task Not_repaired_over_http_needs_the_managers_evidence_and_starts_the_replacement()
    {
        using var factory = Factory();
        _ = factory.Services;
        await using var ctx = AfterSalesTestContext.CreateOn(factory.CreateDbContext());
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var receipt = await OffSiteRepairTests.PickedUpAsync(ctx, o);
        var item = receipt.Items.Single().PickupItemId;
        var route = $"/api/manager/after-sales/pickup-items/{item}/outcome";
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, o.H.ManagerId);

        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, o.H.TechnicianId).PostAsJsonAsync(route,
            new { repairOutcome = "NOT_REPAIRED" })).StatusCode);
        await AssertFailureAsync(await manager.PostAsJsonAsync(route, new { repairOutcome = "NOT_REPAIRED", originalDisposition = "kept" }),
            HttpStatusCode.Conflict, AfterSalesErrorCodes.EvidenceRequired);
        var started = await DataOf(await manager.PostAsJsonAsync(route, new
        {
            repairOutcome = "NOT_REPAIRED", originalDisposition = "Retained by the manufacturer",
            evidenceFileId = await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence),
        }));
        var view = started.GetProperty("items")[0];
        Assert.Equal((ReplacementBlockers.AwaitingReplacementDevice, "NOT_REPAIRED"),
            (view.GetProperty("replacementBlocker").GetString(), view.GetProperty("repairOutcome").GetString()));
        // The customer sees the same receipt without any action to take. No replacement is started automatically (2026-12-12): the eligible free
        // replacement waits for the Manager to record the actual device.
        var mine = await DataOf(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer, o.H.CustomerId)
            .GetAsync($"/api/customers/me/after-sales/pickup-receipts/{receipt.ReceiptId}"));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, mine.GetProperty("items")[0].GetProperty("replacementRequiredAt").ValueKind);
        Assert.Equal("NOT_REPAIRED", mine.GetProperty("items")[0].GetProperty("repairOutcome").GetString());
    }

    [Fact]
    public async Task Working_schedules_are_never_changed_by_technicians_and_an_authorized_night_visit_does_not_block_a_managers_change()
    {
        using var factory = Factory();
        _ = factory.Services;
        await using var ctx = AfterSalesTestContext.CreateOn(factory.CreateDbContext());
        var h = await ctx.HandedOverAsync();
        var night = await ctx.FaultAsync(h, "Night outage");
        var day = await ctx.FaultAsync(h, "Daytime check");
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, h.ManagerId);
        var admin = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Admin, h.AdminId);   // Business V3: visits are scheduled by the Admin (dispatch)
        // A Monday at least ten days from now on the wall clock (the API runs in real time), local Asia/Ho_Chi_Minh.
        var date = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).Date.AddDays(10);
        while (date.DayOfWeek != DayOfWeek.Monday) date = date.AddDays(1);
        DateTimeOffset Local(DateTime d, int hour) => new(d.Year, d.Month, d.Day, hour, 0, 0, TimeSpan.FromHours(7));
        var nightVisit = await DataOf(await admin.PostAsJsonAsync($"/api/manager/after-sales/requests/{night.RequestId}/visits", new
        {
            technicianUserId = h.TechnicianId, startsAt = Local(date, 22), endsAt = Local(date, 22).AddHours(3), reason = "Clinic without power",
            expectedRevision = night.Revision, afterHoursAuthorized = true,
        }));
        Assert.Equal("Clinic without power", nightVisit.GetProperty("visits")[0].GetProperty("afterHoursReason").GetString());
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/manager/after-sales/requests/{day.RequestId}/visits", new
        {
            technicianUserId = h.TechnicianId, startsAt = Local(date.AddDays(1), 9), endsAt = Local(date.AddDays(1), 11), expectedRevision = day.Revision,
        })).StatusCode);

        var route = $"/api/admin/technicians/{h.TechnicianId}/working-schedule";
        object Week(string start, string end) => new
        {
            useDefault = false,
            periods = new[] { "MONDAY", "TUESDAY", "WEDNESDAY", "THURSDAY", "FRIDAY", "SATURDAY" }.Select(d => new { day = d, start, end }).ToArray(),
        };
        // The technician (or Sales) cannot change any working schedule, their own included.
        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, h.TechnicianId).PutAsJsonAsync(route, Week("08:00", "17:00"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales).PutAsJsonAsync(route, Week("08:00", "17:00"))).StatusCode);
        // A Manager may change it: the authorized night visit was already outside working hours and is not counted as a new conflict.
        Assert.Equal(HttpStatusCode.OK, (await manager.PutAsJsonAsync(route, Week("08:00", "17:00"))).StatusCode);
        // A change that would push the daytime visit out of working hours is refused, as before.
        await AssertFailureAsync(await manager.PutAsJsonAsync(route, Week("08:00", "10:00")), HttpStatusCode.Conflict, SchedulingErrorCodes.TechnicianHasConflictingAppointments);
        // Once that visit is no longer active (the work is stopped and its visit cancelled), the change goes through.
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync($"/api/manager/after-sales/requests/{day.RequestId}/stop", new { reason = "Customer cancelled by phone" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PutAsJsonAsync(route, Week("08:00", "10:00"))).StatusCode);
    }
}
