using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Tests.Integration.Catalog;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using static SmartSolar.Tests.TestSupport.FeatureEndpointTestSupport;

namespace SmartSolar.Tests.Integration.AfterSales;

/// <summary>
/// Business V4 (2026-12-12) through the real API: an after-sales repair paid in cash is confirmed by the visiting technician on
/// <c>POST /api/technicians/me/after-sales/quotations/{id}/payment/cash/confirm</c> — validation, RBAC (technician only; Sales / Manager / Admin / customer
/// refused), 404 for another technician, idempotent retry, envelope and codes. The retired receipt routes and the Sales review answer 410; the receipt
/// queue stays readable as history. Data up to the cash choice is built with the production handlers on the API's database.
/// </summary>
public sealed class AfterSalesTechnicianCashEndpointsTests
{
    private static readonly Dictionary<string, string?> Limits = new()
    {
        ["RateLimiting:InstallationWrite:PermitLimit"] = "1000", ["RateLimiting:InstallationRead:PermitLimit"] = "1000",
        ["RateLimiting:QuotationWrite:PermitLimit"] = "1000", ["RateLimiting:ContractRead:PermitLimit"] = "1000", ["RateLimiting:ContractWrite:PermitLimit"] = "1000",
        ["RateLimiting:PaymentCreate:PermitLimit"] = "1000", ["RateLimiting:PaymentStatus:PermitLimit"] = "1000", ["RateLimiting:FilesWrite:PermitLimit"] = "1000",
        ["RateLimiting:RetiredEndpoint:PermitLimit"] = "1000",
        ["Payments:ReconciliationWorkerEnabled"] = "false", ["Installation:ScheduleWorkerEnabled"] = "false", ["AfterSales:WorkerEnabled"] = "false",
    };

    [Fact]
    public async Task After_sales_repair_cash_is_confirmed_by_the_visiting_technician_over_http_and_the_receipt_review_is_retired()
    {
        var storage = new FakeStorageObjectVerifier();
        using var factory = Enabled(storage, new FakeRagServiceClient(), Limits);
        _ = factory.Services;
        await using var ctx = AfterSalesTestContext.CreateOn(factory.CreateDbContext());
        var t = await AfterSalesTechnicianCashTests.TechnicianQuotedAsync(ctx);
        var quotationId = t.Quotation.QuotationId;
        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, t.H.TechnicianId);
        var sales = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Sales, Guid.NewGuid());
        var customer = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer, t.H.CustomerId);
        var route = $"/api/technicians/me/after-sales/quotations/{quotationId}";
        var attemptId = await AfterSalesTechnicianCashTests.CashOpenedAsync(ctx, t.H.TechnicianId, quotationId);
        // The API host runs on the wall clock, the fixture on its fixed clock: keep the quotation valid on the API's timeline.
        await using (var db = factory.CreateDbContext())
        {
            var quotation = await db.ServiceQuotations.SingleAsync(q => q.Id == quotationId);
            quotation.ExpiresAt = DateTimeOffset.UtcNow.AddDays(3);
            await db.SaveChangesAsync();
        }

        // Validation and RBAC.
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/payment/cash/confirm", new { amount = 450_000m }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/payment/cash/confirm", new { paymentAttemptId = attemptId }), HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        await AssertFailureAsync(await technician.PostAsJsonAsync($"{route}/payment/cash/confirm", new { paymentAttemptId = attemptId, amount = 400_000m }),
            HttpStatusCode.Conflict, "PAYMENT_CASH_AMOUNT_MISMATCH");
        var stranger = await ctx.Installation.Scheduling.SeedTechnicianAsync("Stranger", SchedulingTestContext.BinhTan);
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician, stranger.Id).PostAsJsonAsync($"{route}/payment/cash/confirm",
            new { paymentAttemptId = attemptId, amount = 450_000m }), HttpStatusCode.NotFound, "SERVICE_QUOTATION_NOT_FOUND");
        foreach (var role in new[] { RoleCodes.Customer, RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin })
            Assert.Equal(HttpStatusCode.Forbidden, (await CatalogEndpointsTests.ClientFor(factory, role).PostAsJsonAsync($"{route}/payment/cash/confirm",
                new { paymentAttemptId = attemptId, amount = 450_000m })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsJsonAsync($"{route}/payment/cash/confirm",
            new { paymentAttemptId = attemptId, amount = 450_000m })).StatusCode);
        // Staff cannot settle it through the payment desk either.
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Admin).PostAsJsonAsync($"/api/manager/payments/{attemptId}/cash/confirm",
            new { amount = 450_000m, receiptReference = "PT-ADMIN", evidenceFileId = Guid.NewGuid() }), HttpStatusCode.Conflict, "PAYMENT_CASH_CONFIRMED_BY_TECHNICIAN");
        await AssertFailureAsync(await sales.PostAsJsonAsync($"/api/manager/payments/{attemptId}/cash/confirm",
            new { amount = 450_000m, receiptReference = "PT-SALES", evidenceFileId = Guid.NewGuid() }), HttpStatusCode.Forbidden, "AUTH_FORBIDDEN");
        Assert.Equal("PENDING", (await ctx.Db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId)).Status);

        // Confirmed: PAID, work authorized; a retry returns the same paid payment.
        var paid = await DataOf(await technician.PostAsJsonAsync($"{route}/payment/cash/confirm",
            new { paymentAttemptId = attemptId, amount = 450_000m, paymentReference = "PT-AS-HTTP", note = "Khách trả đủ" }));
        Assert.Equal(("PAID", "PAID", "PT-AS-HTTP"), (paid.GetProperty("quotationStatus").GetString(), paid.GetProperty("current").GetProperty("status").GetString(),
            paid.GetProperty("current").GetProperty("providerReference").GetString()));
        var again = await DataOf(await technician.PostAsJsonAsync($"{route}/payment/cash/confirm", new { paymentAttemptId = attemptId, amount = 450_000m, paymentReference = "PT-AS-HTTP" }));
        Assert.Equal("PAID", again.GetProperty("current").GetProperty("status").GetString());
        Assert.Equal("READY_FOR_WORK", (await ctx.Db.ServiceRequests.AsNoTracking().SingleAsync(r => r.Id == t.RequestId)).Status);
        var customerPayment = await DataOf(await customer.GetAsync($"/api/customers/me/after-sales/payments/{attemptId}"));
        Assert.Equal(("PAID", JsonValueKind.Null), (customerPayment.GetProperty("status").GetString(), customerPayment.GetProperty("confirmedByUserId").ValueKind));

        // Retired receipt routes: 410 with the replacement; the queue stays readable (empty history here).
        var retired = await technician.PostAsJsonAsync($"{route}/payment/cash-receipt", new { paymentAttemptId = attemptId, receiptNumber = "PT-X" });
        await AssertFailureAsync(retired, HttpStatusCode.Gone, "ENDPOINT_RETIRED");
        foreach (var action in new[] { "accept", "reject" })
            await AssertFailureAsync(await sales.PostAsJsonAsync($"/api/manager/payments/cash-receipts/{Guid.NewGuid()}/{action}", new { revision = 1, reason = "x" }),
                HttpStatusCode.Gone, "ENDPOINT_RETIRED");
        Assert.Equal(0, (await DataOf(await sales.GetAsync("/api/manager/payments/cash-receipts"))).GetProperty("items").GetArrayLength());
    }
}
