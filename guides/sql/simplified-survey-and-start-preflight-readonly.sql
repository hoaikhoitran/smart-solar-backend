-- SmartSolar — simplified survey & installation start (2026-12-12): PREFLIGHT (read-only). No migration: the schema is unchanged; retired columns
-- (required_permits, conditions_confirmed_*, safety_check_*, installation checklist rows) stay as history. Lists the data the new rules affect.
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/simplified-survey-and-start-preflight-readonly.sql

BEGIN TRANSACTION READ ONLY;

-- 1. Completed surveys that are not FEASIBLE under the new rules (older conditional conclusions are NOT converted): they block new quotations,
--    contract finalization and the installation start until the technician re-assesses the three criteria (amendment, possible only before a contract).
SELECT r.id, r.survey_request_id, r.installation_feasibility, r.fire_safety_suitability, r.structural_suitability, r.electrical_suitability,
       EXISTS (SELECT 1 FROM customer_contract c WHERE c.survey_request_id = r.survey_request_id AND c.status NOT IN ('SUPERSEDED', 'DISCARDED')) AS has_live_contract
FROM onsite_survey_report r
WHERE r.status = 'COMPLETED'
  AND (r.installation_feasibility IS DISTINCT FROM 'FEASIBLE'
       OR 'SUITABLE_WITH_CONDITIONS' IN (r.fire_safety_suitability, r.structural_suitability, r.electrical_suitability)
       OR 'NOT_SUITABLE' IN (r.fire_safety_suitability, r.structural_suitability, r.electrical_suitability))
ORDER BY has_live_contract DESC, r.completed_at;

-- 2. Projects not started yet whose survey is not FEASIBLE (their start is refused: INSTALLATION_SURVEY_NOT_VALID) — decide case by case.
SELECT p.id AS project_id, p.status, c.contract_number, r.installation_feasibility
FROM installation_project p
JOIN customer_contract c ON c.id = p.contract_id
LEFT JOIN LATERAL (SELECT * FROM onsite_survey_report s WHERE s.survey_request_id = p.survey_request_id
                   ORDER BY (s.status = 'COMPLETED') DESC, s.updated_at DESC LIMIT 1) r ON true
WHERE p.status IN ('PENDING_ASSIGNMENT', 'PENDING_TECHNICIAN_ACCEPTANCE', 'SCHEDULED') AND r.installation_feasibility IS DISTINCT FROM 'FEASIBLE';

-- 3. History no longer used by the workflow (kept unchanged): checklist rows, survey permits / conditions confirmations, project safety checks.
SELECT 'checklist_items' AS what, count(*) FROM installation_checklist_item
UNION ALL SELECT 'surveys_with_required_permits', count(*) FROM onsite_survey_report WHERE required_permits IS NOT NULL
UNION ALL SELECT 'surveys_with_conditions_confirmed', count(*) FROM onsite_survey_report WHERE conditions_confirmed_version IS NOT NULL
UNION ALL SELECT 'projects_with_safety_check', count(*) FROM installation_project WHERE safety_check_status IS NOT NULL;

ROLLBACK;
