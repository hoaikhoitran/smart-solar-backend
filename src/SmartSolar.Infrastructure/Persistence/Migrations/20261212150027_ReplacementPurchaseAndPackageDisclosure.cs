using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReplacementPurchaseAndPackageDisclosure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_survey_request_source",
                table: "survey_request");

            migrationBuilder.AddColumn<Guid>(
                name: "origin_pickup_item_id",
                table: "survey_request",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "origin_service_request_id",
                table: "survey_request",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "service_package_disclosure_acknowledgement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    contract_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    acknowledged_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    disclosure_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    disclosure_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    disclosure_json = table.Column<string>(type: "text", nullable: false),
                    asset_ids = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    statement = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    channel = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    payment_attempt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    consumed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_service_package_disclosure_acknowledgement", x => x.id);
                    table.CheckConstraint("ck_package_disclosure_ack_channel", "channel IN ('CUSTOMER_APP', 'CUSTOMER_PURCHASE')");
                    table.CheckConstraint("ck_package_disclosure_ack_consumed", "(consumed_at IS NULL) = (payment_attempt_id IS NULL) AND (consumed_at IS NULL) = (consumed_by_user_id IS NULL)");
                    table.CheckConstraint("ck_package_disclosure_ack_customer", "acknowledged_by_user_id = customer_user_id");
                    table.CheckConstraint("ck_package_disclosure_ack_expiry", "expires_at > acknowledged_at");
                    table.CheckConstraint("ck_package_disclosure_ack_hash", "length(disclosure_hash) = 64");
                    table.ForeignKey(
                        name: "fk_package_disclosure_ack_contract",
                        column: x => x.contract_id,
                        principalTable: "customer_contract",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_package_disclosure_ack_payment_attempt",
                        column: x => x.payment_attempt_id,
                        principalTable: "payment_attempt",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_survey_request_origin_service_request_id",
                table: "survey_request",
                column: "origin_service_request_id");

            migrationBuilder.CreateIndex(
                name: "ux_survey_request_open_replacement_purchase",
                table: "survey_request",
                column: "origin_pickup_item_id",
                unique: true,
                filter: "origin_pickup_item_id IS NOT NULL AND status NOT IN ('Cancelled', 'Closed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_survey_request_replacement_origin",
                table: "survey_request",
                sql: "(source = 'REPLACEMENT_PURCHASE') = (origin_pickup_item_id IS NOT NULL AND origin_service_request_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_survey_request_source",
                table: "survey_request",
                sql: "source IN ('PRE_SURVEY', 'DIRECT_BOOKING', 'REPLACEMENT_PURCHASE')");

            migrationBuilder.CreateIndex(
                name: "ix_package_disclosure_ack_contract",
                table: "service_package_disclosure_acknowledgement",
                columns: new[] { "contract_id", "acknowledged_at" });

            migrationBuilder.CreateIndex(
                name: "ux_package_disclosure_ack_attempt",
                table: "service_package_disclosure_acknowledgement",
                column: "payment_attempt_id",
                unique: true,
                filter: "payment_attempt_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_survey_request_origin_pickup_item",
                table: "survey_request",
                column: "origin_pickup_item_id",
                principalTable: "equipment_pickup_item",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_survey_request_origin_service_request",
                table: "survey_request",
                column: "origin_service_request_id",
                principalTable: "service_request",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_survey_request_origin_pickup_item",
                table: "survey_request");

            migrationBuilder.DropForeignKey(
                name: "fk_survey_request_origin_service_request",
                table: "survey_request");

            migrationBuilder.DropTable(
                name: "service_package_disclosure_acknowledgement");

            migrationBuilder.DropIndex(
                name: "IX_survey_request_origin_service_request_id",
                table: "survey_request");

            migrationBuilder.DropIndex(
                name: "ux_survey_request_open_replacement_purchase",
                table: "survey_request");

            migrationBuilder.DropCheckConstraint(
                name: "ck_survey_request_replacement_origin",
                table: "survey_request");

            migrationBuilder.DropCheckConstraint(
                name: "ck_survey_request_source",
                table: "survey_request");

            migrationBuilder.DropColumn(
                name: "origin_pickup_item_id",
                table: "survey_request");

            migrationBuilder.DropColumn(
                name: "origin_service_request_id",
                table: "survey_request");

            migrationBuilder.AddCheckConstraint(
                name: "ck_survey_request_source",
                table: "survey_request",
                sql: "source IN ('PRE_SURVEY', 'DIRECT_BOOKING')");
        }
    }
}
