using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// B2C cleanup (2026-12-14, REVIEW BEFORE APPLYING — not applied): SmartSolar serves individual customers only, so the customer-side corporate columns
    /// <c>customer.customer_type</c>, <c>customer.company_name</c> and <c>customer.tax_code</c> are dropped. DATA LOSS: every non-null value of these three
    /// columns (measure with guides/sql/B2C_CORPORATE_CUSTOMER_AUDIT_READONLY.sql). Down re-adds them empty (nullable); the values are not restored —
    /// back them up first if they must be kept. Nothing else depends on them (no index, constraint or view). Rolling deploy: an older API build still maps
    /// these columns and fails on customer reads once they are gone — apply only when no older build serves the database. SmartSolar's own tax code
    /// (company configuration) and contract supplements are not touched.
    /// </summary>
    public partial class RemoveCorporateCustomerFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "company_name",
                table: "customer");

            migrationBuilder.DropColumn(
                name: "customer_type",
                table: "customer");

            migrationBuilder.DropColumn(
                name: "tax_code",
                table: "customer");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "company_name",
                table: "customer",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "customer_type",
                table: "customer",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_code",
                table: "customer",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);
        }
    }
}
