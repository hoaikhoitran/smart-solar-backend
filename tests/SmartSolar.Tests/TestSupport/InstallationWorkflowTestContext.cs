using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SmartSolar.Infrastructure.Persistence;
using SmartSolar.Infrastructure.Persistence.InstallationWorkflow;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.OnSiteSurveys;
using SmartSolar.Modules.Scheduling.PreSurveyAppointments;
using static SmartSolar.Tests.TestSupport.SchedulingTestContext;

namespace SmartSolar.Tests.TestSupport;

/// <summary>A survey request that went through all of Flow 1 (booked, accepted by a technician of the area, claimed by Sales).</summary>
public sealed record ConfirmedSurvey(SeededSurveyRequest Request, UserAccount Technician, UserAccount Sales, Guid AppointmentId);

/// <summary>
/// Installation Flow handlers over the SQLite test database (EnsureCreated, so the Installation Flow tables exist without a
/// migration), with the same fixed clock and synthetic geography as the scheduling tests. Files are
/// "uploaded" into a synthetic object store and verified through the real <see cref="FileService"/>.
/// </summary>
public sealed class InstallationWorkflowTestContext : IAsyncDisposable
{
    public const string Bucket = "smartsolar-test";

    private InstallationWorkflowTestContext(SchedulingTestContext scheduling)
    {
        Scheduling = scheduling;
        // As in production with Installation Flow enabled: every scheduling handler sees installation assignments as busy.
        Scheduling.IncludeInstallationAssignments = true;
    }

    public static InstallationWorkflowTestContext Create() => new(SchedulingTestContext.Create());

    /// <summary>Over an existing context, e.g. a disposable PostgreSQL database with the Installation Flow tables.</summary>
    public static InstallationWorkflowTestContext CreateOn(AppDbContext db) => new(SchedulingTestContext.CreateOn(db));

    public SchedulingTestContext Scheduling { get; }
    public AppDbContext Db => Scheduling.Db;
    public FixedTimeProvider Clock => Scheduling.Clock;
    public FakeStorageObjectVerifier Storage { get; } = new();
    public StorageOptions StorageOptions { get; } = new() { DefaultBucket = Bucket };

    public FileService Files(AppDbContext? db = null) => new(new FileStore(db ?? Db), Storage, StorageOptions, Clock, NullLogger<FileService>.Instance);
    public OnSiteSurveyHandlers OnSite() => new(new OnSiteSurveyUnitOfWork(Db), Files(), Scheduling.OnSiteOptions, Scheduling.Policies, Clock);
    public SmartSolar.Modules.Quotations.QuotationOptions QuotationOptions { get; } = new();
    /// <summary>
    /// Quotation handlers WITHOUT the 30/70 agreement contract: an AGREED quotation gets no contract (the 2026-11-18 behaviour), i.e. the agreed
    /// quotations production still holds from before the 30/70 release (paid 100% through the retired quotation payment). New-flow tests use
    /// <see cref="QuotationsWithPaymentPlan"/> (production wiring).
    /// </summary>
    public SmartSolar.Modules.Quotations.QuotationHandlers Quotations(AppDbContext? db = null) => new(new QuotationUnitOfWork(db ?? Db), Files(db), QuotationOptions, Clock);

    /// <summary>Production quotation wiring (2026-11-19): AGREED creates the 30/70 contract and its installments in the same transaction.</summary>
    public SmartSolar.Modules.Quotations.QuotationHandlers QuotationsWithPaymentPlan(AppDbContext? db = null)
        => new(new QuotationUnitOfWork(db ?? Db), Files(db), QuotationOptions, Clock, Ledger(db));

    public SmartSolar.Modules.CustomerContracts.PaymentPlanOptions PaymentPlanOptions { get; } = new();

    /// <summary>30/70 ledger (agreement contract, installment settlement, balance opening, overdue sweep) over <paramref name="db"/>.</summary>
    public SmartSolar.Modules.CustomerContracts.PaymentPlanLedger Ledger(AppDbContext? db = null)
        => new(new ContractUnitOfWork(db ?? Db), PaymentPlanOptions, Clock, null, PanelCoverage(db));

