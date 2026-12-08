﻿using Microsoft.EntityFrameworkCore.Migrations;
using static SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Drops the PostgreSQL constraint of the 41 <see cref="ForeignKeyNormalizationCatalog.RedundantForeignKeys"/>: each reference is already enforced
    /// by an explicit chain of validated, immediate composite FKs (<see cref="ForeignKeyNormalizationCatalog.Hop"/>), none of which is removed.
    /// The EF relationships stay (annotation <see cref="ForeignKeyNormalizationCatalog.NoDatabaseConstraint"/>, honoured by
    /// <see cref="SmartSolarNpgsqlMigrationsSqlGenerator"/>), so navigations, delete behaviour and SQLite schemas are unchanged. No index is dropped
    /// (dropping an FK never drops an index) and no data is read or changed.
    /// <para>
    /// NOT atomic, by design: a guard checks every entry and every hop before anything is dropped; then each DROP runs in its own autocommit
    /// transaction with a lock_timeout (DROP of an FK takes ACCESS EXCLUSIVE on the child AND the principal table); the final verification shares
    /// the __EFMigrationsHistory transaction. Re-runnable: a constraint already gone is skipped.
    /// </para>
    /// <para>
    /// Down re-adds every constraint with its exact previous definition (same name, column, ON DELETE RESTRICT, ON UPDATE NO ACTION, MATCH SIMPLE,
    /// not deferrable, no comment): NOT VALID, then VALIDATE. An identical constraint (e.g. left by an interrupted Down) is kept and validated; any
    /// other object with one of the names stops Down before anything changes. Down never drops anything.
    /// </para>
    /// </summary>
    public partial class RedundantForeignKeyReduction : Migration
    {
        private const string Tag = "RedundantForeignKeyReduction";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(UpGuard(), suppressTransaction: true);
            foreach (var fk in RedundantForeignKeys) migrationBuilder.Sql(Drop(fk), suppressTransaction: true);
            migrationBuilder.Sql(UpVerify());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DownGuard(), suppressTransaction: true);
            foreach (var fk in RedundantForeignKeys.Reverse()) migrationBuilder.Sql(Restore(fk), suppressTransaction: true);
            foreach (var fk in RedundantForeignKeys.Reverse()) migrationBuilder.Sql(Validate(fk), suppressTransaction: true);
            migrationBuilder.Sql(DownVerify());
        }

        private static string Lit(string value) => "'" + value.Replace("'", "''") + "'";

        private static string TextArray(IEnumerable<string> values) => $"ARRAY[{string.Join(", ", values.Select(Lit))}]::text[]";

        private static string RemovedNames => TextArray(RedundantForeignKeys.Select(k => k.Name));

        private static string Shape(string name, string table) => $"""
            SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
                   ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(n, o) JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.n ORDER BY x.o) AS cols,
                   ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(n, o) JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.n ORDER BY x.o) AS pcols,
                   ARRAY(SELECT a.attname::text FROM unnest(k.conkey) x(n) JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.n WHERE NOT a.attnotnull) AS nullable_cols,
                   obj_description(k.oid, 'pg_constraint') AS marker
            FROM pg_constraint k WHERE k.conname = {Lit(name)} AND k.conrelid = 'public.{table}'::regclass
            """;

        /// <summary>True when r is exactly the previous single-column definition (validation state is checked separately).</summary>
        private static string Exact(RedundantForeignKey fk)
            => $"COALESCE(FOUND AND r.contype = 'f' AND r.confrelid = 'public.{fk.Principal}'::regclass AND NOT r.condeferrable AND r.confmatchtype = 's' "
               + $"AND r.confupdtype = '{fk.UpdateRule}' AND r.confdeltype = '{fk.DeleteRule}' AND r.cols = {TextArray([fk.Column])} "
               + $"AND r.pcols = {TextArray([fk.PrincipalColumn])} AND r.marker IS NULL, false)";

        /// <summary>
        /// True when r (the hop constraint) is a validated, immediate FK of the hop table to the hop principal that maps the hop column to the hop
        /// principal column, is not one of the removed names, and whose other columns are NOT NULL or coupled to the hop column by a listed CHECK.
        /// </summary>
        private static string HopHolds(RedundantForeignKey fk, Hop hop)
        {
            var coupled = fk.CouplingChecks.Where(c => c.Table == hop.Table && c.Columns.Contains(hop.Column)).SelectMany(c => c.Columns).Append(hop.Column).Distinct();
            return $"COALESCE(FOUND AND r.contype = 'f' AND r.convalidated AND NOT r.condeferrable AND r.confrelid = 'public.{hop.Principal}'::regclass "
                   + $"AND r.pcols[array_position(r.cols, {Lit(hop.Column)})] = {Lit(hop.PrincipalColumn)} "
                   + $"AND r.nullable_cols <@ {TextArray(coupled)} AND NOT ({Lit(hop.Constraint)} = ANY ({RemovedNames})), false)";
        }

        private static string CheckHolds(CouplingCheck check) => $"""
            EXISTS (SELECT 1 FROM pg_constraint c WHERE c.conname = {Lit(check.Name)} AND c.conrelid = 'public.{check.Table}'::regclass AND c.contype = 'c'
                    AND c.convalidated AND pg_get_constraintdef(c.oid) = {Lit(check.Definition.Trim())})
            """;

        /// <summary>Appends one message per broken hop or coupling check of the entry to <c>conflicts</c>.</summary>
        private static string CoverageChecks(RedundantForeignKey fk) => string.Join("\n", fk.Coverage.Select((hop, i) => $"""
                {Shape(hop.Constraint, hop.Table)} INTO r;
                IF NOT ({HopHolds(fk, hop)}) THEN
                    conflicts := conflicts || {Lit($"{fk.Name}: hop {i + 1} {hop.Constraint} ({hop.Table}.{hop.Column} -> {hop.Principal}.{hop.PrincipalColumn}) is missing, not validated, deferrable, not mapping or not covering")}::text;
                END IF;
            """).Concat(fk.CouplingChecks.Select(check => $"""
                IF NOT {CheckHolds(check)} THEN
                    conflicts := conflicts || {Lit($"{fk.Name}: coupling check {check.Name} is missing, not validated or has another definition")}::text;
                END IF;
            """)));

        private static string Block(string declarations, string body, string failure) => $"""
            DO $fkn$
            DECLARE r record; conflicts text[] := ARRAY[]::text[];{declarations}
            BEGIN
            {body}
                IF cardinality(conflicts) > 0 THEN RAISE EXCEPTION '{failure}: %', array_to_string(conflicts, '; '); END IF;
            END
            $fkn$;
            """;

        // ------------------------------------------------------------------ Up

        /// <summary>Every coverage chain holds and every constraint still present has exactly its expected definition; otherwise nothing is dropped.</summary>
        private static string UpGuard() => Block("", string.Join("\n", RedundantForeignKeys.Select(fk => $"""
                {CoverageChecks(fk)}
                {Shape(fk.Name, fk.Table)} INTO r;
                IF FOUND AND NOT ({Exact(fk)}) THEN conflicts := conflicts || {Lit($"{fk.Name}: definition differs from the expected one")}::text; END IF;
            """)), $"{Tag} refused, nothing was dropped");

        /// <summary>Drops the constraint when it still has its expected definition (absent: already done). RESTRICT, never CASCADE.</summary>
        private static string Drop(RedundantForeignKey fk) => $"""
            DO $fkn$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', '{LockTimeoutFor(fk.Table, fk.Principal)}', true);
                {Shape(fk.Name, fk.Table)} INTO r;
                IF NOT FOUND THEN RETURN; END IF;
                IF NOT ({Exact(fk)}) THEN RAISE EXCEPTION '{Tag}: {fk.Name} changed since the guard; stopped'; END IF;
                EXECUTE {Lit($"ALTER TABLE public.{fk.Table} DROP CONSTRAINT {Quote(fk.Name)} RESTRICT")};
            END
            $fkn$;
            """;

        /// <summary>No removed constraint is left and every coverage chain still holds, in the transaction that records the migration.</summary>
        private static string UpVerify() => Block("", string.Join("\n", RedundantForeignKeys.Select(fk => $"""
                IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(fk.Name)} AND conrelid = 'public.{fk.Table}'::regclass) THEN
                    conflicts := conflicts || {Lit($"{fk.Name}: still present")}::text;
                END IF;
                {CoverageChecks(fk)}
            """)), $"{Tag}: verification failed");

        // ------------------------------------------------------------------ Down

        /// <summary>Each name is free or holds exactly the previous definition (then kept); any other object with the name refuses the whole rollback.</summary>
        private static string DownGuard() => Block("", string.Join("\n", RedundantForeignKeys.Select(fk => $"""
                {Shape(fk.Name, fk.Table)} INTO r;
                IF FOUND AND NOT ({Exact(fk)}) THEN conflicts := conflicts || {Lit($"{fk.Name}: an object with this name exists with another definition")}::text; END IF;
                IF NOT FOUND AND EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(fk.Name)} AND connamespace = 'public'::regnamespace) THEN
                    conflicts := conflicts || {Lit($"{fk.Name}: name used by a constraint on another table")}::text;
                END IF;
                IF EXISTS (SELECT 1 FROM pg_class WHERE relname = {Lit(fk.Name)} AND relnamespace = 'public'::regnamespace) THEN
                    conflicts := conflicts || {Lit($"{fk.Name}: name used by a relation")}::text;
                END IF;
            """)), $"{Tag} Down refused, nothing was changed");

        private static string Rule(char rule) => rule switch
        {
            'r' => "RESTRICT", 'a' => "NO ACTION", 'c' => "CASCADE", 'n' => "SET NULL", 'd' => "SET DEFAULT",
            _ => throw new InvalidOperationException($"Unknown referential action {rule}"),
        };

        /// <summary>Re-adds the exact previous constraint NOT VALID (SHARE ROW EXCLUSIVE on both tables, no scan); an identical one is kept.</summary>
        private static string Restore(RedundantForeignKey fk) => $"""
            DO $fkn$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', '{LockTimeoutFor(fk.Table, fk.Principal)}', true);
                {Shape(fk.Name, fk.Table)} INTO r;
                IF FOUND THEN
                    IF NOT ({Exact(fk)}) THEN RAISE EXCEPTION '{Tag} Down: {fk.Name} changed since the check; stopped'; END IF;
                    RETURN;
                END IF;
                EXECUTE {Lit($"ALTER TABLE public.{fk.Table} ADD CONSTRAINT {Quote(fk.Name)} FOREIGN KEY ({fk.Column}) REFERENCES public.{fk.Principal} ({fk.PrincipalColumn}) "
                             + $"ON UPDATE {Rule(fk.UpdateRule)} ON DELETE {Rule(fk.DeleteRule)} NOT VALID")};
            END
            $fkn$;
            """;

        /// <summary>Validates the existing rows (SHARE UPDATE EXCLUSIVE on the child: reads and writes continue); a no-op once validated.</summary>
        private static string Validate(RedundantForeignKey fk) => $"""
            DO $fkn$
            BEGIN
                PERFORM set_config('lock_timeout', '{LockTimeoutFor(fk.Table, fk.Principal)}', true);
                IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(fk.Name)} AND conrelid = 'public.{fk.Table}'::regclass AND NOT convalidated) THEN
                    EXECUTE {Lit($"ALTER TABLE public.{fk.Table} VALIDATE CONSTRAINT {Quote(fk.Name)}")};
                END IF;
            END
            $fkn$;
            """;

        /// <summary>Every constraint is back, validated, with its exact previous definition; otherwise the rollback is not recorded.</summary>
        private static string DownVerify() => Block("", string.Join("\n", RedundantForeignKeys.Select(fk => $"""
                {Shape(fk.Name, fk.Table)} INTO r;
                IF NOT ({Exact(fk)} AND r.convalidated) THEN conflicts := conflicts || {Lit($"{fk.Name}: not restored")}::text; END IF;
            """)), $"{Tag} Down: verification failed");
    }
}
