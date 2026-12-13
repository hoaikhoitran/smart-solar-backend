using System.Net;
using System.Net.Http.Json;
using SmartSolar.Modules.Identity.Constants;
using SmartSolar.Modules.Quotations;
using SmartSolar.Tests.Integration.Catalog;
using SmartSolar.Tests.TestSupport;
using static SmartSolar.Tests.TestSupport.FeatureEndpointTestSupport;

namespace SmartSolar.Tests.Integration.InstallationWorkflow;

/// <summary>
/// Automatic quotation endpoints through the real pipeline (authentication, role policies, envelope): only Sales, Manager or Admin can
/// trigger generation or read the review queue, and Technicians or Customers can never edit a quotation's prices.
/// </summary>
public sealed class AutomaticQuotationEndpointsTests
{
    private static string Generate(Guid surveyRequestId) => $"/api/survey-requests/{surveyRequestId}/quotations/generate";

    /// <summary>A removed route: 404, or 405 when the same path still serves another method.</summary>
    private static void Gone(HttpResponseMessage response)
        => Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"expected 404/405, got {(int)response.StatusCode}");

    [Fact]
    public async Task The_former_generation_and_review_queue_routes_are_not_served_to_anyone()
    {
        using var factory = Enabled(new FakeStorageObjectVerifier(), new FakeRagServiceClient());
        var anonymous = factory.CreateClient();
        var technician = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician);
        var customer = CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer);

        Gone(await anonymous.PostAsync(Generate(Guid.NewGuid()), null));
        Gone(await anonymous.GetAsync("/api/quotations/pending-review"));
        Gone(await technician.PostAsync(Generate(Guid.NewGuid()), null));
        Gone(await customer.PostAsync(Generate(Guid.NewGuid()), null));
        Gone(await technician.GetAsync("/api/quotations/pending-review"));
        Gone(await customer.GetAsync("/api/quotations/pending-review"));
    }

    /// <summary>Generation, the review queue and every Sales quotation write (retired 2026-11-17) were removed on 2026-12-13: not served (404 / 405 where the path keeps a GET).</summary>
    [Fact]
    public async Task Generation_the_review_queue_and_sales_quotation_writes_are_retired()
    {
        using var factory = Enabled(new FakeStorageObjectVerifier(), new FakeRagServiceClient());
        var id = Guid.NewGuid();
        foreach (var role in new[] { RoleCodes.Sales, RoleCodes.Manager, RoleCodes.Admin })
        {
            var staff = CatalogEndpointsTests.ClientFor(factory, role);
            Gone(await staff.PostAsync(Generate(id), null));
            Gone(await staff.GetAsync("/api/quotations/pending-review"));
            Gone(await staff.PostAsJsonAsync($"/api/survey-requests/{id}/quotations", new { laborCost = 1m }));
            Gone(await staff.PutAsJsonAsync($"/api/quotations/{id}", new { revision = 1 }));
            Gone(await staff.PostAsJsonAsync($"/api/quotations/{id}/lines", new { revision = 1 }));
            Gone(await staff.PutAsJsonAsync($"/api/quotations/{id}/lines/{id}", new { revision = 1 }));
            Gone(await staff.DeleteAsync($"/api/quotations/{id}/lines/{id}?revision=1"));
            Gone(await staff.PostAsJsonAsync($"/api/quotations/{id}/issue", new { revision = 1 }));
            Gone(await staff.PostAsJsonAsync($"/api/quotations/{id}/confirm-survey-version", new { revision = 1, reason = "checked" }));
            Gone(await staff.PostAsync($"/api/quotations/{id}/revisions", null));
            Gone(await staff.PutAsJsonAsync($"/api/quotations/{id}/document", new { fileId = id }));
            // Reading stays: unknown quotation → 404.
            await AssertFailureAsync(await staff.GetAsync($"/api/quotations/{id}"), HttpStatusCode.NotFound, QuotationErrorCodes.NotFound);
        }
    }

    [Fact]
    public async Task Technicians_and_customers_cannot_change_quotation_prices_or_lines()
    {
        using var factory = Enabled(new FakeStorageObjectVerifier(), new FakeRagServiceClient());
        var quotationId = Guid.NewGuid();
        var header = new { laborCost = 1m, transportCost = 0m, otherServiceCost = 0m, discountAmount = 0m, taxRatePercent = 0m, revision = 1 };
        var line = new { productId = Guid.NewGuid(), quantity = 1m, unitPrice = 1m, revision = 1 };

        foreach (var role in new[] { RoleCodes.Technician, RoleCodes.Customer })
        {
            var client = CatalogEndpointsTests.ClientFor(factory, role);
            Gone(await client.PutAsJsonAsync($"/api/quotations/{quotationId}", header));
            Gone(await client.PostAsJsonAsync($"/api/quotations/{quotationId}/lines", line));
            Gone(await client.PostAsJsonAsync($"/api/quotations/{quotationId}/issue", new { revision = 1, reviewNote = "x" }));
            Gone(await client.PostAsJsonAsync($"/api/quotations/{quotationId}/confirm-survey-version", new { revision = 1, reason = "x" }));
        }
    }

    [Fact]
    public async Task Energy_monitoring_is_customer_or_manager_only()
    {
        using var factory = Enabled(new FakeStorageObjectVerifier(), new FakeRagServiceClient());
        var projectId = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync($"/api/customers/me/installation-projects/{projectId}/energy-monitoring")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Technician).GetAsync($"/api/installation-projects/{projectId}/energy-monitoring")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer).GetAsync($"/api/installation-projects/{projectId}/energy-monitoring")).StatusCode);
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Customer).GetAsync($"/api/customers/me/installation-projects/{projectId}/energy-monitoring"),
            HttpStatusCode.NotFound, "INSTALLATION_PROJECT_NOT_FOUND");
        await AssertFailureAsync(await CatalogEndpointsTests.ClientFor(factory, RoleCodes.Manager).GetAsync($"/api/installation-projects/{projectId}/energy-monitoring"),
            HttpStatusCode.NotFound, "INSTALLATION_PROJECT_NOT_FOUND");
    }
}
