using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WarrantyExtensionMvp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_service_subscription_kind",
                table: "service_subscription");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_package_kind",
                table: "service_package");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_coverage",
                table: "service_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_coverage_allocation_kind",
                table: "service_coverage_allocation");

            migrationBuilder.DropCheckConstraint(
                name: "ck_payment_attempt_item_type",
                table: "payment_attempt_item");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_subscription_kind",
                table: "service_subscription",
                sql: "kind IN ('MAINTENANCE', 'DISASTER_PROTECTION', 'WARRANTY_EXTENSION')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_package_kind",
                table: "service_package",
                sql: "kind IN ('MAINTENANCE', 'DISASTER_PROTECTION', 'WARRANTY_EXTENSION')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_coverage",
                table: "service_item",
                sql: "coverage IN ('PENDING', 'INSTALLATION_WARRANTY', 'REPAIR_WARRANTY', 'DISASTER_PROTECTION', 'CHARGEABLE', 'MANUFACTURER_WARRANTY', 'WARRANTY_EXTENSION')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_coverage_allocation_kind",
                table: "service_coverage_allocation",
                sql: "kind IN ('MAINTENANCE', 'DISASTER_PROTECTION', 'WARRANTY_EXTENSION')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_payment_attempt_item_type",
                table: "payment_attempt_item",
                sql: "item_type IN ('CONTRACT', 'MAINTENANCE_PACKAGE', 'DISASTER_PACKAGE', 'REPAIR_QUOTATION', 'MAINTENANCE_QUOTATION', 'INSTALLATION_QUOTATION', 'CONTRACT_INSTALLMENT', 'WARRANTY_EXTENSION_PACKAGE')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_service_subscription_kind",
                table: "service_subscription");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_package_kind",
                table: "service_package");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_item_coverage",
                table: "service_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_coverage_allocation_kind",
                table: "service_coverage_allocation");

            migrationBuilder.DropCheckConstraint(
                name: "ck_payment_attempt_item_type",
                table: "payment_attempt_item");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_subscription_kind",
                table: "service_subscription",
                sql: "kind IN ('MAINTENANCE', 'DISASTER_PROTECTION')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_package_kind",
                table: "service_package",
                sql: "kind IN ('MAINTENANCE', 'DISASTER_PROTECTION')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_item_coverage",
                table: "service_item",
                sql: "coverage IN ('PENDING', 'INSTALLATION_WARRANTY', 'REPAIR_WARRANTY', 'DISASTER_PROTECTION', 'CHARGEABLE', 'MANUFACTURER_WARRANTY')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_coverage_allocation_kind",
                table: "service_coverage_allocation",
                sql: "kind IN ('MAINTENANCE', 'DISASTER_PROTECTION')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_payment_attempt_item_type",
                table: "payment_attempt_item",
                sql: "item_type IN ('CONTRACT', 'MAINTENANCE_PACKAGE', 'DISASTER_PACKAGE', 'REPAIR_QUOTATION', 'MAINTENANCE_QUOTATION', 'INSTALLATION_QUOTATION', 'CONTRACT_INSTALLMENT')");
        }
    }
}
