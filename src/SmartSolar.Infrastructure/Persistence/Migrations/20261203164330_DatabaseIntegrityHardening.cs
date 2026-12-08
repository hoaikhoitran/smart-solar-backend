using Microsoft.EntityFrameworkCore.Migrations;
using static SmartSolar.Infrastructure.Persistence.IntegrityHardeningCatalog;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Database integrity hardening (2026-12-03; design: guides/database-architecture-audit/10_INTEGRITY_HARDENING_DDL.md, report: 14_…).
    /// Adds 16 parent unique keys and 26 cross-entity foreign keys (<see cref="IntegrityHardeningCatalog"/>) as raw SQL. The EF model does not change.
    /// <para>
    /// NOT atomic, by design: every DDL statement runs in its own autocommit transaction (CREATE INDEX CONCURRENTLY cannot run inside a transaction;
    /// ADD CONSTRAINT … NOT VALID and VALIDATE CONSTRAINT each keep their locks short). Only the final verification and the
    /// __EFMigrationsHistory row share one transaction, so the migration is recorded only when every object exists and is valid.
    /// </para>
    /// <para>
    /// Ownership (revision 2, 2026-12-04): every object this migration creates carries <see cref="IntegrityHardeningCatalog.OwnershipMarker"/> as its
    /// comment, set in the same transaction as the creation (constraints) or as the rename from the reserved build name (indexes are built CONCURRENTLY
    /// under <see cref="IntegrityHardeningCatalog.ParentKey.BuildName"/>, then renamed and marked in one transaction). An object that already existed
    /// under one of these names with the same definition is reused WITHOUT the marker, so Down keeps it. Down drops only marked objects, checks the
    /// definitions and dependencies of all 42 names before dropping anything, never uses CASCADE, and is recorded only when no marked object is left
    /// (same transaction as the removal of the history row).
    /// </para>
    /// <para>
    /// Safe to re-run after any interruption: a leftover build index is dropped and rebuilt, a constraint still NOT VALID is validated, and any object
    /// with one of these names but another definition (or an INVALID index without the marker) stops the migration with an explicit error. Every DDL
    /// statement waits at most <see cref="IntegrityHardeningCatalog.LockTimeout"/> for its locks; this bounds each lock wait, not the duration of the
    /// index builds or validations.
    /// </para>
    /// </summary>
    public partial class DatabaseIntegrityHardening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Phase 1: parent keys (outside any transaction, one statement per command).
            foreach (var key in Keys)
            {
                migrationBuilder.Sql(PrepareKey(key), suppressTransaction: true);
                migrationBuilder.Sql($"SET lock_timeout = '{LockTimeout}';", suppressTransaction: true);
                // A leftover of an interrupted build (valid or INVALID) belongs to this migration (reserved name): dropped, then rebuilt.
                migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS public.{key.BuildName};", suppressTransaction: true);
                migrationBuilder.Sql($"CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS {key.BuildName} ON public.{key.Table} ({string.Join(", ", key.Columns)});",
                    suppressTransaction: true);
                migrationBuilder.Sql("RESET lock_timeout;", suppressTransaction: true);
                migrationBuilder.Sql(FinalizeKey(key), suppressTransaction: true);
                // Still present only when an index named key.Name already existed (reused as is): the redundant build is removed.
                migrationBuilder.Sql($"SET lock_timeout = '{LockTimeout}';", suppressTransaction: true);
                migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS public.{key.BuildName};", suppressTransaction: true);
                migrationBuilder.Sql("RESET lock_timeout;", suppressTransaction: true);
                migrationBuilder.Sql(CheckKey(key), suppressTransaction: true);
            }

            // Phase 2: constraints added NOT VALID and marked (brief SHARE ROW EXCLUSIVE locks, no scan), each in its own transaction.
            foreach (var fk in ForeignKeys) migrationBuilder.Sql(AddForeignKey(fk), suppressTransaction: true);

            // Phase 3: validation of the existing rows (SHARE UPDATE EXCLUSIVE: reads and writes continue), each in its own transaction.
            foreach (var fk in ForeignKeys) migrationBuilder.Sql(Validate(fk), suppressTransaction: true);

            // Final verification, in the same transaction as the __EFMigrationsHistory row.
            migrationBuilder.Sql(VerifyAll());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 1. Non-destructive check of all 42 names first: any conflict stops the rollback before anything is dropped.
            migrationBuilder.Sql(DownGuard(), suppressTransaction: true);

            // 2. Constraints created by this migration (marked), in reverse order; RESTRICT, never CASCADE.
            foreach (var fk in ForeignKeys.Reverse()) migrationBuilder.Sql(DropOwnedForeignKey(fk), suppressTransaction: true);

            // 3. Keys created by this migration: renamed back to the reserved build name (only when marked, unchanged and unused), then dropped CONCURRENTLY.
            migrationBuilder.Sql($"SET lock_timeout = '{LockTimeout}';", suppressTransaction: true);
            foreach (var key in Keys.Reverse())
            {
                migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS public.{key.BuildName};", suppressTransaction: true);
                migrationBuilder.Sql(ReleaseOwnedKey(key), suppressTransaction: true);
                migrationBuilder.Sql($"DROP INDEX CONCURRENTLY IF EXISTS public.{key.BuildName};", suppressTransaction: true);
            }
            migrationBuilder.Sql("RESET lock_timeout;", suppressTransaction: true);

            // 4. No marked object and no build index left, in the same transaction as the removal of the history row.
            migrationBuilder.Sql(DownVerify());
        }

        private static string TextArray(IEnumerable<string> values) => $"ARRAY[{string.Join(", ", values.Select(v => $"'{v}'"))}]::text[]";

        private const string IndexShape = """
            SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
                   ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
                         JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
                   obj_description(c.oid, 'pg_class') AS marker
            FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid
            """;

        private static string Mismatch(ParentKey key)
            => $"r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM '{key.Table}' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index "
               + $"OR r.columns IS DISTINCT FROM {TextArray(key.Columns)}";

        private static string Owned => $"r.marker IS NOT DISTINCT FROM '{OwnershipMarker}'";

        private static string Exists(string relation) => $"EXISTS (SELECT 1 FROM pg_class WHERE relname = '{relation}' AND relnamespace = 'public'::regnamespace)";

        /// <summary>Before the build: an index already named key.Name must have the expected definition and be valid (then reused); the build name must be an index.</summary>
        private static string PrepareKey(ParentKey key) => $"""
            DO $hardening$
            DECLARE r record;
            BEGIN
                {IndexShape} INTO r WHERE c.relname = '{key.Name}' AND c.relnamespace = 'public'::regnamespace;
                IF FOUND THEN
                    IF {Mismatch(key)} THEN
                        RAISE EXCEPTION 'DatabaseIntegrityHardening: public.{key.Name} already exists with a different definition; resolve it manually before retrying';
                    END IF;
                    IF NOT r.indisvalid THEN
                        -- This migration never builds under the final name, so an INVALID index there is not its own: never dropped automatically.
                        RAISE EXCEPTION 'DatabaseIntegrityHardening: public.{key.Name} exists but is INVALID and was not created by this migration; resolve it manually before retrying';
                    END IF;
                END IF;
                {IndexShape} INTO r WHERE c.relname = '{key.BuildName}' AND c.relnamespace = 'public'::regnamespace;
                IF FOUND AND r.relkind IS DISTINCT FROM 'i' THEN
                    RAISE EXCEPTION 'DatabaseIntegrityHardening: public.{key.BuildName} (reserved build name) is not an index; resolve it manually before retrying';
                END IF;
            END
            $hardening$;
            """;

        /// <summary>After the build: when no relation is named key.Name, the build is renamed to it and marked, in one transaction.</summary>
        private static string FinalizeKey(ParentKey key) => $"""
            DO $hardening$
            DECLARE r record;
            BEGIN
                {IndexShape} INTO r WHERE c.relname = '{key.BuildName}' AND c.relnamespace = 'public'::regnamespace;
                IF NOT FOUND OR NOT r.indisvalid OR {Mismatch(key)} THEN
                    RAISE EXCEPTION 'DatabaseIntegrityHardening: public.{key.BuildName} is missing, invalid or different after its build; re-run the migration';
                END IF;
                IF NOT {Exists(key.Name)} THEN
                    PERFORM set_config('lock_timeout', '{LockTimeout}', true);
                    EXECUTE 'ALTER INDEX public.{key.BuildName} RENAME TO {key.Name}';
                    EXECUTE 'COMMENT ON INDEX public.{key.Name} IS ''{OwnershipMarker}''';
                END IF;
            END
            $hardening$;
            """;

        /// <summary>The key exists, is valid and has the expected definition; no build index is left.</summary>
        private static string CheckKey(ParentKey key) => $"""
            DO $hardening$
            DECLARE r record;
            BEGIN
                {IndexShape} INTO r WHERE c.relname = '{key.Name}' AND c.relnamespace = 'public'::regnamespace;
                IF NOT FOUND OR NOT r.indisvalid OR {Mismatch(key)} OR {Exists(key.BuildName)} THEN
                    RAISE EXCEPTION 'DatabaseIntegrityHardening: public.{key.Name} is missing, invalid or different after its build; re-run the migration';
                END IF;
            END
            $hardening$;
            """;

        private static string ConstraintShape(ForeignKey fk) => $"""
            SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
                   ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
                         JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
                   ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
                         JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
                   obj_description(k.oid, 'pg_constraint') AS marker
            FROM pg_constraint k WHERE k.conname = '{fk.Name}' AND k.conrelid = 'public.{fk.Table}'::regclass
            """;

        private static string ConstraintMismatch(ForeignKey fk)
            => $"r.contype <> 'f' OR r.confrelid <> 'public.{fk.Principal}'::regclass OR r.condeferrable <> {(fk.Deferred ? "true" : "false")} "
               + $"OR r.condeferred <> {(fk.Deferred ? "true" : "false")} OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' "
               + $"OR r.columns IS DISTINCT FROM {TextArray(fk.Columns)} OR r.principal_columns IS DISTINCT FROM {TextArray(fk.PrincipalColumns)}";

        /// <summary>Adds the constraint NOT VALID and marks it (one transaction), keeps an identical one, refuses a different one with the same name.</summary>
        private static string AddForeignKey(ForeignKey fk) => $"""
            DO $hardening$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', '{LockTimeout}', true);
                {ConstraintShape(fk)} INTO r;
                IF NOT FOUND THEN
                    EXECUTE 'ALTER TABLE public.{fk.Table} ADD CONSTRAINT {fk.Name} FOREIGN KEY ({string.Join(", ", fk.Columns)}) '
                         || 'REFERENCES public.{fk.Principal} ({string.Join(", ", fk.PrincipalColumns)}){(fk.Deferred ? " DEFERRABLE INITIALLY DEFERRED" : "")} NOT VALID';
                    EXECUTE 'COMMENT ON CONSTRAINT {fk.Name} ON public.{fk.Table} IS ''{OwnershipMarker}''';
                ELSIF {ConstraintMismatch(fk)} THEN
                    RAISE EXCEPTION 'DatabaseIntegrityHardening: constraint {fk.Name} already exists with a different definition; resolve it manually before retrying';
                END IF;
            END
            $hardening$;
            """;

        /// <summary>Validates the existing rows when the constraint is still NOT VALID (a no-op on retry once validated).</summary>
        private static string Validate(ForeignKey fk) => $"""
            DO $hardening$
            BEGIN
                PERFORM set_config('lock_timeout', '{LockTimeout}', true);
                IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = '{fk.Name}' AND conrelid = 'public.{fk.Table}'::regclass AND NOT convalidated) THEN
                    EXECUTE 'ALTER TABLE public.{fk.Table} VALIDATE CONSTRAINT {fk.Name}';
                END IF;
            END
            $hardening$;
            """;

        /// <summary>Every key valid with its definition and every constraint validated with its definition, or the migration is not recorded.</summary>
        private static string VerifyAll()
        {
            var checks = Keys.Select(key => $"""
                    {IndexShape} INTO r WHERE c.relname = '{key.Name}' AND c.relnamespace = 'public'::regnamespace;
                    IF NOT FOUND OR NOT r.indisvalid OR {Mismatch(key)} THEN RAISE EXCEPTION 'DatabaseIntegrityHardening: key {key.Name} is not in place'; END IF;
                    IF {Exists(key.BuildName)} THEN RAISE EXCEPTION 'DatabaseIntegrityHardening: build index {key.BuildName} is still present'; END IF;
                """).Concat(ForeignKeys.Select(fk => $"""
                    {ConstraintShape(fk)} INTO r;
                    IF NOT FOUND OR NOT r.convalidated OR {ConstraintMismatch(fk)} THEN RAISE EXCEPTION 'DatabaseIntegrityHardening: constraint {fk.Name} is not in place'; END IF;
                """));
            return $"""
                DO $hardening$
                DECLARE r record;
                BEGIN
                {string.Join("\n", checks)}
                END
                $hardening$;
                """;
        }

        // ------------------------------------------------------------------ Down

        /// <summary>Objects that depend on a constraint of this migration, other than its own internal (RI) triggers.</summary>
        private const string ConstraintDependents = """
            ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
                  WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'))
            """;

        /// <summary>Objects that depend on a key, other than the marked constraints of this migration (which Down drops first).</summary>
        private static string KeyDependents => $"""
            ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
                  WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
                    AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
                        SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY ({TextArray(ForeignKeys.Select(f => f.Name))})
                          AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM '{OwnershipMarker}')))
            """;

        /// <summary>Checks all 42 names before any drop; collects every conflict and refuses the whole rollback if there is one.</summary>
        private static string DownGuard()
        {
            var checks = ForeignKeys.Select(fk => $"""
                    {ConstraintShape(fk)} INTO r;
                    IF FOUND AND {Owned} THEN
                        IF {ConstraintMismatch(fk)} THEN conflicts := conflicts || 'constraint {fk.Name}: marked but its definition changed'::text; END IF;
                        deps := {ConstraintDependents};
                        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint {fk.Name}: used by ' || array_to_string(deps, ', ')); END IF;
                    ELSIF FOUND THEN
                        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint {fk.Name} was not created by this migration; kept';
                    END IF;
                """).Concat(Keys.Select(key => $"""
                    {IndexShape} INTO r WHERE c.relname = '{key.Name}' AND c.relnamespace = 'public'::regnamespace;
                    IF FOUND AND {Owned} THEN
                        IF NOT r.indisvalid OR {Mismatch(key)} THEN conflicts := conflicts || 'index {key.Name}: marked but invalid or its definition changed'::text; END IF;
                        deps := {KeyDependents};
                        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index {key.Name}: used by ' || array_to_string(deps, ', ')); END IF;
                    ELSIF FOUND THEN
                        RAISE NOTICE 'DatabaseIntegrityHardening Down: index {key.Name} was not created by this migration; kept';
                    END IF;
                    {IndexShape} INTO r WHERE c.relname = '{key.BuildName}' AND c.relnamespace = 'public'::regnamespace;
                    IF FOUND THEN
                        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation {key.BuildName}: reserved build name used by a non-index relation'::text; END IF;
                        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
                        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index {key.BuildName}: used by ' || array_to_string(deps, ', ')); END IF;
                    END IF;
                """));
            return $"""
                DO $hardening$
                DECLARE r record; deps text[]; conflicts text[] := ARRAY[]::text[];
                BEGIN
                {string.Join("\n", checks)}
                    IF cardinality(conflicts) > 0 THEN
                        RAISE EXCEPTION 'DatabaseIntegrityHardening Down refused, nothing was dropped: %', array_to_string(conflicts, '; ');
                    END IF;
                END
                $hardening$;
                """;
        }

        /// <summary>Drops the constraint only when it is marked and unchanged (re-checked at drop time); RESTRICT, never CASCADE.</summary>
        private static string DropOwnedForeignKey(ForeignKey fk) => $"""
            DO $hardening$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', '{LockTimeout}', true);
                {ConstraintShape(fk)} INTO r;
                IF NOT FOUND OR NOT ({Owned}) THEN RETURN; END IF;
                IF {ConstraintMismatch(fk)} THEN
                    RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint {fk.Name} changed since the check; stopped';
                END IF;
                EXECUTE 'ALTER TABLE public.{fk.Table} DROP CONSTRAINT {fk.Name} RESTRICT';
            END
            $hardening$;
            """;

        /// <summary>Renames a marked, unchanged and unused key back to its reserved build name, so that the next statement drops it CONCURRENTLY.</summary>
        private static string ReleaseOwnedKey(ParentKey key) => $"""
            DO $hardening$
            DECLARE r record; deps text[];
            BEGIN
                {IndexShape} INTO r WHERE c.relname = '{key.Name}' AND c.relnamespace = 'public'::regnamespace;
                IF NOT FOUND OR NOT ({Owned}) THEN RETURN; END IF;
                deps := {KeyDependents};
                IF NOT r.indisvalid OR {Mismatch(key)} OR cardinality(deps) > 0 THEN
                    RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index {key.Name} changed or is in use since the check; stopped';
                END IF;
                PERFORM set_config('lock_timeout', '{LockTimeout}', true);
                EXECUTE 'ALTER INDEX public.{key.Name} RENAME TO {key.BuildName}';
            END
            $hardening$;
            """;

        /// <summary>No marked object and no build index remains; otherwise the rollback is not recorded.</summary>
        private static string DownVerify()
        {
            var checks = ForeignKeys.Select(fk => $"""
                    {ConstraintShape(fk)} INTO r;
                    IF FOUND AND {Owned} THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint {fk.Name} is still present'; END IF;
                """).Concat(Keys.Select(key => $"""
                    {IndexShape} INTO r WHERE c.relname = '{key.Name}' AND c.relnamespace = 'public'::regnamespace;
                    IF FOUND AND {Owned} THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index {key.Name} is still present'; END IF;
                    IF {Exists(key.BuildName)} THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index {key.BuildName} is still present'; END IF;
                """));
            return $"""
                DO $hardening$
                DECLARE r record;
                BEGIN
                {string.Join("\n", checks)}
                END
                $hardening$;
                """;
        }
    }
}
