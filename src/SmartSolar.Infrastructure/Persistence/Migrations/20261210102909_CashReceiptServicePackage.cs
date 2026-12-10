using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CashReceiptServicePackage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_cash_receipt_submission_context",
                table: "cash_receipt_submission");

            migrationBuilder.AddCheckConstraint(
                name: "ck_cash_receipt_submission_context",
                table: "cash_receipt_submission",
                sql: "(kind = 'INSTALLMENT' AND contract_id IS NOT NULL AND contract_installment_id IS NOT NULL AND service_quotation_id IS NULL AND service_request_id IS NULL) OR (kind = 'SERVICE_QUOTATION' AND service_quotation_id IS NOT NULL AND service_request_id IS NOT NULL AND contract_id IS NULL AND contract_installment_id IS NULL) OR (kind = 'SERVICE_PACKAGE' AND contract_id IS NOT NULL AND contract_installment_id IS NULL AND service_quotation_id IS NULL AND service_request_id IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_cash_receipt_submission_context",
                table: "cash_receipt_submission");

            migrationBuilder.AddCheckConstraint(
                name: "ck_cash_receipt_submission_context",
                table: "cash_receipt_submission",
                sql: "(kind = 'INSTALLMENT' AND contract_id IS NOT NULL AND contract_installment_id IS NOT NULL AND service_quotation_id IS NULL AND service_request_id IS NULL) OR (kind = 'SERVICE_QUOTATION' AND service_quotation_id IS NOT NULL AND service_request_id IS NOT NULL AND contract_id IS NULL AND contract_installment_id IS NULL)");
        }
    }
}
