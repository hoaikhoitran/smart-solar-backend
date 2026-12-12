using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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
/// Business V4 (2026-12-12) through the real API with real JWT accounts: the customer signs in the app, the Manager countersigns or rejects (no separate
/// technical approval: those routes answer 410), the deposit opens only after both signatures, the assigned technician confirms cash on
/// <c>…/installments/{seq}/payment/cash/confirm</c> (Sales has no cash write; the Admin desk write is limited to legacy 100 % contracts; receipt review
/// answers 410), revoked / disabled tokens are refused, the full 30/70 journey over HTTP, and the customer realtime event after the technician's
/// confirmation commits. Storage and presigners are synthetic.
/// </summary>
[Collection(WallClockSensitiveCollection.Name)]
public sealed class ContractSigningAndCashV4EndpointsTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string[] AllRoles = [RoleCodes.Admin, RoleCodes.Manager, RoleCodes.Sales, RoleCodes.Technician, RoleCodes.Customer];

    private static readonly Dictionary<string, string?> Limits = new()
    {
        ["RateLimiting:ContractRead:PermitLimit"] = "1000", ["RateLimiting:ContractWrite:PermitLimit"] = "1000", ["RateLimiting:PaymentCreate:PermitLimit"] = "1000",
        ["RateLimiting:PaymentStatus:PermitLimit"] = "1000", ["RateLimiting:FilesWrite:PermitLimit"] = "1000", ["RateLimiting:InstallationRead:PermitLimit"] = "1000",
        ["RateLimiting:InstallationWrite:PermitLimit"] = "1000", ["RateLimiting:PortalRead:PermitLimit"] = "1000", ["RateLimiting:PortalWrite:PermitLimit"] = "1000",
        ["RateLimiting:RetiredEndpoint:PermitLimit"] = "1000",
        ["Payments:ReconciliationWorkerEnabled"] = "false", ["Installation:ScheduleWorkerEnabled"] = "false", ["AfterSales:WorkerEnabled"] = "false",
        ["ContractDocument:Company:LegalName"] = "Công ty SmartSolar (test fixture)", ["ContractDocument:Company:Address"] = "1 Test Street, District 1",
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
        => await client.SendAsync(new HttpRequestMessage(new HttpMethod(call.Method), call.Path) { Content = call.Body is null ? null : JsonContent.Create(call.Body) });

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

    /// <summary>A verified file uploaded through the API by the caller (presigned upload + registration).</summary>
    private static async Task<Guid> UploadAsync(HttpClient client, FakeStorageObjectVerifier storage, string purpose, bool png = false)
    {
        var (bytes, type, name) = png ? (FakeStorageObjectVerifier.PngBytes, FilePolicies.Png, "chu-ky.png") : (FakeStorageObjectVerifier.JpegBytes, FilePolicies.Jpeg, "file.jpg");
        var presign = await DataOf(await client.PostAsJsonAsync("/api/files/presigned-upload", new { purpose, fileName = name, contentType = type, sizeBytes = bytes.Length }));
        var objectKey = presign.GetProperty("objectKey").GetString()!;
        storage.Put(Bucket, objectKey, bytes);
        var registered = await DataOf(await client.PostAsJsonAsync("/api/files", new { purpose, objectKey, fileName = name, contentType = type, sizeBytes = bytes.Length }),
            HttpStatusCode.Created);
        Assert.Equal(FileStatuses.Verified, registered.GetProperty("status").GetString());
        return registered.GetProperty("fileId").GetGuid();
    }

    private static async Task<HttpResponseMessage> SignAsync(HttpClient client, FakeStorageObjectVerifier storage, string packageRoute, string signRoute)
    {
        var package = await DataOf(await client.GetAsync(packageRoute));
        return await client.PostAsJsonAsync(signRoute, new
        {
            documentHash = package.GetProperty("documentHash").GetString(), approvedRevision = package.GetProperty("approvedRevision").GetInt32(), acceptTerms = true,
            acceptanceStatementVersion = ContractSigningHandlers.StatementVersion, signatureFileId = await UploadAsync(client, storage, FilePurposes.ContractSignature, png: true),
        });
    }

    // ------------------------------------------------------------------ route / role matrix

    [Fact]
    public async Task RBAC_v4_signing_and_cash_routes_follow_the_new_authorization_matrix()
    {
        using var factory = Start(new FakeStorageObjectVerifier());
        var id = Guid.NewGuid();
        var cash = new { amount = 1m, receiptReference = "R", evidenceFileId = id };
        // Payment desk reads: Sales / Manager / Admin (unchanged).
        foreach (var read in new[]
                 {
                     new Call("GET", $"/api/contracts/{id}/payments"), new Call("GET", "/api/manager/payments"), new Call("GET", "/api/manager/payments/cash-receipts"),
                     new Call("GET", $"/api/manager/payments/cash-receipts/{id}"),
                 })
            await AssertRolesAsync(factory, read, RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin);
        // Staff cash write: Admin only (legacy full-payment contracts); Sales lost its cash confirmation role.
        foreach (var write in new[] { new Call("POST", $"/api/contracts/{id}/payments/cash/confirm", cash), new Call("POST", $"/api/manager/payments/{id}/cash/confirm", cash) })
            await AssertRolesAsync(factory, write, RoleCodes.Admin);
        // Technician cash confirmation: technicians only (assignment checked by the handler).
        var confirm = new { paymentAttemptId = id, amount = 1m };
        foreach (var call in new[]
                 {
                     new Call("POST", $"/api/technician/contracts/{id}/installments/1/payment/cash/confirm", confirm),
                     new Call("POST", $"/api/technicians/me/after-sales/quotations/{id}/payment/cash/confirm", confirm),
                     new Call("POST", $"/api/technicians/me/after-sales/projects/{id}/package-payments/{id}/cash/confirm", confirm),
                 })
            await AssertRolesAsync(factory, call, RoleCodes.Technician);
        // Countersignature and rejection: Manager only (no Admin signing bypass).
        var sign = new { documentHash = new string('a', 64), approvedRevision = 1, acceptTerms = true, acceptanceStatementVersion = "x", signatureFileId = id };
        await AssertRolesAsync(factory, new Call("POST", $"/api/contracts/{id}/signing/company-sign", sign), RoleCodes.Manager);
        await AssertRolesAsync(factory, new Call("POST", $"/api/contracts/{id}/signing/reject", new { reason = "x" }), RoleCodes.Manager);
        await AssertRolesAsync(factory, new Call("POST", $"/api/customers/me/contracts/{id}/signing/sign", sign), RoleCodes.Customer);

        // Retired: separate technical approval / return, receipt submissions and their review → 410 for the roles that could call them.
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager);
        foreach (var path in new[] { $"/api/manager/contracts/{id}/technical-review/approve", $"/api/manager/contracts/{id}/technical-review/return" })
            await AssertFailureAsync(await manager.PostAsJsonAsync(path, new { expectedRevision = 1, reason = "x" }), HttpStatusCode.Gone, "ENDPOINT_RETIRED");
        var sales = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales);
        foreach (var action in new[] { "accept", "reject" })
            await AssertFailureAsync(await sales.PostAsJsonAsync($"/api/manager/payments/cash-receipts/{id}/{action}", new { revision = 1, reason = "x" }), HttpStatusCode.Gone, "ENDPOINT_RETIRED");
        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician);
        foreach (var path in new[]
                 {
                     $"/api/technician/contracts/{id}/installments/1/payment/cash-receipt", $"/api/technicians/me/after-sales/quotations/{id}/payment/cash-receipt",
                     $"/api/technicians/me/after-sales/projects/{id}/package-payments/{id}/cash-receipt",
                 })
            await AssertFailureAsync(await technician.PostAsJsonAsync(path, new { paymentAttemptId = id, receiptNumber = "PT", evidenceFileId = id }), HttpStatusCode.Gone, "ENDPOINT_RETIRED");
    }

    [Fact]
    public async Task Refund_and_manager_readiness_routes_are_retired_and_change_nothing_and_the_unapplied_ledger_is_read_only()
    {
        using var factory = Start(new FakeStorageObjectVerifier());
        var id = Guid.NewGuid();
        // SmartSolar does not refund (2026-12-12): the former Sales refund routes answer 410 for the roles that could call them; nothing is written.
        foreach (var role in new[] { RoleCodes.Sales, RoleCodes.Admin })
        {
            var client = CatalogEndpointsTests.ClientFor(factory, role);
            var list = await client.GetAsync("/api/sales/after-sales/refunds");
            await AssertFailureAsync(list, HttpStatusCode.Gone, "ENDPOINT_RETIRED");
            Assert.Contains("unapplied-money", await list.Content.ReadAsStringAsync());
            await AssertFailureAsync(await client.PostAsJsonAsync($"/api/sales/after-sales/refunds/{id}/settle",
                new { refundReference = "R-1", refundedAt = DateTimeOffset.UtcNow, evidenceFileId = id, expectedRevision = 0 }), HttpStatusCode.Gone, "ENDPOINT_RETIRED");
            await AssertFailureAsync(await client.PostAsJsonAsync($"/api/sales/after-sales/pickup-items/{id}/financial-review", new { refundAmount = 1000m, reason = "x" }),
                HttpStatusCode.Gone, "ENDPOINT_RETIRED");
        }
        // The Manager installation readiness approval and its read model are retired (2026-12-12).
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager);
        await AssertFailureAsync(await manager.PostAsJsonAsync($"/api/manager/installation-projects/{id}/readiness", new { revision = 0, approve = true }),
            HttpStatusCode.Gone, "ENDPOINT_RETIRED");
        await AssertFailureAsync(await manager.GetAsync($"/api/manager/installation-projects/{id}/readiness"), HttpStatusCode.Gone, "ENDPOINT_RETIRED");
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Admin).GetAsync($"/api/staff/installation-projects/{id}/readiness"),
            HttpStatusCode.Gone, "ENDPOINT_RETIRED");
        // The unapplied-money ledger stays a read-only list (no status filter, nothing to resolve).
        var ledger = await manager.GetAsync("/api/manager/after-sales/unapplied-money?page=1&pageSize=5");
        Assert.Equal(HttpStatusCode.OK, ledger.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartSolar.Infrastructure.Persistence.AppDbContext>();
        Assert.Equal(0, await db.RefundRecords.CountAsync() + await db.UnappliedPayments.CountAsync());
        // Technicians can no longer upload payment evidence; Sales neither (no refund settlement any more).
        foreach (var role in new[] { RoleCodes.Technician, RoleCodes.Sales })
            await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, role).PostAsJsonAsync("/api/files/presigned-upload",
                new { purpose = FilePurposes.PaymentEvidence, fileName = "r.jpg", contentType = "image/jpeg", sizeBytes = 1000 }), HttpStatusCode.Forbidden, "FILE_UPLOAD_NOT_ALLOWED");
    }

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
                     new Call("POST", $"/api/contracts/{id}/signing/company-sign", new { }), new Call("POST", $"/api/contracts/{id}/signing/reject", new { reason = "x" }),
                     new Call("POST", $"/api/manager/payments/{id}/cash/confirm", new { amount = 1m }),
                 })
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(sales, call)).StatusCode);
    }

    // ------------------------------------------------------------------ signing over HTTP: reject, re-sign, countersign; deposit gate

    [Fact]
    public async Task Customer_signs_manager_rejects_then_countersigns_over_http_and_the_deposit_opens_only_after_both_signatures()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Start(storage);
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "HTTP signing customer");
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        var customer = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer, flow.CustomerId);
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, flow.Manager.Id);
        var customerSigning = $"/api/customers/me/contracts/{flow.ContractId}/signing";
        var staffSigning = $"/api/contracts/{flow.ContractId}/signing";
        var deposit = $"/api/customers/me/contracts/{flow.ContractId}/installments/1/payment";

        await AssertFailureAsync(await customer.PostAsJsonAsync(deposit, new { method = "CASH" }), HttpStatusCode.Conflict, PaymentPlanErrorCodes.InstallmentNotPayable);
        await AssertFailureAsync(await SignAsync(manager, storage, staffSigning, $"{staffSigning}/company-sign"), HttpStatusCode.Conflict, ContractSigningErrorCodes.CustomerSignatureRequired);
        var signed = await DataOf(await SignAsync(customer, storage, customerSigning, $"{customerSigning}/sign"));
        Assert.Equal(SigningStates.AwaitingCompany, signed.GetProperty("state").GetString());
        await AssertFailureAsync(await customer.PostAsJsonAsync(deposit, new { method = "CASH" }), HttpStatusCode.Conflict, PaymentPlanErrorCodes.InstallmentNotPayable);
        var queue = await DataOf(await manager.GetAsync("/api/manager/contracts/technical-reviews"));
        Assert.Equal(flow.ContractId, Assert.Single(queue.GetProperty("items").EnumerateArray()).GetProperty("contractId").GetGuid());

        // Rejection: reason required, back to the technician, the customer signs again.
        await AssertFailureAsync(await manager.PostAsJsonAsync($"{staffSigning}/reject", new { reason = " " }), HttpStatusCode.Conflict, ContractErrorCodes.ReasonRequired);
        var rejected = await DataOf(await manager.PostAsJsonAsync($"{staffSigning}/reject", new { reason = "Sai địa chỉ lắp đặt" }));
        Assert.Equal(SigningStates.NotReady, rejected.GetProperty("state").GetString());
        await using (var db = factory.CreateDbContext())
            Assert.Equal(ContractTechnicalReviewStatuses.Returned, (await db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).TechnicalReviewStatus);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.Equal(SigningStates.AwaitingCustomer, (await DataOf(await customer.GetAsync(customerSigning))).GetProperty("state").GetString());
        await DataOf(await SignAsync(customer, storage, customerSigning, $"{customerSigning}/sign"));
        // Admin is never a signing bypass.
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Admin).PostAsJsonAsync($"{staffSigning}/company-sign", new { }), HttpStatusCode.Forbidden, "AUTH_FORBIDDEN");
        var countersigned = await DataOf(await SignAsync(manager, storage, staffSigning, $"{staffSigning}/company-sign"));
        Assert.Equal(SigningStates.SignedInApp, countersigned.GetProperty("state").GetString());

        var plan = (await DataOf(await customer.GetAsync($"/api/customers/me/contracts/{flow.ContractId}"))).GetProperty("paymentPlan");
        Assert.Equal((PaymentPlanStages.SignedAwaitingDeposit, false), (plan.GetProperty("stage").GetString(), plan.GetProperty("readyForInstallation").GetBoolean()));
        var opened = await DataOf(await customer.PostAsJsonAsync(deposit, new { method = "CASH" }));
        Assert.Equal(InstallmentPaymentStates.AwaitingCashConfirmation, opened.GetProperty("paymentState").GetString());
    }

    // ------------------------------------------------------------------ Manager signatory configuration over HTTP

    [Fact]
    public async Task An_admin_authorizes_a_manager_as_company_signatory_over_http_who_then_countersigns_and_a_revoked_authorization_cannot()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Start(storage);
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "Signatory customer");
        var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        var adminUser = await ctx.Scheduling.SeedStaffAsync("Signatory admin", RoleCodes.Admin);
        await ContractSigningFlow.SeedPoliciesAsync(ctx, contract.QuotationId, adminUser.Id);
        await ContractSigningFlow.CompleteSurveyAssessmentAsync(ctx, contract.SurveyRequestId);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        var admin = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Admin, adminUser.Id);
        var manager = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager, flow.Manager.Id);
        var customer = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer, flow.CustomerId);
        const string signatories = "/api/admin/contract-signatories";

        // Only an Admin authorizes; only an active Manager account can be authorized (no Admin signing bypass).
        foreach (var role in new[] { RoleCodes.Manager, RoleCodes.Sales, RoleCodes.Technician, RoleCodes.Customer })
            Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, role).PostAsJsonAsync(signatories,
                new { userId = flow.Manager.Id, title = "Director" })).StatusCode);
        await AssertFailureAsync(await admin.PostAsJsonAsync(signatories, new { userId = adminUser.Id, title = "Director" }), HttpStatusCode.Conflict,
            ContractSigningErrorCodes.SignatoryNotAuthorized);
        await AssertFailureAsync(await admin.PostAsJsonAsync(signatories, new { userId = flow.Manager.Id, title = " " }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        var authorized = await DataOf(await admin.PostAsJsonAsync(signatories, new { userId = flow.Manager.Id, title = "Giám đốc kỹ thuật", mandateReference = "QĐ-12/2026" }),
            HttpStatusCode.Created);
        var signatoryId = authorized.GetProperty("signatoryId").GetGuid();
        Assert.Contains((await DataOf(await admin.GetAsync(signatories))).EnumerateArray(), x => x.GetProperty("signatoryId").GetGuid() == signatoryId);

        // The customer signs; the authorized Manager countersigns through the API.
        var customerSigning = $"/api/customers/me/contracts/{flow.ContractId}/signing";
        var staffSigning = $"/api/contracts/{flow.ContractId}/signing";
        await DataOf(await SignAsync(customer, storage, customerSigning, $"{customerSigning}/sign"));

        // Revoked before countersigning: refused; authorized again: the countersignature completes the contract.
        await DataOf(await admin.PostAsJsonAsync($"{signatories}/{signatoryId}/revoke", new { reason = "Mandate renewed" }));
        await AssertFailureAsync(await SignAsync(manager, storage, staffSigning, $"{staffSigning}/company-sign"), HttpStatusCode.Conflict,
            ContractSigningErrorCodes.SignatoryNotAuthorized);
        await DataOf(await admin.PostAsJsonAsync(signatories, new { userId = flow.Manager.Id, title = "Giám đốc kỹ thuật", mandateReference = "QĐ-13/2026" }),
            HttpStatusCode.Created);
        var signed = await DataOf(await SignAsync(manager, storage, staffSigning, $"{staffSigning}/company-sign"));
        Assert.Equal(SigningStates.SignedInApp, signed.GetProperty("state").GetString());
        await using var db = factory.CreateDbContext();
        Assert.Equal(ContractStatuses.Signed, (await db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId)).Status);
    }

    // ------------------------------------------------------------------ technician cash over HTTP; staff refused; tokens

    [Fact]
    public async Task The_assigned_technician_confirms_installment_cash_over_http_staff_cannot_and_revoked_or_disabled_tokens_are_refused()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Start(storage);
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "HTTP cash customer");
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, flow, 1);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;
        var route = $"/api/technician/contracts/{flow.ContractId}/installments/1/payment/cash/confirm";
        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, flow.TechnicianId);

        // Sales: 403; Admin desk: 409 (installment cash is the technician's); another technician: 404; validation: 400.
        Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales).PostAsJsonAsync($"/api/manager/payments/{attemptId}/cash/confirm",
            new { amount, receiptReference = "PT-S", evidenceFileId = Guid.NewGuid() })).StatusCode);
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Admin).PostAsJsonAsync($"/api/manager/payments/{attemptId}/cash/confirm",
            new { amount, receiptReference = "PT-A", evidenceFileId = Guid.NewGuid() }), HttpStatusCode.Conflict, PaymentErrorCodes.CashConfirmedByTechnician);
        var stranger = await ctx.Scheduling.SeedTechnicianAsync("Stranger", SchedulingTestContext.BinhTan);
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, stranger.Id).PostAsJsonAsync(route,
            new { paymentAttemptId = attemptId, amount }), HttpStatusCode.NotFound, ContractErrorCodes.NotFound);
        await AssertFailureAsync(await technician.PostAsJsonAsync(route, new { amount }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        await AssertFailureAsync(await technician.PostAsJsonAsync(route, new { paymentAttemptId = attemptId, amount = amount + 1 }), HttpStatusCode.Conflict,
            PaymentErrorCodes.CashAmountMismatch);

        // A revoked session (authorization version bumped) and a disabled account are refused before any write.
        var revokedId = Guid.NewGuid();
        var revoked = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, revokedId);
        await using (var db = factory.CreateDbContext())
        {
            var user = await db.UserAccounts.SingleAsync(u => u.Id == revokedId);
            user.AuthVersion++;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await revoked.PostAsJsonAsync(route, new { paymentAttemptId = attemptId, amount })).StatusCode);
        await using (var db = factory.CreateDbContext())
            Assert.Equal(PaymentStatuses.Pending, (await db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).Status);

        var paid = await DataOf(await technician.PostAsJsonAsync(route, new { paymentAttemptId = attemptId, amount, paymentReference = "PT-HTTP-DEP", note = "Thu tại nhà" }));
        Assert.Equal((InstallmentStatuses.Paid, InstallmentPaymentStates.Paid), (paid.GetProperty("installmentStatus").GetString(), paid.GetProperty("paymentState").GetString()));
        await using (var db = factory.CreateDbContext())
            Assert.Equal(flow.TechnicianId, (await db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).ConfirmedByUserId);
        var retry = await DataOf(await technician.PostAsJsonAsync(route, new { paymentAttemptId = attemptId, amount, paymentReference = "PT-HTTP-DEP" }));
        Assert.Equal(InstallmentPaymentStates.Paid, retry.GetProperty("paymentState").GetString());

        // The technician's account disabled afterwards: refused.
        await using (var db = factory.CreateDbContext())
        {
            var user = await db.UserAccounts.SingleAsync(u => u.Id == flow.TechnicianId);
            user.Status = Modules.Identity.Enums.UserStatus.Disabled;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await technician.PostAsJsonAsync(route, new { paymentAttemptId = attemptId, amount })).StatusCode);
        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(1, await db.PaymentEvents.CountAsync(e => e.PaymentAttemptId == attemptId && e.EventType == "CASH_CONFIRMED"));
            Assert.Equal(0, await db.CashReceiptSubmissions.CountAsync());
        }
    }

    // ------------------------------------------------------------------ full 30/70 journey

    [Fact]
    public async Task F2_01_signed_deposit_and_balance_confirmed_by_the_technician_over_http_pay_the_contract_exactly_once()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Start(storage);
        _ = factory.Services;
        await using var ctx = InstallationWorkflowTestContext.CreateOn(factory.CreateDbContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "HTTP journey customer");
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, flow.TechnicianId);

        async Task PayAsync(int sequence, string reference)
        {
            var opened = await DataOf(await technician.PostAsJsonAsync($"/api/technician/contracts/{flow.ContractId}/installments/{sequence}/payment", new { method = "CASH" }));
            var attemptId = opened.GetProperty("current").GetProperty("paymentAttemptId").GetGuid();
            await DataOf(await technician.PostAsJsonAsync($"/api/technician/contracts/{flow.ContractId}/installments/{sequence}/payment/cash/confirm",
                new { paymentAttemptId = attemptId, amount = opened.GetProperty("amount").GetDecimal(), paymentReference = reference }));
        }

        await PayAsync(1, "PT-F2-DEP");
        var afterDeposit = await PaymentPlanFlow.StaffViewAsync(ctx, flow.ContractId);
        Assert.Equal((PaymentPlanStages.ReadyForInstallation, ContractStatuses.Signed), (afterDeposit.PaymentPlan!.Stage, afterDeposit.Status));
        var planned = await ctx.Schedules().ProposeAsync(flow.TechnicianId, false, flow.ContractId, InstallationScheduleTests.Plan(note: "Agreed in person"), None);
        Assert.True(planned.Succeeded, planned.ErrorCode + " " + planned.Message);
        var projectId = planned.Value!.ProjectId!.Value;
        await InstallationTests.SatisfyPrerequisitesAsync(ctx, projectId, flow.Manager.Id);
        Assert.True((await ctx.Installations().StartProjectAsync(flow.TechnicianId, projectId, None, SmartSolar.Tests.Unit.InstallationWorkflow.InstallationTests.SafeSite)).Succeeded);
        await InstallationTests.AddCompletionEvidenceAsync(ctx, projectId, flow.TechnicianId);
        Assert.True((await InstallationTests.RegisterPanelAndInverterAsync(ctx, projectId, flow.TechnicianId)).Succeeded);
        Assert.True((await ctx.Installations().ReportCompletionAsync(flow.TechnicianId, projectId, "Done", null, None)).Succeeded);
        await PaymentPlanFlow.AcceptAsync(ctx, flow, projectId);
        await PayAsync(2, "PT-F2-BAL");

        var view = await PaymentPlanFlow.StaffViewAsync(ctx, flow.ContractId);
        Assert.Equal((ContractStatuses.Paid, PaymentPlanStages.FullyPaid, 0m), (view.Status, view.PaymentPlan!.Stage, view.PaymentPlan.Outstanding));
        await using var db = factory.CreateDbContext();
        Assert.Equal(view.TotalAmount, await db.PaymentAttemptItems.Where(i => i.ContractInstallmentId != null && i.Status == PaymentItemStatuses.Settled
            && db.ContractInstallments.Any(x => x.Id == i.ContractInstallmentId && x.ContractId == flow.ContractId)).SumAsync(i => i.Amount));
        Assert.Equal(2, await db.PaymentAttempts.CountAsync(a => a.Status == PaymentStatuses.Paid && a.ConfirmedByUserId == flow.TechnicianId));
        Assert.Equal(InstallationStatuses.Completed, (await db.InstallationProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status);
    }

    // ------------------------------------------------------------------ realtime after the technician's confirmation

    [Fact]
    public async Task RT_01_a_technician_cash_confirmation_reaches_the_contract_customer_after_commit_and_nobody_else()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Start(storage, realtime: true);
        var (scope, apiDb) = RealtimeHubTests.ApiDb(factory);
        using var _ = scope;
        var ctx = InstallationWorkflowTestContext.CreateOn(apiDb);
        var flow = await PaymentPlanFlow.AgreedAsync(ctx, "Realtime cash customer");
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, flow, 1);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;
        await using var customer = await RealtimeHubTests.ConnectAsync(factory, RealtimeHubTests.TokenFor(factory, RoleCodes.Customer, flow.CustomerId));
        await using var otherCustomer = await RealtimeHubTests.ConnectAsync(factory, RealtimeHubTests.TokenFor(factory, RoleCodes.Customer, Guid.NewGuid()));

        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, flow.TechnicianId);
        await DataOf(await technician.PostAsJsonAsync($"/api/technician/contracts/{flow.ContractId}/installments/1/payment/cash/confirm",
            new { paymentAttemptId = attemptId, amount, paymentReference = "PT-RT-1" }));
        var deposit = await customer.NextAsync(e => e.NotificationType == Modules.Common.Notifications.CustomerNotificationTypes.ContractDepositReceived);
        await using (var db = factory.CreateDbContext())
            Assert.True(await db.AfterSalesNotifications.AnyAsync(n => n.Id == deposit.EventId && n.RecipientUserId == flow.CustomerId));   // a committed row
        Assert.Empty(await otherCustomer.DrainAsync(TimeSpan.FromMilliseconds(300)));
    }
}
