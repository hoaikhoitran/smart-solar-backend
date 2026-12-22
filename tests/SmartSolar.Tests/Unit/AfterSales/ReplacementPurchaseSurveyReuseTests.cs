using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.OnSiteSurveys;
using SmartSolar.Modules.PreSurvey.Entities;
using SmartSolar.Modules.PreSurvey.Enums;
using SmartSolar.Modules.Quotations;
using SmartSolar.Modules.Scheduling.Constants;
using SmartSolar.Modules.Scheduling.Entities;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;
using static SmartSolar.Tests.Unit.AfterSales.OnSiteReplacementPurchaseTests;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Replacement purchase survey reuse (2026-12-21). A customer-paid replacement (on-site or off-site origin) reuses the original installation's completed survey
/// when it opens: the purchase's own report is COMPLETED at once with the original's measurements, obstacles, three criteria and FEASIBLE conclusion, names the
/// original report and version, has no appointment and no bill of materials; the survey request is Completed with no booking. A stated change or an original
/// survey that cannot be reused opens nothing and returns AFTER_SALES_REPLACEMENT_SURVEY_REQUIRED with the reasons. A purchase opened before 2026-12-21 that
/// still waits on its survey appointment is completed the same way on that appointment, which is cancelled. Normal surveys are untouched. Data is SYNTHETIC.
/// </summary>
public sealed class ReplacementPurchaseSurveyReuseTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<Visit> DamagedAsync(AfterSalesTestContext ctx, int damaged = 1)
    {
        var v = await MaintenanceVisitAsync(ctx, damaged);
        for (var i = 0; i < damaged; i++) Assert.True((await ctx.OnSite().RecordDamageAsync(v.H.TechnicianId, v.VisitId, Damage(v, i), None)).Succeeded);
        return v;
    }

    private static async Task<(Visit V, OnSiteReplacementPurchaseView P)> OpenedAsync(AfterSalesTestContext ctx)
    {
        var v = await DamagedAsync(ctx);
        var started = await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, v.Panels[0].Id, Agreed(v), None);
        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        return (v, started.Value!);
    }

    private static IReadOnlyList<string> Reasons<T>(OperationResult<T> result) => Detail(result, "reasons").EnumerateArray().Select(r => r.GetString()!).ToList();

    private static System.Text.Json.JsonElement Detail<T>(OperationResult<T> result, string name)
        => System.Text.Json.JsonSerializer.SerializeToElement(result.Details, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
            .GetProperty(name);

    private static Task<int> EventsAsync(AfterSalesTestContext ctx, string type) => ctx.Db.AfterSalesEvents.AsNoTracking().CountAsync(e => e.EventType == type);

    /// <summary>
    /// A purchase as the API deployed before 2026-12-21 left it (production shape): the REPLACEMENT_PURCHASE survey request in Scheduled with the technician's
    /// ACCEPTED on-site survey appointment starting now, the item closed DECLINED, no report yet. Written directly, as that version wrote it.
    /// </summary>
    internal static async Task<(SurveyRequest Survey, TechnicianAppointment Appointment)> LegacyPurchaseAsync(AfterSalesTestContext ctx, Visit v, int index = 0)
    {
        var now = ctx.Clock.GetUtcNow();
        var request = await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == v.RequestId);
        var zone = await ctx.Db.InstallationProjects.AsNoTracking().Where(p => p.Id == v.H.ProjectId).Select(p => p.OperationalZoneId).SingleAsync();
        var survey = new SurveyRequest
        {
            Id = Guid.NewGuid(), PropertySiteId = request.PropertySiteId, Source = SurveyRequestSources.ReplacementPurchase, Status = SurveyRequestStatus.Scheduled,
            SubmittedAt = now, AssignedAt = now, ScheduledAt = now, OriginServiceRequestId = request.Id, OriginAssetId = v.Panels[index].Id,
            OriginServiceItemId = v.DamageItems[index],
        };
        ctx.Db.SurveyRequests.Add(survey);
        await ctx.Db.SaveChangesAsync();
        var appointment = new TechnicianAppointment
        {
            Id = Guid.NewGuid(), AppointmentType = AppointmentTypes.PreSurvey, SurveyRequestId = survey.Id, PropertySiteId = request.PropertySiteId,
            OperationalZoneId = zone, StartsAt = now, EndsAt = now.AddMinutes(60), ReservedTechnicianUserId = v.H.TechnicianId,
            AssignedTechnicianUserId = v.H.TechnicianId, Status = AppointmentStatuses.Accepted, AssignmentSource = AssignmentSources.SelfAccepted,
            CustomerNote = $"Mua thiết bị thay thế cho {v.Panels[index].SerialNumber}", BookedByUserId = v.H.TechnicianId, BookedAt = now, AcceptedAt = now,
            AssignedAt = now, CreatedAt = now, UpdatedAt = now,
        };
        ctx.Db.TechnicianAppointments.Add(appointment);
        var item = await ctx.Db.ServiceItems.SingleAsync(i => i.Id == v.DamageItems[index]);
        item.Status = ItemStatuses.Declined;
        await ctx.Db.SaveChangesAsync();
        ctx.Db.ChangeTracker.Clear();
        return (survey, appointment);
    }

    // ================================================================== new purchases: reuse when the purchase opens

    [Fact]
    public async Task A_purchase_reuses_the_original_survey_as_it_stands_with_its_provenance_and_no_new_measurement()
    {
        await using var ctx = Create();
        var v = await DamagedAsync(ctx);
        var original = await OriginalReportAsync(ctx, v.H.ProjectId);
        var originalObstacles = await ctx.Db.OnSiteSurveyObstacles.AsNoTracking().Where(o => o.ReportId == original.Id).OrderBy(o => o.SortOrder).ToListAsync();
        var now = ctx.Clock.GetUtcNow();
        var tech = v.H.TechnicianId;

        var started = await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[0].Id, Agreed(v), None);

        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        var p = started.Value!;
        var report = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == p.SurveyRequestId);
        Assert.Equal(p.SurveyReportId, report.Id);
        // The purchase's own report: COMPLETED now by the after-sales technician, no appointment, naming the reused report and version (never its dates).
        Assert.Equal(((Guid?)null, tech, OnSiteSurveyStatuses.Completed, 1, now, now, (Guid?)original.Id, (int?)original.Version),
            (report.AppointmentId, report.TechnicianUserId, report.Status, report.Version, report.StartedAt!.Value, report.CompletedAt!.Value, report.ReusedFromReportId,
                report.ReusedFromVersion));
        // Measurements, configuration, criteria and conclusion as the original states them; no bill of materials (the cart is new); no photo copied or required.
        Assert.Equal((original.RoofType, original.RoofMaterial, original.RoofLengthM, original.RoofWidthM, original.UsableAreaM2, original.TiltDegree, original.AzimuthDegree,
                original.RoofCondition, original.ElectricalCabinetNotes, original.ElectricalConnectionNotes),
            (report.RoofType, report.RoofMaterial, report.RoofLengthM, report.RoofWidthM, report.UsableAreaM2, report.TiltDegree, report.AzimuthDegree, report.RoofCondition,
                report.ElectricalCabinetNotes, report.ElectricalConnectionNotes));
        Assert.Equal((original.FireSafetySuitability, original.StructuralSuitability, original.ElectricalSuitability, "FEASIBLE"),
            (report.FireSafetySuitability, report.StructuralSuitability, report.ElectricalSuitability, report.InstallationFeasibility));
        Assert.Null(report.BillOfMaterialsJson);
        Assert.False(await ctx.Db.OnSiteSurveyAttachments.AnyAsync(a => a.ReportId == report.Id));
        var obstacles = await ctx.Db.OnSiteSurveyObstacles.AsNoTracking().Where(o => o.ReportId == report.Id).OrderBy(o => o.SortOrder).ToListAsync();
        Assert.Equal(originalObstacles.Select(o => (o.Kind, o.Description, o.HeightM, o.AreaM2)), obstacles.Select(o => (o.Kind, o.Description, o.HeightM, o.AreaM2)));
        Assert.Contains($"biên bản khảo sát kỹ thuật lần {original.Version} của công trình hiện hữu", report.Notes);
        Assert.Contains("không khảo sát lại", report.Notes);
        // No booking, no appointment, no new site survey claimed.
        var survey = await ctx.Db.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == p.SurveyRequestId);
        Assert.Equal((SurveyRequestStatus.Completed, (DateTimeOffset?)null, (DateTimeOffset?)null, (Guid?)null),
            (survey.Status, survey.AssignedAt, survey.ScheduledAt, survey.AssignedSaleId));
        Assert.False(await ctx.Db.TechnicianAppointments.AnyAsync(a => a.SurveyRequestId == survey.Id));
        // The original survey is never changed; the reuse is audited on the report, the device and the request.
        var after = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.Id == original.Id);
        Assert.Equal((original.Version, original.Revision, original.UpdatedAt, original.Status), (after.Version, after.Revision, after.UpdatedAt, after.Status));
        var events = await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.EventType == ReplacementSurveyReuse.ReusedEvent).ToListAsync();
        Assert.Equal([(EventSubjects.Asset, v.Panels[0].Id), (EventSubjects.Request, v.RequestId), (EventSubjects.SurveyReport, report.Id)],
            events.Select(e => (e.SubjectType, e.SubjectId)).OrderBy(e => e.SubjectType, StringComparer.Ordinal));
        Assert.All(events, e => Assert.Contains($"{original.Id} v{original.Version}", e.Detail));
        Assert.Equal(0, await EventsAsync(ctx, ReplacementSurveyReasons.ConfirmedEvent));
        // Contract and installation read the purchase facts labelled as reused; the original installation's survey stays an on-site measurement.
        var contracts = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.ContractUnitOfWork(ctx.Db);
        Assert.Equal(TechnicalDataSources.ReusedOriginalSurvey, (await contracts.GetSurveyConclusionAsync(p.SurveyRequestId, None))!.Source);
        Assert.Equal(TechnicalDataSources.OnSiteMeasurement, (await contracts.GetSurveyConclusionAsync(original.SurveyRequestId, None))!.Source);
        var installations = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.InstallationUnitOfWork(ctx.Db);
        var conclusion = (await installations.GetSurveyConclusionAsync(p.SurveyRequestId, None))!;
        Assert.Equal((TechnicalDataSources.ReusedOriginalSurvey, false, 0), (conclusion.Source, conclusion.Blocks, conclusion.MissingAssessment().Count));
        // The device view: the purchase continues (its survey does not wait).
        var device = Assert.Single((await ctx.OnSite().ListAsync(tech, v.VisitId, None)).Value!);
        Assert.Equal((DamagedDeviceActions.ContinuePurchase, (Guid?)report.Id, false),
            (device.NextAction, device.ReplacementPurchase!.SurveyReportId, device.ReplacementPurchase.AwaitsSurvey));

        // The technician builds the quotation straight away: an empty cart of the purchase (nothing of the original installation).
        var cart = await ctx.Installation.Quotations().CreateCartAsync(tech, p.SurveyRequestId, "Replacement panel", None);
        Assert.True(cart.Succeeded, cart.ErrorCode + " " + cart.Message);
        Assert.Empty(cart.Value!.Lines);
        Assert.Equal(report.Id, (await ctx.Db.Quotations.AsNoTracking().SingleAsync(q => q.Id == cart.Value.QuotationId)).OnSiteSurveyReportId);
    }

    [Theory]
    [InlineData("MISSING_FIRE_SAFETY", ReplacementSurveyReasons.OriginalSurveyIncomplete)]
    [InlineData("MISSING_MEASUREMENT", ReplacementSurveyReasons.OriginalSurveyIncomplete)]
    [InlineData("CONDITIONAL", ReplacementSurveyReasons.OriginalSurveyNotFeasible)]
    [InlineData("NOT_SUITABLE", ReplacementSurveyReasons.OriginalSurveyNotFeasible)]
    [InlineData("NOT_COMPLETED", ReplacementSurveyReasons.OriginalSurveyNotFound)]
    public async Task An_original_survey_that_is_incomplete_incompatible_or_unfinished_is_never_reused_and_nothing_is_opened(string state, string reason)
    {
        await using var ctx = Create();
        var v = await DamagedAsync(ctx);
        var original = await OriginalReportAsync(ctx, v.H.ProjectId);
        var reports = ctx.Db.OnSiteSurveyReports.Where(r => r.Id == original.Id);
        _ = state switch
        {
            "MISSING_FIRE_SAFETY" => await reports.ExecuteUpdateAsync(s => s.SetProperty(r => r.FireSafetySuitability, (string?)null)),
            "MISSING_MEASUREMENT" => await reports.ExecuteUpdateAsync(s => s.SetProperty(r => r.RoofType, (string?)null)),
            "CONDITIONAL" => await reports.ExecuteUpdateAsync(s => s.SetProperty(r => r.StructuralSuitability, "SUITABLE_WITH_CONDITIONS")
                .SetProperty(r => r.InstallationFeasibility, "FEASIBLE_WITH_CONDITIONS")),
            "NOT_SUITABLE" => await reports.ExecuteUpdateAsync(s => s.SetProperty(r => r.ElectricalSuitability, "NOT_SUITABLE")
                .SetProperty(r => r.InstallationFeasibility, "NOT_FEASIBLE")),
            _ => await reports.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, OnSiteSurveyStatuses.InProgress)),
        };
        var item = await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == v.DamageItems[0]);

        var refused = await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, v.Panels[0].Id, Agreed(v), None);

        Assert.Equal(AfterSalesErrorCodes.ReplacementSurveyRequired, refused.ErrorCode);
        Assert.Equal([reason], Reasons(refused));
        Assert.Equal(original.Id.ToString(), Detail(refused, "originalReportId").GetString());
        if (state == "MISSING_MEASUREMENT") Assert.True(Detail(refused, "missing").TryGetProperty("roofType", out _));
        // Nothing written: no purchase, no report, the item still offered, the original never amended or filled in.
        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
        Assert.Equal(1, await ctx.Db.OnSiteSurveyReports.CountAsync());
        Assert.Equal((item.Status, item.UpdatedAt), await ctx.Db.ServiceItems.AsNoTracking().Where(i => i.Id == item.Id).Select(i => ValueTuple.Create(i.Status, i.UpdatedAt)).SingleAsync());
        Assert.Equal(original.Version, (await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.Id == original.Id)).Version);
        Assert.Equal(0, await EventsAsync(ctx, ReplacementSurveyReuse.ReusedEvent));
        Assert.NotNull((await ctx.Db.InstalledAssets.AsNoTracking().SingleAsync(a => a.Id == v.Panels[0].Id)).NonOperationalSince);   // still damaged
    }

    [Fact]
    public async Task A_stated_change_requires_a_new_survey_and_changes_required_is_mandatory_and_validated()
    {
        await using var ctx = Create();
        var v = await DamagedAsync(ctx);
        var tech = v.H.TechnicianId;
        Task<OperationResult<OnSiteReplacementPurchaseView>> Start(IReadOnlyList<string>? changes)
            => ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[0].Id, Agreed(v) with { ChangesRequired = changes }, None);

        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await Start(null)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await Start(["ROOF_COLOUR"])).ErrorCode);
        var changed = await Start(["STRUCTURAL", "configuration", "structural"]);

        Assert.Equal(AfterSalesErrorCodes.ReplacementSurveyRequired, changed.ErrorCode);
        Assert.Equal([ReplacementSurveyReasons.StructuralChange, ReplacementSurveyReasons.ConfigurationChange], Reasons(changed));
        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
        Assert.Equal(ItemStatuses.Open, (await ctx.Db.ServiceItems.AsNoTracking().SingleAsync(i => i.Id == v.DamageItems[0])).Status);
        // The same device can be bought once the technician states that no change is needed.
        Assert.True((await Start([])).Succeeded);
    }

    // ================================================================== off-site (pickup) origin

    [Fact]
    public async Task An_off_site_purchase_reuses_the_survey_at_the_return_visit_or_after_it_was_reported_and_reaches_a_new_contract()
    {
        await using var ctx = Create();
        var (o, item) = await OffSiteReturnClosureTests.UnrepairedReturnAuthorizedAsync(ctx);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var tech = o.H.TechnicianId;
        Assert.True((await ctx.Pickups().VerifyReturnAsync(tech, visit, item, await OffSiteRepairTests.ReturnAsync(ctx, o, o.Devices[0].SerialNumber!), None)).Succeeded);
        // The return visit is reported and closed (the technician left without installing anything); the customer confirms the return, which closes the
        // request NOT_COMPLETED / RETURNED_UNREPAIRED — the customer decides to buy afterwards.
        var closed = await ctx.Technician().ReportWorkAsync(tech, visit, "Unrepaired panel handed back", [], [], null, None);
        Assert.True(closed.Succeeded, closed.ErrorCode + " " + closed.Message);
        Assert.True((await ctx.Pickups().AcknowledgeReturnAsync(o.H.CustomerId, item, "Received the original panel", None)).Succeeded);
        var finalRequest = await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == o.RequestId);
        Assert.Equal((ServiceRequestStatuses.NotCompleted, ServiceOutcomes.ReturnedUnrepaired), (finalRequest.Status, finalRequest.Outcome));
        var other = (await ctx.Installation.Scheduling.SeedTechnicianAsync("Other technician", SchedulingTestContext.BinhTan)).Id;

        Assert.Equal(AfterSalesErrorCodes.VisitNotFound, (await ctx.Pickups().StartReplacementPurchaseAsync(other, visit, item, [], None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ValidationFailed, (await ctx.Pickups().StartReplacementPurchaseAsync(tech, visit, item, null, None)).ErrorCode);
        Assert.Equal(AfterSalesErrorCodes.ReplacementSurveyRequired, (await ctx.Pickups().StartReplacementPurchaseAsync(tech, visit, item, ["ELECTRICAL"], None)).ErrorCode);
        Assert.Empty(await ctx.Db.SurveyRequests.AsNoTracking().Where(s => s.OriginPickupItemId == item).ToListAsync());

        var started = await ctx.Pickups().StartReplacementPurchaseAsync(tech, visit, item, [], None);

        Assert.True(started.Succeeded, started.ErrorCode + " " + started.Message);
        var purchase = started.Value!;
        Assert.Null(purchase.AppointmentId);
        var report = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == purchase.SurveyRequestId);
        var original = await OriginalReportAsync(ctx, o.H.ProjectId);
        Assert.Equal((purchase.SurveyReportId, (Guid?)original.Id, (Guid?)null), (report.Id, report.ReusedFromReportId, report.AppointmentId));
        Assert.Equal(VisitStatuses.Reported, (await ctx.Db.ServiceVisits.AsNoTracking().SingleAsync(x => x.Id == visit)).Status);   // never reopened
        Assert.Equal((finalRequest.Status, finalRequest.Outcome, finalRequest.CompletedAt),   // the purchase never changes the closed request
            await ctx.Db.ServiceRequests.AsNoTracking().Where(r => r.Id == o.RequestId).Select(r => ValueTuple.Create(r.Status, r.Outcome, r.CompletedAt)).SingleAsync());
        Assert.Equal(1, await ctx.Db.AfterSalesEvents.CountAsync(e => e.EventType == ReplacementSurveyReuse.ReusedEvent && e.SubjectType == EventSubjects.Asset
            && e.SubjectId == purchase.OriginalAssetId));

        var flow = ctx.Installation;
        var catalog = await AutomaticQuotationFixture.SeedCatalogAsync(flow);
        var cart = (await flow.Quotations().CreateCartAsync(tech, purchase.SurveyRequestId, "Replacement panel", None)).Value!;
        foreach (var (product, quantity) in new[] { (catalog.Panel.Id, 1m), (catalog.Labor.Id, 1m) })
            cart = (await flow.Quotations().AddCartLineAsync(tech, cart.QuotationId, cart.Revision, product, quantity, None)).Value!;
        Assert.Equal(QuotationErrorCodes.ServicePackageIncompatible, (await flow.Quotations().SetCartServicePackageAsync(tech, cart.QuotationId,
            QuotationPackageRules.DisasterProtection, Guid.NewGuid(), cart.Revision, None)).ErrorCode);
        var issued = await flow.Quotations().IssueCartAsync(tech, cart.QuotationId, cart.Revision, None);
        Assert.True(issued.Succeeded, issued.Message);
        var agreed = await flow.QuotationsWithPaymentPlan().RecordOnSiteDecisionAsync(tech, cart.QuotationId,
            new OnSiteDecisionInput(OnSiteDecisions.Agreed, issued.Value!.Revision, "Agreed to buy the replacement"), None);
        Assert.True(agreed.Succeeded, agreed.Message);
        var contractId = agreed.Value!.ContractId!.Value;

        await ContractSigningFlow.SignedAsync(flow, tech, o.H.CustomerId, o.H.ManagerId, contractId);
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        Assert.NotEqual(o.H.ContractId, contractId);
        Assert.Equal((purchase.SurveyRequestId, issued.Value.TotalAmount, (decimal?)null), (contract.SurveyRequestId, contract.TotalAmount, contract.ServicePackagesTotal));
        Assert.False(await ctx.Db.ContractServicePackages.AnyAsync(s => s.ContractId == contractId));   // nothing of the original contract is transferred
        var signed = await ContractRefinementTests.FinalModelAsync(flow, contractId);
        Assert.Equal(TechnicalDataSources.ReusedOriginalSurvey, signed.Content.TechnicalSurvey!.Source);
        Assert.Equal(contract.TotalAmount, signed.Content.PaymentObligations.Sum(x => x.Amount));
        Assert.Contains("Cơ sở số liệu khảo sát", ContractRefinementTests.PdfText(signed));

        // Idempotent from the reported visit.
        var again = await ctx.Pickups().StartReplacementPurchaseAsync(tech, visit, item, [], None);
        Assert.Equal((true, false, purchase.SurveyRequestId), (again.Succeeded, again.Value!.Created, again.Value.SurveyRequestId));
    }

    [Fact]
    public async Task An_off_site_purchase_is_never_opened_from_a_cancelled_or_duplicate_request()
    {
        await using var ctx = Create();
        var (o, item) = await OffSiteReturnClosureTests.UnrepairedReturnAuthorizedAsync(ctx);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var tech = o.H.TechnicianId;
        Assert.True((await ctx.Pickups().VerifyReturnAsync(tech, visit, item, await OffSiteRepairTests.ReturnAsync(ctx, o, o.Devices[0].SerialNumber!), None)).Succeeded);
        Assert.True((await ctx.Technician().ReportWorkAsync(tech, visit, "Unrepaired panel handed back", [], [], null, None)).Succeeded);
        foreach (var status in new[] { ServiceRequestStatuses.Cancelled, ServiceRequestStatuses.ClosedDuplicate })
        {
            await ctx.Db.ServiceRequests.Where(r => r.Id == o.RequestId).ExecuteUpdateAsync(x => x.SetProperty(r => r.Status, status)
                .SetProperty(r => r.CancelledAt, ctx.Clock.GetUtcNow()));
            Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.Pickups().StartReplacementPurchaseAsync(tech, visit, item, [], None)).ErrorCode);
        }
        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
    }

    [Fact]
    public async Task An_on_site_purchase_is_never_opened_from_a_closed_request_because_opening_it_settles_the_request()
    {
        await using var ctx = Create();
        // Withdrawn after the reported inspection.
        var v = await DamagedAsync(ctx);
        await ctx.Db.ServiceVisits.Where(x => x.Id == v.VisitId).ExecuteUpdateAsync(x => x.SetProperty(y => y.Status, VisitStatuses.Reported)
            .SetProperty(y => y.Purpose, VisitPurposes.Inspection).SetProperty(y => y.Report, "Inspection reported").SetProperty(y => y.ReportedAt, ctx.Clock.GetUtcNow()));
        await ctx.Db.ServiceRequests.Where(r => r.Id == v.RequestId).ExecuteUpdateAsync(x => x.SetProperty(r => r.Status, ServiceRequestStatuses.Cancelled)
            .SetProperty(r => r.CancelledAt, ctx.Clock.GetUtcNow()));
        Assert.Equal(AfterSalesErrorCodes.InvalidState, (await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, v.Panels[0].Id, Agreed(v), None)).ErrorCode);
        Assert.Equal(0, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
    }

    // ================================================================== purchases opened before 2026-12-21 (waiting on a survey appointment)

    [Fact]
    public async Task An_older_purchase_waiting_on_its_appointment_is_completed_by_reuse_and_the_appointment_is_cancelled_not_completed()
    {
        await using var ctx = Create();
        var v = await DamagedAsync(ctx);
        var (survey, appointment) = await LegacyPurchaseAsync(ctx, v);
        var tech = v.H.TechnicianId;
        var surveys = ctx.Installation.OnSite();
        var original = await OriginalReportAsync(ctx, v.H.ProjectId);

        // The device view shows the purchase still waiting on its survey; the basis says it can be reused.
        var waiting = Assert.Single((await ctx.OnSite().ListAsync(tech, v.VisitId, None)).Value!);
        Assert.Equal((DamagedDeviceActions.ContinuePurchase, true, (Guid?)appointment.Id),
            (waiting.NextAction, waiting.ReplacementPurchase!.AwaitsSurvey, waiting.ReplacementPurchase.AppointmentId));
        var basis = (await surveys.GetReplacementBasisAsync(tech, appointment.Id, None)).Value!;
        Assert.Equal((true, 0, (Guid?)original.Id, false), (basis.CanConfirm, basis.ReassessmentReasons.Count, basis.OriginalReportId, basis.Confirmed));
        Assert.Null(basis.OriginalData!.BillOfMaterials);
        // The quotation cannot be built before (no completed survey).
        Assert.False((await ctx.Installation.Quotations().CreateCartAsync(tech, survey.Id, null, None)).Succeeded);

        var reused = await surveys.ConfirmReplacementCompatibilityAsync(tech, appointment.Id, new ReplacementCompatibilityInput([]), None);

        Assert.True(reused.Succeeded, reused.ErrorCode + " " + reused.Message);
        var report = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == survey.Id);
        Assert.Equal(((Guid?)null, (Guid?)original.Id, (int?)original.Version, OnSiteSurveyStatuses.Completed, 1),
            (report.AppointmentId, report.ReusedFromReportId, report.ReusedFromVersion, report.Status, report.Version));
        Assert.Equal((report.ReusedFromReportId, report.ReusedFromVersion), (reused.Value!.ReusedFromReportId, reused.Value.ReusedFromVersion));
        // No survey took place: the appointment is CANCELLED with the reason (never COMPLETED), the request is Completed.
        var cancelled = await ctx.Db.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == appointment.Id);
        Assert.Equal((AppointmentStatuses.Cancelled, OnSiteSurveyHandlers.ReuseCancellationReason), (cancelled.Status, cancelled.CancellationReason));
        Assert.NotNull(cancelled.CancelledAt);
        Assert.Equal(SurveyRequestStatus.Completed, (await ctx.Db.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == survey.Id)).Status);
        Assert.Equal(3, await EventsAsync(ctx, ReplacementSurveyReuse.ReusedEvent));
        var contracts = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.ContractUnitOfWork(ctx.Db);
        Assert.Equal(TechnicalDataSources.ReusedOriginalSurvey, (await contracts.GetSurveyConclusionAsync(survey.Id, None))!.Source);
        var device = Assert.Single((await ctx.OnSite().ListAsync(tech, v.VisitId, None)).Value!);
        Assert.False(device.ReplacementPurchase!.AwaitsSurvey);

        // Repeating it returns the same report (nothing written twice); the cart opens.
        var again = await surveys.ConfirmReplacementCompatibilityAsync(tech, appointment.Id, new ReplacementCompatibilityInput([]), None);
        Assert.True(again.Succeeded, again.ErrorCode + " " + again.Message);
        Assert.Equal(report.Id, again.Value!.ReportId);
        Assert.Equal(3, await EventsAsync(ctx, ReplacementSurveyReuse.ReusedEvent));
        Assert.True((await ctx.Installation.Quotations().CreateCartAsync(tech, survey.Id, null, None)).Succeeded);
        // Another technician never sees it through the cancelled appointment.
        var other = await ctx.Installation.Scheduling.SeedTechnicianAsync("Other technician", SchedulingTestContext.BinhTan);
        Assert.Equal(OnSiteSurveyErrorCodes.AppointmentNotFound,
            (await surveys.ConfirmReplacementCompatibilityAsync(other.Id, appointment.Id, new ReplacementCompatibilityInput([]), None)).ErrorCode);
    }

    [Fact]
    public async Task An_older_purchase_whose_survey_was_started_is_completed_in_place_keeping_its_start_and_photos()
    {
        await using var ctx = Create();
        var v = await DamagedAsync(ctx);
        var (survey, appointment) = await LegacyPurchaseAsync(ctx, v);
        var tech = v.H.TechnicianId;
        var surveys = ctx.Installation.OnSite();
        // The production shape: the technician started the survey (IN_PROGRESS, empty) and added a photo, then never completed it.
        var draft = await surveys.StartAsync(tech, appointment.Id, None);
        Assert.True(draft.Succeeded, draft.ErrorCode + " " + draft.Message);
        var photo = await ctx.Installation.VerifiedFileAsync(tech, FilePurposes.OnSiteSurveyEvidence);
        var attached = await surveys.AddAttachmentAsync(new AddOnSiteSurveyAttachmentCommand(tech, appointment.Id, photo, "SITE", "Damaged panel position"), None);
        Assert.True(attached.Succeeded, attached.ErrorCode + " " + attached.Message);
        var startedAt = (await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.Id == draft.Value!.ReportId)).StartedAt;
        ctx.Clock.Now = ctx.Clock.GetUtcNow().AddMinutes(20);

        var reused = await surveys.ConfirmReplacementCompatibilityAsync(tech, appointment.Id, new ReplacementCompatibilityInput([], ExpectedRevision: attached.Value!.Revision), None);

        Assert.True(reused.Succeeded, reused.ErrorCode + " " + reused.Message);
        var report = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == survey.Id);
        Assert.Equal((draft.Value!.ReportId, startedAt, ctx.Clock.GetUtcNow(), (Guid?)null, OnSiteSurveyStatuses.Completed),
            (report.Id, report.StartedAt, report.CompletedAt!.Value, report.AppointmentId, report.Status));
        Assert.NotNull(report.ReusedFromReportId);
        Assert.Equal(photo, (await ctx.Db.OnSiteSurveyAttachments.AsNoTracking().SingleAsync(a => a.ReportId == report.Id)).FileId);
        Assert.Equal(AppointmentStatuses.Cancelled, (await ctx.Db.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == appointment.Id)).Status);
    }

    [Fact]
    public async Task An_older_purchase_with_a_stated_change_or_a_criterion_not_suitable_keeps_its_appointment_for_the_full_survey()
    {
        await using var ctx = Create();
        var v = await DamagedAsync(ctx);
        var (survey, appointment) = await LegacyPurchaseAsync(ctx, v);
        var tech = v.H.TechnicianId;
        var surveys = ctx.Installation.OnSite();

        Assert.Equal(CommonErrorCodes.ValidationFailed, (await surveys.ConfirmReplacementCompatibilityAsync(tech, appointment.Id, new ReplacementCompatibilityInput(null), None)).ErrorCode);
        var changed = await surveys.ConfirmReplacementCompatibilityAsync(tech, appointment.Id, new ReplacementCompatibilityInput(["STRUCTURAL"]), None);
        Assert.Equal(OnSiteSurveyErrorCodes.ReassessmentRequired, changed.ErrorCode);
        Assert.Equal([ReplacementSurveyReasons.StructuralChange], Reasons(changed));
        var unsuitable = await surveys.ConfirmReplacementCompatibilityAsync(tech, appointment.Id,
            new ReplacementCompatibilityInput([], "SUITABLE", "NOT_SUITABLE", "SUITABLE", "Rafters rotten"), None);
        Assert.Equal(OnSiteSurveyErrorCodes.ReassessmentRequired, unsuitable.ErrorCode);
        Assert.Equal([ReplacementSurveyReasons.CriterionNotSuitable], Reasons(unsuitable));
        Assert.Equal(OnSiteSurveyErrorCodes.AppointmentNotFound,
            (await surveys.ConfirmReplacementCompatibilityAsync(v.H.ManagerId, appointment.Id, new ReplacementCompatibilityInput([]), None)).ErrorCode);
        Assert.False(await ctx.Db.OnSiteSurveyReports.AnyAsync(r => r.SurveyRequestId == survey.Id));
        Assert.Equal(AppointmentStatuses.Accepted, (await ctx.Db.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == appointment.Id)).Status);
        Assert.Equal(0, await EventsAsync(ctx, ReplacementSurveyReuse.ReusedEvent));

        // The full on-site survey runs on the same appointment (a real measurement); a later reuse never relabels it.
        var started = await surveys.StartAsync(tech, appointment.Id, None);
        Assert.True((await surveys.SaveAsync(new SaveOnSiteSurveyCommand(tech, appointment.Id, started.Value!.Revision, OnSiteSurveyTests.FullData()), None)).Succeeded);
        var attached = await surveys.AddAttachmentAsync(new AddOnSiteSurveyAttachmentCommand(tech, appointment.Id,
            await ctx.Installation.VerifiedFileAsync(tech, FilePurposes.OnSiteSurveyEvidence), "ROOF", "New mounting frame"), None);
        Assert.True((await surveys.CompleteAsync(new CompleteOnSiteSurveyCommand(tech, appointment.Id, attached.Value!.Revision), None)).Succeeded);
        Assert.Equal(AppointmentStatuses.Completed, (await ctx.Db.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == appointment.Id)).Status);
        var contracts = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.ContractUnitOfWork(ctx.Db);
        Assert.Equal(TechnicalDataSources.OnSiteMeasurement, (await contracts.GetSurveyConclusionAsync(survey.Id, None))!.Source);
        Assert.Equal(OnSiteSurveyErrorCodes.AlreadyCompleted,
            (await surveys.ConfirmReplacementCompatibilityAsync(tech, appointment.Id, new ReplacementCompatibilityInput([]), None)).ErrorCode);
    }

    [Fact]
    public async Task A_new_purchase_of_a_device_whose_older_purchase_still_waits_returns_that_purchase_instead_of_opening_another()
    {
        await using var ctx = Create();
        var v = await DamagedAsync(ctx);
        var (survey, appointment) = await LegacyPurchaseAsync(ctx, v);

        var again = await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, v.Panels[0].Id, Agreed(v), None);

        Assert.True(again.Succeeded, again.ErrorCode + " " + again.Message);
        Assert.Equal((false, survey.Id, (Guid?)appointment.Id, (Guid?)null), (again.Value!.Created, again.Value.SurveyRequestId, again.Value.AppointmentId, again.Value.SurveyReportId));
        Assert.Equal(1, await ctx.Db.SurveyRequests.CountAsync(s => s.Source == SurveyRequestSources.ReplacementPurchase));
        Assert.False(await ctx.Db.OnSiteSurveyReports.AnyAsync(r => r.SurveyRequestId == survey.Id));
    }

    [Fact]
    public async Task A_normal_survey_appointment_never_takes_the_reuse_and_keeps_the_full_on_site_survey()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var normal = await ctx.ConfirmedSurveyAsync("Normal survey customer");

        Assert.Equal(OnSiteSurveyErrorCodes.NotReplacementPurchase,
            (await ctx.OnSite().ConfirmReplacementCompatibilityAsync(normal.Technician.Id, normal.AppointmentId, new ReplacementCompatibilityInput([]), None)).ErrorCode);
        Assert.Equal(OnSiteSurveyErrorCodes.NotReplacementPurchase, (await ctx.OnSite().GetReplacementBasisAsync(normal.Technician.Id, normal.AppointmentId, None)).ErrorCode);
        Assert.False(await ctx.Db.OnSiteSurveyReports.AnyAsync(r => r.SurveyRequestId == normal.Request.Request.Id));
        await OnSiteSurveyTests.CompleteAsync(ctx, normal);   // the normal survey is unchanged
        var report = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == normal.Request.Request.Id);
        Assert.Equal(((Guid?)normal.AppointmentId, (Guid?)null), (report.AppointmentId, report.ReusedFromReportId));
        var contracts = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.ContractUnitOfWork(ctx.Db);
        Assert.Equal(TechnicalDataSources.OnSiteMeasurement, (await contracts.GetSurveyConclusionAsync(normal.Request.Request.Id, None))!.Source);
    }
}
