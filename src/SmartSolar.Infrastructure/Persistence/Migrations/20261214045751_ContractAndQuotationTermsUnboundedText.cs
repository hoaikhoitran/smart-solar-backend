using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// 2026-12-14: <c>quotation.terms</c> varchar(4000) → text and <c>customer_contract.terms</c> varchar(8000) → text, so the complete quotation terms and the
    /// complete contract text (formal template, the quotation's terms verbatim, bundled package clauses) are stored without truncation. Non-destructive:
    /// PostgreSQL changes varchar(n) → text in the catalog only (no table rewrite, no row changed), and older API builds (which still cap what they write at
    /// 4,000 / 8,000 characters) keep working against the new columns. Down refuses — instead of truncating — while a longer text exists.
    /// </summary>
    public partial class ContractAndQuotationTermsUnboundedText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "terms",
                table: "quotation",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(4000)",
                oldMaxLength: 4000,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "terms",
                table: "customer_contract",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(8000)",
                oldMaxLength: 8000,
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Never truncate quotation or contract content on rollback.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM quotation WHERE char_length(terms) > 4000) THEN
                        RAISE EXCEPTION 'quotation.terms holds texts longer than 4000 characters; rolling back to varchar(4000) would truncate quotation terms.';
                    END IF;
                    IF EXISTS (SELECT 1 FROM customer_contract WHERE char_length(terms) > 8000) THEN
                        RAISE EXCEPTION 'customer_contract.terms holds texts longer than 8000 characters; rolling back to varchar(8000) would truncate contract content.';
                    END IF;
                END $$;
                """);
            migrationBuilder.AlterColumn<string>(
                name: "terms",
                table: "quotation",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "terms",
                table: "customer_contract",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
