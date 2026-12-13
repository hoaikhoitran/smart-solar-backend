using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Common.Notifications;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.OnSiteSurveys;
using SmartSolar.Modules.Quotations;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.SchedulingTestContext;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Survey feasibility (2026-12-13): the three criteria are mandatory, the backend derives the result (any NOT_SUITABLE = NOT_FEASIBLE, never overridden), a
/// NOT_FEASIBLE result needs the technician's explanation, the customer sees the result (label, failed criteria, explanation, completion time) on the survey
/// request and receives one notification, and a failed survey never reaches a quotation.
/// </summary>
public sealed class SurveyFeasibilityResultTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(InstallationWorkflowTestContext Ctx, ConfirmedSurvey Survey, int Revision)> StartedAsync()
    {
        var ctx = InstallationWorkflowTestContext.Create();
        var survey = await ctx.ConfirmedSurveyAsync();
        ctx.Clock.Now = At(10).ToUniversalTime();
        var started = await ctx.OnSite().StartAsync(survey.Technician.Id, survey.AppointmentId, None);
        Assert.True(started.Succeeded, started.Message);
        return (ctx, survey, started.Value!.Revision);
    }

    private static async Task<Modules.Common.Results.OperationResult<OnSiteSurveyView>> SaveAndCompleteAsync(InstallationWorkflowTestContext ctx, ConfirmedSurvey s,
        int revision, OnSiteSurveyData data)
    {
        var saved = await ctx.OnSite().SaveAsync(new SaveOnSiteSurveyCommand(s.Technician.Id, s.AppointmentId, revision, data), None);
        if (!saved.Succeeded) return saved;
        var photo = await ctx.VerifiedFileAsync(s.Technician.Id, FilePurposes.OnSiteSurveyEvidence);
        var attached = await ctx.OnSite().AddAttachmentAsync(new AddOnSiteSurveyAttachmentCommand(s.Technician.Id, s.AppointmentId, photo, "ROOF", null), None);
        return await ctx.OnSite().CompleteAsync(new CompleteOnSiteSurveyCommand(s.Technician.Id, s.AppointmentId, attached.Value!.Revision), None);
    }

    private static Task<List<Modules.AfterSales.AfterSalesNotification>> NoticesAsync(InstallationWorkflowTestContext ctx, ConfirmedSurvey s)
        => ctx.Db.AfterSalesNotifications.AsNoTracking()
            .Where(n => n.RecipientUserId == s.Request.Customer.Id && n.Type == CustomerNotificationTypes.SurveyNotFeasible).ToListAsync();

    [Fact]
    public async Task All_criteria_suitable_is_FEASIBLE_and_the_customer_sees_it_without_a_notice()
    {
        var (ctx, s, revision) = await StartedAsync();
        await using var _ = ctx;
        var completed = await SaveAndCompleteAsync(ctx, s, revision, OnSiteSurveyTests.FullData() with { InstallationFeasibility = null });
        Assert.True(completed.Succeeded, completed.Message);
        Assert.Equal("FEASIBLE", completed.Value!.Data.InstallationFeasibility);

        var detail = (await ctx.Scheduling.CustomerQueries().GetAsync(s.Request.Customer.Id, s.Request.Request.Id, None)).Value!;
        Assert.Equal(("FEASIBLE", "Đủ điều kiện lắp đặt"), (detail.SurveyResult!.Result, detail.SurveyResult.ResultLabel));
        Assert.Empty(detail.SurveyResult.FailedCriteria);
        Assert.Null(detail.SurveyResult.Explanation);
        Assert.Empty(await NoticesAsync(ctx, s));
    }

    [Fact]
    public async Task A_failed_criterion_makes_it_NOT_FEASIBLE_needs_a_real_reason_and_the_customer_sees_the_failed_criteria_and_explanation_once()
    {
        var (ctx, s, revision) = await StartedAsync();
        await using var _ = ctx;
        var failing = OnSiteSurveyTests.FullData() with { StructuralSuitability = "NOT_SUITABLE", ElectricalSuitability = "NOT_SUITABLE", InstallationFeasibility = null };

        // A technician cannot conclude FEASIBLE against a failed criterion.
        var overridden = await ctx.OnSite().SaveAsync(new SaveOnSiteSurveyCommand(s.Technician.Id, s.AppointmentId, revision,
            failing with { InstallationFeasibility = "FEASIBLE", FeasibilityReasons = "x" }), None);
        Assert.Equal("VALIDATION_FAILED", overridden.ErrorCode);
        // Without a reason, or with only whitespace, the failed survey cannot be completed.
        foreach (var blank in new[] { null, "    " })
        {
            var refused = await SaveAndCompleteAsync(ctx, s, (await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync()).Revision, failing with { FeasibilityReasons = blank });
            Assert.Equal(OnSiteSurveyErrorCodes.Incomplete, refused.ErrorCode);
            Assert.Contains("feasibilityReasons", System.Text.Json.JsonSerializer.Serialize(refused.Details));
        }
        // Another technician cannot touch it.
        var stranger = await ctx.Scheduling.SeedStaffAsync("Other technician", SmartSolar.Modules.Identity.Constants.RoleCodes.Technician);
        Assert.Equal(OnSiteSurveyErrorCodes.AppointmentNotFound, (await ctx.OnSite().CompleteAsync(new CompleteOnSiteSurveyCommand(stranger.Id, s.AppointmentId, (await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync()).Revision), None)).ErrorCode);

        const string reason = "Mái tôn đã mục, không chịu được tải trọng giàn pin; tủ điện chính không đủ chỗ lắp thiết bị bảo vệ.";
        var completed = await SaveAndCompleteAsync(ctx, s, (await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync()).Revision, failing with { FeasibilityReasons = reason });
        Assert.True(completed.Succeeded, completed.Message);
        Assert.Equal("NOT_FEASIBLE", completed.Value!.Data.InstallationFeasibility);
        // Repeating the completion returns the result and never notifies twice.
        Assert.True((await ctx.OnSite().CompleteAsync(new CompleteOnSiteSurveyCommand(s.Technician.Id, s.AppointmentId, (await ctx.Db.OnSiteSurveyReports.AsNoTracking().SingleAsync()).Revision), None)).Succeeded);

        var detail = (await ctx.Scheduling.CustomerQueries().GetAsync(s.Request.Customer.Id, s.Request.Request.Id, None)).Value!.SurveyResult!;
        Assert.Equal(("NOT_FEASIBLE", "Không đủ điều kiện lắp đặt", reason), (detail.Result, detail.ResultLabel, detail.Explanation));
        Assert.Equal(["structuralSuitability", "electricalSuitability"], detail.FailedCriteria.Select(c => c.Criterion));
        Assert.Equal(["Kết cấu mái", "Khả năng đấu nối điện"], detail.FailedCriteria.Select(c => c.Label));
        Assert.Equal(At(10), detail.CompletedAt);
        var notice = Assert.Single(await NoticesAsync(ctx, s));
        Assert.Equal("Kết quả khảo sát cho thấy địa điểm chưa đủ điều kiện lắp đặt hệ thống điện mặt trời. Tiêu chí chưa đạt: Kết cấu mái, Khả năng đấu nối điện. Lý do: "
                     + reason, notice.Message);
        // Another customer never sees it.
        Assert.False((await ctx.Scheduling.CustomerQueries().GetAsync(s.Technician.Id, s.Request.Request.Id, None)).Succeeded);

        // A failed survey never reaches a quotation.
        Assert.Equal(QuotationErrorCodes.SurveyNotFeasible, (await ctx.Quotations().CreateCartAsync(s.Technician.Id, s.Request.Request.Id, null, None)).ErrorCode);
    }

    [Fact]
    public async Task An_amendment_that_fails_a_criterion_needs_its_reason_and_informs_the_customer_and_an_empty_amendment_is_refused()
    {
        var (ctx, s, revision) = await StartedAsync();
        await using var _ = ctx;
        var completed = (await SaveAndCompleteAsync(ctx, s, revision, OnSiteSurveyTests.FullData() with { InstallationFeasibility = null })).Value!;

        var noReason = await ctx.OnSite().AmendAsync(new AmendOnSiteSurveyCommand(s.Technician.Id, s.AppointmentId, "Re-checked the roof",
            Empty() with { FireSafetySuitability = "NOT_SUITABLE" }, null, completed.Revision), None);
        Assert.Equal("VALIDATION_FAILED", noReason.ErrorCode);   // the amended survey would be NOT_FEASIBLE without a reason
        var amended = await ctx.OnSite().AmendAsync(new AmendOnSiteSurveyCommand(s.Technician.Id, s.AppointmentId, "Re-checked the roof",
            Empty() with { FireSafetySuitability = "NOT_SUITABLE", FeasibilityReasons = "Không có lối thoát hiểm đạt yêu cầu phòng cháy." }, null, completed.Revision), None);
        Assert.True(amended.Succeeded, amended.Message);
        Assert.Equal("NOT_FEASIBLE", amended.Value!.Data.InstallationFeasibility);
        Assert.Contains("Không có lối thoát hiểm", Assert.Single(await NoticesAsync(ctx, s)).Message);

        Assert.Equal("VALIDATION_FAILED", (await ctx.OnSite().AmendAsync(new AmendOnSiteSurveyCommand(s.Technician.Id, s.AppointmentId, "nothing", Empty(), null,
            amended.Value.Revision), None)).ErrorCode);
        Assert.Single(await NoticesAsync(ctx, s));
    }

    private static OnSiteSurveyData Empty() => new(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
}
