using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.Integration.Catalog;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.FeatureEndpointTestSupport;

namespace SmartSolar.Tests.Integration.AfterSales;

/// <summary>
/// HTTP contracts of bulk serial registration, off-site repair and after-hours visits (2026-12-08) through the real API pipeline (JWT, roles, envelope,
/// error-code → status mapping). Data up to the step under test is built with the production handlers on the API's database (fixture business clock);
/// the steps under test go through HTTP. Storage and presigners are synthetic.
/// </summary>
public sealed class OffSiteRepairEndpointsTests
{
    private static readonly Dictionary<string, string?> Limits = new()
    {
        ["RateLimiting:InstallationWrite:PermitLimit"] = "1000", ["RateLimiting:InstallationRead:PermitLimit"] = "1000",
        ["RateLimiting:InstallationScheduling:PermitLimit"] = "1000", ["RateLimiting:QuotationWrite:PermitLimit"] = "1000",
        ["RateLimiting:ContractRead:PermitLimit"] = "1000", ["RateLimiting:ContractWrite:PermitLimit"] = "1000", ["RateLimiting:PaymentCreate:PermitLimit"] = "1000",
        ["RateLimiting:PaymentStatus:PermitLimit"] = "1000", ["RateLimiting:FilesWrite:PermitLimit"] = "1000",
        ["Payments:ReconciliationWorkerEnabled"] = "false", ["Installation:ScheduleWorkerEnabled"] = "false", ["AfterSales:WorkerEnabled"] = "false",
    };

    private static AuthApiFactory Factory(FakeStorageObjectVerifier? storage = null)
        => Enabled(storage ?? new FakeStorageObjectVerifier(), new FakeRagServiceClient(), Limits, services =>
        {
            services.RemoveAll<IStorageUploadUrlSigner>();
            services.AddSingleton<IStorageUploadUrlSigner>(new FakeStorageUploadUrlSigner());
        });

