using static SmartSolar.Infrastructure.Persistence.ForeignKeyNormalizationCatalog;

namespace SmartSolar.Infrastructure.Persistence;

/// <summary>
/// SQL of the extended retarget migrations (<see cref="ForeignKeyNormalizationCatalog.RetargetPlan"/>): the same build / validate / swap pattern as
/// <c>TechnicianDomainForeignKeyNormalization</c>, parameterized by the new principal. Per constraint: the new definition is added NOT VALID under the
/// reserved <see cref="ForeignKeyNormalizationCatalog.DomainRetarget.TempName"/> with the plan's marker (one transaction), validated (reads and writes
/// continue), then swapped in one short transaction (DROP RESTRICT of the old constraint, RENAME of the build). Every DDL statement runs with a
/// lock_timeout. Down reverts only constraints carrying the plan's marker. Both directions are re-runnable after an interruption. Counts only; no data
/// is read into the output or changed.
/// </summary>
internal static class ForeignKeyRetargetSql
{
    private const string Old = RetargetPlan.OldPrincipal, OldCol = RetargetPlan.OldPrincipalColumn, NewCol = RetargetPlan.NewPrincipalColumn;

    private static string Lit(string value) => "'" + value.Replace("'", "''") + "'";

    private static string Col(RetargetPlan plan, string principal) => principal == plan.NewPrincipal ? NewCol : OldCol;

    private static string Other(RetargetPlan plan, string principal) => principal == plan.NewPrincipal ? Old : plan.NewPrincipal;

    private static string OtherMarker(RetargetPlan plan, string marker) => marker == plan.Marker ? plan.RollbackMarker : plan.Marker;

    private static string Shape(string name, string table) => $"""
        SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
               ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(n, o) JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.n ORDER BY x.o) AS cols,
               ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(n, o) JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.n ORDER BY x.o) AS pcols,
               obj_description(k.oid, 'pg_constraint') AS marker
        FROM pg_constraint k WHERE k.conname = {Lit(name)} AND k.conrelid = 'public.{table}'::regclass
        """;

    /// <summary>True when r (FOUND) is exactly the single-column FK to principal with the catalog rules and the given comment (null: none).</summary>
    private static string Is(RetargetPlan plan, DomainRetarget fk, string principal, string? marker)
        => $"COALESCE(FOUND AND r.contype = 'f' AND r.confrelid = 'public.{principal}'::regclass AND NOT r.condeferrable AND r.confmatchtype = 's' "
           + $"AND r.confupdtype = '{RetargetPlan.UpdateRule}' AND r.confdeltype = '{RetargetPlan.DeleteRule}' "
           + $"AND r.cols = ARRAY[{Lit(fk.Column)}]::text[] AND r.pcols = ARRAY[{Lit(Col(plan, principal))}]::text[] "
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

    private static string TempChecks(RetargetPlan plan, DomainRetarget fk) => $"""
            {Shape(fk.TempName, fk.Table)} INTO r;
            IF FOUND AND NOT ({Is(plan, fk, plan.NewPrincipal, plan.Marker)}) AND NOT ({Is(plan, fk, Old, plan.RollbackMarker)}) THEN
                conflicts := conflicts || {Lit($"{fk.TempName}: reserved name used by another constraint")}::text;
            END IF;
            IF NOT FOUND AND EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(fk.TempName)} AND connamespace = 'public'::regnamespace) THEN
                conflicts := conflicts || {Lit($"{fk.TempName}: reserved name used on another table")}::text;
            END IF;
            IF EXISTS (SELECT 1 FROM pg_class WHERE relname = {Lit(fk.TempName)} AND relnamespace = 'public'::regnamespace) THEN
                conflicts := conflicts || {Lit($"{fk.TempName}: reserved name used by a relation")}::text;
            END IF;
        """;

