# 13 — Legacy schema cleanup plan (separate from integrity hardening; NOT APPLIED)

**Audience:** the database owner. **Status:** plan only. The SQL below was executed only on disposable PostgreSQL databases (see 12 §E). It must never be
combined with the hardening migration: different risk (irreversible data loss) and different approval.

## 1. Correction to the earlier audit

Documents 01 and 05 stated that the "cleanup draft" referenced by `guides/database-migration-business-rules-redesign.md` was missing. **It exists:**
`guides/sql/business-rules-cleanup-draft.sql`.
- **Status:** never applied; guarded; rehearsed on a throwaway clone according to the migration guide §8.
- **Covers 8 tables and 5 columns:** `technician_travel_estimate`, `technician_schedule_recalculation`, `technician_profile.base_*` (4), `solar_simulation`,
  the three installation milestone/shift tables plus `installation_team_member`, and `product.image_url`.
- **Does not cover** the objects retired later by `20261020051352_AdministrativeLocationsZonesDispatchAndSettings`. The migration guide lists them as
  "retained, no longer mapped … removal is a separate, approval-gated cleanup":
  - `service_area`, `technician_service_area`;
  - `installation_project.service_area_id`, `technician_appointment.service_area_id`;
  - `property_site.district_code`, `property_site.ward_code`.

This plan **extends** the existing draft with those six objects; it does not replace its guards.

## 2. Scope and exact effect

| Group | Objects | FKs removed (to `user_account`) |
|---|---|---|
| L1a (existing draft) | `technician_travel_estimate` (3), `technician_schedule_recalculation` (1), `solar_simulation` (3), `installation_milestone_evidence` (4), `installation_milestone` (2), `installation_shift_assignment` (3), `installation_shift` (1), `installation_team_member` (3); columns `technician_profile.base_label/base_latitude/base_longitude/earliest_base_departure`, `product.image_url` | **20** (8) |
| L1b (zones retirement) | `technician_service_area` (4), `service_area` (2); columns `installation_project.service_area_id` (1), `technician_appointment.service_area_id` (1), `property_site.district_code`, `property_site.ward_code` | **8** (3) |
| **Total** | **10 tables, 9 columns** | **28 (11)** |

Also removed with the tables:
- the exclusion constraint `ex_installation_shift_assignment_no_overlap`;
- the alternate key `ak_solar_simulation_pre_survey_id_id`;
- their checks and indexes (listed live by preflight Q46).

**Measured on a disposable database** (12 §E):

| State | Tables | FKs | FKs to `user_account` | Exclusion constraints |
|---|---|---|---|---|
| Before | 118 | 332 (358 with the hardening) | 128 | 4 |
| After | 108 | 304 (330 with the hardening) | 117 | 3 |

**Out of scope:** `user_account.avatar_file_id`. It is still mapped by the EF model (`UserAccount.cs:17`, `UserAccountConfiguration.cs:64`). A SQL-only
drop would make every `UserAccount` query fail in the current build and in any deployed build. Removing it needs a code change plus an EF migration
deployed with expand/contract. It is **deferred** (see 12 §H).

## 3. Dependency verification

| Check | Result |
|---|---|
| Views, functions, triggers or rules that reference the legacy objects (`pg_depend` + source search, preflight P05) | **none** (disposable DB). Run P05 live |
| Inbound FKs from live tables | only the two `service_area_id` columns, which the plan drops first |
| `DROP … CASCADE` | **not used**. Every statement is a plain `DROP`: an unexpected dependency makes it fail and the transaction rolls back |
| Application code (`src/`, excluding migrations) | 0 references to the 10 tables; none of the 10 columns is in the EF model (snapshot diff) |
| Repository scripts | only documentation SQL in `guides/sql/` (the drafts themselves and historical verification scripts); `tools/` has no reference |
| Deployed API builds | Any build at or after `20261020051352` does not map these objects. **Prerequisite:** confirm the image/commit of every API instance that uses the target database (BLOCKED until confirmed) |
| EF migration history | After the cleanup, `Down` of `20261016161547` and `20261020051352` is no longer possible (their Down expects the objects). This is an accepted, documented limitation |

## 4. Data retention

