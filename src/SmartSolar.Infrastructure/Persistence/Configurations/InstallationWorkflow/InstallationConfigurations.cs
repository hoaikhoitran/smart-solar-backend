using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartSolar.Modules.Catalog.Entities;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.Installations;
using SmartSolar.Modules.PreSurvey.Entities;
using SmartSolar.Modules.Scheduling.Entities;
using SmartSolar.Modules.Scheduling.Zones;

namespace SmartSolar.Infrastructure.Persistence.Configurations.InstallationWorkflow;

public sealed class InstallationProjectConfiguration : IEntityTypeConfiguration<InstallationProject>
{
    private static string In(params string[] statuses) => $"status IN ({string.Join(", ", statuses.Select(s => $"'{s}'"))})";

    public void Configure(EntityTypeBuilder<InstallationProject> builder)
    {
        builder.ToTable("installation_project", t =>
        {
            t.HasCheckConstraint("ck_installation_project_status", In(InstallationStatuses.All.ToArray()));
            t.HasCheckConstraint("ck_installation_project_readiness_status",
                $"readiness_status IS NULL OR readiness_status IN ({string.Join(", ", ReadinessStatuses.All.Select(s => $"'{s}'"))})");
            t.HasCheckConstraint("ck_installation_project_readiness_decision",
                $"readiness_status IS NULL OR readiness_status = '{ReadinessStatuses.Pending}' OR (readiness_decided_by_user_id IS NOT NULL AND readiness_decided_at IS NOT NULL)");
            t.HasCheckConstraint("ck_installation_project_readiness_rejection",
                $"readiness_status IS NULL OR readiness_status <> '{ReadinessStatuses.Rejected}' OR readiness_reason IS NOT NULL");
            t.HasCheckConstraint("ck_installation_project_safety_check",
                $"safety_check_status IS NULL OR (safety_check_status IN ({string.Join(", ", SiteSafetyCheckStatuses.All.Select(s => $"'{s}'"))}) "
                + "AND safety_checked_at IS NOT NULL AND safety_checked_by_user_id IS NOT NULL AND safety_check_assignment_id IS NOT NULL "
                + $"AND (safety_check_status <> '{SiteSafetyCheckStatuses.IssueReported}' OR safety_check_note IS NOT NULL))");
            t.HasCheckConstraint("ck_installation_project_dates", "planned_end_date IS NULL OR planned_start_date IS NULL OR planned_end_date >= planned_start_date");
            t.HasCheckConstraint("ck_installation_project_completed", $"status <> '{InstallationStatuses.Completed}' OR (completed_at IS NOT NULL AND handover_at IS NOT NULL)");
            t.HasCheckConstraint("ck_installation_project_schedule",
                "(scheduled_starts_at IS NULL) = (scheduled_ends_at IS NULL) AND (scheduled_ends_at IS NULL OR scheduled_ends_at > scheduled_starts_at)");
            t.HasCheckConstraint("ck_installation_project_unassigned",
                $"status <> '{InstallationStatuses.PendingAssignment}' OR (responsible_technician_user_id IS NULL AND technician_accepted_at IS NULL)");
            t.HasCheckConstraint("ck_installation_project_assigned",
                $"NOT {In(InstallationStatuses.PendingTechnicianAcceptance, InstallationStatuses.Scheduled, InstallationStatuses.PendingCustomerAcceptance)} "
                + "OR (responsible_technician_user_id IS NOT NULL AND scheduled_starts_at IS NOT NULL)");
            t.HasCheckConstraint("ck_installation_project_accepted",
                $"NOT {In(InstallationStatuses.Scheduled, InstallationStatuses.PendingCustomerAcceptance)} OR technician_accepted_at IS NOT NULL");
            t.HasCheckConstraint("ck_installation_project_started",
                $"NOT {In(InstallationStatuses.InProgress, InstallationStatuses.PendingCustomerAcceptance, InstallationStatuses.ReworkRequired, InstallationStatuses.Completed)} "
                + "OR started_at IS NOT NULL");
            t.HasCheckConstraint("ck_installation_project_cancelled",
                $"(status = '{InstallationStatuses.Cancelled}') = (cancelled_at IS NOT NULL) AND (status <> '{InstallationStatuses.Cancelled}' OR cancellation_reason IS NOT NULL)");
            t.HasCheckConstraint("ck_installation_project_round", "acceptance_round >= 0");
        });
        builder.HasKey(x => x.Id);
        builder.Ignore(x => x.CurrentRound);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired();
        builder.Property(x => x.SurveyRequestId).HasColumnName("survey_request_id").IsRequired();
        builder.Property(x => x.CustomerUserId).HasColumnName("customer_user_id").IsRequired();
        builder.Property(x => x.PropertySiteId).HasColumnName("property_site_id").IsRequired();
        builder.Property(x => x.ManagerUserId).HasColumnName("manager_user_id").IsRequired(false);
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(40).IsRequired();
        // service_area_id stays in the database (nullable, unused) until the cleanup draft; the zone replaces it.
        builder.Property(x => x.OperationalZoneId).HasColumnName("operational_zone_id");
        builder.Property(x => x.ResponsibleTechnicianUserId).HasColumnName("responsible_technician_user_id");
        builder.Property(x => x.TechnicianAcceptedAt).HasColumnName("technician_accepted_at");
        builder.Property(x => x.ScheduledStartsAt).HasColumnName("scheduled_starts_at");
        builder.Property(x => x.ScheduledEndsAt).HasColumnName("scheduled_ends_at");
        builder.Property(x => x.PlannedStartDate).HasColumnName("planned_start_date");
        builder.Property(x => x.PlannedEndDate).HasColumnName("planned_end_date");
        builder.Property(x => x.StartedAt).HasColumnName("started_at");
        builder.Property(x => x.AcceptanceRequestedAt).HasColumnName("acceptance_requested_at");
        builder.Property(x => x.CompletedAt).HasColumnName("completed_at");
        builder.Property(x => x.HandoverAt).HasColumnName("handover_at");
        builder.Property(x => x.AcceptanceRound).HasColumnName("acceptance_round").IsRequired();
        builder.Property(x => x.CancelledAt).HasColumnName("cancelled_at");
        builder.Property(x => x.CancellationReason).HasColumnName("cancellation_reason").HasMaxLength(500);
        builder.Property(x => x.ReadinessStatus).HasColumnName("readiness_status").HasMaxLength(20);
        builder.Property(x => x.ReadinessRound).HasColumnName("readiness_round").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.ReadinessDecidedByUserId).HasColumnName("readiness_decided_by_user_id");
        builder.Property(x => x.ReadinessDecidedAt).HasColumnName("readiness_decided_at");
        builder.Property(x => x.ReadinessReason).HasColumnName("readiness_reason").HasMaxLength(1000);
        builder.Property(x => x.SafetyCheckStatus).HasColumnName("safety_check_status").HasMaxLength(20);
        builder.Property(x => x.SafetyCheckedAt).HasColumnName("safety_checked_at");
        builder.Property(x => x.SafetyCheckedByUserId).HasColumnName("safety_checked_by_user_id");
        builder.Property(x => x.SafetyCheckAssignmentId).HasColumnName("safety_check_assignment_id");
        builder.Property(x => x.SafetyCheckNote).HasColumnName("safety_check_note").HasMaxLength(1000);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        builder.HasIndex(x => x.ContractId).IsUnique().HasDatabaseName("ux_installation_project_contract");
        builder.HasIndex(x => new { x.CustomerUserId, x.Status }).HasDatabaseName("ix_installation_project_customer_status");
        builder.HasIndex(x => x.ResponsibleTechnicianUserId).HasDatabaseName("ix_installation_project_responsible_technician");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SurveyRequest>().WithMany().HasForeignKey(x => x.SurveyRequestId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PropertySite>().WithMany().HasForeignKey(x => x.PropertySiteId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ManagerUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.SafetyCheckedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_project_safety_checked_by");
        builder.HasOne<InstallationAssignment>().WithMany().HasForeignKey(x => x.SafetyCheckAssignmentId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_project_safety_check_assignment");
        builder.HasOne<OperationalZone>().WithMany().HasForeignKey(x => x.OperationalZoneId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_project_operational_zone");
        builder.HasOne<TechnicianProfile>().WithMany().HasForeignKey(x => x.ResponsibleTechnicianUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_project_responsible_technician");
    }
}

public sealed class InstallationAssignmentConfiguration : IEntityTypeConfiguration<InstallationAssignment>
{
    public void Configure(EntityTypeBuilder<InstallationAssignment> builder)
    {
        // ex_installation_assignment_no_overlap (EXCLUDE USING gist on technician + tstzrange WHERE status IN ('PENDING','ACCEPTED'), PostgreSQL)
        // is created by manual migration SQL.
        builder.ToTable("installation_assignment", t =>
        {
            t.HasCheckConstraint("ck_installation_assignment_range", "ends_at > starts_at");
            t.HasCheckConstraint("ck_installation_assignment_status", $"status IN ({string.Join(", ", AssignmentStatuses.All.Select(s => $"'{s}'"))})");
            t.HasCheckConstraint("ck_installation_assignment_responded",
                $"status NOT IN ('{AssignmentStatuses.Accepted}', '{AssignmentStatuses.Declined}') OR responded_at IS NOT NULL");
            t.HasCheckConstraint("ck_installation_assignment_declined", $"status <> '{AssignmentStatuses.Declined}' OR response_reason IS NOT NULL");
            t.HasCheckConstraint("ck_installation_assignment_closed",
                $"(status IN ('{AssignmentStatuses.Pending}', '{AssignmentStatuses.Accepted}')) = (closed_at IS NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.TechnicianUserId).HasColumnName("technician_user_id").IsRequired();
        builder.Property(x => x.StartsAt).HasColumnName("starts_at").IsRequired();
        builder.Property(x => x.EndsAt).HasColumnName("ends_at").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.AssignedByUserId).HasColumnName("assigned_by_user_id").IsRequired();
        builder.Property(x => x.AssignedAt).HasColumnName("assigned_at").IsRequired();
        builder.Property(x => x.AssignmentReason).HasColumnName("assignment_reason").HasMaxLength(500);
        builder.Property(x => x.RespondedAt).HasColumnName("responded_at");
        builder.Property(x => x.ResponseReason).HasColumnName("response_reason").HasMaxLength(500);
        builder.Property(x => x.ClosedAt).HasColumnName("closed_at");
        builder.Property(x => x.WorkReportedAt).HasColumnName("work_reported_at");
        // Flow 3: an after-sales visit's technician interval lives here too (same overlap exclusion and locks).
        builder.Property(x => x.ServiceVisitId).HasColumnName("service_visit_id");
        // One current (PENDING or ACCEPTED) installation assignment per project — after-sales visits are counted separately.
        builder.HasIndex(x => x.ProjectId).IsUnique()
            .HasFilter($"status IN ('{AssignmentStatuses.Pending}', '{AssignmentStatuses.Accepted}') AND service_visit_id IS NULL")
            .HasDatabaseName("ux_installation_assignment_current");
        // One current assignment per after-sales visit.
        builder.HasIndex(x => x.ServiceVisitId).IsUnique()
            .HasFilter($"status IN ('{AssignmentStatuses.Pending}', '{AssignmentStatuses.Accepted}') AND service_visit_id IS NOT NULL")
            .HasDatabaseName("ux_installation_assignment_current_visit");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceVisit>().WithMany().HasForeignKey(x => x.ServiceVisitId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_assignment_service_visit");
        builder.HasIndex(x => new { x.TechnicianUserId, x.StartsAt }).HasDatabaseName("ix_installation_assignment_technician_starts_at");
        builder.HasIndex(x => new { x.ProjectId, x.AssignedAt }).HasDatabaseName("ix_installation_assignment_project_assigned_at");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_assignment_project");
        builder.HasOne<TechnicianProfile>().WithMany().HasForeignKey(x => x.TechnicianUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_assignment_technician_profile");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.AssignedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_assignment_assigned_by");
    }
}

public sealed class InstallationEvidenceConfiguration : IEntityTypeConfiguration<InstallationEvidence>
{
    public void Configure(EntityTypeBuilder<InstallationEvidence> builder)
    {
        builder.ToTable("installation_evidence", t => t.HasCheckConstraint("ck_installation_evidence_round", "round >= 1"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.Round).HasColumnName("round").IsRequired();
        builder.Property(x => x.FileId).HasColumnName("file_id").IsRequired();
        builder.Property(x => x.Caption).HasColumnName("caption").HasMaxLength(300);
        builder.Property(x => x.AddedByUserId).HasColumnName("added_by_user_id").IsRequired();
        builder.Property(x => x.AddedAt).HasColumnName("added_at").IsRequired();
        builder.HasIndex(x => x.FileId).IsUnique().HasDatabaseName("ux_installation_evidence_file");
        builder.HasIndex(x => new { x.ProjectId, x.Round }).HasDatabaseName("ix_installation_evidence_project_round");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_evidence_project");
        builder.HasOne<StoredFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_evidence_file_reference");
        builder.HasOne<SmartSolar.Modules.Scheduling.Entities.TechnicianProfile>().WithMany().HasForeignKey(x => x.AddedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_evidence_added_by");
    }
}

public sealed class InstallationAcceptanceConfiguration : IEntityTypeConfiguration<InstallationAcceptance>
{
    public void Configure(EntityTypeBuilder<InstallationAcceptance> builder)
    {
        builder.ToTable("installation_acceptance", t =>
        {
            t.HasCheckConstraint("ck_installation_acceptance_decision",
                $"decision IN ('{AcceptanceDecisions.Pending}', '{AcceptanceDecisions.Accepted}', '{AcceptanceDecisions.ReworkRequested}')");
            t.HasCheckConstraint("ck_installation_acceptance_decided", $"(decision = '{AcceptanceDecisions.Pending}') = (decided_at IS NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.Round).HasColumnName("round").IsRequired();
        builder.Property(x => x.RequestedByUserId).HasColumnName("requested_by_user_id").IsRequired();
        builder.Property(x => x.RequestedAt).HasColumnName("requested_at").IsRequired();
        builder.Property(x => x.CompletionReport).HasColumnName("completion_report").HasMaxLength(8000).IsRequired();
        builder.Property(x => x.Decision).HasColumnName("decision").HasMaxLength(30).IsRequired();
        builder.Property(x => x.DecidedByUserId).HasColumnName("decided_by_user_id");
        builder.Property(x => x.DecidedAt).HasColumnName("decided_at");
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(2000);
        builder.Property(x => x.DecidedByRole).HasColumnName("decided_by_role").HasMaxLength(20);
        builder.Property(x => x.EvidenceFileIds).HasColumnName("evidence_file_ids").HasColumnType("jsonb");
        builder.HasIndex(x => new { x.ProjectId, x.Round }).IsUnique().HasDatabaseName("ux_installation_acceptance_project_round");
        builder.HasIndex(x => new { x.ProjectId, x.Decision }).IsUnique().HasFilter($"decision = '{AcceptanceDecisions.Pending}'").HasDatabaseName("ux_installation_acceptance_one_pending");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SmartSolar.Modules.Scheduling.Entities.TechnicianProfile>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_installation_acceptance_user_account_requested_by_user_id");   // technician actor: technician_profile(user_id), name kept
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.DecidedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class InstalledAssetConfiguration : IEntityTypeConfiguration<InstalledAsset>
{
    public void Configure(EntityTypeBuilder<InstalledAsset> builder)
    {
        builder.ToTable("installed_asset", t =>
        {
            t.HasCheckConstraint("ck_installed_asset_type", $"asset_type IN ({string.Join(", ", AssetTypes.All.Select(s => $"'{s}'"))})");
            t.HasCheckConstraint("ck_installed_asset_warranty", "warranty_months IS NULL OR warranty_months BETWEEN 0 AND 600");
            t.HasCheckConstraint("ck_installed_asset_replacement_funding", "replacement_funding IS NULL OR replacement_funding IN ('WARRANTY', 'PURCHASED')");
            t.HasCheckConstraint("ck_installed_asset_status", $"status IN ({string.Join(", ", InstalledAssetStatuses.All.Select(s => $"'{s}'"))})");
            // A duration always states its source (existing durations are backfilled as LEGACY_UNVERIFIED by the migration).
            t.HasCheckConstraint("ck_installed_asset_warranty_source",
                $"(warranty_months IS NULL) = (warranty_source IS NULL) AND (warranty_source IS NULL OR warranty_source IN ({string.Join(", ", EquipmentWarrantySources.All.Select(s => $"'{s}'"))}))");
            t.HasCheckConstraint("ck_installed_asset_warranty_period",
                "warranty_ends_at IS NULL OR (warranty_starts_at IS NOT NULL AND warranty_months IS NOT NULL AND warranty_ends_at > warranty_starts_at)");
            // A serialised device is exactly one unit; a lot (no serial) counts at least one unit and names its catalog product.
            t.HasCheckConstraint("ck_installed_asset_quantity", $"quantity BETWEEN 1 AND {InstallationLimits.MaxLotQuantity} AND (serial_number IS NULL OR quantity = 1)");
            t.HasCheckConstraint("ck_installed_asset_lot_product", "serial_number IS NOT NULL OR product_id IS NOT NULL");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.AssetType).HasColumnName("asset_type").HasMaxLength(20).IsRequired();
        builder.Property(x => x.ProductId).HasColumnName("product_id");
        builder.Property(x => x.Manufacturer).HasColumnName("manufacturer").HasMaxLength(100).IsRequired();
        builder.Property(x => x.Model).HasColumnName("model").HasMaxLength(100).IsRequired();
        builder.Property(x => x.SerialNumber).HasColumnName("serial_number").HasMaxLength(100);
        // Existing rows (all serialised) become single units through the column default.
        builder.Property(x => x.Quantity).HasColumnName("quantity").HasDefaultValue(1).IsRequired();
        builder.Property(x => x.PositionCode).HasColumnName("position_code").HasMaxLength(50);
        builder.Property(x => x.WarrantyMonths).HasColumnName("warranty_months");
        builder.Property(x => x.RegisteredByUserId).HasColumnName("registered_by_user_id").IsRequired();
        builder.Property(x => x.RegisteredAt).HasColumnName("registered_at").IsRequired();
        // Existing rows become ACTIVE through the column default.
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue(InstalledAssetStatuses.Active).IsRequired();
        builder.Property(x => x.ReplacesAssetId).HasColumnName("replaces_asset_id");
        builder.Property(x => x.ServiceRequestId).HasColumnName("service_request_id");
        builder.Property(x => x.Specifications).HasColumnName("specifications").HasMaxLength(500);
        builder.Property(x => x.WarrantySource).HasColumnName("warranty_source").HasMaxLength(30);
        builder.Property(x => x.WarrantyStartsAt).HasColumnName("warranty_starts_at");
        builder.Property(x => x.WarrantyEndsAt).HasColumnName("warranty_ends_at");
        builder.Property(x => x.ContractWarrantyItemId).HasColumnName("contract_warranty_item_id");
        builder.Property(x => x.ReplacementFunding).HasColumnName("replacement_funding").HasMaxLength(20);
        builder.Property(x => x.NonOperationalSince).HasColumnName("non_operational_since");
        builder.Property(x => x.NonOperationalReason).HasColumnName("non_operational_reason").HasMaxLength(1000);
        builder.HasOne<SmartSolar.Modules.Warranty.ContractWarrantyItem>().WithMany().HasForeignKey(x => x.ContractWarrantyItemId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installed_asset_contract_warranty_item");
        builder.HasIndex(x => x.ContractWarrantyItemId).HasDatabaseName("ix_installed_asset_contract_warranty_item");
        // A serial number is unique for its manufacturer across all assets, replaced ones included (history is kept). Lots have no serial:
        // NULLs are distinct in a unique index (PostgreSQL and SQLite), so any number of lots per manufacturer is allowed.
        builder.HasIndex(x => new { x.Manufacturer, x.SerialNumber }).IsUnique().HasDatabaseName("ux_installed_asset_manufacturer_serial");
        builder.HasOne<InstalledAsset>().WithMany().HasForeignKey(x => x.ReplacesAssetId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installed_asset_replaces");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceRequest>().WithMany().HasForeignKey(x => x.ServiceRequestId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installed_asset_service_request");
        builder.HasIndex(x => x.ProjectId).HasDatabaseName("ix_installed_asset_project");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SmartSolar.Modules.Scheduling.Entities.TechnicianProfile>().WithMany().HasForeignKey(x => x.RegisteredByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_installed_asset_user_account_registered_by_user_id");   // technician actor: technician_profile(user_id), name kept
    }
}

/// <summary>Actual material consumption: one row per project and product; quantity numeric(12,3) ≥ 0 (same precision as quotation quantities).</summary>
public sealed class InstallationMaterialUsageConfiguration : IEntityTypeConfiguration<InstallationMaterialUsage>
{
    public void Configure(EntityTypeBuilder<InstallationMaterialUsage> builder)
    {
        builder.ToTable("installation_material_usage", t =>
            t.HasCheckConstraint("ck_installation_material_usage_quantity", $"quantity >= 0 AND quantity <= {InstallationLimits.MaxMaterialQuantity:0}"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.ProductId).HasColumnName("product_id").IsRequired();
        builder.Property(x => x.Contracted).HasColumnName("contracted").IsRequired();
        builder.Property(x => x.Unit).HasColumnName("unit").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Quantity).HasColumnName("quantity").HasPrecision(12, 3).IsRequired();
        builder.Property(x => x.RecordedByUserId).HasColumnName("recorded_by_user_id").IsRequired();
        builder.Property(x => x.RecordedAt).HasColumnName("recorded_at").IsRequired();
        builder.Property(x => x.UpdatedByUserId).HasColumnName("updated_by_user_id").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        // No duplicate or ambiguous record: one actual quantity per product and project.
        builder.HasIndex(x => new { x.ProjectId, x.ProductId }).IsUnique().HasDatabaseName("ux_installation_material_usage_project_product");
        builder.HasIndex(x => x.ProductId).HasDatabaseName("ix_installation_material_usage_product");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_material_usage_project");
        builder.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_material_usage_product");
        builder.HasOne<SmartSolar.Modules.Scheduling.Entities.TechnicianProfile>().WithMany().HasForeignKey(x => x.RecordedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_material_usage_recorded_by");
        builder.HasOne<SmartSolar.Modules.Scheduling.Entities.TechnicianProfile>().WithMany().HasForeignKey(x => x.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_material_usage_updated_by");
    }
}

/// <summary>Idempotency keys of technician installation requests: unique per actor, project, operation and key.</summary>
public sealed class InstallationRequestKeyConfiguration : IEntityTypeConfiguration<InstallationRequestKey>
{
    public void Configure(EntityTypeBuilder<InstallationRequestKey> builder)
    {
        builder.ToTable("installation_request_key", t =>
            t.HasCheckConstraint("ck_installation_request_key_operation", $"operation IN ({string.Join(", ", InstallationRequestOperations.All.Select(s => $"'{s}'"))})"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.ActorUserId).HasColumnName("actor_user_id").IsRequired();
        builder.Property(x => x.Operation).HasColumnName("operation").HasMaxLength(40).IsRequired();
        builder.Property(x => x.Key).HasColumnName("request_key").HasMaxLength(InstallationLimits.MaxIdempotencyKeyLength).IsRequired();
        builder.Property(x => x.RequestHash).HasColumnName("request_hash").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ResultRevision).HasColumnName("result_revision").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.HasIndex(x => new { x.ActorUserId, x.ProjectId, x.Operation, x.Key }).IsUnique().HasDatabaseName("ux_installation_request_key_scope");
        builder.HasIndex(x => x.ProjectId).HasDatabaseName("ix_installation_request_key_project");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_request_key_project");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_request_key_actor");
    }
}

public sealed class InstallationChecklistItemConfiguration : IEntityTypeConfiguration<InstallationChecklistItem>
{
    public void Configure(EntityTypeBuilder<InstallationChecklistItem> builder)
    {
        builder.ToTable("installation_checklist_item", t =>
        {
            t.HasCheckConstraint("ck_installation_checklist_item_status",
                $"status IN ('{ChecklistStatuses.Pending}', '{ChecklistStatuses.Satisfied}', '{ChecklistStatuses.NotApplicable}')");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.Code).HasColumnName("code").HasMaxLength(50).IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        builder.Property(x => x.IsRequired).HasColumnName("is_required").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.EvidenceFileId).HasColumnName("evidence_file_id");
        builder.Property(x => x.Note).HasColumnName("note").HasMaxLength(1000);
        builder.Property(x => x.VerifiedByUserId).HasColumnName("verified_by_user_id");
        builder.Property(x => x.VerifiedAt).HasColumnName("verified_at");
        builder.HasIndex(x => new { x.ProjectId, x.Code }).IsUnique().HasDatabaseName("ux_installation_checklist_item_project_code");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StoredFile>().WithMany().HasForeignKey(x => x.EvidenceFileId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.VerifiedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class InstallationEventConfiguration : IEntityTypeConfiguration<InstallationEvent>
{
    public void Configure(EntityTypeBuilder<InstallationEvent> builder)
    {
        builder.ToTable("installation_event");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(40).IsRequired();
        builder.Property(x => x.ActorUserId).HasColumnName("actor_user_id").IsRequired();
        builder.Property(x => x.FromStatus).HasColumnName("from_status").HasMaxLength(40);
        builder.Property(x => x.ToStatus).HasColumnName("to_status").HasMaxLength(40);
        builder.Property(x => x.Detail).HasColumnName("detail").HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.HasIndex(x => new { x.ProjectId, x.CreatedAt }).HasDatabaseName("ix_installation_event_project_created_at");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ActorUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EquipmentSubstitutionConfiguration : IEntityTypeConfiguration<EquipmentSubstitution>
{
    public void Configure(EntityTypeBuilder<EquipmentSubstitution> builder)
    {
        builder.ToTable("installation_equipment_substitution", t =>
        {
            t.HasCheckConstraint("ck_installation_equipment_substitution_status",
                $"status IN ({string.Join(", ", EquipmentSubstitutionStatuses.All.Select(s => $"'{s}'"))})");
            t.HasCheckConstraint("ck_installation_equipment_substitution_approved",
                $"status <> '{EquipmentSubstitutionStatuses.Approved}' OR customer_approved_at IS NOT NULL");
            t.HasCheckConstraint("ck_installation_equipment_substitution_declined",
                $"status <> '{EquipmentSubstitutionStatuses.CustomerDeclined}' OR customer_declined_at IS NOT NULL");
            t.HasCheckConstraint("ck_installation_equipment_substitution_customer",
                "(customer_approved_at IS NULL OR customer_declined_at IS NULL) AND ((customer_approved_at IS NULL AND customer_declined_at IS NULL) = (customer_user_id IS NULL))");
            t.HasCheckConstraint("ck_installation_equipment_substitution_superseded",
                $"(status = '{EquipmentSubstitutionStatuses.Superseded}') = (superseded_at IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired();
        builder.Property(x => x.QuotationId).HasColumnName("quotation_id").IsRequired();
        builder.Property(x => x.Fingerprint).HasColumnName("fingerprint").HasMaxLength(64).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(30).IsRequired();
        builder.Property(x => x.ManagerUserId).HasColumnName("manager_user_id").IsRequired();
        builder.Property(x => x.ManagerReason).HasColumnName("manager_reason").HasMaxLength(400).IsRequired();
        builder.Property(x => x.ManagerApprovedAt).HasColumnName("manager_approved_at").IsRequired();
        builder.Property(x => x.CustomerUserId).HasColumnName("customer_user_id");
        builder.Property(x => x.CustomerApprovedAt).HasColumnName("customer_approved_at");
        builder.Property(x => x.CustomerDeclinedAt).HasColumnName("customer_declined_at");
        builder.Property(x => x.CustomerDeclineReason).HasColumnName("customer_decline_reason").HasMaxLength(2000);
        builder.Property(x => x.SupersededAt).HasColumnName("superseded_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        // At most one active (pending or approved) substitution per project: duplicate or concurrent approvals cannot both commit.
        builder.HasIndex(x => x.ProjectId).IsUnique()
            .HasFilter($"status IN ('{EquipmentSubstitutionStatuses.CustomerApprovalPending}', '{EquipmentSubstitutionStatuses.Approved}', '{EquipmentSubstitutionStatuses.InternallyApproved}')")
            .HasDatabaseName("ux_installation_equipment_substitution_active");
        builder.HasIndex(x => new { x.ProjectId, x.CreatedAt }).HasDatabaseName("ix_installation_equipment_substitution_project_created_at");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SmartSolar.Modules.CustomerContracts.CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_equipment_substitution_contract");
        builder.HasOne<SmartSolar.Modules.Quotations.Quotation>().WithMany().HasForeignKey(x => x.QuotationId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_equipment_substitution_quotation");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ManagerUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_equipment_substitution_manager");
        builder.HasOne<global::Customer>().WithMany().HasForeignKey(x => x.CustomerUserId).HasPrincipalKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_equipment_substitution_customer");
    }
}

public sealed class EquipmentSubstitutionItemConfiguration : IEntityTypeConfiguration<EquipmentSubstitutionItem>
{
    public void Configure(EntityTypeBuilder<EquipmentSubstitutionItem> builder)
    {
        builder.ToTable("installation_equipment_substitution_item", t =>
            t.HasCheckConstraint("ck_installation_equipment_substitution_item_quantities",
                "contracted_quantity >= 0 AND installed_quantity >= 0 AND contracted_quantity <> installed_quantity"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.SubstitutionId).HasColumnName("substitution_id").IsRequired();
        builder.Property(x => x.ProductId).HasColumnName("product_id");
        builder.Property(x => x.ProductType).HasColumnName("product_type").HasMaxLength(40).IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(255);
        builder.Property(x => x.ContractedQuantity).HasColumnName("contracted_quantity").HasPrecision(18, 3).IsRequired();
        builder.Property(x => x.InstalledQuantity).HasColumnName("installed_quantity").IsRequired();
        builder.HasIndex(x => x.SubstitutionId).HasDatabaseName("ix_installation_equipment_substitution_item_substitution");
        builder.HasOne<EquipmentSubstitution>().WithMany().HasForeignKey(x => x.SubstitutionId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_equipment_substitution_item_substitution");
        builder.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_equipment_substitution_item_product");
    }
}


/// <summary>Technician-agreed installation schedules (one live row per contract; history kept).</summary>
public sealed class InstallationScheduleProposalConfiguration : IEntityTypeConfiguration<InstallationScheduleProposal>
{
    public void Configure(EntityTypeBuilder<InstallationScheduleProposal> builder)
    {
        static string In(IEnumerable<string> values) => "(" + string.Join(", ", values.Select(v => $"'{v}'")) + ")";
        builder.ToTable("installation_schedule_proposal", t =>
        {
            t.HasCheckConstraint("ck_installation_schedule_proposal_status", $"status IN {In(InstallationScheduleStatuses.All)}");
            t.HasCheckConstraint("ck_installation_schedule_proposal_interval", "ends_at > starts_at");
            t.HasCheckConstraint("ck_installation_schedule_proposal_confirmed",
                $"status <> '{InstallationScheduleStatuses.Confirmed}' OR (project_id IS NOT NULL AND confirmed_at IS NOT NULL)");
            t.HasCheckConstraint("ck_installation_schedule_proposal_reschedule",
                $"status <> '{InstallationScheduleStatuses.RescheduleRequired}' OR (reschedule_reason_code IS NOT NULL AND reschedule_required_at IS NOT NULL)");
            t.HasCheckConstraint("ck_installation_schedule_proposal_reschedule_reason",
                $"reschedule_reason_code IS NULL OR reschedule_reason_code IN {In(InstallationScheduleRescheduleReasons.All)}");
            t.HasCheckConstraint("ck_installation_schedule_proposal_cancelled",
                $"(status = '{InstallationScheduleStatuses.Cancelled}') = (cancelled_at IS NOT NULL) AND (status <> '{InstallationScheduleStatuses.Cancelled}' OR cancellation_reason IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired();
        builder.Property(x => x.SurveyRequestId).HasColumnName("survey_request_id").IsRequired();
        builder.Property(x => x.CustomerUserId).HasColumnName("customer_user_id").IsRequired();
        builder.Property(x => x.PropertySiteId).HasColumnName("property_site_id").IsRequired();
        builder.Property(x => x.TechnicianUserId).HasColumnName("technician_user_id").IsRequired();
        builder.Property(x => x.StartsAt).HasColumnName("starts_at").IsRequired();
        builder.Property(x => x.EndsAt).HasColumnName("ends_at").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(30).IsRequired();
        builder.Property(x => x.CustomerAgreementNote).HasColumnName("customer_agreement_note").HasMaxLength(500).IsRequired();
        builder.Property(x => x.ChangeReason).HasColumnName("change_reason").HasMaxLength(500);
        builder.Property(x => x.ReplacesProposalId).HasColumnName("replaces_proposal_id");
        builder.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id");
        builder.Property(x => x.ConfirmedAt).HasColumnName("confirmed_at");
        builder.Property(x => x.RescheduleReasonCode).HasColumnName("reschedule_reason_code").HasMaxLength(40);
        builder.Property(x => x.RescheduleDetail).HasColumnName("reschedule_detail").HasMaxLength(500);
        builder.Property(x => x.RescheduleRequiredAt).HasColumnName("reschedule_required_at");
        builder.Property(x => x.CustomerChangeRequestedAt).HasColumnName("customer_change_requested_at");
        builder.Property(x => x.CustomerChangeRequestNote).HasColumnName("customer_change_request_note").HasMaxLength(500);
        builder.Property(x => x.CancelledAt).HasColumnName("cancelled_at");
        builder.Property(x => x.CancelledByUserId).HasColumnName("cancelled_by_user_id");
        builder.Property(x => x.CancellationReason).HasColumnName("cancellation_reason").HasMaxLength(500);
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        builder.HasIndex(x => x.ContractId).IsUnique().HasDatabaseName("ux_installation_schedule_proposal_one_live")
            .HasFilter($"status IN {In(InstallationScheduleStatuses.Live)}");
        builder.HasIndex(x => new { x.TechnicianUserId, x.Status }).HasDatabaseName("ix_installation_schedule_proposal_technician_status");
        builder.HasIndex(x => new { x.CustomerUserId, x.Status }).HasDatabaseName("ix_installation_schedule_proposal_customer_status");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_schedule_proposal_contract");
        builder.HasOne<SurveyRequest>().WithMany().HasForeignKey(x => x.SurveyRequestId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_schedule_proposal_survey_request");
        builder.HasOne<PropertySite>().WithMany().HasForeignKey(x => x.PropertySiteId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_schedule_proposal_property_site");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_schedule_proposal_customer");
        builder.HasOne<TechnicianProfile>().WithMany().HasForeignKey(x => x.TechnicianUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_schedule_proposal_technician");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_schedule_proposal_created_by");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CancelledByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_schedule_proposal_cancelled_by");
        builder.HasOne<InstallationProject>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_schedule_proposal_project");
        builder.HasOne<InstallationScheduleProposal>().WithMany().HasForeignKey(x => x.ReplacesProposalId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_schedule_proposal_replaces");
    }
}

/// <summary>Installation intervals offered by the responsible technician for the customer to choose (history kept; no capacity held).</summary>
public sealed class InstallationSlotOfferConfiguration : IEntityTypeConfiguration<InstallationSlotOffer>
{
    public void Configure(EntityTypeBuilder<InstallationSlotOffer> builder)
    {
        static string In(IEnumerable<string> values) => "(" + string.Join(", ", values.Select(v => $"'{v}'")) + ")";
        builder.ToTable("installation_slot_offer", t =>
        {
            t.HasCheckConstraint("ck_installation_slot_offer_status", $"status IN {In(InstallationSlotOfferStatuses.All)}");
            t.HasCheckConstraint("ck_installation_slot_offer_interval", "ends_at > starts_at");
            t.HasCheckConstraint("ck_installation_slot_offer_selected",
                $"(status = '{InstallationSlotOfferStatuses.Selected}') = (selected_at IS NOT NULL AND selected_schedule_id IS NOT NULL)");
            t.HasCheckConstraint("ck_installation_slot_offer_withdrawn",
                $"(status = '{InstallationSlotOfferStatuses.Withdrawn}') = (withdrawn_at IS NOT NULL AND withdrawn_reason IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired();
        builder.Property(x => x.TechnicianUserId).HasColumnName("technician_user_id").IsRequired();
        builder.Property(x => x.StartsAt).HasColumnName("starts_at").IsRequired();
        builder.Property(x => x.EndsAt).HasColumnName("ends_at").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Note).HasColumnName("note").HasMaxLength(500);
        builder.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(x => x.SelectedAt).HasColumnName("selected_at");
        builder.Property(x => x.SelectedScheduleId).HasColumnName("selected_schedule_id");
        builder.Property(x => x.WithdrawnAt).HasColumnName("withdrawn_at");
        builder.Property(x => x.WithdrawnReason).HasColumnName("withdrawn_reason").HasMaxLength(500);
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        builder.HasIndex(x => new { x.ContractId, x.Status }).HasDatabaseName("ix_installation_slot_offer_contract_status");
        builder.HasIndex(x => new { x.TechnicianUserId, x.Status }).HasDatabaseName("ix_installation_slot_offer_technician_status");
        // The same interval is offered at most once at a time for a contract.
        builder.HasIndex(x => new { x.ContractId, x.StartsAt, x.EndsAt }).IsUnique().HasDatabaseName("ux_installation_slot_offer_open_interval")
            .HasFilter($"status = '{InstallationSlotOfferStatuses.Open}'");
        builder.HasIndex(x => x.SelectedScheduleId).IsUnique().HasDatabaseName("ux_installation_slot_offer_selected_schedule")
            .HasFilter("selected_schedule_id IS NOT NULL");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_slot_offer_contract");
        builder.HasOne<TechnicianProfile>().WithMany().HasForeignKey(x => x.TechnicianUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_slot_offer_technician");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_slot_offer_created_by");
        builder.HasOne<InstallationScheduleProposal>().WithMany().HasForeignKey(x => x.SelectedScheduleId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_installation_slot_offer_selected_schedule");
    }
}
