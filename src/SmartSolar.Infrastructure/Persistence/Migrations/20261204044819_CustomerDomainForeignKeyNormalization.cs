using Microsoft.EntityFrameworkCore.Migrations;
using static SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Extended normalization (additive): retargets the 7 customer FKs of <see cref="ForeignKeyNormalizationCatalog.CustomerRetargets"/> from
    /// user_account(id) to customer(user_id). Each constraint keeps its name, column, ON DELETE RESTRICT, ON UPDATE NO ACTION, MATCH SIMPLE, nullability
    /// and indexes; no data is changed. The principal key is the existing unique index <see cref="ForeignKeyNormalizationCatalog.CustomerUserKey"/>, turned
    /// into a unique constraint of the same name backed by the same index (USING INDEX: no index is added or removed); EF models it as the alternate key
    /// of HasPrincipalKey. Chains that end at quotation.customer_user_id now continue through customer(user_id) and
    /// <see cref="ForeignKeyNormalizationCatalog.CustomerUserAccountForeignKey"/> to user_account (verified).
    /// Up refuses before any DDL when a value has no customer row (counts only). Down reverts only objects carrying this migration's marker, restoring the
    /// plain unique index with its exact previous definition.
    /// </summary>
    public partial class CustomerDomainForeignKeyNormalization : Migration
    {
        private static string Lit(string value) => "'" + value.Replace("'", "''") + "'";

        private const string IndexDefinition = "CREATE UNIQUE INDEX \"IX_customer_user_id\" ON public.customer USING btree (user_id)";

        /// <summary>The unique index on customer(user_id) exactly as EF created it (plain, valid, not partial, one key column).</summary>
        private static string PlainIndex => $"""
            EXISTS (SELECT 1 FROM pg_index x JOIN pg_class ic ON ic.oid = x.indexrelid
                    WHERE ic.relname = {Lit(CustomerUserKey)} AND ic.relnamespace = 'public'::regnamespace AND x.indrelid = 'public.customer'::regclass
                      AND x.indisunique AND x.indisvalid AND pg_get_indexdef(x.indexrelid) = {Lit(IndexDefinition)})
            """;

        private static string KeyShape => $"""
            SELECT k.contype, obj_description(k.oid, 'pg_constraint') AS marker FROM pg_constraint k
            WHERE k.conname = {Lit(CustomerUserKey)} AND k.conrelid = 'public.customer'::regclass
            """;

        private static string KeyGuard(RetargetPlan plan) => $"""

                {KeyShape} INTO r;
                IF FOUND AND NOT (r.contype = 'u' AND r.marker IS NOT DISTINCT FROM {Lit(plan.Marker)}) THEN
                    conflicts := conflicts || {Lit($"{CustomerUserKey}: a constraint not created by this migration")}::text;
                ELSIF NOT FOUND AND NOT {PlainIndex} THEN
                    conflicts := conflicts || {Lit($"{CustomerUserKey}: not the expected unique index on customer(user_id)")}::text;
                END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(CustomerUserAccountForeignKey)} AND conrelid = 'public.customer'::regclass
                               AND contype = 'f' AND confrelid = 'public.user_account'::regclass AND convalidated) THEN
                    conflicts := conflicts || {Lit($"{CustomerUserAccountForeignKey}: customer(user_id) -> user_account is not in place")}::text;
                END IF;
            """;

        /// <summary>The existing unique index becomes the unique constraint of the same name (metadata only), marked as this migration's.</summary>
        private static string KeyUp(RetargetPlan plan) => $"""
            DO $fkn$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', {Lit(LockTimeout)}, true);
                {KeyShape} INTO r;
                IF FOUND THEN RETURN; END IF;
                EXECUTE {Lit($"ALTER TABLE public.customer ADD CONSTRAINT {Quote(CustomerUserKey)} UNIQUE USING INDEX {Quote(CustomerUserKey)}")};
                EXECUTE {Lit($"COMMENT ON CONSTRAINT {Quote(CustomerUserKey)} ON public.customer IS {Lit(plan.Marker)}")};
            END
            $fkn$;
            """;

        /// <summary>After the FKs are reverted: the marked constraint goes back to the plain unique index (one transaction; RESTRICT on dependents).</summary>
        private static string KeyDown(RetargetPlan plan) => $"""
            DO $fkn$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', {Lit(LockTimeout)}, true);
                {KeyShape} INTO r;
                IF NOT FOUND THEN RETURN; END IF;
                IF r.marker IS DISTINCT FROM {Lit(plan.Marker)} THEN RAISE EXCEPTION '{plan.Tag} Down: {CustomerUserKey} was not created by this migration; stopped'; END IF;
                EXECUTE {Lit($"ALTER TABLE public.customer DROP CONSTRAINT {Quote(CustomerUserKey)} RESTRICT")};
                EXECUTE {Lit(IndexDefinition)};
            END
            $fkn$;
            """;

        private static string KeyVerifyUp(RetargetPlan plan) => $"""

                {KeyShape} INTO r;
                IF NOT (FOUND AND r.contype = 'u' AND r.marker IS NOT DISTINCT FROM {Lit(plan.Marker)}) OR NOT {PlainIndex} THEN
                    conflicts := conflicts || {Lit($"{CustomerUserKey}: unique constraint not in place")}::text;
                END IF;
                IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(CustomerUserAccountForeignKey)} AND conrelid = 'public.customer'::regclass
                               AND contype = 'f' AND confrelid = 'public.user_account'::regclass AND convalidated) THEN
                    conflicts := conflicts || {Lit($"{CustomerUserAccountForeignKey}: chain to user_account broken")}::text;
                END IF;
            """;

        private static string KeyDownGuard(RetargetPlan plan) => $"""

                {KeyShape} INTO r;
                IF FOUND AND r.marker IS DISTINCT FROM {Lit(plan.Marker)} THEN
                    conflicts := conflicts || {Lit($"{CustomerUserKey}: constraint not created by this migration; not reverted")}::text;
                END IF;
            """;

        private static string KeyVerifyDown => $"""

                {KeyShape} INTO r;
                IF FOUND OR NOT {PlainIndex} THEN conflicts := conflicts || {Lit($"{CustomerUserKey}: plain unique index not restored")}::text; END IF;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            var plan = CustomerRetargets;
            migrationBuilder.Sql(ForeignKeyRetargetSql.UpGuard(plan, KeyGuard(plan)), suppressTransaction: true);
            migrationBuilder.Sql(KeyUp(plan), suppressTransaction: true);
            foreach (var step in ForeignKeyRetargetSql.UpSteps(plan)) migrationBuilder.Sql(step, suppressTransaction: true);
            migrationBuilder.Sql(ForeignKeyRetargetSql.Verify(plan, up: true, KeyVerifyUp(plan)));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            var plan = CustomerRetargets;
            migrationBuilder.Sql(ForeignKeyRetargetSql.DownGuard(plan, KeyDownGuard(plan)), suppressTransaction: true);
            foreach (var step in ForeignKeyRetargetSql.DownSteps(plan)) migrationBuilder.Sql(step, suppressTransaction: true);
            migrationBuilder.Sql(KeyDown(plan), suppressTransaction: true);
            migrationBuilder.Sql(ForeignKeyRetargetSql.Verify(plan, up: false, KeyVerifyDown));
        }
    }
}
