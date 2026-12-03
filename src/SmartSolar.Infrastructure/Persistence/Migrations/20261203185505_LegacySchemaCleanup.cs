using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    public partial class LegacySchemaCleanup : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                SET LOCAL lock_timeout = '5s';

                LOCK TABLE
                    public.installation_milestone,
                    public.installation_milestone_evidence,
                    public.installation_project,
                    public.installation_shift,
                    public.installation_shift_assignment,
                    public.installation_team_member,
                    public.product,
                    public.property_site,
                    public.service_area,
                    public.solar_simulation,
                    public.technician_appointment,
                    public.technician_profile,
                    public.technician_schedule_recalculation,
                    public.technician_service_area,
                    public.technician_travel_estimate
                IN ACCESS EXCLUSIVE MODE;

                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1
                        FROM public."__EFMigrationsHistory"
                        WHERE "MigrationId" =
                            '20261203164330_DatabaseIntegrityHardening'
                    ) THEN
                        RAISE EXCEPTION
                            'Legacy cleanup refused: integrity hardening is not applied';
                    END IF;

                    PERFORM set_config('TimeZone', 'UTC', true);
                    PERFORM set_config('DateStyle', 'ISO, YMD', true);
                    PERFORM set_config('IntervalStyle', 'postgres', true);
                    PERFORM set_config('extra_float_digits', '3', true);
                    PERFORM set_config('bytea_output', 'hex', true);
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.installation_milestone) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: installation_milestone';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.installation_milestone_evidence) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: installation_milestone_evidence';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.installation_shift) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: installation_shift';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.installation_shift_assignment) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: installation_shift_assignment';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.installation_team_member) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: installation_team_member';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.service_area) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: service_area';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.solar_simulation) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '20:5c346846bb394a9a448663643bc48c7f') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: solar_simulation';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.technician_schedule_recalculation) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: technician_schedule_recalculation';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.technician_service_area) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: technician_service_area';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT * FROM public.technician_travel_estimate) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '3:737d41c12e3a86e53a1e8c2af479b11a') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: technician_travel_estimate';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT id, image_url FROM public.product
                        WHERE image_url IS NOT NULL) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '7:e3f023706257e04a73cb67ce8b70052a') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: product';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT user_id, base_label, base_latitude,
                               base_longitude, earliest_base_departure
                        FROM public.technician_profile
                        WHERE base_label IS NOT NULL
                           OR base_latitude IS NOT NULL
                           OR base_longitude IS NOT NULL
                           OR earliest_base_departure IS NOT NULL) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '2:f5b9bc0a3a865ff96328485ed26ae1ae') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: technician_profile';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT id, service_area_id
                        FROM public.installation_project
                        WHERE service_area_id IS NOT NULL) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: installation_project';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT id, service_area_id
                        FROM public.technician_appointment
                        WHERE service_area_id IS NOT NULL) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: technician_appointment';
                    END IF;
                    IF (SELECT count(*)::text || ':' || md5(COALESCE(string_agg(h, '' ORDER BY h COLLATE "C"), '')) FROM (SELECT md5(to_jsonb(t)::text) AS h FROM (SELECT id, district_code, ward_code
                        FROM public.property_site
                        WHERE district_code IS NOT NULL
                           OR ward_code IS NOT NULL) t) x) NOT IN ('0:d41d8cd98f00b204e9800998ecf8427e', '0:d41d8cd98f00b204e9800998ecf8427e') THEN
                        RAISE EXCEPTION 'Legacy archive mismatch: property_site';
                    END IF;
                    -- Legacy URLs retained in verified backup.
                END $$;

                DROP TABLE public.technician_travel_estimate;
                DROP TABLE public.technician_schedule_recalculation;

                ALTER TABLE public.technician_profile
                    DROP CONSTRAINT IF EXISTS ck_technician_profile_base_paired;

                ALTER TABLE public.technician_profile
                    DROP COLUMN base_latitude,
                    DROP COLUMN base_longitude,
                    DROP COLUMN base_label,
                    DROP COLUMN earliest_base_departure;

                DROP TABLE public.solar_simulation;

                DROP TABLE public.installation_milestone_evidence;
                DROP TABLE public.installation_milestone;
                DROP TABLE public.installation_shift_assignment;
                DROP TABLE public.installation_shift;
                DROP TABLE public.installation_team_member;

                ALTER TABLE public.product
                    DROP COLUMN image_url;

                ALTER TABLE public.technician_appointment
                    DROP COLUMN service_area_id;

                ALTER TABLE public.installation_project
                    DROP COLUMN service_area_id;

                DROP TABLE public.technician_service_area;
                DROP TABLE public.service_area;

                ALTER TABLE public.property_site
                    DROP COLUMN district_code,
                    DROP COLUMN ward_code;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.NotSupportedException(
                "LegacySchemaCleanup is irreversible. " +
                "Recover legacy schema and historical data " +
                "from a verified pre-cleanup backup.");
        }
    }
}