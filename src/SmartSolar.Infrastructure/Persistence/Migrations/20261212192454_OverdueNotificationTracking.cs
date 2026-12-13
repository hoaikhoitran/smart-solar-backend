using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Preliminary, additive step of the final schema cleanup (2026-12-13): <c>contract_installment.overdue_notified_at</c> replaces the collection case as
    /// the once-only guard of the overdue notice. Back-filled from the earliest collection case of each installment, so an installment whose customer was
    /// already notified (a case was opened) is never notified again. Backward compatible: the previous API ignores the column and keeps opening cases; the
    /// destructive migration repeats the same back-fill (only where still null) before it drops the case tables.
    /// </summary>
    public partial class OverdueNotificationTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "overdue_notified_at",
                table: "contract_installment",
                type: "timestamp with time zone",
                nullable: true);

            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                // Idempotent: only installments still without a notice time.
                migrationBuilder.Sql(@"
UPDATE contract_installment i
SET overdue_notified_at = c.first_opened_at
FROM (SELECT installment_id, min(opened_at) AS first_opened_at FROM contract_collection_case GROUP BY installment_id) c
WHERE c.installment_id = i.id AND i.overdue_notified_at IS NULL;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "overdue_notified_at",
                table: "contract_installment");
        }
    }
}
