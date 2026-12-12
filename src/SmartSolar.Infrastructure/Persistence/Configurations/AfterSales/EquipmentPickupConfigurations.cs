using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.Installations;

namespace SmartSolar.Infrastructure.Persistence.Configurations.AfterSales;

// Off-site warranty and repair (2026-12-08): pickup receipts and their devices. Every foreign key is RESTRICT (history is never deleted); the
// invariants that matter under concurrency are partial unique indexes (one active off-site repair per device, one approval per replacement serial,
// each evidence photo used once) and check constraints (states and their required facts).

public sealed class EquipmentPickupReceiptConfiguration : IEntityTypeConfiguration<EquipmentPickupReceipt>
{
    public void Configure(EntityTypeBuilder<EquipmentPickupReceipt> builder)
    {
        builder.ToTable("equipment_pickup_receipt", t =>
        {
            t.HasCheckConstraint("ck_equipment_pickup_receipt_status", $"status IN ({AfterSalesSql.In(PickupReceiptStatuses.All)})");
            t.HasCheckConstraint("ck_equipment_pickup_receipt_purpose", $"purpose IN ({AfterSalesSql.In(PickupPurposes.All)})");
            t.HasCheckConstraint("ck_equipment_pickup_receipt_destination", $"destination_type IN ({AfterSalesSql.In(RepairDestinations.All)})");
            t.HasCheckConstraint("ck_equipment_pickup_receipt_acknowledged",
                $"status <> '{PickupReceiptStatuses.Confirmed}' OR customer_acknowledged_at IS NOT NULL");
            t.HasCheckConstraint("ck_equipment_pickup_receipt_cancelled",
                $"(status = '{PickupReceiptStatuses.Cancelled}') = (cancelled_at IS NOT NULL) AND (cancelled_at IS NULL OR customer_acknowledged_at IS NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ReceiptNumber).HasColumnName("receipt_number").HasMaxLength(40).IsRequired();
        builder.Property(x => x.RequestId).HasColumnName("request_id").IsRequired();
        builder.Property(x => x.VisitId).HasColumnName("visit_id").IsRequired();
        builder.Property(x => x.Purpose).HasColumnName("purpose").HasMaxLength(20).IsRequired();
        builder.Property(x => x.DestinationType).HasColumnName("destination_type").HasMaxLength(30).IsRequired();
        builder.Property(x => x.DestinationName).HasColumnName("destination_name").HasMaxLength(200).IsRequired();
        builder.Property(x => x.ManufacturerReference).HasColumnName("manufacturer_reference").HasMaxLength(100);
        builder.Property(x => x.ExpectedReturnAt).HasColumnName("expected_return_at");
        builder.Property(x => x.Notes).HasColumnName("notes").HasMaxLength(1000);
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(30).IsRequired();
        builder.Property(x => x.PickedUpAt).HasColumnName("picked_up_at").IsRequired();
        builder.Property(x => x.TechnicianAcknowledgedAt).HasColumnName("technician_acknowledged_at").IsRequired();
        builder.Property(x => x.CustomerAcknowledgedAt).HasColumnName("customer_acknowledged_at");
        builder.Property(x => x.CustomerAcknowledgementNote).HasColumnName("customer_acknowledgement_note").HasMaxLength(500);
        builder.Property(x => x.CancelledAt).HasColumnName("cancelled_at");
        builder.Property(x => x.CancellationReason).HasColumnName("cancellation_reason").HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        builder.HasIndex(x => x.ReceiptNumber).IsUnique().HasDatabaseName("ux_equipment_pickup_receipt_number");
        builder.HasIndex(x => x.RequestId).HasDatabaseName("ix_equipment_pickup_receipt_request");
        builder.HasOne<ServiceRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_receipt_request");
        builder.HasOne<ServiceVisit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_receipt_visit");
    }
}

public sealed class EquipmentPickupItemConfiguration : IEntityTypeConfiguration<EquipmentPickupItem>
{
    public void Configure(EntityTypeBuilder<EquipmentPickupItem> builder)
    {
        builder.ToTable("equipment_pickup_item", t =>
        {
            t.HasCheckConstraint("ck_equipment_pickup_item_status", $"status IN ({AfterSalesSql.In(PickupItemStatuses.All)})");
            t.HasCheckConstraint("ck_equipment_pickup_item_financial_resolution",
                "financial_resolution_status IS NULL OR financial_resolution_status IN ('UNRESOLVED_PAID_REPAIR', 'REFUND_PENDING', 'REFUNDED', 'NO_REFUND_DUE', 'REQUIRES_FINANCIAL_REVIEW')");
            t.HasCheckConstraint("ck_equipment_pickup_item_replacement_funding",
                $"replacement_funding IS NULL OR replacement_funding IN ({AfterSalesSql.In(ReplacementFundings.All)})");
            // An unrepaired return is authorized only on a failed repair, with its Manager and reason.
            t.HasCheckConstraint("ck_equipment_pickup_item_unrepaired_return",
                $"unrepaired_return_authorized_at IS NULL OR (repair_outcome = '{OffSiteRepairOutcomes.NotRepaired}' AND unrepaired_return_authorized_by_user_id IS NOT NULL "
                + "AND unrepaired_return_reason IS NOT NULL)");
            t.HasCheckConstraint("ck_equipment_pickup_item_outcome", $"repair_outcome IS NULL OR repair_outcome IN ({AfterSalesSql.In(OffSiteRepairOutcomes.All)})");
            t.HasCheckConstraint("ck_equipment_pickup_item_original_serial", "length(trim(original_serial_number)) > 0");
            // A manufacturer replacement is approved as a whole: serial, model, reason, evidence and approving actor together, and it is the outcome.
            t.HasCheckConstraint("ck_equipment_pickup_item_replacement",
                "(replacement_serial_number IS NULL) = (replacement_approved_at IS NULL) AND (replacement_serial_number IS NULL) = (replacement_evidence_id IS NULL) "
                + "AND (replacement_serial_number IS NULL) = (replacement_approved_by_user_id IS NULL) AND (replacement_serial_number IS NULL) = (replacement_reason IS NULL) "
                + "AND (replacement_serial_number IS NULL) = (replacement_manufacturer IS NULL) AND (replacement_serial_number IS NULL) = (replacement_model IS NULL) "
                + $"AND (replacement_serial_number IS NULL) = (repair_outcome IS NULL OR repair_outcome <> '{OffSiteRepairOutcomes.ReplacedByManufacturer}')");
            // A returned device was verified on site: serial typed, two photos, the visit and the technician.
            t.HasCheckConstraint("ck_equipment_pickup_item_returned",
                $"status NOT IN ('{PickupItemStatuses.Returned}', '{PickupItemStatuses.Replaced}') OR (returned_serial_number IS NOT NULL AND return_visit_id IS NOT NULL "
                + "AND return_photo_evidence_id IS NOT NULL AND return_serial_label_evidence_id IS NOT NULL AND returned_by_user_id IS NOT NULL "
                + "AND (reinstalled_at IS NOT NULL OR unrepaired_return_authorized_at IS NOT NULL) AND repair_outcome IS NOT NULL)");
            // An unsuccessful repair is recorded with the evidence and the original device's disposition (no automatic replacement since 2026-12-12).
            t.HasCheckConstraint("ck_equipment_pickup_item_not_repaired",
                $"repair_outcome IS NULL OR repair_outcome <> '{OffSiteRepairOutcomes.NotRepaired}' OR (outcome_evidence_id IS NOT NULL AND original_disposition IS NOT NULL)");
            // A return is booked only once the device is ready to return.
            t.HasCheckConstraint("ck_equipment_pickup_item_return_booking",
                "(return_booked_at IS NULL) = (return_preferred_starts_at IS NULL) AND (return_booked_at IS NULL) = (return_booking_id IS NULL) "
                + "AND (return_booked_at IS NULL OR return_ready_at IS NOT NULL)");
            t.HasCheckConstraint("ck_equipment_pickup_item_replaced",
                $"(status = '{PickupItemStatuses.Replaced}') = (replacement_asset_id IS NOT NULL) "
                + $"AND (status <> '{PickupItemStatuses.Replaced}' OR repair_outcome = '{OffSiteRepairOutcomes.ReplacedByManufacturer}')");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ReceiptId).HasColumnName("receipt_id").IsRequired();
        builder.Property(x => x.AssetId).HasColumnName("asset_id").IsRequired();
        builder.Property(x => x.ServiceItemId).HasColumnName("service_item_id").IsRequired();
        builder.Property(x => x.OriginalManufacturer).HasColumnName("original_manufacturer").HasMaxLength(100).IsRequired();
        builder.Property(x => x.OriginalModel).HasColumnName("original_model").HasMaxLength(100).IsRequired();
        builder.Property(x => x.OriginalSerialNumber).HasColumnName("original_serial_number").HasMaxLength(100).IsRequired();
        builder.Property(x => x.PhysicalCondition).HasColumnName("physical_condition").HasMaxLength(500).IsRequired();
        builder.Property(x => x.ReportedFault).HasColumnName("reported_fault").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.EquipmentPhotoEvidenceId).HasColumnName("equipment_photo_evidence_id").IsRequired();
        builder.Property(x => x.SerialLabelEvidenceId).HasColumnName("serial_label_evidence_id").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.RepairOutcome).HasColumnName("repair_outcome").HasMaxLength(30);
        builder.Property(x => x.ReceivedBackAt).HasColumnName("received_back_at");
        builder.Property(x => x.ProgressNote).HasColumnName("progress_note").HasMaxLength(1000);
        builder.Property(x => x.ReplacementRequiredAt).HasColumnName("replacement_required_at");
        builder.Property(x => x.OutcomeEvidenceId).HasColumnName("outcome_evidence_id");
        builder.Property(x => x.OriginalDisposition).HasColumnName("original_disposition").HasMaxLength(500);
        builder.Property(x => x.ReplacementManufacturer).HasColumnName("replacement_manufacturer").HasMaxLength(100);
        builder.Property(x => x.ReplacementModel).HasColumnName("replacement_model").HasMaxLength(100);
        builder.Property(x => x.ReplacementSerialNumber).HasColumnName("replacement_serial_number").HasMaxLength(100);
        builder.Property(x => x.ReplacementSpecifications).HasColumnName("replacement_specifications").HasMaxLength(500);
        builder.Property(x => x.ReplacementReason).HasColumnName("replacement_reason").HasMaxLength(500);
        builder.Property(x => x.ReplacementEvidenceId).HasColumnName("replacement_evidence_id");
        builder.Property(x => x.ReplacementApprovedByUserId).HasColumnName("replacement_approved_by_user_id");
        builder.Property(x => x.ReplacementApprovedAt).HasColumnName("replacement_approved_at");
        builder.Property(x => x.ReturnedSerialNumber).HasColumnName("returned_serial_number").HasMaxLength(100);
        builder.Property(x => x.ReturnVisitId).HasColumnName("return_visit_id");
        builder.Property(x => x.ReturnPhotoEvidenceId).HasColumnName("return_photo_evidence_id");
        builder.Property(x => x.ReturnSerialLabelEvidenceId).HasColumnName("return_serial_label_evidence_id");
        builder.Property(x => x.ReturnedByUserId).HasColumnName("returned_by_user_id");
        builder.Property(x => x.ReinstalledAt).HasColumnName("reinstalled_at");
        builder.Property(x => x.ReplacementAssetId).HasColumnName("replacement_asset_id");
        builder.Property(x => x.ReplacementFunding).HasColumnName("replacement_funding").HasMaxLength(20);
        builder.Property(x => x.ReplacementServiceItemId).HasColumnName("replacement_service_item_id");
        builder.Property(x => x.ReplacementProductId).HasColumnName("replacement_product_id");
        builder.Property(x => x.UnrepairedReturnAuthorizedAt).HasColumnName("unrepaired_return_authorized_at");
        builder.Property(x => x.UnrepairedReturnAuthorizedByUserId).HasColumnName("unrepaired_return_authorized_by_user_id");
        builder.Property(x => x.UnrepairedReturnReason).HasColumnName("unrepaired_return_reason").HasMaxLength(1000);
        builder.Property(x => x.ReturnAcknowledgedAt).HasColumnName("return_acknowledged_at");
        builder.Property(x => x.ReturnAcknowledgementNote).HasColumnName("return_acknowledgement_note").HasMaxLength(500);
        builder.Property(x => x.FinancialResolutionStatus).HasColumnName("financial_resolution_status").HasMaxLength(40);
        builder.Property(x => x.ReturnReadyAt).HasColumnName("return_ready_at");
        builder.Property(x => x.ReturnBookedAt).HasColumnName("return_booked_at");
        builder.Property(x => x.ReturnBookingId).HasColumnName("return_booking_id");
        builder.Property(x => x.ReturnPreferredStartsAt).HasColumnName("return_preferred_starts_at");
        builder.Property(x => x.HandedBackAt).HasColumnName("handed_back_at");
        builder.HasOne<ServiceItem>().WithMany().HasForeignKey(x => x.ReplacementServiceItemId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_replacement_service_item");
        builder.HasIndex(x => x.ReplacementServiceItemId).IsUnique().HasFilter("replacement_service_item_id IS NOT NULL")
            .HasDatabaseName("ux_equipment_pickup_item_replacement_service_item");
        builder.HasOne<SmartSolar.Modules.Catalog.Entities.Product>().WithMany().HasForeignKey(x => x.ReplacementProductId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_replacement_product");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(x => x.ReceiptId).HasDatabaseName("ix_equipment_pickup_item_receipt");
        builder.HasIndex(x => x.ServiceItemId).HasDatabaseName("ix_equipment_pickup_item_service_item");
        // One active off-site repair per physical device (a retry or a concurrent pickup of the same device fails here).
        builder.HasIndex(x => x.AssetId).IsUnique().HasFilter($"status = '{PickupItemStatuses.UnderRepair}'")
            .HasDatabaseName("ux_equipment_pickup_item_active_asset");
        builder.HasIndex(x => new { x.ReplacementManufacturer, x.ReplacementSerialNumber }).IsUnique().HasFilter("replacement_serial_number IS NOT NULL")
            .HasDatabaseName("ux_equipment_pickup_item_replacement_serial");
        builder.HasIndex(x => x.ReplacementAssetId).IsUnique().HasFilter("replacement_asset_id IS NOT NULL")
            .HasDatabaseName("ux_equipment_pickup_item_replacement_asset");
        // Each evidence row proves one fact of one device.
        builder.HasIndex(x => x.EquipmentPhotoEvidenceId).IsUnique().HasDatabaseName("ux_equipment_pickup_item_equipment_photo");
        builder.HasIndex(x => x.SerialLabelEvidenceId).IsUnique().HasDatabaseName("ux_equipment_pickup_item_serial_photo");
        builder.HasIndex(x => x.ReturnPhotoEvidenceId).IsUnique().HasFilter("return_photo_evidence_id IS NOT NULL")
            .HasDatabaseName("ux_equipment_pickup_item_return_photo");
        builder.HasIndex(x => x.ReturnSerialLabelEvidenceId).IsUnique().HasFilter("return_serial_label_evidence_id IS NOT NULL")
            .HasDatabaseName("ux_equipment_pickup_item_return_serial_photo");
        builder.HasIndex(x => x.OutcomeEvidenceId).IsUnique().HasFilter("outcome_evidence_id IS NOT NULL")
            .HasDatabaseName("ux_equipment_pickup_item_outcome_evidence");
        builder.HasIndex(x => x.ReplacementEvidenceId).IsUnique().HasFilter("replacement_evidence_id IS NOT NULL")
            .HasDatabaseName("ux_equipment_pickup_item_replacement_evidence");

        builder.HasOne<EquipmentPickupReceipt>().WithMany().HasForeignKey(x => x.ReceiptId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_receipt");
        builder.HasOne<InstalledAsset>().WithMany().HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_asset");
        builder.HasOne<ServiceItem>().WithMany().HasForeignKey(x => x.ServiceItemId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_service_item");
        builder.HasOne<ServiceEvidence>().WithMany().HasForeignKey(x => x.EquipmentPhotoEvidenceId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_equipment_photo");
        builder.HasOne<ServiceEvidence>().WithMany().HasForeignKey(x => x.SerialLabelEvidenceId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_serial_photo");
        builder.HasOne<ServiceEvidence>().WithMany().HasForeignKey(x => x.ReturnPhotoEvidenceId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_return_photo");
        builder.HasOne<ServiceEvidence>().WithMany().HasForeignKey(x => x.ReturnSerialLabelEvidenceId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_return_serial_photo");
        builder.HasOne<ServiceEvidence>().WithMany().HasForeignKey(x => x.ReplacementEvidenceId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_replacement_evidence");
        builder.HasOne<ServiceEvidence>().WithMany().HasForeignKey(x => x.OutcomeEvidenceId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_outcome_evidence");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ReplacementApprovedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_replacement_approved_by");
        builder.HasOne<ServiceVisit>().WithMany().HasForeignKey(x => x.ReturnVisitId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_return_visit");
        builder.HasOne<SmartSolar.Modules.Scheduling.Entities.TechnicianProfile>().WithMany().HasForeignKey(x => x.ReturnedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_returned_by");
        builder.HasOne<InstalledAsset>().WithMany().HasForeignKey(x => x.ReplacementAssetId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_equipment_pickup_item_replacement_asset");
    }
}
