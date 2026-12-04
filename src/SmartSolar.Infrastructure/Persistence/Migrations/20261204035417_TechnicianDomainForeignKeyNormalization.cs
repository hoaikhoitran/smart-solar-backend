﻿using Microsoft.EntityFrameworkCore.Migrations;
using static SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Retargets the 8 <see cref="ForeignKeyNormalizationCatalog.RetargetedForeignKeys"/> from user_account(id) to technician_profile(user_id), the
    /// profile's primary key. Each constraint keeps its name (including EF-truncated names ending in '~'), column, ON DELETE RESTRICT, ON UPDATE NO ACTION,
    /// MATCH SIMPLE and indexes; nullability is unchanged. EF's own DropForeignKey + AddForeignKey is replaced, because it would leave the column
    /// unprotected in between and validate under ACCESS EXCLUSIVE.
    /// <para>
    /// Up: a guard refuses before any DDL when a constraint has an unexpected definition, a reserved build name is taken, or any non-null value in the
    /// 8 columns has no technician_profile row (counts only; no data is changed). Per constraint: the new definition is added NOT VALID under
    /// <see cref="ForeignKeyNormalizationCatalog.RetargetedForeignKey.TempName"/> and marked <see cref="ForeignKeyNormalizationCatalog.RetargetMarker"/>
    /// (one transaction), validated (reads and writes continue), then swapped in one short transaction: DROP of the old constraint (RESTRICT) and
    /// RENAME of the build to the final name. Every DDL statement runs with a lock_timeout (shorter when user_account is locked). The verification
    /// shares the __EFMigrationsHistory transaction.
    /// </para>
    /// <para>
    /// Down mirrors Up and reverts only constraints carrying the marker; the restored constraint has the exact previous definition and no comment.
    /// Both directions are re-runnable after an interruption: a marked build of either direction left under the reserved name is this migration's own
    /// and is reused or removed.
    /// </para>
    /// </summary>
    public partial class TechnicianDomainForeignKeyNormalization : Migration
    {
        private const string Tag = "TechnicianDomainForeignKeyNormalization";
        private const string Old = RetargetedForeignKey.OldPrincipal, OldCol = RetargetedForeignKey.OldPrincipalColumn;
        private const string New = RetargetedForeignKey.NewPrincipal, NewCol = RetargetedForeignKey.NewPrincipalColumn;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(UpGuard(), suppressTransaction: true);
            foreach (var fk in RetargetedForeignKeys) migrationBuilder.Sql(BuildTemp(fk, to: New, toMarker: RetargetMarker, fromMarker: null), suppressTransaction: true);
            foreach (var fk in RetargetedForeignKeys) migrationBuilder.Sql(ValidateTemp(fk), suppressTransaction: true);
            foreach (var fk in RetargetedForeignKeys) migrationBuilder.Sql(Swap(fk, to: New, toMarker: RetargetMarker, fromMarker: null), suppressTransaction: true);
            migrationBuilder.Sql(Verify(New, RetargetMarker, "Up"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DownGuard(), suppressTransaction: true);
            foreach (var fk in RetargetedForeignKeys.Reverse()) migrationBuilder.Sql(BuildTemp(fk, to: Old, toMarker: RetargetRollbackMarker, fromMarker: RetargetMarker), suppressTransaction: true);
            foreach (var fk in RetargetedForeignKeys.Reverse()) migrationBuilder.Sql(ValidateTemp(fk), suppressTransaction: true);
            foreach (var fk in RetargetedForeignKeys.Reverse()) migrationBuilder.Sql(Swap(fk, to: Old, toMarker: RetargetRollbackMarker, fromMarker: RetargetMarker), suppressTransaction: true);
            migrationBuilder.Sql(Verify(Old, null, "Down"));
        }

        private static string Lit(string value) => "'" + value.Replace("'", "''") + "'";

        private static string Other(string principal) => principal == New ? Old : New;

        private static string Col(string principal) => principal == New ? NewCol : OldCol;

        private static string OtherMarker(string marker) => marker == RetargetMarker ? RetargetRollbackMarker : RetargetMarker;

        private static string Shape(string name, string table) => $"""
            SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
                   ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(n, o) JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.n ORDER BY x.o) AS cols,
                   ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(n, o) JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.n ORDER BY x.o) AS pcols,
                   obj_description(k.oid, 'pg_constraint') AS marker
            FROM pg_constraint k WHERE k.conname = {Lit(name)} AND k.conrelid = 'public.{table}'::regclass
            """;

        /// <summary>True when r (FOUND) is exactly the single-column FK to principal with the catalog rules and the given comment (null: none).</summary>
        private static string Is(RetargetedForeignKey fk, string principal, string marker)
            => $"COALESCE(FOUND AND r.contype = 'f' AND r.confrelid = 'public.{principal}'::regclass AND NOT r.condeferrable AND r.confmatchtype = 's' "
               + $"AND r.confupdtype = '{RetargetedForeignKey.UpdateRule}' AND r.confdeltype = '{RetargetedForeignKey.DeleteRule}' "
               + $"AND r.cols = ARRAY[{Lit(fk.Column)}]::text[] AND r.pcols = ARRAY[{Lit(Col(principal))}]::text[] "
               + $"AND r.marker IS NOT DISTINCT FROM {(marker is null ? "NULL" : Lit(marker))}, false)";

        private static string Block(string declarations, string body, string failure) => $"""
            DO $fkn$
            DECLARE r record; conflicts text[] := ARRAY[]::text[];{declarations}
            BEGIN
            {body}
                IF cardinality(conflicts) > 0 THEN RAISE EXCEPTION '{failure}: %', array_to_string(conflicts, '; '); END IF;
            END
            $fkn$;
            """;

        private static string TempChecks(RetargetedForeignKey fk) => $"""
                {Shape(fk.TempName, fk.Table)} INTO r;
                IF FOUND AND NOT ({Is(fk, New, RetargetMarker)}) AND NOT ({Is(fk, Old, RetargetRollbackMarker)}) THEN
                    conflicts := conflicts || {Lit($"{fk.TempName}: reserved name used by another constraint")}::text;
                END IF;
                IF NOT FOUND AND EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(fk.TempName)} AND connamespace = 'public'::regnamespace) THEN
                    conflicts := conflicts || {Lit($"{fk.TempName}: reserved name used on another table")}::text;
                END IF;
                IF EXISTS (SELECT 1 FROM pg_class WHERE relname = {Lit(fk.TempName)} AND relnamespace = 'public'::regnamespace) THEN
                    conflicts := conflicts || {Lit($"{fk.TempName}: reserved name used by a relation")}::text;
                END IF;
            """;

        // ------------------------------------------------------------------ guards

        private static string UpGuard() => Block(" n bigint;", string.Join("\n", RetargetedForeignKeys.Select(fk => $"""
                {Shape(fk.Name, fk.Table)} INTO r;
                IF NOT ({Is(fk, Old, null)} AND r.convalidated) AND NOT ({Is(fk, New, RetargetMarker)}) THEN
                    conflicts := conflicts || {Lit($"{fk.Name}: neither the expected previous definition nor this migration's retargeted one")}::text;
                END IF;
                {TempChecks(fk)}
                SELECT count(*) INTO n FROM public.{fk.Table} t
                WHERE t.{fk.Column} IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public.{New} p WHERE p.{NewCol} = t.{fk.Column});
                IF n > 0 THEN conflicts := conflicts || ({Lit($"{fk.Table}.{fk.Column}: ")} || n || ' row(s) reference a user without technician_profile'); END IF;
            """)) + SourceAppointmentCheck, $"{Tag} refused, nothing was changed");

        /// <summary>
        /// The two technician_appointment columns stay on user_account (blocked), but onsite_survey_report.technician_user_id is copied from
        /// assigned_technician_user_id and the overtime worker writes technician_schedule_conflict rows for reserved holders. A non-cancelled
        /// appointment held by a user without technician_profile would make those later writes fail, so the migration refuses instead (counts only).
        /// Current code cannot create such an appointment (eligibility requires a profile); this protects against legacy rows.
        /// </summary>
        private const string SourceAppointmentCheck = """

                SELECT count(*) INTO n FROM public.technician_appointment a
                WHERE a.status <> 'CANCELLED'
                  AND ((a.assigned_technician_user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public.technician_profile p WHERE p.user_id = a.assigned_technician_user_id))
                    OR (a.reserved_technician_user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public.technician_profile p WHERE p.user_id = a.reserved_technician_user_id)));
                IF n > 0 THEN conflicts := conflicts || ('technician_appointment: ' || n || ' non-cancelled appointment(s) held by a user without technician_profile'); END IF;
            """;

        private static string DownGuard() => Block("", string.Join("\n", RetargetedForeignKeys.Select(fk => $"""
                {Shape(fk.Name, fk.Table)} INTO r;
                IF {Is(fk, New, null)} THEN
                    conflicts := conflicts || {Lit($"{fk.Name}: retargeted but not by this migration (no marker); not reverted")}::text;
                ELSIF NOT ({Is(fk, New, RetargetMarker)}) AND NOT ({Is(fk, Old, null)}) THEN
                    conflicts := conflicts || {Lit($"{fk.Name}: unexpected definition")}::text;
                END IF;
                {TempChecks(fk)}
            """)), $"{Tag} Down refused, nothing was changed");

        // ------------------------------------------------------------------ steps

        /// <summary>
        /// While the final name still holds the definition being replaced: removes a marked build of the other direction (left by an interrupted run),
        /// keeps a build of this direction, otherwise adds the target definition NOT VALID under the reserved name and marks it (one transaction).
        /// </summary>
        private static string BuildTemp(RetargetedForeignKey fk, string to, string toMarker, string fromMarker) => $"""
            DO $fkn$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', '{LockTimeoutFor(fk.Table, to)}', true);
                {Shape(fk.Name, fk.Table)} INTO r;
                IF NOT ({Is(fk, Other(to), fromMarker)}) THEN RETURN; END IF;
                {Shape(fk.TempName, fk.Table)} INTO r;
                IF {Is(fk, to, toMarker)} THEN RETURN; END IF;
                IF {Is(fk, Other(to), OtherMarker(toMarker))} THEN
                    EXECUTE {Lit($"ALTER TABLE public.{fk.Table} DROP CONSTRAINT {Quote(fk.TempName)} RESTRICT")};
                ELSIF FOUND THEN
                    RAISE EXCEPTION '{Tag}: {fk.TempName} changed since the guard; stopped';
                END IF;
                EXECUTE {Lit($"ALTER TABLE public.{fk.Table} ADD CONSTRAINT {Quote(fk.TempName)} FOREIGN KEY ({fk.Column}) REFERENCES public.{to} ({Col(to)}) "
                             + "ON UPDATE NO ACTION ON DELETE RESTRICT NOT VALID")};
                EXECUTE {Lit($"COMMENT ON CONSTRAINT {Quote(fk.TempName)} ON public.{fk.Table} IS {Lit(toMarker)}")};
            END
            $fkn$;
            """;

        /// <summary>SHARE UPDATE EXCLUSIVE on the child (reads and writes continue); a no-op once validated or when there is no build.</summary>
        private static string ValidateTemp(RetargetedForeignKey fk) => $"""
            DO $fkn$
            BEGIN
                PERFORM set_config('lock_timeout', '{LockTimeoutFor(fk.Table, New)}', true);
                IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(fk.TempName)} AND conrelid = 'public.{fk.Table}'::regclass AND NOT convalidated) THEN
                    EXECUTE {Lit($"ALTER TABLE public.{fk.Table} VALIDATE CONSTRAINT {Quote(fk.TempName)}")};
                END IF;
            END
            $fkn$;
            """;

        /// <summary>
        /// One short transaction (ACCESS EXCLUSIVE on the child, user_account and technician_profile, bounded by lock_timeout): the old definition is
        /// dropped RESTRICT and the validated build takes the final name with its final comment (Up: marker; Down: none).
        /// </summary>
        private static string Swap(RetargetedForeignKey fk, string to, string toMarker, string fromMarker) => $"""
            DO $fkn$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', '{UserAccountLockTimeout}', true);
                {Shape(fk.TempName, fk.Table)} INTO r;
                IF NOT FOUND THEN RETURN; END IF;
                IF {Is(fk, Other(to), OtherMarker(toMarker))} THEN
                    EXECUTE {Lit($"ALTER TABLE public.{fk.Table} DROP CONSTRAINT {Quote(fk.TempName)} RESTRICT")};
                    RETURN;
                END IF;
                IF NOT ({Is(fk, to, toMarker)} AND r.convalidated) THEN RAISE EXCEPTION '{Tag}: {fk.TempName} is not the validated build; stopped'; END IF;
                {Shape(fk.Name, fk.Table)} INTO r;
                IF {Is(fk, Other(to), fromMarker)} THEN
                    EXECUTE {Lit($"ALTER TABLE public.{fk.Table} DROP CONSTRAINT {Quote(fk.Name)} RESTRICT")};
                ELSIF FOUND THEN
                    RAISE EXCEPTION '{Tag}: {fk.Name} changed since the guard; stopped';
                END IF;
                EXECUTE {Lit($"ALTER TABLE public.{fk.Table} RENAME CONSTRAINT {Quote(fk.TempName)} TO {Quote(fk.Name)}")};
                EXECUTE {Lit($"COMMENT ON CONSTRAINT {Quote(fk.Name)} ON public.{fk.Table} IS {(to == New ? Lit(RetargetMarker) : "NULL")}")};
            END
            $fkn$;
            """;

        private static string Verify(string principal, string marker, string direction) => Block("", string.Join("\n", RetargetedForeignKeys.Select(fk => $"""
                {Shape(fk.Name, fk.Table)} INTO r;
                IF NOT ({Is(fk, principal, marker)} AND r.convalidated) THEN conflicts := conflicts || {Lit($"{fk.Name}: not in place")}::text; END IF;
                IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(fk.TempName)} AND connamespace = 'public'::regnamespace) THEN
                    conflicts := conflicts || {Lit($"{fk.TempName}: still present")}::text;
                END IF;
            """)), $"{Tag} {direction}: verification failed");
    }
}