    /// <summary>Refuses before any DDL: unexpected definitions, taken reserved names, or a value without a row in the new principal (counted).</summary>
    public static string UpGuard(RetargetPlan plan, string extraChecks = "") => Block(" n bigint;", string.Join("\n", plan.Keys.Select(fk => $"""
            {Shape(fk.Name, fk.Table)} INTO r;
            IF NOT ({Is(plan, fk, Old, null)} AND r.convalidated) AND NOT ({Is(plan, fk, plan.NewPrincipal, plan.Marker)}) THEN
                conflicts := conflicts || {Lit($"{fk.Name}: neither the expected previous definition nor this migration's retargeted one")}::text;
            END IF;
            {TempChecks(plan, fk)}
            SELECT count(*) INTO n FROM public.{fk.Table} t
            WHERE t.{fk.Column} IS NOT NULL AND NOT EXISTS (SELECT 1 FROM public.{plan.NewPrincipal} p WHERE p.{NewCol} = t.{fk.Column});
            IF n > 0 THEN conflicts := conflicts || ({Lit($"{fk.Table}.{fk.Column}: ")} || n || {Lit($" row(s) reference a user without {plan.NewPrincipal}")}); END IF;
        """)) + extraChecks, $"{plan.Tag} refused, nothing was changed");

    public static string DownGuard(RetargetPlan plan, string extraChecks = "") => Block("", string.Join("\n", plan.Keys.Select(fk => $"""
            {Shape(fk.Name, fk.Table)} INTO r;
            IF {Is(plan, fk, plan.NewPrincipal, null)} THEN
                conflicts := conflicts || {Lit($"{fk.Name}: retargeted but not by this migration (no marker); not reverted")}::text;
            ELSIF NOT ({Is(plan, fk, plan.NewPrincipal, plan.Marker)}) AND NOT ({Is(plan, fk, Old, null)}) THEN
                conflicts := conflicts || {Lit($"{fk.Name}: unexpected definition")}::text;
            END IF;
            {TempChecks(plan, fk)}
        """)) + extraChecks, $"{plan.Tag} Down refused, nothing was changed");

    /// <summary>
    /// While the final name still holds the definition being replaced: removes a marked build of the other direction (left by an interrupted run),
    /// keeps a build of this direction, otherwise adds the target definition NOT VALID under the reserved name and marks it (one transaction).
    /// </summary>
    public static string BuildTemp(RetargetPlan plan, DomainRetarget fk, bool up)
    {
        var to = up ? plan.NewPrincipal : Old;
        var toMarker = up ? plan.Marker : plan.RollbackMarker;
        string? fromMarker = up ? null : plan.Marker;
        return $"""
            DO $fkn$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', '{LockTimeoutFor(fk.Table, to)}', true);
                {Shape(fk.Name, fk.Table)} INTO r;
                IF NOT ({Is(plan, fk, Other(plan, to), fromMarker)}) THEN RETURN; END IF;
                {Shape(fk.TempName, fk.Table)} INTO r;
                IF {Is(plan, fk, to, toMarker)} THEN RETURN; END IF;
                IF {Is(plan, fk, Other(plan, to), OtherMarker(plan, toMarker))} THEN
                    EXECUTE {Lit($"ALTER TABLE public.{fk.Table} DROP CONSTRAINT {Quote(fk.TempName)} RESTRICT")};
                ELSIF FOUND THEN
                    RAISE EXCEPTION '{plan.Tag}: {fk.TempName} changed since the guard; stopped';
                END IF;
                EXECUTE {Lit($"ALTER TABLE public.{fk.Table} ADD CONSTRAINT {Quote(fk.TempName)} FOREIGN KEY ({fk.Column}) REFERENCES public.{to} ({Col(plan, to)}) "
                             + "ON UPDATE NO ACTION ON DELETE RESTRICT NOT VALID")};
                EXECUTE {Lit($"COMMENT ON CONSTRAINT {Quote(fk.TempName)} ON public.{fk.Table} IS {Lit(toMarker)}")};
            END
            $fkn$;
            """;
    }

    /// <summary>SHARE UPDATE EXCLUSIVE on the child (reads and writes continue); a no-op once validated or when there is no build.</summary>
    public static string ValidateTemp(RetargetPlan plan, DomainRetarget fk) => $"""
        DO $fkn$
        BEGIN
            PERFORM set_config('lock_timeout', '{LockTimeoutFor(fk.Table, plan.NewPrincipal)}', true);
            IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(fk.TempName)} AND conrelid = 'public.{fk.Table}'::regclass AND NOT convalidated) THEN
                EXECUTE {Lit($"ALTER TABLE public.{fk.Table} VALIDATE CONSTRAINT {Quote(fk.TempName)}")};
            END IF;
        END
        $fkn$;
        """;