According to the drafts and guides, the Supabase Dev database held:
- 3 `technician_travel_estimate` rows;
- 20 `solar_simulation` snapshots (11 already summarised in `selected_simulation`);
- 6 `product.image_url` values (copied to `product_image`).

Live values for every object are **UNVERIFIED** until preflight Q44 runs. The owner must decide, per non-empty object: export (CSV or `pg_dump -t`) and
archive, or written confirmation that it is not needed. The guard refuses to run while any object still holds data.

## 5. Procedure

1. Preflight (read-only, approved): P01, P05, Q44, Q46 on the target database.
2. Archive or export the non-empty objects; record the owner's decision.
3. Verified backup: `pg_dump -Fc` plus SHA-256, and a restore test into a disposable database.
4. Rehearse this script on the restored copy; compare the before/after counts with §2.
5. Apply in a maintenance window, in one transaction, then run P02 and P03.
6. Later, after approval, an EF migration with an empty model diff that records the cleanup in `__EFMigrationsHistory` (as the existing draft notes).

## 6. Cleanup SQL (single transaction, guarded, no CASCADE)

```sql
-- CLEANUP PHASE (one transaction; refuses to run while any legacy object holds data)
BEGIN;
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261016161547_BusinessRulesFlow1And2Redesign')
       OR NOT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261020051352_AdministrativeLocationsZonesDispatchAndSettings') THEN
        RAISE EXCEPTION 'cleanup refused: the retiring migrations are not applied';
    END IF;
    IF EXISTS (SELECT 1 FROM technician_travel_estimate) OR EXISTS (SELECT 1 FROM technician_schedule_recalculation) OR EXISTS (SELECT 1 FROM solar_simulation)
       OR EXISTS (SELECT 1 FROM installation_milestone_evidence) OR EXISTS (SELECT 1 FROM installation_milestone) OR EXISTS (SELECT 1 FROM installation_shift_assignment)
       OR EXISTS (SELECT 1 FROM installation_shift) OR EXISTS (SELECT 1 FROM installation_team_member)
       OR EXISTS (SELECT 1 FROM technician_service_area) OR EXISTS (SELECT 1 FROM service_area) THEN
        RAISE EXCEPTION 'cleanup refused: a legacy table still holds rows (archive first)';
    END IF;
    IF EXISTS (SELECT 1 FROM technician_profile WHERE base_label IS NOT NULL OR base_latitude IS NOT NULL OR base_longitude IS NOT NULL OR earliest_base_departure IS NOT NULL)
       OR EXISTS (SELECT 1 FROM product WHERE image_url IS NOT NULL)
       OR EXISTS (SELECT 1 FROM installation_project WHERE service_area_id IS NOT NULL)
       OR EXISTS (SELECT 1 FROM technician_appointment WHERE service_area_id IS NOT NULL)
       OR EXISTS (SELECT 1 FROM property_site WHERE district_code IS NOT NULL OR ward_code IS NOT NULL) THEN
        RAISE EXCEPTION 'cleanup refused: a legacy column still holds values (archive first, then NULL them in an approved step)';
    END IF;
END $$;
DROP TABLE technician_travel_estimate;
DROP TABLE technician_schedule_recalculation;
ALTER TABLE technician_profile DROP CONSTRAINT IF EXISTS ck_technician_profile_base_paired;
ALTER TABLE technician_profile DROP COLUMN base_latitude, DROP COLUMN base_longitude, DROP COLUMN base_label, DROP COLUMN earliest_base_departure;
DROP TABLE solar_simulation;
DROP TABLE installation_milestone_evidence;
DROP TABLE installation_milestone;
DROP TABLE installation_shift_assignment;
DROP TABLE installation_shift;
DROP TABLE installation_team_member;
ALTER TABLE product DROP COLUMN image_url;
ALTER TABLE technician_appointment DROP COLUMN service_area_id;
ALTER TABLE installation_project DROP COLUMN service_area_id;
DROP TABLE technician_service_area;
DROP TABLE service_area;
ALTER TABLE property_site DROP COLUMN district_code, DROP COLUMN ward_code;
COMMIT;
```

Rollback: only by restoring the backup from step 3. An EF `Down` cannot re-create the data.
