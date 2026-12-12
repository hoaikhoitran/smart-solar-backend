using Microsoft.EntityFrameworkCore;
using SmartSolar.Modules.Catalog.Entities;
using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.PreSurvey.Entities;
using SmartSolar.Modules.Scheduling.Entities;
using SmartSolar.Modules.SolarSimulation.Entities;

namespace SmartSolar.Infrastructure.Persistence;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<UserAccount> UserAccounts => Set<UserAccount>();

    public DbSet<Role> Roles => Set<Role>();

    public DbSet<Permission> Permissions => Set<Permission>();

    public DbSet<UserRole> UserRoles => Set<UserRole>();

    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();

    public DbSet<AuthActionToken> AuthActionTokens => Set<AuthActionToken>();

    public DbSet<SmartSolar.Modules.Identity.PasswordRecovery.PasswordResetDispatch> PasswordResetDispatches => Set<SmartSolar.Modules.Identity.PasswordRecovery.PasswordResetDispatch>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<PropertySite> PropertySites => Set<PropertySite>();

    public DbSet<PreSurvey> PreSurveys => Set<PreSurvey>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<ProductImage> ProductImages => Set<ProductImage>();

    public DbSet<SurveyRequest> SurveyRequests
    => Set<SurveyRequest>();

    public DbSet<SelectedSimulation> SelectedSimulations => Set<SelectedSimulation>();

    public DbSet<TechnicianProfile> TechnicianProfiles => Set<TechnicianProfile>();

    public DbSet<TechnicianUnavailablePeriod> TechnicianUnavailablePeriods => Set<TechnicianUnavailablePeriod>();

    public DbSet<TechnicianAppointment> TechnicianAppointments => Set<TechnicianAppointment>();

    public DbSet<TechnicianWorkingPeriod> TechnicianWorkingPeriods => Set<TechnicianWorkingPeriod>();

    public DbSet<SmartSolar.Modules.Scheduling.Zones.OperationalZone> OperationalZones => Set<SmartSolar.Modules.Scheduling.Zones.OperationalZone>();

    public DbSet<SmartSolar.Modules.Scheduling.Zones.OperationalZoneCommune> OperationalZoneCommunes => Set<SmartSolar.Modules.Scheduling.Zones.OperationalZoneCommune>();

    public DbSet<SmartSolar.Modules.Scheduling.Zones.TechnicianZoneMembership> TechnicianZoneMemberships => Set<SmartSolar.Modules.Scheduling.Zones.TechnicianZoneMembership>();

    // ---- Official administrative catalog (reference data; written only by the admin-catalog CLI import) ----

    public DbSet<SmartSolar.Modules.AdministrativeUnits.AdministrativeProvince> AdministrativeProvinces => Set<SmartSolar.Modules.AdministrativeUnits.AdministrativeProvince>();

    public DbSet<SmartSolar.Modules.AdministrativeUnits.AdministrativeCommune> AdministrativeCommunes => Set<SmartSolar.Modules.AdministrativeUnits.AdministrativeCommune>();

    public DbSet<SmartSolar.Modules.AdministrativeUnits.AdministrativeLegacyCommuneMap> AdministrativeLegacyCommuneMaps => Set<SmartSolar.Modules.AdministrativeUnits.AdministrativeLegacyCommuneMap>();

    public DbSet<SmartSolar.Modules.AdministrativeUnits.AdministrativeCatalogImport> AdministrativeCatalogImports => Set<SmartSolar.Modules.AdministrativeUnits.AdministrativeCatalogImport>();

    public DbSet<SurveyRequestEvent> SurveyRequestEvents => Set<SurveyRequestEvent>();

    public DbSet<TechnicianAppointmentEvent> TechnicianAppointmentEvents => Set<TechnicianAppointmentEvent>();

    public DbSet<TechnicianScheduleConflict> TechnicianScheduleConflicts => Set<TechnicianScheduleConflict>();

    public DbSet<SchedulingNotification> SchedulingNotifications => Set<SchedulingNotification>();

    public DbSet<UserAccountAuditEntry> UserAccountAuditEntries => Set<UserAccountAuditEntry>();

    // ---- Installation Flow / knowledge base (tables pending a manual, approved migration) ----

    public DbSet<SmartSolar.Modules.Files.StoredFile> StoredFiles => Set<SmartSolar.Modules.Files.StoredFile>();

    public DbSet<SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyReport> OnSiteSurveyReports => Set<SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyReport>();

    public DbSet<SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyObstacle> OnSiteSurveyObstacles => Set<SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyObstacle>();

    public DbSet<SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyAttachment> OnSiteSurveyAttachments => Set<SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyAttachment>();

    public DbSet<SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyAmendment> OnSiteSurveyAmendments => Set<SmartSolar.Modules.OnSiteSurveys.OnSiteSurveyAmendment>();

    public DbSet<SmartSolar.Modules.Quotations.Quotation> Quotations => Set<SmartSolar.Modules.Quotations.Quotation>();

    public DbSet<SmartSolar.Modules.Quotations.QuotationLine> QuotationLines => Set<SmartSolar.Modules.Quotations.QuotationLine>();

    public DbSet<SmartSolar.Modules.Quotations.QuotationEvent> QuotationEvents => Set<SmartSolar.Modules.Quotations.QuotationEvent>();

    public DbSet<SmartSolar.Modules.Quotations.QuotationServicePackage> QuotationServicePackages => Set<SmartSolar.Modules.Quotations.QuotationServicePackage>();

    public DbSet<SmartSolar.Modules.CustomerContracts.CustomerContract> CustomerContracts => Set<SmartSolar.Modules.CustomerContracts.CustomerContract>();

    public DbSet<SmartSolar.Modules.CustomerContracts.ContractSignatureSubmission> ContractSignatureSubmissions => Set<SmartSolar.Modules.CustomerContracts.ContractSignatureSubmission>();

    public DbSet<SmartSolar.Modules.CustomerContracts.ContractEvent> ContractEvents => Set<SmartSolar.Modules.CustomerContracts.ContractEvent>();

    public DbSet<SmartSolar.Modules.CustomerContracts.ContractInstallment> ContractInstallments => Set<SmartSolar.Modules.CustomerContracts.ContractInstallment>();

    public DbSet<SmartSolar.Modules.CustomerContracts.ContractSignatureSet> ContractSignatureSets => Set<SmartSolar.Modules.CustomerContracts.ContractSignatureSet>();

    public DbSet<SmartSolar.Modules.CustomerContracts.ContractSignedPage> ContractSignedPages => Set<SmartSolar.Modules.CustomerContracts.ContractSignedPage>();

    public DbSet<SmartSolar.Modules.CustomerContracts.ContractCollectionCase> ContractCollectionCases => Set<SmartSolar.Modules.CustomerContracts.ContractCollectionCase>();

    public DbSet<SmartSolar.Modules.CustomerContracts.ContractCollectionActivity> ContractCollectionActivities => Set<SmartSolar.Modules.CustomerContracts.ContractCollectionActivity>();

    public DbSet<SmartSolar.Modules.CustomerContracts.ContractAccessAudit> ContractAccessAudits => Set<SmartSolar.Modules.CustomerContracts.ContractAccessAudit>();

    public DbSet<SmartSolar.Modules.CustomerContracts.ContractServicePackage> ContractServicePackages => Set<SmartSolar.Modules.CustomerContracts.ContractServicePackage>();

    public DbSet<SmartSolar.Modules.Payments.PaymentAttempt> PaymentAttempts => Set<SmartSolar.Modules.Payments.PaymentAttempt>();

    public DbSet<SmartSolar.Modules.Payments.PaymentAttemptItem> PaymentAttemptItems => Set<SmartSolar.Modules.Payments.PaymentAttemptItem>();

    public DbSet<SmartSolar.Modules.Payments.PaymentWebhookEvent> PaymentWebhookEvents => Set<SmartSolar.Modules.Payments.PaymentWebhookEvent>();

    public DbSet<SmartSolar.Modules.Payments.PaymentEvent> PaymentEvents => Set<SmartSolar.Modules.Payments.PaymentEvent>();
    public DbSet<SmartSolar.Modules.Payments.CashReceiptSubmission> CashReceiptSubmissions => Set<SmartSolar.Modules.Payments.CashReceiptSubmission>();

    public DbSet<SmartSolar.Modules.Installations.InstallationProject> InstallationProjects => Set<SmartSolar.Modules.Installations.InstallationProject>();
    public DbSet<SmartSolar.Modules.Installations.InstallationScheduleProposal> InstallationScheduleProposals => Set<SmartSolar.Modules.Installations.InstallationScheduleProposal>();
    public DbSet<SmartSolar.Modules.Installations.InstallationSlotOffer> InstallationSlotOffers => Set<SmartSolar.Modules.Installations.InstallationSlotOffer>();

    public DbSet<SmartSolar.Modules.Installations.InstallationAssignment> InstallationAssignments => Set<SmartSolar.Modules.Installations.InstallationAssignment>();

    public DbSet<SmartSolar.Modules.Installations.InstallationEvidence> InstallationEvidence => Set<SmartSolar.Modules.Installations.InstallationEvidence>();

    public DbSet<SmartSolar.Modules.Installations.InstallationAcceptance> InstallationAcceptances => Set<SmartSolar.Modules.Installations.InstallationAcceptance>();

    public DbSet<SmartSolar.Modules.Installations.InstalledAsset> InstalledAssets => Set<SmartSolar.Modules.Installations.InstalledAsset>();
    public DbSet<SmartSolar.Modules.Installations.InstallationMaterialUsage> InstallationMaterialUsages => Set<SmartSolar.Modules.Installations.InstallationMaterialUsage>();
    public DbSet<SmartSolar.Modules.Installations.InstallationRequestKey> InstallationRequestKeys => Set<SmartSolar.Modules.Installations.InstallationRequestKey>();

    public DbSet<SmartSolar.Modules.Installations.InstallationChecklistItem> InstallationChecklistItems => Set<SmartSolar.Modules.Installations.InstallationChecklistItem>();

    public DbSet<SmartSolar.Modules.Installations.InstallationEvent> InstallationEvents => Set<SmartSolar.Modules.Installations.InstallationEvent>();
    public DbSet<SmartSolar.Modules.Installations.EquipmentSubstitution> EquipmentSubstitutions => Set<SmartSolar.Modules.Installations.EquipmentSubstitution>();
    public DbSet<SmartSolar.Modules.Installations.EquipmentSubstitutionItem> EquipmentSubstitutionItems => Set<SmartSolar.Modules.Installations.EquipmentSubstitutionItem>();

    public DbSet<SmartSolar.Modules.KnowledgeBase.KnowledgeDocument> KnowledgeDocuments => Set<SmartSolar.Modules.KnowledgeBase.KnowledgeDocument>();
    public DbSet<SmartSolar.Modules.KnowledgeBase.KnowledgeDocumentAudienceChange> KnowledgeDocumentAudienceChanges => Set<SmartSolar.Modules.KnowledgeBase.KnowledgeDocumentAudienceChange>();
    public DbSet<SmartSolar.Modules.KnowledgeBase.KnowledgePublicationApproval> KnowledgePublicationApprovals => Set<SmartSolar.Modules.KnowledgeBase.KnowledgePublicationApproval>();

    public DbSet<SmartSolar.Modules.KnowledgeBase.KnowledgeDocumentVersion> KnowledgeDocumentVersions => Set<SmartSolar.Modules.KnowledgeBase.KnowledgeDocumentVersion>();

    public DbSet<SmartSolar.Modules.KnowledgeBase.KnowledgeIngestionJob> KnowledgeIngestionJobs => Set<SmartSolar.Modules.KnowledgeBase.KnowledgeIngestionJob>();

    public DbSet<SmartSolar.Modules.KnowledgeBase.ChatSession> ChatSessions => Set<SmartSolar.Modules.KnowledgeBase.ChatSession>();

    public DbSet<SmartSolar.Modules.KnowledgeBase.ChatMessage> ChatMessages => Set<SmartSolar.Modules.KnowledgeBase.ChatMessage>();

    public DbSet<SmartSolar.Modules.KnowledgeBase.ChatCitation> ChatCitations => Set<SmartSolar.Modules.KnowledgeBase.ChatCitation>();

    public DbSet<SmartSolar.Modules.KnowledgeBase.RagUsageDaily> RagUsageDaily => Set<SmartSolar.Modules.KnowledgeBase.RagUsageDaily>();

    public DbSet<SmartSolar.Modules.KnowledgeBase.RagUsageReservation> RagUsageReservations => Set<SmartSolar.Modules.KnowledgeBase.RagUsageReservation>();
    public DbSet<SmartSolar.Modules.KnowledgeBase.AiUsageLedgerEntry> AiUsageLedger => Set<SmartSolar.Modules.KnowledgeBase.AiUsageLedgerEntry>();
    public DbSet<SmartSolar.Modules.KnowledgeBase.AiBudgetPeriod> AiBudgetPeriods => Set<SmartSolar.Modules.KnowledgeBase.AiBudgetPeriod>();

    // Flow 3 — After-Sales Services
    public DbSet<SmartSolar.Modules.AfterSales.WarrantyOption> WarrantyOptions => Set<SmartSolar.Modules.AfterSales.WarrantyOption>();

    public DbSet<SmartSolar.Modules.AfterSales.ServicePackage> ServicePackages => Set<SmartSolar.Modules.AfterSales.ServicePackage>();

    public DbSet<SmartSolar.Modules.AfterSales.ServiceSubscription> ServiceSubscriptions => Set<SmartSolar.Modules.AfterSales.ServiceSubscription>();

    public DbSet<SmartSolar.Modules.AfterSales.ServiceCoverageAllocation> ServiceCoverageAllocations => Set<SmartSolar.Modules.AfterSales.ServiceCoverageAllocation>();

    public DbSet<SmartSolar.Modules.AfterSales.MaintenanceEntitlement> MaintenanceEntitlements => Set<SmartSolar.Modules.AfterSales.MaintenanceEntitlement>();

    public DbSet<SmartSolar.Modules.AfterSales.ServiceRequest> ServiceRequests => Set<SmartSolar.Modules.AfterSales.ServiceRequest>();

    public DbSet<SmartSolar.Modules.AfterSales.ServiceItem> ServiceItems => Set<SmartSolar.Modules.AfterSales.ServiceItem>();
    public DbSet<SmartSolar.Modules.AfterSales.ServiceItemFactConfirmation> ServiceItemFactConfirmations => Set<SmartSolar.Modules.AfterSales.ServiceItemFactConfirmation>();

    // Business V3 structured warranty
    public DbSet<SmartSolar.Modules.Warranty.DiagnosticFault> DiagnosticFaults => Set<SmartSolar.Modules.Warranty.DiagnosticFault>();
    public DbSet<SmartSolar.Modules.Warranty.WarrantyPolicy> WarrantyPolicies => Set<SmartSolar.Modules.Warranty.WarrantyPolicy>();
    public DbSet<SmartSolar.Modules.Warranty.WarrantyPolicyFault> WarrantyPolicyFaults => Set<SmartSolar.Modules.Warranty.WarrantyPolicyFault>();
    public DbSet<SmartSolar.Modules.Warranty.ContractWarrantyItem> ContractWarrantyItems => Set<SmartSolar.Modules.Warranty.ContractWarrantyItem>();
    public DbSet<SmartSolar.Modules.CustomerContracts.ContractInAppSignature> ContractInAppSignatures => Set<SmartSolar.Modules.CustomerContracts.ContractInAppSignature>();
    public DbSet<SmartSolar.Modules.CustomerContracts.ContractSignatory> ContractSignatories => Set<SmartSolar.Modules.CustomerContracts.ContractSignatory>();
    public DbSet<SmartSolar.Modules.CustomerContracts.ContractFinalDocument> ContractFinalDocuments => Set<SmartSolar.Modules.CustomerContracts.ContractFinalDocument>();
    public DbSet<SmartSolar.Modules.CustomerContracts.ContractSigningSnapshot> ContractSigningSnapshots => Set<SmartSolar.Modules.CustomerContracts.ContractSigningSnapshot>();

    public DbSet<SmartSolar.Modules.AfterSales.ServiceVisit> ServiceVisits => Set<SmartSolar.Modules.AfterSales.ServiceVisit>();

    public DbSet<SmartSolar.Modules.AfterSales.ServiceEvidence> ServiceEvidence => Set<SmartSolar.Modules.AfterSales.ServiceEvidence>();

    public DbSet<SmartSolar.Modules.AfterSales.EquipmentPickupReceipt> EquipmentPickupReceipts => Set<SmartSolar.Modules.AfterSales.EquipmentPickupReceipt>();

    public DbSet<SmartSolar.Modules.AfterSales.EquipmentPickupItem> EquipmentPickupItems => Set<SmartSolar.Modules.AfterSales.EquipmentPickupItem>();

    public DbSet<SmartSolar.Modules.AfterSales.ServiceQuotation> ServiceQuotations => Set<SmartSolar.Modules.AfterSales.ServiceQuotation>();

    public DbSet<SmartSolar.Modules.AfterSales.DisasterClaim> DisasterClaims => Set<SmartSolar.Modules.AfterSales.DisasterClaim>();

    public DbSet<SmartSolar.Modules.AfterSales.SalesTask> SalesTasks => Set<SmartSolar.Modules.AfterSales.SalesTask>();

    /// <summary>HISTORY ONLY (2026-12-12): refund_record rows written before SmartSolar stopped supporting refunds; no code writes them.</summary>
    public DbSet<SmartSolar.Modules.AfterSales.RefundRecord> RefundRecords => Set<SmartSolar.Modules.AfterSales.RefundRecord>();

    /// <summary>Money received but not applied (record only, no refund workflow).</summary>
    public DbSet<SmartSolar.Modules.Payments.UnappliedPayment> UnappliedPayments => Set<SmartSolar.Modules.Payments.UnappliedPayment>();

    public DbSet<SmartSolar.Modules.AfterSales.AfterSalesEvent> AfterSalesEvents => Set<SmartSolar.Modules.AfterSales.AfterSalesEvent>();

    public DbSet<SmartSolar.Modules.AfterSales.AfterSalesNotification> AfterSalesNotifications => Set<SmartSolar.Modules.AfterSales.AfterSalesNotification>();

    // IoT energy monitoring (device registry, bindings to installation projects, telemetry)
    public DbSet<SmartSolar.Modules.IotMonitoring.IotDevice> IotDevices => Set<SmartSolar.Modules.IotMonitoring.IotDevice>();

    public DbSet<SmartSolar.Modules.IotMonitoring.IotDeviceBinding> IotDeviceBindings => Set<SmartSolar.Modules.IotMonitoring.IotDeviceBinding>();

    public DbSet<SmartSolar.Modules.IotMonitoring.IotTelemetryReading> IotTelemetryReadings => Set<SmartSolar.Modules.IotMonitoring.IotTelemetryReading>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(AppDbContext).Assembly);

        // Redundant single-column FKs keep their EF relationship but have no PostgreSQL constraint (ForeignKeyNormalizationCatalog).
        modelBuilder.ApplyDatabaseConstraintPolicy();
    }

    /// <summary>
    /// PostgreSQL only: the migrations SQL generator that honours <see cref="ForeignKeyNormalizationCatalog.NoDatabaseConstraint"/>. Set here rather
    /// than in DependencyInjection so that every Npgsql context (DI, CLI, tests, design time) gets it; the replacement is part of the options, so EF
    /// keeps one cached internal service provider per configuration. SQLite contexts keep EF's generator and every FK.
    /// </summary>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
#pragma warning disable EF1001 // NpgsqlOptionsExtension identifies the provider; no public equivalent before the context is built.
        if (optionsBuilder.Options.FindExtension<Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal.NpgsqlOptionsExtension>() is not null)
#pragma warning restore EF1001
            optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Migrations.IMigrationsSqlGenerator, SmartSolarNpgsqlMigrationsSqlGenerator>();
    }
}
