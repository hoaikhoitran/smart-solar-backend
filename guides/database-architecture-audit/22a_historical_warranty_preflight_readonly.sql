-- Historical warranty commencement (owner policy 2026-12-08) — READ-ONLY preflight. Plain SQL (psql or any client); every statement is a SELECT
-- inside a READ ONLY transaction that is rolled back. Counts only, no customer data.
-- Rule: an installation asset's catalog warranty starts at the customer's acceptance of its installation. Reliable evidence = the project's
-- installation_acceptance row with decision ACCEPTED, decided_by_role CUSTOMER, decided_by_user_id = the project's customer and a decided_at.
-- Nothing is inferred from the deployment date, a staff (internal) acceptance, handover_at alone, or an unverified (LEGACY_UNVERIFIED) duration.
SET default_transaction_read_only = on;
BEGIN READ ONLY;

WITH evidence AS (
    SELECT p.id AS project_id, max(x.decided_at) AS accepted_at, count(*) AS rounds
    FROM installation_project p
    JOIN installation_acceptance x ON x.project_id = p.id AND x.decision = 'ACCEPTED' AND x.decided_by_role = 'CUSTOMER'
                                   AND x.decided_by_user_id = p.customer_user_id AND x.decided_at IS NOT NULL
    WHERE p.status = 'COMPLETED'
    GROUP BY p.id
), own AS (
    SELECT a.*, p.status AS project_status FROM installed_asset a JOIN installation_project p ON p.id = a.project_id WHERE a.service_request_id IS NULL
)
SELECT
    (SELECT count(*) FROM own WHERE warranty_starts_at IS NOT NULL) AS already_dated_kept,
    (SELECT count(*) FROM own o JOIN evidence e ON e.project_id = o.project_id
       WHERE o.warranty_starts_at IS NULL AND o.warranty_source = 'CATALOG_PRODUCT' AND o.warranty_months > 0 AND e.rounds = 1) AS would_be_dated,
    (SELECT count(DISTINCT o.project_id) FROM own o JOIN evidence e ON e.project_id = o.project_id
       WHERE o.warranty_starts_at IS NULL AND o.warranty_source = 'CATALOG_PRODUCT' AND o.warranty_months > 0 AND e.rounds = 1) AS projects_would_be_dated,
    (SELECT count(*) FROM own o LEFT JOIN evidence e ON e.project_id = o.project_id
       WHERE o.project_status = 'COMPLETED' AND o.warranty_starts_at IS NULL AND o.warranty_source = 'CATALOG_PRODUCT' AND o.warranty_months > 0
         AND (e.project_id IS NULL OR e.rounds <> 1)) AS unresolved_no_customer_acceptance_evidence,
    (SELECT count(*) FROM own o WHERE o.project_status = 'COMPLETED' AND o.warranty_starts_at IS NULL
       AND (o.warranty_source IS DISTINCT FROM 'CATALOG_PRODUCT' OR coalesce(o.warranty_months, 0) = 0)) AS unresolved_unknown_or_unverified_duration,
    (SELECT count(*) FROM installed_asset r WHERE r.service_request_id IS NOT NULL AND r.replaces_asset_id IS NOT NULL
       AND r.warranty_starts_at IS NULL AND r.warranty_months IS NULL AND r.warranty_source IS NULL) AS replacements_without_warranty;

ROLLBACK;
