using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Common.Results;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.OnSiteSurveys;
using SmartSolar.Modules.Quotations;
using SmartSolar.Modules.Scheduling.Constants;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.AfterSalesTestContext;
using static SmartSolar.Tests.Unit.AfterSales.OnSiteReplacementPurchaseTests;

namespace SmartSolar.Tests.Unit.AfterSales;

/// <summary>
/// Replacement purchase survey shortcut (2026-12-19): a REPLACEMENT_PURCHASE (on-site or off-site origin) gets its own completed survey from the original
/// installation's verified survey plus the technician's minimal compatibility confirmation (no change reported, the three criteria re-assessed, one new
/// photo); the measurements are carried over and labelled CONFIRMED_ORIGINAL_SURVEY, never the bill of materials. A reported change or an original survey
/// that cannot be reused requires the full on-site survey on the same appointment, and nothing is written. Normal surveys are untouched. The full purchase →
/// contract → installation → acceptance journey is OnSiteReplacementPurchaseTests.The_purchase_continues_through_flow_2_… Data is SYNTHETIC.
/// </summary>
public sealed class ReplacementPurchaseSurveyShortcutTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The confirmation of a replacement that needs no change, every criterion still met.</summary>
    internal static ReplacementCompatibilityInput Compatible(Guid? photo, IReadOnlyList<string>? changes = null, string structural = "SUITABLE", string? reasons = null)
        => new(changes ?? [], "SUITABLE", structural, "SUITABLE", reasons, photo, "SITE", "Same mounting rail and string connection", null);

    private static async Task<(Visit V, OnSiteReplacementPurchaseView P)> OpenedAsync(AfterSalesTestContext ctx)
    {
        var v = await MaintenanceVisitAsync(ctx);
        Assert.True((await ctx.OnSite().RecordDamageAsync(v.H.TechnicianId, v.VisitId, Damage(v), None)).Succeeded);
        var started = await ctx.OnSite().StartAsync(v.H.TechnicianId, v.VisitId, v.Panels[0].Id, Agreed(v), None);
        Assert.True(started.Succeeded, started.Message);
        return (v, started.Value!);
    }

    private static async Task<OnSiteSurveyReport> OriginalReportAsync(AfterSalesTestContext ctx, Guid projectId)
    {
        var request = await ctx.Db.InstallationProjects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.SurveyRequestId).SingleAsync();
        return await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == request);
    }

    private static Task<Guid> PhotoAsync(AfterSalesTestContext ctx, Guid technician) => ctx.Installation.VerifiedFileAsync(technician, FilePurposes.OnSiteSurveyEvidence);

    private static IReadOnlyList<string> Reasons<T>(OperationResult<T> result)
        => System.Text.Json.JsonSerializer.SerializeToElement(result.Details, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
            .GetProperty("reasons").EnumerateArray().Select(r => r.GetString()!).ToList();

    private static Task<int> ConfirmationEventsAsync(AfterSalesTestContext ctx)
        => ctx.Db.AfterSalesEvents.AsNoTracking().CountAsync(e => e.EventType == ReplacementSurveyReasons.ConfirmedEvent);

    // ================================================================== on-site origin

    [Fact]
    public async Task A_replacement_purchase_reuses_the_original_survey_with_a_minimal_confirmation_labelled_as_carried_over()
    {
        await using var ctx = Create();
        var (v, p) = await OpenedAsync(ctx);
        var tech = v.H.TechnicianId;
        var surveys = ctx.Installation.OnSite();
        var original = await OriginalReportAsync(ctx, v.H.ProjectId);

        // Before confirming, the technician sees the original survey (never its bill of materials) and that it can be reused.
        var basis = (await surveys.GetReplacementBasisAsync(tech, p.AppointmentId, None)).Value!;
        Assert.Equal((true, 0, original.Id, original.Version, false, (string?)null), (basis.CanConfirm, basis.ReassessmentReasons.Count, basis.OriginalReportId!.Value,
            basis.OriginalVersion!.Value, basis.Confirmed, basis.PurchaseSurveyStatus));
        Assert.Equal((original.UsableAreaM2, original.RoofType, v.Panels[0].Id), (basis.OriginalData!.UsableAreaM2, basis.OriginalData.RoofType, basis.OriginalAssetId));
        Assert.Null(basis.OriginalData.BillOfMaterials);

        var now = ctx.Clock.GetUtcNow();
        var photo = await PhotoAsync(ctx, tech);
        var confirmed = await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId, Compatible(photo), None);

        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        var report = await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.SurveyRequestId == p.SurveyRequestId);
        // The purchase's own report, by the after-sales technician, on the purchase appointment; completed now (never the original's dates).
        Assert.Equal((p.AppointmentId, tech, OnSiteSurveyStatuses.Completed, 1, now, now), (report.AppointmentId, report.TechnicianUserId, report.Status, report.Version,
            report.StartedAt!.Value, report.CompletedAt!.Value));
        Assert.NotEqual(original.TechnicianUserId, report.TechnicianUserId);
        // Measurements and configuration carried over; the three criteria re-assessed now; no bill of materials (the original cart is never copied).
        Assert.Equal((original.RoofType, original.RoofMaterial, original.RoofLengthM, original.RoofWidthM, original.UsableAreaM2, original.TiltDegree, original.AzimuthDegree,
                original.RoofCondition, original.ElectricalCabinetNotes),
            (report.RoofType, report.RoofMaterial, report.RoofLengthM, report.RoofWidthM, report.UsableAreaM2, report.TiltDegree, report.AzimuthDegree, report.RoofCondition,
                report.ElectricalCabinetNotes));
        Assert.Equal(("SUITABLE", "SUITABLE", "SUITABLE", "FEASIBLE"),
            (report.FireSafetySuitability, report.StructuralSuitability, report.ElectricalSuitability, report.InstallationFeasibility));
        Assert.Null(report.BillOfMaterialsJson);
        Assert.Contains($"biên bản khảo sát kỹ thuật lần {original.Version} của công trình hiện hữu", report.Notes);
        Assert.Contains("không đo lại", report.Notes);
        var attachment = await ctx.Db.OnSiteSurveyAttachments.AsNoTracking().SingleAsync(a => a.ReportId == report.Id);
        Assert.Equal((photo, "SITE"), (attachment.FileId, attachment.Category));
        // Appointment and request completed exactly as after a full survey; the confirmation is audited on the report, the device and the request.
        Assert.Equal(AppointmentStatuses.Completed, (await ctx.Db.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == p.AppointmentId)).Status);
        Assert.Equal(SmartSolar.Modules.PreSurvey.Enums.SurveyRequestStatus.Completed,
            (await ctx.Db.SurveyRequests.AsNoTracking().SingleAsync(s => s.Id == p.SurveyRequestId)).Status);
        var events = await ctx.Db.AfterSalesEvents.AsNoTracking().Where(e => e.EventType == ReplacementSurveyReasons.ConfirmedEvent).ToListAsync();
        Assert.Equal([(EventSubjects.Asset, v.Panels[0].Id), (EventSubjects.Request, v.RequestId), (EventSubjects.SurveyReport, report.Id)],
            events.Select(e => (e.SubjectType, e.SubjectId)).OrderBy(e => e.SubjectType, StringComparer.Ordinal));
        Assert.Contains(original.Id.ToString(), events[0].Detail);
        // Contract and installation read the purchase facts labelled as carried over; the original installation's survey stays an on-site measurement.
        var contracts = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.ContractUnitOfWork(ctx.Db);
        Assert.Equal(TechnicalDataSources.ConfirmedOriginalSurvey, (await contracts.GetSurveyConclusionAsync(p.SurveyRequestId, None))!.Source);
        Assert.Equal(TechnicalDataSources.OnSiteMeasurement, (await contracts.GetSurveyConclusionAsync(original.SurveyRequestId, None))!.Source);
        var installations = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.InstallationUnitOfWork(ctx.Db);
        var conclusion = (await installations.GetSurveyConclusionAsync(p.SurveyRequestId, None))!;
        Assert.Equal((TechnicalDataSources.ConfirmedOriginalSurvey, false, 0), (conclusion.Source, conclusion.Blocks, conclusion.MissingAssessment().Count));

        // Repeating it returns the confirmed report; the basis now shows it as confirmed.
        var again = await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId, Compatible(null), None);
        Assert.Equal(report.Id, again.Value!.ReportId);
        Assert.Equal(3, await ConfirmationEventsAsync(ctx));
        var after = (await surveys.GetReplacementBasisAsync(tech, p.AppointmentId, None)).Value!;
        Assert.Equal((false, true, OnSiteSurveyStatuses.Completed), (after.CanConfirm, after.Confirmed, after.PurchaseSurveyStatus));

        // The technician builds the quotation straight away: an empty cart of the purchase (nothing of the original installation).
        var cart = await ctx.Installation.Quotations().CreateCartAsync(tech, p.SurveyRequestId, "Replacement panel", None);
        Assert.True(cart.Succeeded, cart.Message);
        Assert.Empty(cart.Value!.Lines);
    }

    [Fact]
    public async Task A_reported_change_requires_the_full_survey_on_the_same_appointment_and_writes_nothing()
    {
        await using var ctx = Create();
        var (v, p) = await OpenedAsync(ctx);
        var tech = v.H.TechnicianId;
        var surveys = ctx.Installation.OnSite();

        var refused = await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId, Compatible(await PhotoAsync(ctx, tech), ["STRUCTURAL", "configuration"]), None);

        Assert.Equal(OnSiteSurveyErrorCodes.ReassessmentRequired, refused.ErrorCode);
        Assert.Equal([ReplacementSurveyReasons.StructuralChange, ReplacementSurveyReasons.ConfigurationChange], Reasons(refused));
        Assert.False(await ctx.Db.OnSiteSurveyReports.AnyAsync(r => r.SurveyRequestId == p.SurveyRequestId));
        Assert.Equal(AppointmentStatuses.Accepted, (await ctx.Db.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == p.AppointmentId)).Status);
        Assert.Equal(0, await ConfirmationEventsAsync(ctx));

        // The reassessment is the normal on-site survey on the same appointment; its facts are an on-site measurement and the cart follows as usual.
        var started = await surveys.StartAsync(tech, p.AppointmentId, None);
        Assert.True(started.Succeeded, started.Message);
        Assert.True((await surveys.SaveAsync(new SaveOnSiteSurveyCommand(tech, p.AppointmentId, started.Value!.Revision, OnSiteSurveyTests.FullData()), None)).Succeeded);
        var attached = await surveys.AddAttachmentAsync(new AddOnSiteSurveyAttachmentCommand(tech, p.AppointmentId, await PhotoAsync(ctx, tech), "ROOF", "New mounting frame"), None);
        Assert.True((await surveys.CompleteAsync(new CompleteOnSiteSurveyCommand(tech, p.AppointmentId, attached.Value!.Revision), None)).Succeeded);
        var contracts = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.ContractUnitOfWork(ctx.Db);
        Assert.Equal(TechnicalDataSources.OnSiteMeasurement, (await contracts.GetSurveyConclusionAsync(p.SurveyRequestId, None))!.Source);
        Assert.True((await ctx.Installation.Quotations().CreateCartAsync(tech, p.SurveyRequestId, null, None)).Succeeded);
        // A survey completed in full is never relabelled by a later confirmation.
        Assert.Equal(OnSiteSurveyErrorCodes.AlreadyCompleted, (await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId, Compatible(null), None)).ErrorCode);
    }

    [Theory]
    [InlineData("MISSING_FIRE_SAFETY", ReplacementSurveyReasons.OriginalSurveyIncomplete)]
    [InlineData("CONDITIONAL", ReplacementSurveyReasons.OriginalSurveyNotFeasible)]
    [InlineData("NOT_COMPLETED", ReplacementSurveyReasons.OriginalSurveyNotFound)]
    public async Task An_original_survey_that_is_legacy_conditional_or_unfinished_is_never_reused_or_filled_in(string state, string reason)
    {
        await using var ctx = Create();
        var (v, p) = await OpenedAsync(ctx);
        var original = await OriginalReportAsync(ctx, v.H.ProjectId);
        var reports = ctx.Db.OnSiteSurveyReports.Where(r => r.Id == original.Id);
        _ = state switch
        {
            "MISSING_FIRE_SAFETY" => await reports.ExecuteUpdateAsync(s => s.SetProperty(r => r.FireSafetySuitability, (string?)null)),
            "CONDITIONAL" => await reports.ExecuteUpdateAsync(s => s.SetProperty(r => r.StructuralSuitability, "SUITABLE_WITH_CONDITIONS")
                .SetProperty(r => r.InstallationFeasibility, "FEASIBLE_WITH_CONDITIONS")),
            _ => await reports.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, OnSiteSurveyStatuses.InProgress)),
        };
        var surveys = ctx.Installation.OnSite();

        var basis = (await surveys.GetReplacementBasisAsync(v.H.TechnicianId, p.AppointmentId, None)).Value!;
        var refused = await surveys.ConfirmReplacementCompatibilityAsync(v.H.TechnicianId, p.AppointmentId, Compatible(await PhotoAsync(ctx, v.H.TechnicianId)), None);

        Assert.Equal((false, reason), (basis.CanConfirm, Assert.Single(basis.ReassessmentReasons)));
        Assert.Equal(OnSiteSurveyErrorCodes.ReassessmentRequired, refused.ErrorCode);
        Assert.Equal([reason], Reasons(refused));
        Assert.False(await ctx.Db.OnSiteSurveyReports.AnyAsync(r => r.SurveyRequestId == p.SurveyRequestId));
        Assert.Equal(original.Version, (await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync(r => r.Id == original.Id)).Version);   // never amended
    }

    [Fact]
    public async Task A_criterion_assessed_not_suitable_now_completes_the_purchase_survey_not_feasible_and_blocks_the_quotation()
    {
        await using var ctx = Create();
        var (v, p) = await OpenedAsync(ctx);
        var tech = v.H.TechnicianId;
        var surveys = ctx.Installation.OnSite();
        var photo = await PhotoAsync(ctx, tech);

        Assert.Equal(CommonErrorCodes.ValidationFailed,
            (await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId, Compatible(photo, structural: "NOT_SUITABLE"), None)).ErrorCode);   // reason required
        var confirmed = await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId,
            Compatible(photo, structural: "NOT_SUITABLE", reasons: "Rafters under the damaged panel are rotten"), None);

        Assert.True(confirmed.Succeeded, confirmed.Message);
        Assert.Equal(("NOT_FEASIBLE", "Rafters under the damaged panel are rotten"), (confirmed.Value!.Data.InstallationFeasibility, confirmed.Value.Data.FeasibilityReasons));
        Assert.Equal(1, await ctx.Db.AfterSalesNotifications.CountAsync(n => n.RecipientUserId == v.H.CustomerId
            && n.Type == SmartSolar.Modules.Common.Notifications.CustomerNotificationTypes.SurveyNotFeasible));
        Assert.Equal(QuotationErrorCodes.SurveyNotFeasible, (await ctx.Installation.Quotations().CreateCartAsync(tech, p.SurveyRequestId, null, None)).ErrorCode);
    }

    [Fact]
    public async Task The_confirmation_needs_an_explicit_answer_a_new_photo_the_assigned_technician_and_a_replacement_purchase()
    {
        await using var ctx = Create();
        var (v, p) = await OpenedAsync(ctx);
        var tech = v.H.TechnicianId;
        var surveys = ctx.Installation.OnSite();
        var photo = await PhotoAsync(ctx, tech);

        Assert.Equal(CommonErrorCodes.ValidationFailed, (await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId,
            Compatible(photo) with { ChangesRequired = null }, None)).ErrorCode);
        Assert.Equal(CommonErrorCodes.ValidationFailed, (await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId, Compatible(photo, ["ROOF_COLOUR"]), None)).ErrorCode);
        Assert.Equal(CommonErrorCodes.ValidationFailed, (await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId,
            Compatible(photo) with { FireSafetySuitability = null }, None)).ErrorCode);
        Assert.Equal(OnSiteSurveyErrorCodes.EvidenceRequired, (await surveys.ConfirmReplacementCompatibilityAsync(tech, p.AppointmentId, Compatible(null), None)).ErrorCode);
        Assert.False(await ctx.Db.OnSiteSurveyReports.AnyAsync(r => r.SurveyRequestId == p.SurveyRequestId));   // rolled back
        Assert.Equal(OnSiteSurveyErrorCodes.AppointmentNotFound,
            (await surveys.ConfirmReplacementCompatibilityAsync(v.H.ManagerId, p.AppointmentId, Compatible(photo), None)).ErrorCode);
    }

    [Fact]
    public async Task A_normal_survey_appointment_never_takes_the_shortcut_and_keeps_the_full_on_site_survey()
    {
        await using var ctx = InstallationWorkflowTestContext.Create();
        var normal = await ctx.ConfirmedSurveyAsync("Normal survey customer");
        var photo = await ctx.VerifiedFileAsync(normal.Technician.Id, FilePurposes.OnSiteSurveyEvidence);

        Assert.Equal(OnSiteSurveyErrorCodes.NotReplacementPurchase,
            (await ctx.OnSite().ConfirmReplacementCompatibilityAsync(normal.Technician.Id, normal.AppointmentId, Compatible(photo), None)).ErrorCode);
        Assert.Equal(OnSiteSurveyErrorCodes.NotReplacementPurchase, (await ctx.OnSite().GetReplacementBasisAsync(normal.Technician.Id, normal.AppointmentId, None)).ErrorCode);
        Assert.False(await ctx.Db.OnSiteSurveyReports.AnyAsync(r => r.SurveyRequestId == normal.Request.Request.Id));
        await OnSiteSurveyTests.CompleteAsync(ctx, normal);   // the normal survey is unchanged
        var contracts = new SmartSolar.Infrastructure.Persistence.InstallationWorkflow.ContractUnitOfWork(ctx.Db);
        Assert.Equal(TechnicalDataSources.OnSiteMeasurement, (await contracts.GetSurveyConclusionAsync(normal.Request.Request.Id, None))!.Source);
    }

    [Fact]
    public async Task A_confirmed_purchase_frees_the_rest_of_its_hour_for_the_next_purchase_of_the_visit()
    {
        await using var ctx = Create();
        var v = await MaintenanceVisitAsync(ctx, damaged: 2);
        var tech = v.H.TechnicianId;
        foreach (var i in new[] { 0, 1 }) Assert.True((await ctx.OnSite().RecordDamageAsync(tech, v.VisitId, Damage(v, i), None)).Succeeded);
        var first = (await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[0].Id, Agreed(v, 0), None)).Value!;
        var firstSlot = await ctx.Db.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == first.AppointmentId);
        ctx.Clock.Now = firstSlot.StartsAt.AddMinutes(10).ToUniversalTime();
        Assert.True((await ctx.Installation.OnSite().ConfirmReplacementCompatibilityAsync(tech, first.AppointmentId, Compatible(await PhotoAsync(ctx, tech)), None)).Succeeded);

        var second = (await ctx.OnSite().StartAsync(tech, v.VisitId, v.Panels[1].Id, Agreed(v, 1), None)).Value!;

        var secondSlot = await ctx.Db.TechnicianAppointments.AsNoTracking().SingleAsync(a => a.Id == second.AppointmentId);
        Assert.Equal(ctx.Clock.GetUtcNow(), secondSlot.StartsAt);   // not pushed to the end of the first purchase's hour
        Assert.True(secondSlot.StartsAt < firstSlot.EndsAt);
    }

    // ================================================================== off-site (pickup) origin

    [Fact]
    public async Task An_off_site_purchase_takes_the_same_shortcut_to_a_new_independent_contract_without_packages()
    {
        await using var ctx = Create();
        var (o, item) = await OffSiteReturnClosureTests.UnrepairedReturnAuthorizedAsync(ctx);
        var visit = await OffSiteRepairTests.ReinstallationVisitAsync(ctx, o);
        var tech = o.H.TechnicianId;
        var purchase = (await ctx.Pickups().StartReplacementPurchaseAsync(tech, visit, item, None)).Value!;
        var flow = ctx.Installation;

        var confirmed = await flow.OnSite().ConfirmReplacementCompatibilityAsync(tech, purchase.AppointmentId, Compatible(await PhotoAsync(ctx, tech)), None);
        Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        Assert.Equal(1, await ctx.Db.AfterSalesEvents.CountAsync(e => e.EventType == ReplacementSurveyReasons.ConfirmedEvent && e.SubjectType == EventSubjects.Asset
            && e.SubjectId == purchase.OriginalAssetId));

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
        Assert.Equal(TechnicalDataSources.ConfirmedOriginalSurvey, signed.Content.TechnicalSurvey!.Source);
        Assert.Equal(contract.TotalAmount, signed.Content.PaymentObligations.Sum(o => o.Amount));
        Assert.Contains("Cơ sở số liệu khảo sát", ContractRefinementTests.PdfText(signed));
    }
}