    [Fact]
    public async Task Serial_batch_endpoint_registers_a_range_with_rbac_validation_quantity_and_idempotency()
    {
        using var factory = Factory();
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var (_, project, tech, other) = await InstallationTests.ScheduledAsync(ctx);
        await InstallationTests.StartAsync(ctx, project.ProjectId, tech);
        var (panel, _) = await InstallationLotRegistrationTests.ContractedAsync(ctx, project.ContractId);
        var route = $"/api/technicians/me/installation-projects/{project.ProjectId}/assets/serial-batch";
        var range = new { assetType = "PANEL", productId = panel.Id, manufacturer = panel.Brand, model = panel.Model, range = new { prefix = "JK", start = "000001", end = "000010" } };
        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, tech);

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsJsonAsync(route, range)).StatusCode);
        foreach (var role in new[] { RoleCodes.Customer, RoleCodes.Sales, RoleCodes.Manager })
            Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, role).PostAsJsonAsync(route, range)).StatusCode);
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, other).PostAsJsonAsync(route, range),
            HttpStatusCode.NotFound, InstallationErrorCodes.ProjectNotFound);
        var invalid = await technician.PostAsJsonAsync(route, range with { range = new { prefix = "JK", start = "000010", end = "000001" } });
        await AssertFailureAsync(invalid, HttpStatusCode.BadRequest, InstallationErrorCodes.SerialRangeInvalid);
        Assert.True((await BodyOf(invalid)).GetProperty("error").GetProperty("details").TryGetProperty("range.end", out _));

        var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(range) };
        request.Headers.Add("Idempotency-Key", "http-batch-0001");
        var data = await DataOf(await technician.SendAsync(request));
        var panels = data.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("assetType").GetString() == "PANEL").ToList();
        Assert.Equal(10, panels.Count);
        Assert.Contains(panels, a => a.GetProperty("serialNumber").GetString() == "JK000001" && a.GetProperty("quantity").GetInt32() == 1);
        var retry = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(range) };
        retry.Headers.Add("Idempotency-Key", "http-batch-0001");
        Assert.Equal(HttpStatusCode.OK, (await technician.SendAsync(retry)).StatusCode);

        await AssertFailureAsync(await technician.PostAsJsonAsync(route, range with { range = new { prefix = "JK", start = "000011", end = "000013" } }),
            HttpStatusCode.Conflict, InstallationErrorCodes.AssetQuantityExceeded);
        await AssertFailureAsync(await technician.PostAsJsonAsync(route, new { assetType = "PANEL", productId = panel.Id, manufacturer = panel.Brand, model = panel.Model,
            serialNumbers = new[] { "JK000003" } }), HttpStatusCode.Conflict, InstallationErrorCodes.DuplicateSerial);
        await using var check = factory.CreateDbContext();
        Assert.Equal(10, await check.InstalledAssets.CountAsync(a => a.ProjectId == project.ProjectId));
    }

    [Fact]
    public async Task Off_site_repair_endpoints_cover_pickup_acknowledgment_outcome_replacement_and_serial_verification()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Factory(storage);
        _ = factory.Services;
        await using var ctx = AfterSalesTestContext.CreateOn(factory.CreateDbContext());
        var o = await OffSiteRepairTests.RepairVisitAsync(ctx);
        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, o.H.TechnicianId);
        var customer = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer, o.H.CustomerId);
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, o.H.ManagerId);
        var item = await OffSiteRepairTests.ItemAsync(ctx, o, 0);
        var body = new
        {
            destinationType = "MANUFACTURER", destinationName = "Jinko service center", technicianAcknowledged = true,
            items = new[] { new { assetId = item.AssetId, serviceItemId = item.ServiceItemId, physicalCondition = "intact", reportedFault = "hot spot",
                equipmentPhotoFileId = item.EquipmentPhotoFileId, serialLabelPhotoFileId = item.SerialLabelPhotoFileId } },
        };
        var visitRoute = $"/api/technicians/me/after-sales/visits/{o.VisitId}";

        // Pickup: roles, required evidence, then 201 with the receipt.
        foreach (var role in new[] { RoleCodes.Customer, RoleCodes.Sales, RoleCodes.Manager })
            Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, role).PostAsJsonAsync($"{visitRoute}/pickup-receipts", body)).StatusCode);
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{visitRoute}/pickup-receipts", body with { technicianAcknowledged = false }),
            HttpStatusCode.BadRequest, AfterSalesErrorCodes.ValidationFailed);
        var created = await DataOf(await technician.PostAsJsonAsync($"{visitRoute}/pickup-receipts", body), HttpStatusCode.Created);
        var receiptId = created.GetProperty("receiptId").GetGuid();
        Assert.Equal(PickupReceiptStatuses.PendingAcknowledgement, created.GetProperty("status").GetString());
        var pickupItem = created.GetProperty("items")[0];
        var pickupItemId = pickupItem.GetProperty("pickupItemId").GetGuid();
        Assert.Equal(o.Devices[0].SerialNumber, pickupItem.GetProperty("originalSerialNumber").GetString());
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{visitRoute}/pickup-receipts", body), HttpStatusCode.BadRequest, AfterSalesErrorCodes.ValidationFailed);   // photos already used

        // Customer: only their own receipt; acknowledgment.
        var stranger = await ctx.Installation.Scheduling.Inner.SeedUserAsync("Stranger customer");
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer, stranger.Id).PostAsJsonAsync(
            $"/api/customers/me/after-sales/pickup-receipts/{receiptId}/acknowledge", new { note = "x" }), HttpStatusCode.NotFound, AfterSalesErrorCodes.PickupReceiptNotFound);
        var listed = await DataOf(await customer.GetAsync($"/api/customers/me/after-sales/requests/{o.RequestId}/pickup-receipts"));
        Assert.Equal(receiptId, Assert.Single(listed.EnumerateArray()).GetProperty("receiptId").GetGuid());
        var acknowledged = await DataOf(await customer.PostAsJsonAsync($"/api/customers/me/after-sales/pickup-receipts/{receiptId}/acknowledge", new { note = "ok" }));
        Assert.Equal(PickupReceiptStatuses.Confirmed, acknowledged.GetProperty("status").GetString());
        Assert.Equal(OffSiteLabels.UnderWarranty, acknowledged.GetProperty("items")[0].GetProperty("label").GetString());
        Assert.Equal(JsonValueKind.Null, acknowledged.GetProperty("items")[0].GetProperty("replacement").ValueKind);
        var warranty = await DataOf(await customer.GetAsync($"/api/customers/me/after-sales/installations/{o.H.ProjectId}/warranty"));
        var device = warranty.GetProperty("assets").EnumerateArray().Single(a => a.GetProperty("assetId").GetGuid() == o.Devices[0].Id);
        Assert.Equal((PickupItemStatuses.UnderRepair, OffSiteLabels.UnderWarranty), (device.GetProperty("offSiteStatus").GetString(), device.GetProperty("offSiteLabel").GetString()));
        Assert.True((await ctx.Technician().ReportWorkAsync(o.H.TechnicianId, o.VisitId, "taken", [], [], null, CancellationToken.None)).Succeeded);

        // Manager: replacement needs the manufacturer's evidence uploaded by the approver (Manager may now upload SERVICE_EVIDENCE; Sales still may not).
        Assert.Equal(HttpStatusCode.OK, (await manager.PostAsJsonAsync("/api/files/presigned-upload",
            new { purpose = FilePurposes.ServiceEvidence, fileName = "rma.jpg", contentType = FilePolicies.Jpeg, sizeBytes = FakeStorageObjectVerifier.JpegBytes.Length })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales).PostAsJsonAsync("/api/files/presigned-upload",
            new { purpose = FilePurposes.ServiceEvidence, fileName = "rma.jpg", contentType = FilePolicies.Jpeg, sizeBytes = FakeStorageObjectVerifier.JpegBytes.Length })).StatusCode);
        var replacementRoute = $"/api/manager/after-sales/pickup-items/{pickupItemId}/replacement";
        var approval = new { manufacturer = "Jinko", model = "Tiger Neo", serialNumber = "HTTP-RPL-1", specifications = "550 W", reason = "RMA swap", evidenceFileId = (Guid?)null };
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.PostAsJsonAsync(replacementRoute, approval)).StatusCode);
        var evidence = await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence);
        // 2026-12-14: the free-replacement entitlement is decided by the backend at the failed repair — no device can be registered before NOT_REPAIRED.
        await AssertFailureAsync(await manager.PostAsJsonAsync(replacementRoute, approval with { evidenceFileId = evidence }), HttpStatusCode.Conflict,
            SmartSolar.Modules.Warranty.WarrantyErrorCodes.ReplacementNotEligible);
        var failed = await DataOf(await manager.PostAsJsonAsync($"/api/manager/after-sales/pickup-items/{pickupItemId}/outcome", new
        {
            repairOutcome = "NOT_REPAIRED", note = "Manufacturer test bench: cells dead",
            evidenceFileId = await ctx.Installation.VerifiedFileAsync(o.H.ManagerId, FilePurposes.ServiceEvidence), originalDisposition = "Retained by the manufacturer",
        }));
        Assert.Equal(OffSiteRepairOutcomes.NotRepaired, failed.GetProperty("items")[0].GetProperty("repairOutcome").GetString());
        await AssertFailureAsync(await manager.PostAsJsonAsync(replacementRoute, approval), HttpStatusCode.Conflict, AfterSalesErrorCodes.EvidenceRequired);
        var approved = await DataOf(await manager.PostAsJsonAsync(replacementRoute, approval with { evidenceFileId = evidence }));
        Assert.Equal("HTTP-RPL-1", approved.GetProperty("items")[0].GetProperty("replacement").GetProperty("serialNumber").GetString());
        Assert.Equal(o.H.ManagerId, approved.GetProperty("items")[0].GetProperty("replacement").GetProperty("approvedByUserId").GetGuid());
        await AssertFailureAsync(await manager.PostAsJsonAsync($"/api/manager/after-sales/pickup-items/{pickupItemId}/outcome", new { repairOutcome = "REPAIRED" }),
            HttpStatusCode.Conflict, AfterSalesErrorCodes.InvalidState);
        var staff = await DataOf(await manager.GetAsync($"/api/manager/after-sales/requests/{o.RequestId}/pickup-receipts"));
        Assert.Equal(OffSiteRepairOutcomes.ReplacedByManufacturer, staff[0].GetProperty("items")[0].GetProperty("repairOutcome").GetString());

        // Technician on the reinstallation visit: mismatch 409 with details, then the approved serial.
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var returnRoute = $"/api/technicians/me/after-sales/visits/{visit}/pickup-items/{pickupItemId}/return";
        var wrong = await OffSiteRepairTests.ReturnAsync(ctx, o, o.Devices[0].SerialNumber!);
        var mismatch = await technician.PostAsJsonAsync(returnRoute, new { returnedSerialNumber = wrong.ReturnedSerialNumber,
            returnPhotoFileId = wrong.ReturnPhotoFileId, serialLabelPhotoFileId = wrong.SerialLabelPhotoFileId });
        await AssertFailureAsync(mismatch, HttpStatusCode.Conflict, AfterSalesErrorCodes.SerialMismatch);
        Assert.Equal("HTTP-RPL-1", (await BodyOf(mismatch)).GetProperty("error").GetProperty("details").GetProperty("expectedSerialNumber").GetString());
        var verified = await DataOf(await technician.PostAsJsonAsync(returnRoute, new { returnedSerialNumber = "http-rpl-1",
            returnPhotoFileId = wrong.ReturnPhotoFileId, serialLabelPhotoFileId = wrong.SerialLabelPhotoFileId }));
        Assert.Equal(PickupItemStatuses.Replaced, verified.GetProperty("items")[0].GetProperty("status").GetString());
        await using var check = factory.CreateDbContext();
        Assert.Equal(InstalledAssetStatuses.PendingAcceptance, (await check.InstalledAssets.AsNoTracking().SingleAsync(a => a.SerialNumber == "HTTP-RPL-1")).Status);
    }

    [Fact]
    public async Task After_hours_visit_scheduling_needs_the_manager_flag_and_a_reason_and_returns_it()
    {
        using var factory = Factory();
        _ = factory.Services;
        await using var ctx = AfterSalesTestContext.CreateOn(factory.CreateDbContext());
        var h = await ctx.HandedOverAsync();
        var fault = await ctx.FaultAsync(h, "Night outage");
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, h.ManagerId);
        // The API runs on the wall clock: a night ten days from now (local Asia/Ho_Chi_Minh), 22:00 → 01:00.
        var date = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).Date.AddDays(10);
        var startsAt = new DateTimeOffset(date.Year, date.Month, date.Day, 22, 0, 0, TimeSpan.FromHours(7));
        var route = $"/api/manager/after-sales/requests/{fault.RequestId}/visits";
        var body = new { technicianUserId = h.TechnicianId, startsAt, endsAt = startsAt.AddHours(3), reason = (string?)null, expectedRevision = fault.Revision,
            crossZoneAuthorized = false, companyCaused = false, afterHoursAuthorized = true };

        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales).PostAsJsonAsync(route, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, h.TechnicianId).PostAsJsonAsync(route, body)).StatusCode);
        // Business V3: visit scheduling is Admin dispatch (a Manager gets 403).
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync(route, body)).StatusCode);
        var admin = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Admin, h.AdminId);
        await AssertFailureAsync(await admin.PostAsJsonAsync(route, body), HttpStatusCode.BadRequest, AfterSalesErrorCodes.ReasonRequired);
        var refused = await admin.PostAsJsonAsync(route, body with { reason = "Outage", afterHoursAuthorized = false });
        await AssertFailureAsync(refused, HttpStatusCode.Conflict, AfterSalesErrorCodes.TechnicianConflict);

        var scheduled = await DataOf(await admin.PostAsJsonAsync(route, body with { reason = "Outage at a clinic" }));
        var visit = scheduled.GetProperty("visits")[0];
        Assert.Equal("Outage at a clinic", visit.GetProperty("afterHoursReason").GetString());
        Assert.Equal(startsAt, visit.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal(TimeSpan.FromHours(7), visit.GetProperty("startsAt").GetDateTimeOffset().Offset);
    }
}