    /// <summary>Production wiring of the bundled per-panel package provisioning (after-sales module) over the same database context.</summary>
    public SmartSolar.Modules.AfterSales.PanelCoverageService PanelCoverage(AppDbContext? db = null)
    {
        var data = new SmartSolar.Infrastructure.Persistence.AfterSales.AfterSalesUnitOfWork(db ?? Db);
        return new(data, new SmartSolar.Modules.AfterSales.SubscriptionTerms(data, Scheduling.Policies, Scheduling.Calendar), Clock);
    }

    public SmartSolar.Modules.CustomerContracts.InstallmentPaymentHandlers InstallmentPayments(AppDbContext? db = null)
        => new(new ContractUnitOfWork(db ?? Db), PaymentsWithCash(db), PaymentOptions, Clock);

    /// <summary>Paper signature with the production follow-up (finalizing confirms the technician-agreed schedule).</summary>
    public SmartSolar.Modules.CustomerContracts.PaperSignatureHandlers PaperSignatures(AppDbContext? db = null)
        => new(new ContractUnitOfWork(db ?? Db), Files(db), PaymentPlanOptions, Clock, Schedules(db));

    public SmartSolar.Modules.CustomerContracts.ContractDirectoryHandlers Directory(AppDbContext? db = null) => new(new ContractUnitOfWork(db ?? Db), Clock);
    public SmartSolar.Modules.CustomerContracts.CollectionHandlers Collections(AppDbContext? db = null) => new(new ContractUnitOfWork(db ?? Db), Files(db), Clock);
    public SmartSolar.Modules.CustomerContracts.FinanceOverview Finance(AppDbContext? db = null)
        => new(new FinanceOverviewQueries(db ?? Db), Scheduling.Calendar, Clock);

    /// <summary>
    /// LEGACY (retired 2026-11-17): completing the survey no longer generates a quotation in production. Tests that cover the retired automatic
    /// quotation code (still present for legacy data, unreachable from the API) get the old behaviour through this explicit shim.
    /// </summary>
    public LegacyAutomaticQuotationSurvey OnSiteWithAutomaticQuotation(AppDbContext? db = null)
        => new(new OnSiteSurveyHandlers(new OnSiteSurveyUnitOfWork(db ?? Db), Files(db), Scheduling.OnSiteOptions, Scheduling.Policies, Clock, Quotations(db)), Quotations(db));

    /// <summary>SmartSolar's configured legal identity (part of the signed content; signing is refused while it is blank).</summary>
    public SmartSolar.Modules.CustomerContracts.ContractDocumentOptions ContractDocuments { get; } = new()
    {
        Company = new SmartSolar.Modules.CustomerContracts.CompanyIdentity { LegalName = "Công ty SmartSolar (test fixture)", Address = "1 Test Street, District 1", TaxCode = "0000000000" },
    };

    /// <summary>Contract preparation (technician finalize / supplement, Manager queue) — production wiring.</summary>
    public SmartSolar.Modules.CustomerContracts.ContractTechnicalReviewHandlers ContractReviews(AppDbContext? db = null)
        => new(new ContractUnitOfWork(db ?? Db), new SmartSolar.Infrastructure.Persistence.Warranty.WarrantyUnitOfWork(db ?? Db), Scheduling.Calendar, Clock);

    /// <summary>In-app signing (customer signature, Manager countersignature / rejection) with the production installation follow-up; no PDF renderer.</summary>
    public SmartSolar.Modules.CustomerContracts.ContractSigningHandlers ContractSigning(AppDbContext? db = null)
        => new(new ContractUnitOfWork(db ?? Db), new SmartSolar.Infrastructure.Persistence.Warranty.WarrantyUnitOfWork(db ?? Db), Files(db), ContractReviews(db),
            Scheduling.Calendar, Clock, Schedules(db), null, ContractDocuments);

