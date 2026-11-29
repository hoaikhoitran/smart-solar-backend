using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Identity.Contracts.Security;
using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.Integration.Catalog;
using SmartSolar.Tests.Integration.Realtime;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.InstallationWorkflow;
using static SmartSolar.Tests.TestSupport.FeatureEndpointTestSupport;

namespace SmartSolar.Tests.Integration.InstallationWorkflow;

/// <summary>
/// Cash payment confirmation transferred from Manager to Sales (2026-11-29), through the real API with real JWT accounts: payment desk reads for
/// Sales / Manager / Admin, cash confirmation and receipt accept / reject for Sales (operator) and Admin (fallback) only, Manager 403 without any
/// mutation, multi-role tokens, revoked tokens, Sales evidence upload and ownership, audit actor role, no new Sales authority elsewhere, the full 30/70
/// journey confirmed by Sales, and the existing customer realtime event after a Sales confirmation.
/// </summary>
[Collection(WallClockSensitiveCollection.Name)]
public sealed class SalesPaymentDeskEndpointsTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string[] AllRoles = [RoleCodes.Admin, RoleCodes.Manager, RoleCodes.Sales, RoleCodes.Technician, RoleCodes.Customer];

    private static readonly Dictionary<string, string?> Limits = new()
    {
        ["RateLimiting:ContractRead:PermitLimit"] = "1000", ["RateLimiting:ContractWrite:PermitLimit"] = "1000", ["RateLimiting:PaymentCreate:PermitLimit"] = "1000",
        ["RateLimiting:PaymentStatus:PermitLimit"] = "1000", ["RateLimiting:FilesWrite:PermitLimit"] = "1000", ["RateLimiting:InstallationRead:PermitLimit"] = "1000",
        ["RateLimiting:InstallationWrite:PermitLimit"] = "1000", ["RateLimiting:PortalRead:PermitLimit"] = "1000", ["RateLimiting:PortalWrite:PermitLimit"] = "1000",
        ["Payments:ReconciliationWorkerEnabled"] = "false", ["Installation:ScheduleWorkerEnabled"] = "false", ["AfterSales:WorkerEnabled"] = "false",
    };

    private static AuthApiFactory Start(FakeStorageObjectVerifier storage, bool realtime = false)
    {
        var settings = new Dictionary<string, string?>(Limits) { ["Realtime:Enabled"] = realtime ? "true" : "false" };
        return Enabled(storage, new FakeRagServiceClient(), settings, services =>
        {
            services.RemoveAll<IStorageUrlSigner>();
            services.AddSingleton<IStorageUrlSigner>(new FakeStorageUrlSigner());
            services.RemoveAll<IStorageUploadUrlSigner>();
            services.AddSingleton<IStorageUploadUrlSigner>(new FakeStorageUploadUrlSigner());
        });
    }

    private sealed record Call(string Method, string Path, object? Body = null);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Call call)
        => await client.SendAsync(new HttpRequestMessage(new HttpMethod(call.Method), call.Path)
        {
            Content = call.Body is null ? null : JsonContent.Create(call.Body),
        });

    /// <summary>Allowed roles pass the authorization layer (any status but 401/403); every other role is 403; anonymous is 401.</summary>
    private static async Task AssertRolesAsync(AuthApiFactory factory, Call call, params string[] allowed)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(factory.CreateClient(), call)).StatusCode);
        foreach (var role in AllRoles)
        {
            var status = (await SendAsync(CatalogEndpointsTests.ClientFor(factory, role), call)).StatusCode;
            if (allowed.Contains(role)) Assert.True(status is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized), $"{call.Method} {call.Path} as {role}: {status}");
            else Assert.True(status == HttpStatusCode.Forbidden, $"{call.Method} {call.Path} as {role}: expected 403, got {status}");
        }
    }

    /// <summary>A real account holding several roles (user_role rows) and a token carrying them, as the login issues it.</summary>
    private static HttpClient MultiRole(AuthApiFactory factory, Guid userId, params string[] roles)
    {
        _ = CatalogEndpointsTests.ClientFor(factory, roles[0], userId);
        using var db = factory.CreateDbContext();
        foreach (var role in roles.Skip(1))
        {
            var roleRow = db.Roles.AsNoTracking().Single(r => r.Code == role);
            if (!db.UserRoles.Any(r => r.UserId == userId && r.RoleId == roleRow.Id))
                db.UserRoles.Add(new UserRole { UserId = userId, RoleId = roleRow.Id, AssignedAt = DateTimeOffset.UtcNow });
        }
        db.SaveChanges();
        var user = db.UserAccounts.AsNoTracking().Single(u => u.Id == userId);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Services.GetRequiredService<IAccessTokenService>().Generate(user, roles).Token);
        return client;
    }

    private static async Task<Guid> EvidenceAsync(HttpClient client, FakeStorageObjectVerifier storage, string fileName = "phieu-thu.jpg", string contentType = FilePolicies.Jpeg)
    {
        var bytes = contentType == FilePolicies.Pdf ? FakeStorageObjectVerifier.PdfBytes : FakeStorageObjectVerifier.JpegBytes;
        var presign = await DataOf(await client.PostAsJsonAsync("/api/files/presigned-upload",
            new { purpose = FilePurposes.PaymentEvidence, fileName, contentType, sizeBytes = bytes.Length }));
        var objectKey = presign.GetProperty("objectKey").GetString()!;
        storage.Put(Bucket, objectKey, bytes);
        var registered = await DataOf(await client.PostAsJsonAsync("/api/files",
            new { purpose = FilePurposes.PaymentEvidence, objectKey, fileName, contentType, sizeBytes = bytes.Length }), HttpStatusCode.Created);
        Assert.Equal(FileStatuses.Verified, registered.GetProperty("status").GetString());
        return registered.GetProperty("fileId").GetGuid();
    }

    // ------------------------------------------------------------------ RBAC-01..05: route / role matrix

    [Fact]
    public async Task RBAC_every_payment_desk_route_reads_for_sales_manager_admin_and_writes_for_sales_admin_only()
    {
        using var factory = Start(new FakeStorageObjectVerifier());
        var id = Guid.NewGuid();
        var cash = new { amount = 1m, receiptReference = "R", evidenceFileId = id };
        var review = new { revision = 1, reason = "x", note = "y" };
        foreach (var read in new[]
                 {
                     new Call("GET", $"/api/contracts/{id}/payments"), new Call("GET", "/api/manager/payments"), new Call("GET", "/api/manager/payments/cash-receipts"),
                     new Call("GET", $"/api/manager/payments/cash-receipts/{id}"), new Call("GET", $"/api/manager/payments/cash-receipts/{id}/evidence/url"),
                 })
            await AssertRolesAsync(factory, read, RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin);
        foreach (var write in new[]
                 {
                     new Call("POST", $"/api/contracts/{id}/payments/cash/confirm", cash), new Call("POST", $"/api/manager/payments/{id}/cash/confirm", cash),
                     new Call("POST", $"/api/manager/payments/cash-receipts/{id}/accept", review), new Call("POST", $"/api/manager/payments/cash-receipts/{id}/reject", review),
                 })
            await AssertRolesAsync(factory, write, RoleCodes.Sales, RoleCodes.Admin);
        // Customer and PayOS webhook controllers are unchanged (customer-only / anonymous signed webhook).
        await AssertRolesAsync(factory, new Call("POST", $"/api/customers/me/contracts/{id}/payments/cash"), RoleCodes.Customer);
        // Evidence upload: Sales and Admin (own direct confirmations) and the technician (receipts); never Manager or Customer.
        var upload = new Call("POST", "/api/files/presigned-upload", new { purpose = FilePurposes.PaymentEvidence, fileName = "a.jpg", contentType = FilePolicies.Jpeg, sizeBytes = 10 });
        await AssertRolesAsync(factory, upload, RoleCodes.Sales, RoleCodes.Admin, RoleCodes.Technician);
    }

    // ------------------------------------------------------------------ RBAC-06: no new Sales authority elsewhere

    [Fact]
    public async Task RBAC_sales_gains_no_refund_legal_finance_signature_installation_or_staff_after_sales_authority()
    {
        using var factory = Start(new FakeStorageObjectVerifier());
        var id = Guid.NewGuid();
        var sales = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales);
        foreach (var call in new[]
                 {
                     new Call("GET", "/api/manager/after-sales/unapplied-money"),
                     new Call("POST", $"/api/collections/{id}/legal-review", new { reason = "x" }), new Call("POST", $"/api/collections/{id}/resolve", new { reason = "x" }),
                     new Call("GET", "/api/admin/finance/overview"),
                     new Call("POST", $"/api/contracts/{id}/signature-set", new { expectedPageCount = 2 }), new Call("POST", $"/api/contracts/{id}/signature-set/finalize"),
                     new Call("POST", $"/api/contracts/{id}/installation-project"),
                     new Call("POST", $"/api/installation-projects/{id}/acceptance", new { expectedRevision = 0, note = "x" }),
                     new Call("POST", $"/api/manager/after-sales/bundled-packages/{id}/reconcile"),
                     new Call("GET", "/api/admin/after-sales/dashboard/overview"),
                 })
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(sales, call)).StatusCode);
    }

    // ------------------------------------------------------------------ RBAC-03 / FILE-01 / FILE-02 / PAY-02 / PAY-03 on real data

    [Fact]
    public async Task Sales_confirms_an_installment_in_cash_with_own_evidence_manager_gets_403_without_any_mutation_and_evidence_rules_hold()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Start(storage);
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "Office cash customer");
        var attemptId = await TechnicianCashReceiptTests.CashChosenAsync(ctx, flow, 1);
        var deposit = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;
        var salesId = Guid.NewGuid();
        var sales = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales, salesId);
        var managerId = Guid.NewGuid();
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, managerId);
        var route = $"/api/manager/payments/{attemptId}/cash/confirm";

        // Manager: 403 on both confirm routes; no attempt, event or file change.
        int Events() { using var db = factory.CreateDbContext(); return db.PaymentEvents.Count(e => e.PaymentAttemptId == attemptId); }
        var eventsBefore = Events();
        var salesEvidence = await EvidenceAsync(sales, storage);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync(route, new { amount = deposit, receiptReference = "PT-MGR-1", evidenceFileId = salesEvidence })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PostAsJsonAsync($"/api/contracts/{flow.ContractId}/payments/cash/confirm",
            new { amount = deposit, receiptReference = "PT-MGR-2", evidenceFileId = salesEvidence })).StatusCode);
        Assert.Equal(eventsBefore, Events());
        await using (var db = factory.CreateDbContext())
            Assert.Equal((PaymentStatuses.Pending, (Guid?)null), await db.PaymentAttempts.AsNoTracking().Where(a => a.Id == attemptId).Select(a => new ValueTuple<string, Guid?>(a.Status, a.ConfirmedByUserId)).SingleAsync());
        // The Manager still reads the desk and the contract payment view.
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/api/manager/payments?method=CASH&status=PENDING")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/contracts/{flow.ContractId}/payments")).StatusCode);

        // Evidence rules for Sales: another user's file, wrong purpose, unverified, unknown → refused, nothing settled.
        var technicianFile = await ctx.VerifiedFileAsync(flow.TechnicianId, FilePurposes.PaymentEvidence);
        await AssertFailureAsync(await sales.PostAsJsonAsync(route, new { amount = deposit, receiptReference = "PT-S-1", evidenceFileId = technicianFile }), HttpStatusCode.Forbidden, FileErrorCodes.NotOwned);
        var wrongPurpose = await ctx.VerifiedFileAsync(salesId, FilePurposes.CollectionEvidence);
        await AssertFailureAsync(await sales.PostAsJsonAsync(route, new { amount = deposit, receiptReference = "PT-S-1", evidenceFileId = wrongPurpose }), HttpStatusCode.BadRequest, FileErrorCodes.WrongPurpose);
        var unverified = await ctx.UnverifiedFileAsync(salesId, FilePurposes.PaymentEvidence);
        await AssertFailureAsync(await sales.PostAsJsonAsync(route, new { amount = deposit, receiptReference = "PT-S-1", evidenceFileId = unverified }), HttpStatusCode.Conflict, FileErrorCodes.NotVerified);
        await AssertFailureAsync(await sales.PostAsJsonAsync(route, new { amount = deposit, receiptReference = "PT-S-1", evidenceFileId = Guid.NewGuid() }), HttpStatusCode.NotFound, FileErrorCodes.NotFound);
        // Upload type / size rules are unchanged for Sales.
        await AssertFailureAsync(await sales.PostAsJsonAsync("/api/files/presigned-upload",
            new { purpose = FilePurposes.PaymentEvidence, fileName = "a.gif", contentType = "image/gif", sizeBytes = 10 }), HttpStatusCode.BadRequest, FileErrorCodes.TypeNotAllowed);
        await AssertFailureAsync(await sales.PostAsJsonAsync("/api/files/presigned-upload",
            new { purpose = FilePurposes.PaymentEvidence, fileName = "a.pdf", contentType = FilePolicies.Pdf, sizeBytes = 15 * 1024 * 1024 + 1 }), HttpStatusCode.BadRequest, FileErrorCodes.TooLarge);
        // Validation and amount guards unchanged.
        await AssertFailureAsync(await sales.PostAsJsonAsync(route, new { receiptReference = "PT-S-1", evidenceFileId = salesEvidence }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        await AssertFailureAsync(await sales.PostAsJsonAsync(route, new { amount = deposit + 1, receiptReference = "PT-S-1", evidenceFileId = salesEvidence }), HttpStatusCode.Conflict,
            PaymentErrorCodes.CashAmountMismatch);
        await AssertFailureAsync(await sales.PostAsJsonAsync($"/api/manager/payments/{Guid.NewGuid()}/cash/confirm", new { amount = deposit, receiptReference = "PT-S-1", evidenceFileId = salesEvidence }),
            HttpStatusCode.NotFound, PaymentErrorCodes.AttemptNotFound);
        // A 30/70 contract is never confirmed through the legacy 100 % route.
        await AssertFailureAsync(await sales.PostAsJsonAsync($"/api/contracts/{flow.ContractId}/payments/cash/confirm", new { amount = deposit, receiptReference = "PT-S-1", evidenceFileId = salesEvidence }),
            HttpStatusCode.Conflict, PaymentErrorCodes.ContractHasInstallments);
        Assert.Equal(eventsBefore, Events());

        // Valid: Sales confirms the exact deposit with its own PDF evidence; the recorded actor is the Sales user; a second confirmation is refused.
        var pdf = await EvidenceAsync(sales, storage, "phieu-thu.pdf", FilePolicies.Pdf);
        var paid = await DataOf(await sales.PostAsJsonAsync(route, new { amount = deposit, receiptReference = "PT-S-1", evidenceFileId = pdf, note = "Thu tại văn phòng" }));
        Assert.Equal((PaymentStatuses.Paid, salesId, pdf), (paid.GetProperty("status").GetString(), paid.GetProperty("confirmedByUserId").GetGuid(), paid.GetProperty("evidenceFileId").GetGuid()));
        await AssertFailureAsync(await sales.PostAsJsonAsync(route, new { amount = deposit, receiptReference = "PT-S-2", evidenceFileId = pdf }), HttpStatusCode.Conflict, PaymentErrorCodes.AlreadyPaid);
        Assert.Equal(InstallmentStatuses.Paid, (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Status);

        // The same receipt reference and evidence cannot be reused on another payment.
        var other = await PaymentPlanFlow.AgreedAsync(ctx, "Second office customer");
        var otherAttempt = await TechnicianCashReceiptTests.CashChosenAsync(ctx, other, 1);
        var otherDeposit = (await PaymentPlanFlow.InstallmentAsync(ctx, other.ContractId, 1)).Amount;
        await AssertFailureAsync(await sales.PostAsJsonAsync($"/api/manager/payments/{otherAttempt}/cash/confirm",
            new { amount = otherDeposit, receiptReference = "PT-S-1", evidenceFileId = await EvidenceAsync(sales, storage) }), HttpStatusCode.Conflict, PaymentErrorCodes.CashReceiptDuplicate);

        // PAY-02: while a technician receipt is under review Sales cannot bypass it with a direct confirmation.
        await TechnicianCashReceiptTests.SentAsync(ctx, other, 1, otherAttempt, "PT-TECH-9");
        await AssertFailureAsync(await sales.PostAsJsonAsync($"/api/manager/payments/{otherAttempt}/cash/confirm",
            new { amount = otherDeposit, receiptReference = "PT-S-9", evidenceFileId = await EvidenceAsync(sales, storage) }), HttpStatusCode.Conflict, CashReceiptErrorCodes.UnderReview);
    }

    // ------------------------------------------------------------------ RBAC-05 / RBAC-07: Admin fallback, multi-role, revoked token

    [Fact]
    public async Task Admin_keeps_the_fallback_multi_role_tokens_follow_any_allowed_role_and_revoked_tokens_are_refused()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Start(storage);
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "Multi role customer");
        var attemptId = await TechnicianCashReceiptTests.CashChosenAsync(ctx, flow, 1);
        // The technician uploads the photo through the API (its storage signs the URL later) and sends the receipt.
        var photo = await EvidenceAsync(CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, flow.TechnicianId), storage);
        var sent = await TechnicianCashReceiptTests.SendAsync(ctx, flow, 1, attemptId, "PT-MR-1", photo);
        Assert.True(sent.Succeeded, sent.Message);
        var receipt = sent.Value!.CurrentCashReceipt!;
        var accept = $"/api/manager/payments/cash-receipts/{receipt.CashReceiptId}/accept";

        // Manager + Technician (no desk write role): still 403.
        var managerTechnician = MultiRole(factory, Guid.NewGuid(), RoleCodes.Manager, RoleCodes.Technician);
        Assert.Equal(HttpStatusCode.Forbidden, (await managerTechnician.PostAsJsonAsync(accept, new { revision = receipt.Revision })).StatusCode);
        // Sales + Manager: the Sales role authorizes the write (existing any-role behaviour); the audit role is SALES.
        var salesManagerId = Guid.NewGuid();
        var salesManager = MultiRole(factory, salesManagerId, RoleCodes.Sales, RoleCodes.Manager);
        Assert.Equal(HttpStatusCode.OK, (await salesManager.GetAsync($"/api/manager/payments/cash-receipts/{receipt.CashReceiptId}/evidence/url")).StatusCode);
        await using (var db = factory.CreateDbContext())
            Assert.Equal(RoleCodes.Sales, (await db.ContractAccessAudits.AsNoTracking().SingleAsync(a => a.ActorUserId == salesManagerId)).ActorRole);
        // A revoked session (authorization version bumped: logout everywhere / role change / deletion) is refused before any write.
        await using (var db = factory.CreateDbContext())
        {
            var user = await db.UserAccounts.SingleAsync(u => u.Id == salesManagerId);
            user.AuthVersion++;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await salesManager.PostAsJsonAsync(accept, new { revision = receipt.Revision })).StatusCode);
        // A disabled Sales account is refused too.
        var disabledId = Guid.NewGuid();
        var disabled = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales, disabledId);
        await using (var db = factory.CreateDbContext())
        {
            var user = await db.UserAccounts.SingleAsync(u => u.Id == disabledId);
            user.Status = Modules.Identity.Enums.UserStatus.Disabled;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await disabled.PostAsJsonAsync(accept, new { revision = receipt.Revision })).StatusCode);
        Assert.Equal(CashReceiptStatuses.Submitted, (await DataOf(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager).GetAsync(
            $"/api/manager/payments/cash-receipts/{receipt.CashReceiptId}"))).GetProperty("current").GetProperty("receipt").GetProperty("status").GetString());

        // Admin + Manager: the Admin fallback accepts; the recorded reviewer is that Admin.
        var adminId = Guid.NewGuid();
        var adminManager = MultiRole(factory, adminId, RoleCodes.Admin, RoleCodes.Manager);
        var paid = await DataOf(await adminManager.PostAsJsonAsync(accept, new { revision = receipt.Revision, note = "Admin fallback" }));
        Assert.Equal((PaymentStatuses.Paid, adminId), (paid.GetProperty("status").GetString(), paid.GetProperty("confirmedByUserId").GetGuid()));
        await using (var db = factory.CreateDbContext())
            Assert.Equal(adminId, (await db.CashReceiptSubmissions.AsNoTracking().SingleAsync(r => r.Id == receipt.CashReceiptId)).ReviewedByUserId);
    }

    // ------------------------------------------------------------------ F2-01: full 30/70 journey with Sales

    [Fact]
    public async Task F2_01_deposit_and_balance_receipts_accepted_by_sales_pay_the_contract_exactly_once()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Start(storage);
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "Sales journey customer");
        var salesId = Guid.NewGuid();
        var sales = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales, salesId);

        async Task<CashReceiptView> AcceptBySalesAsync(int sequence, string number)
        {
            var attempt = await TechnicianCashReceiptTests.CashChosenAsync(ctx, flow, sequence);
            var receipt = await TechnicianCashReceiptTests.SentAsync(ctx, flow, sequence, attempt, number);
            var row = (await DataOf(await sales.GetAsync($"/api/manager/payments/cash-receipts/{receipt.CashReceiptId}"))).GetProperty("current");
            Assert.Equal(sequence == 1 ? CashReceiptContexts.InstallationDeposit : CashReceiptContexts.InstallationBalance, row.GetProperty("context").GetString());
            var paid = await DataOf(await sales.PostAsJsonAsync($"/api/manager/payments/cash-receipts/{receipt.CashReceiptId}/accept",
                new { revision = row.GetProperty("receipt").GetProperty("revision").GetInt32(), note = "Đã đối chiếu phiếu thu" }));
            Assert.Equal((PaymentStatuses.Paid, salesId), (paid.GetProperty("status").GetString(), paid.GetProperty("confirmedByUserId").GetGuid()));
            return receipt;
        }

        // Deposit 30 % (rejected once, corrected, accepted by Sales) → paper → schedule → installation → acceptance → balance 70 % by Sales.
        var depositAttempt = await TechnicianCashReceiptTests.CashChosenAsync(ctx, flow, 1);
        var blurred = await TechnicianCashReceiptTests.SentAsync(ctx, flow, 1, depositAttempt, "PT-F2-DEP");
        await DataOf(await sales.PostAsJsonAsync($"/api/manager/payments/cash-receipts/{blurred.CashReceiptId}/reject", new { revision = blurred.Revision, reason = "Ảnh phiếu thu bị mờ, cần chụp lại" }));
        var corrected = await TechnicianCashReceiptTests.SentAsync(ctx, flow, 1, depositAttempt, "PT-F2-DEP");
        await DataOf(await sales.PostAsJsonAsync($"/api/manager/payments/cash-receipts/{corrected.CashReceiptId}/accept", new { revision = corrected.Revision }));
        var afterDeposit = await PaymentPlanFlow.StaffViewAsync(ctx, flow.ContractId);
        Assert.Equal((PaymentPlanStages.DepositVerified, false), (afterDeposit.PaymentPlan!.Stage, afterDeposit.PaymentPlan.FullyPaid));
        Assert.Equal(ContractStatuses.AwaitingSignature, afterDeposit.Status);

        var planned = await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None);
        Assert.True(planned.Succeeded, planned.Message);
        await PaymentPlanFlow.SignOnPaperAsync(ctx, flow);
        var projectId = (await ctx.Schedules().GetForCustomerAsync(flow.CustomerId, flow.ContractId, None)).Value!.First().ProjectId!.Value;
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        Assert.True((await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None)).Succeeded);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, projectId, flow.TechnicianId);
        Assert.True((await InstallationTests.RegisterPanelAndInverterAsync(ctx, projectId, flow.TechnicianId)).Succeeded);
        Assert.True((await ctx.Installations().ReportCompletionAsync(flow.TechnicianId, projectId, "Done", null, None)).Succeeded);
        await PaymentPlanFlow.AcceptAsync(ctx, flow, projectId);
        Assert.Equal(InstallmentStatuses.Due, (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 2)).Status);

        await AcceptBySalesAsync(2, "PT-F2-BAL");
        var view = await PaymentPlanFlow.StaffViewAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Paid, PaymentPlanStages.FullyPaid, 0m), (view.Status, view.PaymentPlan!.Stage, view.PaymentPlan.Outstanding));
        await using var db = factory.CreateDbContext();
        Assert.Equal(view.TotalAmount, await db.PaymentAttemptItems.Where(i => i.ContractInstallmentId != null && i.Status == PaymentItemStatuses.Settled
            && db.ContractInstallments.Any(x => x.Id == i.ContractInstallmentId && x.ContractId == flow.ContractId)).SumAsync(i => i.Amount));
        Assert.Equal(2, await db.PaymentAttempts.CountAsync(a => a.Status == PaymentStatuses.Paid && a.ConfirmedByUserId == salesId));
        Assert.Equal(InstallationStatuses.Completed, (await db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status);
        var history = await db.CashReceiptSubmissions.AsNoTracking().Where(r => r.ContractId == flow.ContractId).ToListAsync();
        Assert.Equal(3, history.Count);
        Assert.All(history, r => Assert.Equal(salesId, r.ReviewedByUserId));
    }

    // ------------------------------------------------------------------ RT-01: realtime after a Sales confirmation

    [Fact]
    public async Task RT_01_a_sales_acceptance_reaches_the_contract_customer_after_commit_and_nobody_else()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Start(storage, realtime: true);
        var (scope, apiDb) = RealtimeHubTests.ApiDb(factory);
        using var _ = scope;
        var ctx = InstallationWorkflowTestContext.CreateOn(apiDb);
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "Realtime sales customer");
        var attemptId = await TechnicianCashReceiptTests.CashChosenAsync(ctx, flow, 1);
        var receipt = await TechnicianCashReceiptTests.SentAsync(ctx, flow, 1, attemptId, "PT-RT-1");
        var salesId = Guid.NewGuid();
        await using var customer = await RealtimeHubTests.ConnectAsync(factory, RealtimeHubTests.TokenFor(factory, RoleCodes.Customer, flow.CustomerId));
        await using var salesSocket = await RealtimeHubTests.ConnectAsync(factory, RealtimeHubTests.TokenFor(factory, RoleCodes.Sales, salesId));
        await using var otherCustomer = await RealtimeHubTests.ConnectAsync(factory, RealtimeHubTests.TokenFor(factory, RoleCodes.Customer, Guid.NewGuid()));

        var sales = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales, salesId);
        await DataOf(await sales.PostAsJsonAsync($"/api/manager/payments/cash-receipts/{receipt.CashReceiptId}/accept", new { revision = receipt.Revision }));
        var deposit = await customer.NextAsync(e => e.NotificationType == Modules.Common.Notifications.CustomerNotificationTypes.ContractDepositReceived);
        await using (var db = factory.CreateDbContext())
            Assert.True(await db.AfterSalesNotifications.AnyAsync(n => n.Id == deposit.EventId && n.RecipientUserId == flow.CustomerId));   // a committed row
        Assert.Empty(await otherCustomer.DrainAsync(TimeSpan.FromMilliseconds(300)));
        Assert.DoesNotContain(await salesSocket.DrainAsync(TimeSpan.FromMilliseconds(50)), e => e.NotificationType == Modules.Common.Notifications.CustomerNotificationTypes.ContractDepositReceived);
    }
}
