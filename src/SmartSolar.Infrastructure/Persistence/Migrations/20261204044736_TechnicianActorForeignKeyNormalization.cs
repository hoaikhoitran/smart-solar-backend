using Microsoft.EntityFrameworkCore.Migrations;
using static SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Extended normalization (additive): retargets the 9 technician audit-actor FKs of <see cref="ForeignKeyNormalizationCatalog.TechnicianActorRetargets"/>
    /// from user_account(id) to technician_profile(user_id), the profile's primary key. Each constraint keeps its name, column, ON DELETE RESTRICT,
    /// ON UPDATE NO ACTION, MATCH SIMPLE, nullability and indexes; no data is changed. EF's DropForeignKey + AddForeignKey is replaced by the guarded
    /// build / validate / swap of <see cref="ForeignKeyRetargetSql"/> (no unprotected window, validation without ACCESS EXCLUSIVE).
    /// Up refuses before any DDL when a value has no technician_profile row (counts only). Down reverts only constraints carrying this migration's marker.
    /// </summary>
    public partial class TechnicianActorForeignKeyNormalization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            var plan = TechnicianActorRetargets;
            migrationBuilder.Sql(ForeignKeyRetargetSql.UpGuard(plan), suppressTransaction: true);
            foreach (var step in ForeignKeyRetargetSql.UpSteps(plan)) migrationBuilder.Sql(step, suppressTransaction: true);
            migrationBuilder.Sql(ForeignKeyRetargetSql.Verify(plan, up: true));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            var plan = TechnicianActorRetargets;
            migrationBuilder.Sql(ForeignKeyRetargetSql.DownGuard(plan), suppressTransaction: true);
            foreach (var step in ForeignKeyRetargetSql.DownSteps(plan)) migrationBuilder.Sql(step, suppressTransaction: true);
            migrationBuilder.Sql(ForeignKeyRetargetSql.Verify(plan, up: false));
        }
    }
}