    /// <summary>The production wiring of payments, including cash evidence verification and the installation-quotation settlement.</summary>
    public SmartSolar.Modules.Payments.PaymentService PaymentsWithCash(AppDbContext? db = null) => new(new PaymentUnitOfWork(db ?? Db), PayOs.Gateway(), PaymentOptions, Clock,
        NullLogger<SmartSolar.Modules.Payments.PaymentService>.Instance, settlement: Settlement(db), orderCodes: OrderCodes, files: Files(db));

    public SmartSolar.Modules.CustomerContracts.ContractHandlers Contracts(AppDbContext? db = null) => new(new ContractUnitOfWork(db ?? Db), Files(db), Clock);

    /// <summary>Production contract wiring: a prepaid contract whose signature is approved becomes PAID and its schedule is confirmed at once.</summary>
    public SmartSolar.Modules.CustomerContracts.ContractHandlers ContractsWithFollowUp(AppDbContext? db = null)
        => new(new ContractUnitOfWork(db ?? Db), Files(db), Clock, Schedules(db));

    /// <summary>Production settlement of verified payments: an installation-quotation line creates the contract (no after-sales lines here).</summary>
    public SmartSolar.Modules.CustomerContracts.InstallationQuotationPaymentSettlement Settlement(AppDbContext? db = null) => new(Contracts(db), null, Ledger(db));

    /// <summary>Technician-led on-site payment of an agreed installation quotation (production wiring).</summary>
    public SmartSolar.Modules.Quotations.OnSiteQuotationPaymentHandlers OnSitePayments(AppDbContext? db = null)
        => new(new QuotationUnitOfWork(db ?? Db), PaymentsWithCash(db), PaymentOptions, Clock);
    public FakePayOsServer PayOs { get; } = new();
    public SmartSolar.Modules.Payments.PaymentOptions PaymentOptions { get; } = new() { ReturnUrl = "https://app.test/payment/return", CancelUrl = "https://app.test/payment/cancel" };
    /// <summary>Replaces the random order-code source of every PaymentService built here (forces collisions in tests).</summary>
    public Func<DateTimeOffset, long>? OrderCodes { get; set; }

    public SmartSolar.Modules.Payments.PaymentService Payments(AppDbContext? db = null) => new(new PaymentUnitOfWork(db ?? Db), PayOs.Gateway(), PaymentOptions, Clock,
        NullLogger<SmartSolar.Modules.Payments.PaymentService>.Instance, orderCodes: OrderCodes);

    /// <summary>Bootstrap defaults of installation.* (shared with the scheduling context's settings provider).</summary>
    public SmartSolar.Modules.Installations.InstallationOptions InstallationOptions => Scheduling.InstallationOptions;

    /// <summary>Scheduling unit of work with current installation assignments in every day state (Installation Flow enabled).</summary>
    public SchedulingUnitOfWork SchedulingWithInstallations(AppDbContext? db = null) => new(db ?? Db, includeInstallationAssignments: true, Clock);

    public SmartSolar.Modules.Installations.InstallationHandlers Installations(AppDbContext? db = null)
    {
        var scheduling = SchedulingWithInstallations(db);
        var planner = new SmartSolar.Modules.Installations.InstallationSchedulePlanner(Scheduling.Eligibility(scheduling), Scheduling.Calendar, InstallationOptions,
            Scheduling.Assignments(scheduling));
        // Production wiring: the customer's acceptance opens the 30/70 balance (nothing for legacy contracts). The warranty unit of work (actor role
        // checks — Admin dispatch, Manager readiness — and the Business V3 link of each registered device to its contract warranty line) is wired only
        // with InstallationsAsInProduction: the shared fixtures still dispatch as the Manager (KNOWN DIVERGENCE, see the property).
        return new(new InstallationUnitOfWork(db ?? Db), scheduling, planner, Files(db), Scheduling.Calendar, InstallationOptions, Clock, Ledger(db),
            InstallationsAsInProduction ? new SmartSolar.Infrastructure.Persistence.Warranty.WarrantyUnitOfWork(db ?? Db) : null);
    }