    /// <summary>
    /// One short transaction (ACCESS EXCLUSIVE on the child, user_account and the new principal, bounded by lock_timeout): the old definition is
    /// dropped RESTRICT and the validated build takes the final name with its final comment (Up: marker; Down: none).
    /// </summary>
    public static string Swap(RetargetPlan plan, DomainRetarget fk, bool up)
    {
        var to = up ? plan.NewPrincipal : Old;
        var toMarker = up ? plan.Marker : plan.RollbackMarker;
        string? fromMarker = up ? null : plan.Marker;
        return $"""
            DO $fkn$
            DECLARE r record;
            BEGIN
                PERFORM set_config('lock_timeout', '{UserAccountLockTimeout}', true);
                {Shape(fk.TempName, fk.Table)} INTO r;
                IF NOT FOUND THEN RETURN; END IF;
                IF {Is(plan, fk, Other(plan, to), OtherMarker(plan, toMarker))} THEN
                    EXECUTE {Lit($"ALTER TABLE public.{fk.Table} DROP CONSTRAINT {Quote(fk.TempName)} RESTRICT")};
                    RETURN;
                END IF;
                IF NOT ({Is(plan, fk, to, toMarker)} AND r.convalidated) THEN RAISE EXCEPTION '{plan.Tag}: {fk.TempName} is not the validated build; stopped'; END IF;
                {Shape(fk.Name, fk.Table)} INTO r;
                IF {Is(plan, fk, Other(plan, to), fromMarker)} THEN
                    EXECUTE {Lit($"ALTER TABLE public.{fk.Table} DROP CONSTRAINT {Quote(fk.Name)} RESTRICT")};
                ELSIF FOUND THEN
                    RAISE EXCEPTION '{plan.Tag}: {fk.Name} changed since the guard; stopped';
                END IF;
                EXECUTE {Lit($"ALTER TABLE public.{fk.Table} RENAME CONSTRAINT {Quote(fk.TempName)} TO {Quote(fk.Name)}")};
                EXECUTE {Lit($"COMMENT ON CONSTRAINT {Quote(fk.Name)} ON public.{fk.Table} IS {(up ? Lit(plan.Marker) : "NULL")}")};
            END
            $fkn$;
            """;
    }

    /// <summary>Every constraint in its final state, no reserved build left. Shares the __EFMigrationsHistory transaction.</summary>
    public static string Verify(RetargetPlan plan, bool up, string extraChecks = "") => Block("", string.Join("\n", plan.Keys.Select(fk => $"""
            {Shape(fk.Name, fk.Table)} INTO r;
            IF NOT ({Is(plan, fk, up ? plan.NewPrincipal : Old, up ? plan.Marker : null)} AND r.convalidated) THEN conflicts := conflicts || {Lit($"{fk.Name}: not in place")}::text; END IF;
            IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = {Lit(fk.TempName)} AND connamespace = 'public'::regnamespace) THEN
                conflicts := conflicts || {Lit($"{fk.TempName}: still present")}::text;
            END IF;
        """)) + extraChecks, $"{plan.Tag} {(up ? "Up" : "Down")}: verification failed");

    /// <summary>The Up steps after the guard, in order.</summary>
    public static IEnumerable<string> UpSteps(RetargetPlan plan)
        => plan.Keys.Select(fk => BuildTemp(plan, fk, up: true))
            .Concat(plan.Keys.Select(fk => ValidateTemp(plan, fk)))
            .Concat(plan.Keys.Select(fk => Swap(plan, fk, up: true)));

    /// <summary>The Down steps after the guard, in order (reverse key order).</summary>
    public static IEnumerable<string> DownSteps(RetargetPlan plan)
    {
        var keys = plan.Keys.Reverse().ToList();
        return keys.Select(fk => BuildTemp(plan, fk, up: false))
            .Concat(keys.Select(fk => ValidateTemp(plan, fk)))
            .Concat(keys.Select(fk => Swap(plan, fk, up: false)));
    }
}
