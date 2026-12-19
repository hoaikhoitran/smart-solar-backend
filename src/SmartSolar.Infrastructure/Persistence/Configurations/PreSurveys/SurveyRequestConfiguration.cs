using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartSolar.Modules.PreSurvey.Entities;
using SmartSolar.Modules.PreSurvey.Enums;

namespace SmartSolar.Infrastructure.Persistence.Configurations.PreSurveys;

public sealed class SurveyRequestConfiguration
    : IEntityTypeConfiguration<SurveyRequest>
{
    public void Configure(
        EntityTypeBuilder<SurveyRequest> builder)
    {
        // Backstop for the redesign: Assigned/Reviewing are retired, so an outdated instance cannot write them.
        builder.ToTable("survey_request", t =>
        {
            t.HasCheckConstraint("ck_survey_request_status",
                $"status IN ({string.Join(", ", Enum.GetNames<SurveyRequestStatus>().Select(n => $"'{n}'"))})");
            // Closure metadata only on a terminal request; a Closed request always carries it. Cancelled rows written before the
            // closure columns existed have none, which stays valid.
            t.HasCheckConstraint("ck_survey_request_closure_terminal",
                $"closed_at IS NULL OR status IN ('{nameof(SurveyRequestStatus.Cancelled)}', '{nameof(SurveyRequestStatus.Closed)}')");
            t.HasCheckConstraint("ck_survey_request_closed_fields",
                $"status <> '{nameof(SurveyRequestStatus.Closed)}' OR (closed_at IS NOT NULL AND closed_by_user_id IS NOT NULL AND closure_reason_code IS NOT NULL)");
            t.HasCheckConstraint("ck_survey_request_closure_reason",
                $"(closed_at IS NULL) = (closure_reason_code IS NULL) AND (closure_reason_code IS NULL OR closure_reason_code IN ({string.Join(", ", SurveyRequestClosureReasons.All.Select(r => $"'{r}'"))}))");
            // Option A always has its pre-survey; Option B (direct booking) never has one (no placeholder pre-survey is created).
            t.HasCheckConstraint("ck_survey_request_source",
                $"source IN ({string.Join(", ", SurveyRequestSources.All.Select(r => $"'{r}'"))})");
            t.HasCheckConstraint("ck_survey_request_source_pre_survey",
                $"(source = '{SurveyRequestSources.PreSurvey}') = (pre_survey_id IS NOT NULL)");
            // A replacement purchase always names its after-sales request and the original device (2026-12-18: the pickup is optional — an on-site purchase
            // has none); no other source carries any origin.
            t.HasCheckConstraint("ck_survey_request_replacement_origin",
                $"(source = '{SurveyRequestSources.ReplacementPurchase}') = (origin_service_request_id IS NOT NULL AND origin_asset_id IS NOT NULL) "
                + $"AND (source = '{SurveyRequestSources.ReplacementPurchase}' OR (origin_pickup_item_id IS NULL AND origin_asset_id IS NULL AND origin_service_item_id IS NULL))");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id");

        builder.Property(x => x.PreSurveyId)
            .HasColumnName("pre_survey_id")
            .IsRequired(false);

        builder.HasIndex(x => x.PreSurveyId)
            .IsUnique();

        builder.Property(x => x.PropertySiteId).HasColumnName("property_site_id").IsRequired();
        builder.Property(x => x.Source).HasColumnName("source").HasMaxLength(20).IsRequired().HasDefaultValue(SurveyRequestSources.PreSurvey);
        builder.Property(x => x.ContactName).HasColumnName("contact_name").HasMaxLength(200);
        builder.Property(x => x.ContactPhone).HasColumnName("contact_phone").HasMaxLength(30);
        builder.HasIndex(x => x.PropertySiteId, "ix_survey_request_property_site");
        // At most one open (Pending / Scheduled) direct booking per site: a double submit cannot create two survey jobs for one site.
        builder.HasIndex(x => x.PropertySiteId, "ux_survey_request_one_open_direct_booking").IsUnique()
            .HasFilter($"source = '{SurveyRequestSources.DirectBooking}' AND status IN ('{nameof(SurveyRequestStatus.Pending)}', '{nameof(SurveyRequestStatus.Scheduled)}')");
        builder.HasOne(x => x.PropertySite).WithMany().HasForeignKey(x => x.PropertySiteId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_survey_request_property_site");
        builder.Property(x => x.OriginServiceRequestId).HasColumnName("origin_service_request_id");
        builder.Property(x => x.OriginPickupItemId).HasColumnName("origin_pickup_item_id");
        // One open replacement purchase per irreparable device: a repeated request reuses it (a declined / withdrawn one may be followed by a new one).
        builder.HasIndex(x => x.OriginPickupItemId, "ux_survey_request_open_replacement_purchase").IsUnique()
            .HasFilter($"origin_pickup_item_id IS NOT NULL AND status NOT IN ('{nameof(SurveyRequestStatus.Cancelled)}', '{nameof(SurveyRequestStatus.Closed)}')");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceRequest>().WithMany().HasForeignKey(x => x.OriginServiceRequestId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_survey_request_origin_service_request");
        builder.HasOne<SmartSolar.Modules.AfterSales.EquipmentPickupItem>().WithMany().HasForeignKey(x => x.OriginPickupItemId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_survey_request_origin_pickup_item");
        builder.Property(x => x.OriginAssetId).HasColumnName("origin_asset_id");
        builder.Property(x => x.OriginServiceItemId).HasColumnName("origin_service_item_id");
        // One open replacement purchase per original device across the on-site and off-site origins (the database decides concurrent requests).
        builder.HasIndex(x => x.OriginAssetId, "ux_survey_request_open_replacement_purchase_asset").IsUnique()
            .HasFilter($"origin_asset_id IS NOT NULL AND status NOT IN ('{nameof(SurveyRequestStatus.Cancelled)}', '{nameof(SurveyRequestStatus.Closed)}')");
        builder.HasIndex(x => x.OriginServiceItemId, "ix_survey_request_origin_service_item");
        builder.HasOne<SmartSolar.Modules.Installations.InstalledAsset>().WithMany().HasForeignKey(x => x.OriginAssetId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_survey_request_origin_asset");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceItem>().WithMany().HasForeignKey(x => x.OriginServiceItemId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_survey_request_origin_service_item");

        builder.Property(x => x.AssignedSaleId)
            .HasColumnName("assigned_sale_id")
            .IsRequired(false);

        builder.Property(x => x.Status)
            .HasColumnName("status")
            .HasMaxLength(30)
            .HasConversion<string>()
            .IsRequired();

        builder.Property(x => x.SubmittedAt)
            .HasColumnName("submitted_at")
            .IsRequired();

        builder.Property(x => x.AssignedAt)
            .HasColumnName("assigned_at")
            .IsRequired(false);

        builder.Property(x => x.ScheduledAt)
            .HasColumnName("scheduled_at")
            .IsRequired(false);

        builder.Property(x => x.SalesNote)
            .HasColumnName("sales_note")
            .HasMaxLength(1000)
            .IsRequired(false);

        builder.Property(x => x.ClosedAt).HasColumnName("closed_at");
        builder.Property(x => x.ClosedByUserId).HasColumnName("closed_by_user_id");
        builder.Property(x => x.ClosureReasonCode).HasColumnName("closure_reason_code").HasMaxLength(40);
        builder.Property(x => x.ClosureNote).HasColumnName("closure_note").HasMaxLength(1000);
        // Sales work queues filter by owner and status.
        builder.HasIndex(x => new { x.AssignedSaleId, x.Status }).HasDatabaseName("ix_survey_request_assigned_sale_status");
        builder.HasOne<SmartSolar.Modules.Identity.Entities.UserAccount>().WithMany().HasForeignKey(x => x.ClosedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_survey_request_closed_by");

        builder.HasOne(x => x.PreSurvey)
            .WithOne(x => x.SurveyRequest)
            .HasForeignKey<SurveyRequest>(
                x => x.PreSurveyId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.AssignedSale)
            .WithMany()
            .HasForeignKey(x => x.AssignedSaleId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}