    /// <summary>
    /// Builds <see cref="Installations"/> exactly as the API's DI does (with the warranty unit of work). Off by default: the shared SQLite fixtures
    /// (InstallationTests.ScheduledAsync, AfterSalesTestContext.HandOverAsync, …) create and assign projects as the Manager, which production refuses
    /// since Business V3 (Admin dispatch); 268 tests depend on them (measured 2026-12-12). The role rules are covered over HTTP with the real wiring.
    /// </summary>
    public bool InstallationsAsInProduction { get; set; }

    /// <summary>Technician-agreed installation schedules (production wiring: confirmation through <see cref="Installations"/>).</summary>
    public SmartSolar.Modules.Installations.InstallationScheduleHandlers Schedules(AppDbContext? db = null)
    {
        var scheduling = SchedulingWithInstallations(db);
        var planner = new SmartSolar.Modules.Installations.InstallationSchedulePlanner(Scheduling.Eligibility(scheduling), Scheduling.Calendar, InstallationOptions,
            Scheduling.Assignments(scheduling));
        return new(new InstallationUnitOfWork(db ?? Db), scheduling, planner, Installations(db), Scheduling.Calendar, Clock,
            NullLogger<SmartSolar.Modules.Installations.InstallationScheduleHandlers>.Instance);
    }

    /// <summary>Production payment wiring: cash evidence verification and the post-PAID schedule confirmation.</summary>
    public SmartSolar.Modules.Payments.PaymentService PaymentsWithSchedule(AppDbContext? db = null) => new(new PaymentUnitOfWork(db ?? Db), PayOs.Gateway(), PaymentOptions,
        Clock, NullLogger<SmartSolar.Modules.Payments.PaymentService>.Instance, settlement: Settlement(db), orderCodes: OrderCodes, files: Files(db), paidFollowUp: Schedules(db));

    /// <summary>Option B: direct survey booking (same booking rules as a pre-survey request).</summary>
    public SmartSolar.Modules.Scheduling.PreSurveyAppointments.DirectSurveyBookingHandler DirectBooking()
        => new(Scheduling.UnitOfWork, Scheduling.Book(), Clock);

    /// <summary>Survey self-acceptance over <paramref name="db"/> that sees installation assignments.</summary>
    public SmartSolar.Modules.Scheduling.PreSurveyAppointments.TechnicianJobHandlers JobsWithInstallations(AppDbContext? db = null)
    {
        var u = SchedulingWithInstallations(db);
        return new(u, Scheduling.Assignments(u), Scheduling.Eligibility(u), Scheduling.Calendar, Clock);
    }

    /// <summary>Survey bookings that see installation assignments (as production does once Installation Flow is enabled).</summary>
    public SmartSolar.Modules.Scheduling.PreSurveyAppointments.BookSurveyAppointmentHandler BookWithInstallations()
    {
        var u = SchedulingWithInstallations();
        return new(u, Scheduling.Reservations(u), Scheduling.Eligibility(u), Scheduling.Coverage(u), Scheduling.Calendar, Clock);
    }

    /// <summary>Flow 1 plus a completed on-site survey: ready for a quotation.</summary>
    public async Task<ConfirmedSurvey> QuotableSurveyAsync(string customer = "Customer")
    {
        var survey = await ConfirmedSurveyAsync(customer);
        await SmartSolar.Tests.Unit.InstallationWorkflow.OnSiteSurveyTests.CompleteAsync(this, survey);
        return survey;
    }

    public async Task<SmartSolar.Modules.Catalog.Entities.Product> ProductAsync(string sku, decimal price)
    {
        var product = PreSurveyTestContext.NewPanelProduct(sku);
        product.UnitPrice = price;
        Db.Products.Add(product);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
        return product;
    }

