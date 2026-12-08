-- Historical warranty commencement (owner policy 2026-12-08) — one-off BACKFILL. Plain SQL, one transaction, idempotent (only rows without a warranty
-- start are touched; a second run changes nothing). Run 22a first and review its counts. NOT for execution without the owner's approval and a backup.
-- 1. Installation assets (not after-sales replacements) of COMPLETED projects with exactly one reliable customer acceptance: start = that acceptance
--    time, end = start + the recorded catalog months in Asia/Ho_Chi_Minh (the same calendar rule as the application). Existing dates are never changed.
-- 2. Historical replacement devices without any warranty facts continue the device they replaced (same months, source, start and end), along chains.
-- Rows without reliable evidence or with an unknown / unverified duration stay unknown (reported by 22a).
BEGIN;

WITH evidence AS (
    SELECT p.id AS project_id, max(x.decided_at) AS accepted_at
    FROM installation_project p
    JOIN installation_acceptance x ON x.project_id = p.id AND x.decision = 'ACCEPTED' AND x.decided_by_role = 'CUSTOMER'
                                   AND x.decided_by_user_id = p.customer_user_id AND x.decided_at IS NOT NULL
    WHERE p.status = 'COMPLETED'
    GROUP BY p.id
    HAVING count(*) = 1
)
UPDATE installed_asset a
SET warranty_starts_at = e.accepted_at,
    warranty_ends_at   = ((e.accepted_at AT TIME ZONE 'Asia/Ho_Chi_Minh') + make_interval(months => a.warranty_months)) AT TIME ZONE 'Asia/Ho_Chi_Minh'
FROM evidence e
WHERE a.project_id = e.project_id AND a.service_request_id IS NULL AND a.warranty_starts_at IS NULL AND a.warranty_ends_at IS NULL
  AND a.warranty_source = 'CATALOG_PRODUCT' AND a.warranty_months > 0;

DO $$
DECLARE changed integer;
BEGIN
    LOOP
        UPDATE installed_asset r
        SET warranty_months = o.warranty_months, warranty_source = o.warranty_source, warranty_starts_at = o.warranty_starts_at, warranty_ends_at = o.warranty_ends_at
        FROM installed_asset o
        WHERE r.replaces_asset_id = o.id AND r.service_request_id IS NOT NULL
          AND r.warranty_months IS NULL AND r.warranty_source IS NULL AND r.warranty_starts_at IS NULL AND r.warranty_ends_at IS NULL
          AND o.warranty_ends_at IS NOT NULL;
        GET DIAGNOSTICS changed = ROW_COUNT;
        EXIT WHEN changed = 0;
    END LOOP;
END $$;

COMMIT;
