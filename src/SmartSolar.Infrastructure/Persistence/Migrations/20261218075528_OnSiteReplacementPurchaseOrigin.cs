using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// 2026-12-18 on-site replacement purchase: a REPLACEMENT_PURCHASE survey request may start without an off-site pickup. Additive and backward compatible:
    /// two nullable origin columns (original device, diagnosed item) with restrict FKs, backfilled for existing pickup-based purchases; the origin check now
    /// requires the after-sales request and the original device (the pickup is optional); one open purchase per device across both origins (filtered unique
    /// index, the existing per-pickup index is kept). A BEFORE INSERT / UPDATE trigger fills the device and item from the pickup when an older API build (that
    /// does not know the new columns) inserts a pickup-based purchase, so the deployed API keeps working during the rollout. Down refuses while an on-site
    /// purchase (no pickup) exists, because the previous schema cannot represent it.
    /// </summary>
    public partial class OnSiteReplacementPurchaseOrigin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_survey_request_replacement_origin",
                table: "survey_request");

            migrationBuilder.AddColumn<Guid>(
                name: "origin_asset_id",
                table: "survey_request",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "origin_service_item_id",
                table: "survey_request",
                type: "uuid",
                nullable: true);

            // Existing pickup-based purchases name their device and diagnosed item (from the pickup item).
            migrationBuilder.Sql("""
                UPDATE survey_request s
                   SET origin_asset_id = COALESCE(s.origin_asset_id, i.asset_id),
                       origin_service_item_id = COALESCE(s.origin_service_item_id, i.service_item_id)
                  FROM equipment_pickup_item i
                 WHERE s.origin_pickup_item_id = i.id
                   AND (s.origin_asset_id IS NULL OR s.origin_service_item_id IS NULL);
                """);

            // Rolling-deploy compatibility: an older API inserts pickup-based purchases without the new columns. When the device already has an open
            // purchase of another origin (opened on site by the new API), the older API's pickup-only duplicate check cannot see it and would retry a unique
            // violation of the per-device index forever: that insert is refused with a plain error instead (never a unique violation).
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION survey_request_fill_replacement_origin() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                    legacy boolean := NEW.origin_asset_id IS NULL;
                BEGIN
                    IF NEW.origin_pickup_item_id IS NOT NULL AND (NEW.origin_asset_id IS NULL OR NEW.origin_service_item_id IS NULL) THEN
                        SELECT COALESCE(NEW.origin_asset_id, i.asset_id), COALESCE(NEW.origin_service_item_id, i.service_item_id)
                          INTO NEW.origin_asset_id, NEW.origin_service_item_id
                          FROM equipment_pickup_item i
                         WHERE i.id = NEW.origin_pickup_item_id;
                        IF legacy AND TG_OP = 'INSERT' AND NEW.status NOT IN ('Cancelled', 'Closed') AND EXISTS (
                               SELECT 1 FROM survey_request o
                                WHERE o.origin_asset_id = NEW.origin_asset_id AND o.status NOT IN ('Cancelled', 'Closed')
                                  AND o.origin_pickup_item_id IS DISTINCT FROM NEW.origin_pickup_item_id) THEN
                            RAISE EXCEPTION 'A replacement purchase of device % is already open (opened on site).', NEW.origin_asset_id
                                USING ERRCODE = 'P0001';
                        END IF;
                    END IF;
                    RETURN NEW;
                END $$;
                DROP TRIGGER IF EXISTS trg_survey_request_fill_replacement_origin ON survey_request;
                CREATE TRIGGER trg_survey_request_fill_replacement_origin BEFORE INSERT OR UPDATE OF origin_pickup_item_id ON survey_request
                    FOR EACH ROW EXECUTE FUNCTION survey_request_fill_replacement_origin();
                """);

            migrationBuilder.CreateIndex(
                name: "ix_survey_request_origin_service_item",
                table: "survey_request",
                column: "origin_service_item_id");

            migrationBuilder.CreateIndex(
                name: "ux_survey_request_open_replacement_purchase_asset",
                table: "survey_request",
                column: "origin_asset_id",
                unique: true,
                filter: "origin_asset_id IS NOT NULL AND status NOT IN ('Cancelled', 'Closed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_survey_request_replacement_origin",
                table: "survey_request",
                sql: "(source = 'REPLACEMENT_PURCHASE') = (origin_service_request_id IS NOT NULL AND origin_asset_id IS NOT NULL) AND (source = 'REPLACEMENT_PURCHASE' OR (origin_pickup_item_id IS NULL AND origin_asset_id IS NULL AND origin_service_item_id IS NULL))");

            migrationBuilder.AddForeignKey(
                name: "fk_survey_request_origin_asset",
                table: "survey_request",
                column: "origin_asset_id",
                principalTable: "installed_asset",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_survey_request_origin_service_item",
                table: "survey_request",
                column: "origin_service_item_id",
                principalTable: "service_item",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The previous schema cannot represent a purchase without a pickup: refuse instead of deleting or corrupting it.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM survey_request WHERE source = 'REPLACEMENT_PURCHASE' AND origin_pickup_item_id IS NULL) THEN
                        RAISE EXCEPTION 'survey_request holds on-site replacement purchases (no pickup item); the previous schema cannot represent them.';
                    END IF;
                END $$;
                DROP TRIGGER IF EXISTS trg_survey_request_fill_replacement_origin ON survey_request;
                DROP FUNCTION IF EXISTS survey_request_fill_replacement_origin();
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_survey_request_origin_asset",
                table: "survey_request");

            migrationBuilder.DropForeignKey(
                name: "fk_survey_request_origin_service_item",
                table: "survey_request");

            migrationBuilder.DropIndex(
                name: "ix_survey_request_origin_service_item",
                table: "survey_request");

            migrationBuilder.DropIndex(
                name: "ux_survey_request_open_replacement_purchase_asset",
                table: "survey_request");

            migrationBuilder.DropCheckConstraint(
                name: "ck_survey_request_replacement_origin",
                table: "survey_request");

            migrationBuilder.DropColumn(
                name: "origin_asset_id",
                table: "survey_request");

            migrationBuilder.DropColumn(
                name: "origin_service_item_id",
                table: "survey_request");

            migrationBuilder.AddCheckConstraint(
                name: "ck_survey_request_replacement_origin",
                table: "survey_request",
                sql: "(source = 'REPLACEMENT_PURCHASE') = (origin_pickup_item_id IS NOT NULL AND origin_service_request_id IS NOT NULL)");
        }
    }
}