    /// <summary>
    /// Flow 1 end to end: a technician of Binh Tan self-accepts a 10:00 booking on <see cref="Day"/>, then Sales
    /// claims the request (ownership after scheduling).
    /// </summary>
    public async Task<ConfirmedSurvey> ConfirmedSurveyAsync(string customer = "Customer")
    {
        var technician = await Scheduling.SeedTechnicianAsync($"Tech for {customer}", BinhTan);
        var request = await Scheduling.SeedSurveyRequestAsync(BinhTan, customer);
        var booked = await Scheduling.Book().HandleAsync(new BookSurveyAppointmentCommand(request.Customer.Id, request.Request.Id, At(10), null), CancellationToken.None);
        Assert.True(booked.Succeeded, booked.Message);
        var accepted = await Scheduling.AcceptAsync(technician.Id, booked.Value!.AppointmentId);
        Assert.True(accepted.Succeeded, accepted.Message);
        var sales = await Scheduling.ClaimAsync(request);
        return new ConfirmedSurvey(request, technician, sales, booked.Value.AppointmentId);
    }

    /// <summary>
    /// The Admin setup every new contract needs: an active default INSTALLATION warranty option (120 months), unless a test already
    /// configured its own options.
    /// </summary>
    public async Task EnsureInstallationWarrantyOptionAsync()
    {
        if (await Db.WarrantyOptions.AnyAsync(o => o.Kind == SmartSolar.Modules.AfterSales.WarrantyOptionKinds.Installation && o.IsActive)) return;
        Db.WarrantyOptions.Add(new SmartSolar.Modules.AfterSales.WarrantyOption
        {
            Id = Guid.NewGuid(), Kind = SmartSolar.Modules.AfterSales.WarrantyOptionKinds.Installation, Months = 120, IsActive = true, IsDefault = true,
            CreatedAt = Clock.GetUtcNow(), UpdatedAt = Clock.GetUtcNow(),
        });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
    }

    /// <summary>Registers a file while storage is unreachable, so it stays PENDING_VERIFICATION.</summary>
    public async Task<Guid> UnverifiedFileAsync(Guid uploader, string purpose)
    {
        var policy = FilePolicies.ByPurpose[purpose];
        var key = $"{policy.KeyPrefix}{uploader}/{Guid.NewGuid():N}.jpg";
        Storage.Put(Bucket, key, FakeStorageObjectVerifier.JpegBytes);
        Storage.Unavailable = true;
        try
        {
            await Files().RegisterAsync(new RegisterFileCommand(uploader, purpose, null, key, "file.jpg", FilePolicies.Jpeg, FakeStorageObjectVerifier.JpegBytes.Length, null),
                CancellationToken.None);
        }
        finally
        {
            Storage.Unavailable = false;
        }
        var file = await Db.StoredFiles.AsNoTracking().SingleAsync(f => f.ObjectKey == key);
        Assert.Equal(FileStatuses.PendingVerification, file.Status);
        return file.Id;
    }

    /// <summary>Puts synthetic bytes into the object store and registers + verifies them for the uploader.</summary>
    public async Task<Guid> VerifiedFileAsync(Guid uploader, string purpose, string extension = "jpg")
    {
        var policy = FilePolicies.ByPurpose[purpose];
        var (bytes, type) = extension switch
        {
            "pdf" => (FakeStorageObjectVerifier.PdfBytes, FilePolicies.Pdf),
            "png" => (FakeStorageObjectVerifier.PngBytes, FilePolicies.Png),
            _ => (FakeStorageObjectVerifier.JpegBytes, FilePolicies.Jpeg),
        };
        var key = $"{policy.KeyPrefix}{uploader}/{Guid.NewGuid():N}.{extension}";
        Storage.Put(Bucket, key, bytes);
        var result = await Files().RegisterAsync(new RegisterFileCommand(uploader, purpose, null, key, $"file.{extension}", type, bytes.Length, null), CancellationToken.None);
        Assert.True(result.Succeeded && result.Value!.Status == FileStatuses.Verified, result.Message ?? result.Value?.RejectionReason);
        return result.Value!.FileId;
    }

    public ValueTask DisposeAsync() => Scheduling.DisposeAsync();
}
