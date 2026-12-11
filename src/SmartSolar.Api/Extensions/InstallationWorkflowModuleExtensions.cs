using SmartSolar.Infrastructure.Persistence.InstallationWorkflow;
using SmartSolar.Modules.OnSiteSurveys;

namespace SmartSolar.Api.Extensions;

/// <summary>
/// Installation Flow: on-site survey → quotation → contract → PayOS payment → installation.
/// Requires <see cref="FileStorageModuleExtensions.AddFeatureFlagsAndFileStorage"/>. Options are
/// validated at startup; secrets come only from the environment.
/// </summary>
public static class InstallationWorkflowModuleExtensions
{
    public static IServiceCollection AddInstallationWorkflow(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(ConfigurationBinding.Bind<OnSiteSurveyOptions>(configuration, OnSiteSurveyOptions.SectionName));
        services.AddScoped<IOnSiteSurveyUnitOfWork, OnSiteSurveyUnitOfWork>();
        services.AddScoped<OnSiteSurveyHandlers>();
        services.AddScoped<OnSiteSurveyAttachmentUrlHandlers>();

        var quotationOptions = ConfigurationBinding.Bind<SmartSolar.Modules.Quotations.QuotationOptions>(configuration, SmartSolar.Modules.Quotations.QuotationOptions.SectionName);
        if (quotationOptions.Validate() is { Count: > 0 } quotationProblems)
            throw new InvalidOperationException($"Invalid quotation settings: {string.Join(" ", quotationProblems)}");
        services.AddSingleton(quotationOptions);
        services.AddScoped<SmartSolar.Modules.Quotations.IQuotationUnitOfWork, QuotationUnitOfWork>();
        services.AddScoped<SmartSolar.Modules.Quotations.QuotationHandlers>();

        services.AddScoped<SmartSolar.Modules.CustomerContracts.IContractUnitOfWork, ContractUnitOfWork>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.ContractHandlers>();
        // 30/70 payment plan (2026-11-19): contract at the on-site agreement, installments, paper signature, customer acceptance → balance, collection.
        var paymentPlan = ConfigurationBinding.Bind<SmartSolar.Modules.CustomerContracts.PaymentPlanOptions>(configuration,
            SmartSolar.Modules.CustomerContracts.PaymentPlanOptions.SectionName);
        if (paymentPlan.BalanceDueHours is < 1 or > SmartSolar.Modules.CustomerContracts.PaymentPlanCalculator.MaxBalanceDueHours)
            throw new InvalidOperationException("'PaymentPlan:BalanceDueHours' must be between 1 and 72 (the balance is due at most 3 days after acceptance).");
        services.AddSingleton(paymentPlan);
        // Business V3: structured warranty (fault catalog, versioned policies, contract warranty schedules) and the Manager's contract technical review.
        services.AddScoped<SmartSolar.Modules.Warranty.IWarrantyUnitOfWork, SmartSolar.Infrastructure.Persistence.Warranty.WarrantyUnitOfWork>();
        services.AddScoped<SmartSolar.Modules.Warranty.WarrantyCatalogHandlers>();
        services.AddScoped<SmartSolar.Modules.OnSiteSurveys.IPreSurveyEstimateQuery, SmartSolar.Infrastructure.Persistence.Warranty.PreSurveyEstimateQuery>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.ContractTechnicalReviewHandlers>();
        // Business V3 finalized contract PDF: company identity from configuration (never invented), PDFsharp/MigraDoc renderer, bounded retries.
        services.AddSingleton(ConfigurationBinding.Bind<SmartSolar.Modules.CustomerContracts.ContractDocumentOptions>(configuration,
            SmartSolar.Modules.CustomerContracts.ContractDocumentOptions.SectionName));
        services.AddSingleton<SmartSolar.Modules.CustomerContracts.IContractPdfRenderer, SmartSolar.Infrastructure.Documents.MigraDocContractPdfRenderer>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.ContractFinalDocumentService>();
        services.AddScoped<SmartSolar.Modules.Warranty.BusinessV3ReadinessQuery>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.ContractSigningHandlers>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.PaymentPlanLedger>();
        services.AddScoped<SmartSolar.Modules.Quotations.IAgreedQuotationContracts>(sp => sp.GetRequiredService<SmartSolar.Modules.CustomerContracts.PaymentPlanLedger>());
        services.AddScoped<SmartSolar.Modules.Installations.IInstallationAcceptanceHook>(sp => sp.GetRequiredService<SmartSolar.Modules.CustomerContracts.PaymentPlanLedger>());
        services.AddScoped<SmartSolar.Modules.CustomerContracts.InstallmentPaymentHandlers>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.PaperSignatureHandlers>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.ContractDirectoryHandlers>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.CollectionHandlers>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.IFinanceOverviewQueries, FinanceOverviewQueries>();
        services.AddScoped<SmartSolar.Modules.CustomerContracts.FinanceOverview>();
        // Technician-led on-site sales (2026-11-18): the technician opens the payment of the agreed quotation; the verified payment creates the contract.
        services.AddScoped<SmartSolar.Modules.Quotations.OnSiteQuotationPaymentHandlers>();
        // Payment settlement: installation-quotation lines create the contract (same transaction, same scoped AppDbContext); every other line goes to
        // the after-sales settlement (registered by AddAfterSales; absent → those lines are flagged for manual handling).
        services.AddScoped<SmartSolar.Modules.Payments.IPaymentItemSettlement>(sp => new SmartSolar.Modules.CustomerContracts.InstallationQuotationPaymentSettlement(
            sp.GetRequiredService<SmartSolar.Modules.CustomerContracts.ContractHandlers>(), sp.GetService<SmartSolar.Modules.AfterSales.AfterSalesPaymentSettlement>(),
            sp.GetRequiredService<SmartSolar.Modules.CustomerContracts.PaymentPlanLedger>()));
        services.AddScoped<SmartSolar.Modules.CustomerContracts.ContractDocumentHandlers>();

        var payments = ConfigurationBinding.Bind<SmartSolar.Modules.Payments.PaymentOptions>(configuration, SmartSolar.Modules.Payments.PaymentOptions.SectionName);
        var payOs = ConfigurationBinding.Bind<SmartSolar.Infrastructure.ExternalProviders.PayOS.PayOsOptions>(configuration, SmartSolar.Infrastructure.ExternalProviders.PayOS.PayOsOptions.SectionName);
        if (payOs.Enabled)
        {
            var missing = new[] { (payOs.ClientId, "ClientId"), (payOs.ApiKey, "ApiKey"), (payOs.ChecksumKey, "ChecksumKey") }
                .Where(x => string.IsNullOrWhiteSpace(x.Item1)).Select(x => x.Item2).ToList();
            if (missing.Count > 0) throw new InvalidOperationException($"'Providers:PayOS' is enabled but missing: {string.Join(", ", missing)}.");
            if (!Uri.TryCreate(payments.ReturnUrl, UriKind.Absolute, out _) || !Uri.TryCreate(payments.CancelUrl, UriKind.Absolute, out _))
                throw new InvalidOperationException("'Payments:ReturnUrl' and 'Payments:CancelUrl' must be absolute URLs when PayOS is enabled.");
        }
        services.AddSingleton(payments);
        services.AddSingleton(payOs);
        services.AddHttpClient<SmartSolar.Modules.Payments.IPaymentGateway, SmartSolar.Infrastructure.ExternalProviders.PayOS.PayOsGateway>(client =>
        {
            client.BaseAddress = new Uri(payOs.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(payOs.TimeoutSeconds, 3, 60));
        }).RemoveAllLoggers();
        services.AddScoped<SmartSolar.Modules.Payments.IPaymentUnitOfWork, PaymentUnitOfWork>();
        services.AddScoped<SmartSolar.Modules.Payments.PaymentService>();
        services.AddSingleton(ConfigurationBinding.Bind<SmartSolar.Modules.Installations.InstallationOptions>(configuration, SmartSolar.Modules.Installations.InstallationOptions.SectionName));
        services.AddScoped<SmartSolar.Modules.Installations.IInstallationUnitOfWork, InstallationUnitOfWork>();
        services.AddScoped<SmartSolar.Modules.Installations.InstallationSchedulePlanner>();
        services.AddScoped<SmartSolar.Modules.Installations.InstallationHandlers>();
        // Technician-agreed installation dates; confirmed after payment (follow-up of PaymentService + sweep worker).
        services.AddScoped<SmartSolar.Modules.Installations.InstallationScheduleHandlers>();
        services.AddScoped<SmartSolar.Modules.Installations.IContractPaidFollowUp>(sp => sp.GetRequiredService<SmartSolar.Modules.Installations.InstallationScheduleHandlers>());
        services.AddScoped<SmartSolar.Modules.Installations.InstallationEvidenceHandlers>();
        services.AddScoped<SmartSolar.Modules.Installations.EnergyMonitoringHandlers>();

        if (configuration.GetValue("Payments:ReconciliationWorkerEnabled", true))
            services.AddHostedService<Background.PaymentReconciliationWorker>();
        if (configuration.GetValue("Installation:ScheduleWorkerEnabled", true))
            services.AddHostedService<Background.InstallationScheduleWorker>();

        return services;
    }
}
