using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Installations;
using SmartSolar.Tests.Integration.Catalog;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.FeatureEndpointTestSupport;
using static SmartSolar.Tests.TestSupport.SchedulingTestContext;

namespace SmartSolar.Tests.Integration.InstallationWorkflow;

/// <summary>
/// The installation equipment HTTP contract (2026-11-30) through the real API: GET contracted-equipment, the unchanged POST assets, PUT and DELETE of one
/// asset — envelope, RBAC (401 / 403 / 404), validation (400), state and revision conflicts (409), and the Swagger operations. The project up to
/// IN_PROGRESS is built with the production handlers on the API's database; every step under test goes through HTTP. Data is SYNTHETIC.
/// </summary>
public sealed class InstallationAssetEndpointsTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly Dictionary<string, string?> GenerousLimits = new()
    {
        ["RateLimiting:InstallationWrite:PermitLimit"] = "1000", ["RateLimiting:InstallationRead:PermitLimit"] = "1000",
        ["RateLimiting:InstallationScheduling:PermitLimit"] = "1000", ["RateLimiting:SchedulingRead:PermitLimit"] = "1000",
        ["Payments:ReconciliationWorkerEnabled"] = "false", ["Installation:ScheduleWorkerEnabled"] = "false", ["AfterSales:WorkerEnabled"] = "false",
        ["Scheduling:EscalationWorkerEnabled"] = "false", ["Dispatch:WorkerEnabled"] = "false",
    };

    [Fact]
    public async Task Technician_loads_contracted_equipment_registers_corrects_and_removes_assets_through_the_api()
    {
        using var factory = Enabled(new FakeStorageObjectVerifier(), new FakeRagServiceClient(), GenerousLimits);
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);   // Business V4: both signatures before the deposit
        await PaymentPlanFlow.PayCashAsync(ctx, flow, 1);
        Assert.True((await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None)).Succeeded);
        var projectId = (await ctx.Schedules().GetForCustomerAsync(flow.CustomerId, flow.ContractId, None)).Value!.First().ProjectId!.Value;
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        ctx.Clock.Now = At(9, 0, Day.AddDays(1)).ToUniversalTime();
        Assert.True((await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.SafeSite)).Succeeded);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, projectId, flow.TechnicianId);

        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, flow.TechnicianId);
        var stranger = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, Guid.NewGuid());
        var route = $"/api/technicians/me/installation-projects/{projectId}";

        // GET contracted-equipment: RBAC, then the signed quotation's equipment, nothing installed yet.
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync($"{route}/contracted-equipment")).StatusCode);
        foreach (var role in new[] { RoleCodes.Customer, RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin })
            Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, role).GetAsync($"{route}/contracted-equipment")).StatusCode);
        await AssertFailureAsync(await stranger.GetAsync($"{route}/contracted-equipment"), HttpStatusCode.NotFound, InstallationErrorCodes.ProjectNotFound);
        var contractedResponse = await technician.GetAsync($"{route}/contracted-equipment");
        var envelope = JsonDocument.Parse(await contractedResponse.Content.ReadAsStringAsync()).RootElement;
        Assert.True(envelope.GetProperty("isSuccess").GetBoolean());
        Assert.Equal(JsonValueKind.Null, envelope.GetProperty("error").ValueKind);
        Assert.False(string.IsNullOrEmpty(envelope.GetProperty("traceId").GetString()));
        var contracted = envelope.GetProperty("data");
        Assert.Equal(flow.ContractId, contracted.GetProperty("contractId").GetGuid());
        Assert.True(contracted.GetProperty("canModifyAssets").GetBoolean());
        var items = contracted.GetProperty("items").EnumerateArray().ToList();
        var panelItem = items.Single(i => i.GetProperty("assetType").GetString() == "PANEL");
        var inverterItem = items.Single(i => i.GetProperty("assetType").GetString() == "INVERTER");
        var panelId = panelItem.GetProperty("productId").GetGuid();
        var inverterId = inverterItem.GetProperty("productId").GetGuid();
        var panels = (int)panelItem.GetProperty("contractedQuantity").GetDecimal();
        Assert.Equal(0, panelItem.GetProperty("installedQuantity").GetInt32());
        Assert.Contains(contracted.GetProperty("excludedLines").EnumerateArray(), e => e.GetProperty("reason").GetString() == ExcludedLineReasons.Service);

        // POST assets (owner rule 2026-12-08): 3 panels too many are refused (409) and nothing is stored; a lot typed 1 short is accepted (pending difference).
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/assets", new
        {
            assets = new object[] { new { assetType = "PANEL", productId = panelId, manufacturer = "Jinko", model = "Tiger Neo", quantity = panels + 3, positionCode = "ROOF" } },
        }), HttpStatusCode.Conflict, InstallationErrorCodes.AssetQuantityExceeded);
        var registered = await DataOf(await technician.PostAsJsonAsync($"{route}/assets", new
        {
            assets = new object[]
            {
                new { assetType = "PANEL", productId = panelId, manufacturer = "Jinko", model = "Tiger Neo", quantity = panels - 1, positionCode = "ROOF" },
                new { assetType = "INVERTER", productId = inverterId, manufacturer = "Huawei", model = "SUN2000", serialNumber = "HTTP-INV-0001" },
            },
        }));
        Assert.Equal(EquipmentComparisonStatuses.ApprovalRequired, registered.GetProperty("equipment").GetProperty("status").GetString());
        var lotId = registered.GetProperty("assets").EnumerateArray().Single(a => a.GetProperty("assetType").GetString() == "PANEL").GetProperty("assetId").GetGuid();
        var revision = registered.GetProperty("revision").GetInt32();

        // PUT: validation (400), missing revision (400), stale revision (409), RBAC; then the correction.
        object Body(int? rev, int quantity, string? reason = "Typed the wrong count") => new
        {
            revision = rev, assetType = "PANEL", productId = panelId, manufacturer = "Jinko", model = "Tiger Neo", quantity, positionCode = "ROOF", reason,
        };
        var assetRoute = $"{route}/assets/{lotId}";
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PutAsJsonAsync(assetRoute, Body(revision, panels))).StatusCode);
        foreach (var role in new[] { RoleCodes.Customer, RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin })
            Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, role).PutAsJsonAsync(assetRoute, Body(revision, panels))).StatusCode);
        await AssertFailureAsync(await stranger.PutAsJsonAsync(assetRoute, Body(revision, panels)), HttpStatusCode.NotFound, InstallationErrorCodes.ProjectNotFound);
        await AssertFailureAsync(await technician.PutAsJsonAsync(assetRoute, Body(revision, 0)), HttpStatusCode.BadRequest, InstallationErrorCodes.AssetQuantityInvalid);
        await AssertFailureAsync(await technician.PutAsJsonAsync(assetRoute, Body(null, panels)), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        await AssertFailureAsync(await technician.PutAsJsonAsync(assetRoute, Body(revision - 1, panels)), HttpStatusCode.Conflict, InstallationErrorCodes.StaleRevision);
        await AssertFailureAsync(await technician.PutAsJsonAsync(assetRoute, Body(revision, panels, null)), HttpStatusCode.Conflict, InstallationErrorCodes.ReasonRequired);
        await AssertFailureAsync(await technician.PutAsJsonAsync($"{route}/assets/{Guid.NewGuid()}", Body(revision, panels)), HttpStatusCode.NotFound,
            InstallationErrorCodes.AssetNotFound);
        var corrected = await DataOf(await technician.PutAsJsonAsync(assetRoute, Body(revision, panels)));
        Assert.Equal(EquipmentComparisonStatuses.Matches, corrected.GetProperty("equipment").GetProperty("status").GetString());
        Assert.Equal(revision + 1, corrected.GetProperty("revision").GetInt32());
        Assert.Equal(panels, corrected.GetProperty("assets").EnumerateArray().Single(a => a.GetProperty("assetId").GetGuid() == lotId).GetProperty("quantity").GetInt32());
        // The same correction again: nothing to change (409), and the contracted view reflects the match.
        await AssertFailureAsync(await technician.PutAsJsonAsync(assetRoute, Body(revision + 1, panels)), HttpStatusCode.Conflict, InstallationErrorCodes.AssetUnchanged);
        var after = await DataOf(await technician.GetAsync($"{route}/contracted-equipment"));
        var panelAfter = after.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == panelId);
        Assert.Equal((panels, 0m, 0m), (panelAfter.GetProperty("installedQuantity").GetInt32(), panelAfter.GetProperty("remainingQuantity").GetDecimal(),
            panelAfter.GetProperty("excessQuantity").GetDecimal()));

        // DELETE with query metadata: an extra lot (here of non-contracted mounting material, which the quantity rule does not limit) is removed;
        // repeating it is 404; customers / staff are 403.
        var rail = await InstallationAssetCorrectionTests.ProductAsync(ctx, "CABLE", "Cadivi", unit: "m", warranty: null);
        var extra = await DataOf(await technician.PostAsJsonAsync($"{route}/assets", new
        {
            assets = new object[] { new { assetType = "OTHER", productId = rail.Id, manufacturer = "Cadivi", model = "CV-4", quantity = 2, positionCode = "DUP" } },
        }));
        var extraId = extra.GetProperty("assets").EnumerateArray().Single(a => a.GetProperty("positionCode").GetString() == "DUP").GetProperty("assetId").GetGuid();
        var current = extra.GetProperty("revision").GetInt32();
        var deleteRoute = $"{route}/assets/{extraId}?revision={current}&reason={Uri.EscapeDataString("Registered the lot twice")}";
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().DeleteAsync(deleteRoute)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer, flow.CustomerId).DeleteAsync(deleteRoute)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, flow.Manager.Id).DeleteAsync(deleteRoute)).StatusCode);
        await AssertFailureAsync(await technician.DeleteAsync($"{route}/assets/{extraId}?revision={current}"), HttpStatusCode.Conflict, InstallationErrorCodes.ReasonRequired);
        await AssertFailureAsync(await technician.DeleteAsync($"{route}/assets/{extraId}?reason=x"), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        var removed = await DataOf(await technician.DeleteAsync(deleteRoute));
        Assert.DoesNotContain(removed.GetProperty("assets").EnumerateArray(), a => a.GetProperty("assetId").GetGuid() == extraId);
        Assert.Equal(EquipmentComparisonStatuses.Matches, removed.GetProperty("equipment").GetProperty("status").GetString());
        await AssertFailureAsync(await technician.DeleteAsync($"{route}/assets/{extraId}?revision={current + 1}&reason=again"), HttpStatusCode.NotFound,
            InstallationErrorCodes.AssetNotFound);

        // The Manager sees the audit trail of both operations; after the completion report the assets are frozen (409).
        var staff = await DataOf(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, flow.Manager.Id).GetAsync($"/api/installation-projects/{projectId}"));
        var events = staff.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("eventType").GetString()).ToList();
        Assert.Contains(InstallationEventTypes.AssetCorrected, events);
        Assert.Contains(InstallationEventTypes.AssetRemoved, events);
        // Final serial rule (2026-12-09): the count-only panel lot blocks the completion (409, listed in details.unidentified); the technician replaces it by
        // the actual serials (delete the lot, register the range) and then reports.
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/completion-report", new { completionReport = "Array and inverter commissioned." }),
            HttpStatusCode.Conflict, InstallationErrorCodes.SerialsRequired);
        var beforeSerials = (await DataOf(await technician.GetAsync(route))).GetProperty("revision").GetInt32();
        await DataOf(await technician.DeleteAsync($"{route}/assets/{lotId}?revision={beforeSerials}&reason={Uri.EscapeDataString("Replaced by the actual serials")}"));
        var serialised = await DataOf(await technician.PostAsJsonAsync($"{route}/assets/serial-batch", new
        {
            assetType = "PANEL", productId = panelId, manufacturer = "Jinko", model = "Tiger Neo", positionCode = "ROOF",
            range = new { prefix = $"HTTP{Guid.NewGuid():N}"[..12], start = "001", end = panels.ToString("000") },
        }));
        var serialAssetId = serialised.GetProperty("assets").EnumerateArray().First(a => a.GetProperty("assetType").GetString() == "PANEL").GetProperty("assetId").GetGuid();
        var reported = await DataOf(await technician.PostAsJsonAsync($"{route}/completion-report", new { completionReport = "Array and inverter commissioned." }));
        var frozen = reported.GetProperty("revision").GetInt32();
        await AssertFailureAsync(await technician.PutAsJsonAsync($"{route}/assets/{serialAssetId}", Body(frozen, 1)), HttpStatusCode.Conflict, InstallationErrorCodes.InvalidState);
        await AssertFailureAsync(await technician.DeleteAsync($"{route}/assets/{serialAssetId}?revision={frozen}&reason=x"), HttpStatusCode.Conflict, InstallationErrorCodes.InvalidState);
        Assert.False((await DataOf(await technician.GetAsync($"{route}/contracted-equipment"))).GetProperty("canModifyAssets").GetBoolean());
    }

    [Fact]
    public async Task Materials_and_keyed_registrations_through_the_api_with_rbac_validation_and_replay()
    {
        using var factory = Enabled(new FakeStorageObjectVerifier(), new FakeRagServiceClient(), GenerousLimits);
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);   // Business V4: both signatures before the deposit
        await PaymentPlanFlow.PayCashAsync(ctx, flow, 1);
        Assert.True((await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None)).Succeeded);
        var projectId = (await ctx.Schedules().GetForCustomerAsync(flow.CustomerId, flow.ContractId, None)).Value!.First().ProjectId!.Value;
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        ctx.Clock.Now = At(9, 0, Day.AddDays(1)).ToUniversalTime();
        Assert.True((await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.SafeSite)).Succeeded);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, projectId, flow.TechnicianId);
        var cable = await InstallationAssetCorrectionTests.ProductAsync(ctx, "CABLE", "Cadivi", unit: "m", warranty: null);
        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, flow.TechnicianId);
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, flow.Manager.Id);
        var stranger = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, Guid.NewGuid());
        var route = $"/api/technicians/me/installation-projects/{projectId}";
        var contracted = await DataOf(await technician.GetAsync($"{route}/contracted-equipment"));
        var panelId = contracted.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("assetType").GetString() == "PANEL").GetProperty("productId").GetGuid();
        var panels = (int)contracted.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("assetType").GetString() == "PANEL").GetProperty("contractedQuantity").GetDecimal();

        // POST assets with Idempotency-Key: the retry replays (same revision, no new row); another body under the key is 409; a bad key is 400.
        HttpRequestMessage Register(string? key, int quantity)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, $"{route}/assets")
            {
                Content = JsonContent.Create(new { assets = new object[] { new { assetType = "PANEL", productId = panelId, manufacturer = "Jinko", model = "Tiger Neo", quantity } } }),
            };
            if (key is not null) message.Headers.Add("Idempotency-Key", key);
            return message;
        }
        var key = Guid.NewGuid().ToString();
        var first = await DataOf(await technician.SendAsync(Register(key, panels)));
        var replay = await DataOf(await technician.SendAsync(Register(key, panels)));
        Assert.Equal(first.GetProperty("revision").GetInt32(), replay.GetProperty("revision").GetInt32());
        Assert.Equal(1, replay.GetProperty("assets").GetArrayLength());
        await AssertFailureAsync(await technician.SendAsync(Register(key, panels + 1)), HttpStatusCode.Conflict, InstallationErrorCodes.IdempotencyKeyReused);
        await AssertFailureAsync(await technician.SendAsync(Register("bad key!", panels)), HttpStatusCode.BadRequest, InstallationErrorCodes.IdempotencyKeyInvalid);
        Assert.Equal(1, (await DataOf(await technician.GetAsync(route))).GetProperty("assets").GetArrayLength());

        // POST materials: RBAC, validation, then 35 m of an uncontracted cable.
        var revision = replay.GetProperty("revision").GetInt32();
        object Material(int? rev, decimal quantity) => new { revision = rev, productId = cable.Id, quantity, note = "Longer route" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsJsonAsync($"{route}/materials", Material(revision, 35m))).StatusCode);
        foreach (var role in new[] { RoleCodes.Customer, RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin })
            Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, role).PostAsJsonAsync($"{route}/materials", Material(revision, 35m))).StatusCode);
        await AssertFailureAsync(await stranger.PostAsJsonAsync($"{route}/materials", Material(revision, 35m)), HttpStatusCode.NotFound, InstallationErrorCodes.ProjectNotFound);
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/materials", Material(revision, -1m)), HttpStatusCode.BadRequest, InstallationErrorCodes.MaterialQuantityInvalid);
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/materials", Material(revision, 1.2345m)), HttpStatusCode.BadRequest, InstallationErrorCodes.MaterialQuantityInvalid);
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/materials", new { revision, productId = panelId, quantity = 1 }), HttpStatusCode.BadRequest,
            InstallationErrorCodes.MaterialProductInvalid);
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/materials", Material(revision - 1, 35m)), HttpStatusCode.Conflict, InstallationErrorCodes.StaleRevision);
        var recorded = await DataOf(await technician.PostAsJsonAsync($"{route}/materials", Material(revision, 35m)));
        var extra = recorded.GetProperty("uncontractedMaterials")[0];
        var usageId = extra.GetProperty("materialUsageId").GetGuid();
        Assert.Equal((35m, "m"), (extra.GetProperty("actualQuantity").GetDecimal(), extra.GetProperty("unit").GetString()));
        // Materials never touch the panel/inverter comparison (same fingerprint and status as before the record).
        Assert.Equal(replay.GetProperty("equipment").GetProperty("fingerprint").GetString(), recorded.GetProperty("comparison").GetProperty("fingerprint").GetString());
        Assert.Equal(replay.GetProperty("equipment").GetProperty("status").GetString(), recorded.GetProperty("comparison").GetProperty("status").GetString());
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/materials", Material(recorded.GetProperty("revision").GetInt32(), 1m)), HttpStatusCode.Conflict,
            InstallationErrorCodes.MaterialAlreadyRecorded);

        // PUT and DELETE.
        var current = recorded.GetProperty("revision").GetInt32();
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync($"{route}/materials/{usageId}", new { revision = current, quantity = 25.5m, reason = "x" })).StatusCode);
        await AssertFailureAsync(await technician.PutAsJsonAsync($"{route}/materials/{usageId}", new { revision = current, quantity = 25.5m }), HttpStatusCode.Conflict,
            InstallationErrorCodes.ReasonRequired);
        var corrected = await DataOf(await technician.PutAsJsonAsync($"{route}/materials/{usageId}", new { revision = current, quantity = 25.5m, reason = "Remeasured" }));
        Assert.Equal(25.5m, corrected.GetProperty("uncontractedMaterials")[0].GetProperty("actualQuantity").GetDecimal());
        await AssertFailureAsync(await technician.PutAsJsonAsync($"{route}/materials/{Guid.NewGuid()}", new { revision = current + 1, quantity = 1, reason = "x" }),
            HttpStatusCode.NotFound, InstallationErrorCodes.MaterialNotFound);

        // The Manager reads the same comparison (read-only); technicians cannot use the staff route.
        var staffView = await DataOf(await manager.GetAsync($"/api/installation-projects/{projectId}/contracted-equipment"));
        Assert.Equal((false, "FORBIDDEN"), (staffView.GetProperty("canModifyAssets").GetBoolean(), staffView.GetProperty("modifyBlockedReason").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await technician.GetAsync($"/api/installation-projects/{projectId}/contracted-equipment")).StatusCode);

        var removed = await DataOf(await technician.DeleteAsync($"{route}/materials/{usageId}?revision={current + 1}&reason={Uri.EscapeDataString("Wrong site")}"));
        Assert.Equal(0, removed.GetProperty("uncontractedMaterials").GetArrayLength());
        await AssertFailureAsync(await technician.DeleteAsync($"{route}/materials/{usageId}?revision={current + 2}&reason=again"), HttpStatusCode.NotFound,
            InstallationErrorCodes.MaterialNotFound);

        // After the completion report (inverter registered first): frozen.
        var inverterId = contracted.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("assetType").GetString() == "INVERTER").GetProperty("productId").GetGuid();
        await DataOf(await technician.PostAsJsonAsync($"{route}/assets", new
        {
            assets = new object[] { new { assetType = "INVERTER", productId = inverterId, manufacturer = "Huawei", model = "SUN2000", serialNumber = "HTTP-MAT-INV" } },
        }));
        // The keyed panel lot was count-only: the completion needs the actual serials (2026-12-09), so the lot is replaced by a serial range first.
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/completion-report", new { completionReport = "Done." }), HttpStatusCode.Conflict,
            InstallationErrorCodes.SerialsRequired);
        var lotId = first.GetProperty("assets")[0].GetProperty("assetId").GetGuid();
        var beforeSerials = (await DataOf(await technician.GetAsync(route))).GetProperty("revision").GetInt32();
        await DataOf(await technician.DeleteAsync($"{route}/assets/{lotId}?revision={beforeSerials}&reason={Uri.EscapeDataString("Replaced by the actual serials")}"));
        await DataOf(await technician.PostAsJsonAsync($"{route}/assets/serial-batch", new
        {
            assetType = "PANEL", productId = panelId, manufacturer = "Jinko", model = "Tiger Neo",
            range = new { prefix = $"MAT{Guid.NewGuid():N}"[..12], start = "001", end = panels.ToString("000") },
        }));
        var reported = await DataOf(await technician.PostAsJsonAsync($"{route}/completion-report", new { completionReport = "Done." }));
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/materials", Material(reported.GetProperty("revision").GetInt32(), 1m)), HttpStatusCode.Conflict,
            InstallationErrorCodes.InvalidState);
    }

    [Fact]
    public async Task Swagger_documents_the_new_operations_next_to_the_existing_registration()
    {
        using var factory = new AuthApiFactory(new() { ["Swagger:Enabled"] = "true", ["Features:InstallationWorkflow"] = "true" });
        var doc = JsonDocument.Parse(await factory.CreateClient().GetStringAsync("/swagger/v1/swagger.json")).RootElement.GetProperty("paths");
        const string root = "/api/technicians/me/installation-projects/{projectId}";
        Assert.True(doc.GetProperty($"{root}/contracted-equipment").TryGetProperty("get", out _));
        Assert.True(doc.GetProperty($"{root}/assets").TryGetProperty("post", out _));
        var asset = doc.GetProperty($"{root}/assets/{{assetId}}");
        Assert.True(asset.TryGetProperty("put", out _));
        var delete = asset.GetProperty("delete");
        var parameters = delete.GetProperty("parameters").EnumerateArray().Select(p => (p.GetProperty("name").GetString(), p.GetProperty("in").GetString())).ToList();
        Assert.Contains(("revision", "query"), parameters);
        Assert.Contains(("reason", "query"), parameters);
        Assert.Contains(doc.GetProperty($"{root}/assets").GetProperty("post").GetProperty("parameters").EnumerateArray(),
            p => p.GetProperty("name").GetString() == "Idempotency-Key" && p.GetProperty("in").GetString() == "header");
        Assert.True(doc.GetProperty($"{root}/materials").TryGetProperty("post", out _));
        var material = doc.GetProperty($"{root}/materials/{{materialUsageId}}");
        Assert.True(material.TryGetProperty("put", out _));
        Assert.True(material.TryGetProperty("delete", out _));
        Assert.True(doc.GetProperty("/api/installation-projects/{projectId}/contracted-equipment").TryGetProperty("get", out _));
    }
}
