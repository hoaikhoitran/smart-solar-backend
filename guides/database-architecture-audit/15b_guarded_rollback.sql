-- 15b — Rollback of 20261203164330_DatabaseIntegrityHardening, revision 2 (2026-12-04).
-- GENERATED, do not edit: `dotnet ef migrations script 20261203164330_DatabaseIntegrityHardening 20261130175622_InstallationMaterialUsageAndRequestKeys`
-- It is exactly the migration's Down, so `dotnet ef database update 20261130175622_…` and this file behave the same.
--   1. Checks all 42 names first (definitions + dependencies); any conflict stops it before anything is dropped.
--   2. Drops only objects carrying the ownership marker set by Up (COMMENT 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening');
--      pre-existing objects, even with identical definitions, are kept. RESTRICT only, never CASCADE.
--   3. Removes the history row in the same transaction as the final check that nothing of the migration is left
--      (after a partial Up the row is absent and the DELETE does nothing).
-- Run ONLY against an explicitly named target, never on production without the owner's approval:
--   env -u PGHOST -u PGPORT -u PGDATABASE -u PGUSER -u PGPASSWORD -u PGSERVICE psql "$TARGET_DB_URI" --no-psqlrc -X -v ON_ERROR_STOP=1 -f 15b_guarded_rollback.sql
\set ON_ERROR_STOP on
DO $hardening$
DECLARE r record; deps text[]; conflicts text[] := ARRAY[]::text[];
BEGIN
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_project_contract_owner' AND k.conrelid = 'public.installation_project'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id', 'survey_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] THEN conflicts := conflicts || 'constraint fk_installation_project_contract_owner: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_installation_project_contract_owner: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_installation_project_contract_owner was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_project_survey_site' AND k.conrelid = 'public.installation_project'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.survey_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] THEN conflicts := conflicts || 'constraint fk_installation_project_survey_site: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_installation_project_survey_site: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_installation_project_survey_site was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_customer_contract_quotation_owner' AND k.conrelid = 'public.customer_contract'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.quotation'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['quotation_id', 'customer_user_id', 'survey_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] THEN conflicts := conflicts || 'constraint fk_customer_contract_quotation_owner: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_customer_contract_quotation_owner: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_customer_contract_quotation_owner was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_request_project_owner' AND k.conrelid = 'public.service_request'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.installation_project'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['project_id', 'customer_user_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'property_site_id']::text[] THEN conflicts := conflicts || 'constraint fk_service_request_project_owner: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_service_request_project_owner: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_service_request_project_owner was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_request_suspected_asset_project' AND k.conrelid = 'public.service_request'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.installed_asset'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['suspected_asset_id', 'project_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] THEN conflicts := conflicts || 'constraint fk_service_request_suspected_asset_project: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_service_request_suspected_asset_project: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_service_request_suspected_asset_project was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_signed_page_set_contract' AND k.conrelid = 'public.contract_signed_page'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.contract_signature_set'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['signature_set_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN conflicts := conflicts || 'constraint fk_contract_signed_page_set_contract: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_contract_signed_page_set_contract: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_contract_signed_page_set_contract was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_collection_case_installment_contract' AND k.conrelid = 'public.contract_collection_case'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.contract_installment'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['installment_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN conflicts := conflicts || 'constraint fk_contract_collection_case_installment_contract: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_contract_collection_case_installment_contract: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_contract_collection_case_installment_contract was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_collection_case_contract_owner' AND k.conrelid = 'public.contract_collection_case'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id']::text[] THEN conflicts := conflicts || 'constraint fk_contract_collection_case_contract_owner: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_contract_collection_case_contract_owner: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_contract_collection_case_contract_owner was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_subscription_contract_owner' AND k.conrelid = 'public.service_subscription'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id']::text[] THEN conflicts := conflicts || 'constraint fk_service_subscription_contract_owner: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_service_subscription_contract_owner: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_service_subscription_contract_owner was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_subscription_project_contract' AND k.conrelid = 'public.service_subscription'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.installation_project'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['project_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN conflicts := conflicts || 'constraint fk_service_subscription_project_contract: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_service_subscription_project_contract: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_service_subscription_project_contract was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_cash_receipt_submission_installment_contract' AND k.conrelid = 'public.cash_receipt_submission'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.contract_installment'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_installment_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN conflicts := conflicts || 'constraint fk_cash_receipt_submission_installment_contract: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_cash_receipt_submission_installment_contract: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_cash_receipt_submission_installment_contract was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_cash_receipt_submission_quotation_request' AND k.conrelid = 'public.cash_receipt_submission'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.service_quotation'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['service_quotation_id', 'service_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'request_id']::text[] THEN conflicts := conflicts || 'constraint fk_cash_receipt_submission_quotation_request: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_cash_receipt_submission_quotation_request: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_cash_receipt_submission_quotation_request was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_schedule_proposal_contract_owner' AND k.conrelid = 'public.installation_schedule_proposal'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id', 'survey_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] THEN conflicts := conflicts || 'constraint fk_installation_schedule_proposal_contract_owner: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_installation_schedule_proposal_contract_owner: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_installation_schedule_proposal_contract_owner was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_schedule_proposal_survey_site' AND k.conrelid = 'public.installation_schedule_proposal'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.survey_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] THEN conflicts := conflicts || 'constraint fk_installation_schedule_proposal_survey_site: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_installation_schedule_proposal_survey_site: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_installation_schedule_proposal_survey_site was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_schedule_proposal_project_contract' AND k.conrelid = 'public.installation_schedule_proposal'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.installation_project'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['project_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN conflicts := conflicts || 'constraint fk_installation_schedule_proposal_project_contract: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_installation_schedule_proposal_project_contract: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_installation_schedule_proposal_project_contract was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_equipment_substitution_project_contract' AND k.conrelid = 'public.installation_equipment_substitution'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.installation_project'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['project_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN conflicts := conflicts || 'constraint fk_installation_equipment_substitution_project_contract: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_installation_equipment_substitution_project_contract: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_installation_equipment_substitution_project_contract was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installed_asset_service_request_project' AND k.conrelid = 'public.installed_asset'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.service_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['service_request_id', 'project_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] THEN conflicts := conflicts || 'constraint fk_installed_asset_service_request_project: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_installed_asset_service_request_project: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_installed_asset_service_request_project was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_payment_attempt_contract_owner' AND k.conrelid = 'public.payment_attempt'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id']::text[] THEN conflicts := conflicts || 'constraint fk_payment_attempt_contract_owner: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_payment_attempt_contract_owner: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_payment_attempt_contract_owner was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_installment_current_attempt_item' AND k.conrelid = 'public.contract_installment'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.payment_attempt_item'::regclass OR r.condeferrable <> true OR r.condeferred <> true OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['current_payment_attempt_id', 'id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['payment_attempt_id', 'contract_installment_id']::text[] THEN conflicts := conflicts || 'constraint fk_contract_installment_current_attempt_item: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_contract_installment_current_attempt_item: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_contract_installment_current_attempt_item was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_service_package_subscription_pair' AND k.conrelid = 'public.contract_service_package'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.service_subscription'::regclass OR r.condeferrable <> true OR r.condeferred <> true OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['subscription_id', 'id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_service_package_id']::text[] THEN conflicts := conflicts || 'constraint fk_contract_service_package_subscription_pair: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_contract_service_package_subscription_pair: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_contract_service_package_subscription_pair was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_subscription_package_pair' AND k.conrelid = 'public.service_subscription'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.contract_service_package'::regclass OR r.condeferrable <> true OR r.condeferred <> true OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_service_package_id', 'id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'subscription_id']::text[] THEN conflicts := conflicts || 'constraint fk_service_subscription_package_pair: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_service_subscription_package_pair: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_service_subscription_package_pair was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_dispatch_request_survey_site' AND k.conrelid = 'public.dispatch_request'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.survey_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] THEN conflicts := conflicts || 'constraint fk_dispatch_request_survey_site: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_dispatch_request_survey_site: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_dispatch_request_survey_site was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_technician_appointment_survey_site' AND k.conrelid = 'public.technician_appointment'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.survey_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] THEN conflicts := conflicts || 'constraint fk_technician_appointment_survey_site: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_technician_appointment_survey_site: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_technician_appointment_survey_site was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_quotation_survey_report' AND k.conrelid = 'public.quotation'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.onsite_survey_report'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'onsite_survey_report_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['survey_request_id', 'id']::text[] THEN conflicts := conflicts || 'constraint fk_quotation_survey_report: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_quotation_survey_report: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_quotation_survey_report was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_onsite_survey_report_appointment_survey' AND k.conrelid = 'public.onsite_survey_report'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.technician_appointment'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['appointment_id', 'survey_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'survey_request_id']::text[] THEN conflicts := conflicts || 'constraint fk_onsite_survey_report_appointment_survey: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_onsite_survey_report_appointment_survey: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_onsite_survey_report_appointment_survey was not created by this migration; kept';
    END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installed_asset_replaces_project' AND k.conrelid = 'public.installed_asset'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF r.contype <> 'f' OR r.confrelid <> 'public.installed_asset'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['replaces_asset_id', 'project_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] THEN conflicts := conflicts || 'constraint fk_installed_asset_replaces_project: marked but its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_constraint'::regclass AND d.refobjid = r.oid AND NOT (d.classid = 'pg_trigger'::regclass AND d.deptype = 'i'));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('constraint fk_installed_asset_replaces_project: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: constraint fk_installed_asset_replaces_project was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_customer_contract_id_customer_survey' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'customer_contract' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] THEN conflicts := conflicts || 'index ak_customer_contract_id_customer_survey: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_customer_contract_id_customer_survey: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_customer_contract_id_customer_survey was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_customer_contract_id_customer_survey__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_customer_contract_id_customer_survey__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_customer_contract_id_customer_survey__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_customer_contract_id_customer' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'customer_contract' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'customer_user_id']::text[] THEN conflicts := conflicts || 'index ak_customer_contract_id_customer: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_customer_contract_id_customer: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_customer_contract_id_customer was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_customer_contract_id_customer__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_customer_contract_id_customer__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_customer_contract_id_customer__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_survey_request_id_property_site' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'survey_request' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] THEN conflicts := conflicts || 'index ak_survey_request_id_property_site: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_survey_request_id_property_site: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_survey_request_id_property_site was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_survey_request_id_property_site__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_survey_request_id_property_site__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_survey_request_id_property_site__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_quotation_id_customer_survey' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'quotation' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] THEN conflicts := conflicts || 'index ak_quotation_id_customer_survey: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_quotation_id_customer_survey: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_quotation_id_customer_survey was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_quotation_id_customer_survey__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_quotation_id_customer_survey__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_quotation_id_customer_survey__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installation_project_id_customer_property' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'installation_project' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'property_site_id']::text[] THEN conflicts := conflicts || 'index ak_installation_project_id_customer_property: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_installation_project_id_customer_property: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_installation_project_id_customer_property was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installation_project_id_customer_property__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_installation_project_id_customer_property__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_installation_project_id_customer_property__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installation_project_id_contract' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'installation_project' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN conflicts := conflicts || 'index ak_installation_project_id_contract: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_installation_project_id_contract: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_installation_project_id_contract was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installation_project_id_contract__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_installation_project_id_contract__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_installation_project_id_contract__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installed_asset_id_project' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'installed_asset' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] THEN conflicts := conflicts || 'index ak_installed_asset_id_project: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_installed_asset_id_project: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_installed_asset_id_project was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installed_asset_id_project__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_installed_asset_id_project__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_installed_asset_id_project__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_signature_set_id_contract' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'contract_signature_set' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN conflicts := conflicts || 'index ak_contract_signature_set_id_contract: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_contract_signature_set_id_contract: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_contract_signature_set_id_contract was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_signature_set_id_contract__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_contract_signature_set_id_contract__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_contract_signature_set_id_contract__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_installment_id_contract' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'contract_installment' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN conflicts := conflicts || 'index ak_contract_installment_id_contract: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_contract_installment_id_contract: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_contract_installment_id_contract was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_installment_id_contract__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_contract_installment_id_contract__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_contract_installment_id_contract__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_quotation_id_request' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'service_quotation' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'request_id']::text[] THEN conflicts := conflicts || 'index ak_service_quotation_id_request: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_service_quotation_id_request: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_service_quotation_id_request was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_quotation_id_request__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_service_quotation_id_request__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_service_quotation_id_request__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_request_id_project' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'service_request' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] THEN conflicts := conflicts || 'index ak_service_request_id_project: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_service_request_id_project: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_service_request_id_project was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_request_id_project__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_service_request_id_project__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_service_request_id_project__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_onsite_survey_report_survey_id' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'onsite_survey_report' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'id']::text[] THEN conflicts := conflicts || 'index ak_onsite_survey_report_survey_id: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_onsite_survey_report_survey_id: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_onsite_survey_report_survey_id was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_onsite_survey_report_survey_id__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_onsite_survey_report_survey_id__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_onsite_survey_report_survey_id__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_technician_appointment_id_survey' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'technician_appointment' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'survey_request_id']::text[] THEN conflicts := conflicts || 'index ak_technician_appointment_id_survey: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_technician_appointment_id_survey: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_technician_appointment_id_survey was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_technician_appointment_id_survey__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_technician_appointment_id_survey__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_technician_appointment_id_survey__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_payment_attempt_item_attempt_installment' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'payment_attempt_item' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['payment_attempt_id', 'contract_installment_id']::text[] THEN conflicts := conflicts || 'index ak_payment_attempt_item_attempt_installment: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_payment_attempt_item_attempt_installment: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_payment_attempt_item_attempt_installment was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_payment_attempt_item_attempt_installment__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_payment_attempt_item_attempt_installment__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_payment_attempt_item_attempt_installment__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_subscription_id_package' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'service_subscription' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'contract_service_package_id']::text[] THEN conflicts := conflicts || 'index ak_service_subscription_id_package: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_service_subscription_id_package: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_service_subscription_id_package was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_subscription_id_package__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_service_subscription_id_package__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_service_subscription_id_package__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_service_package_id_subscription' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN
        IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'contract_service_package' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'subscription_id']::text[] THEN conflicts := conflicts || 'index ak_contract_service_package_id_subscription: marked but invalid or its definition changed'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_contract_service_package_id_subscription: used by ' || array_to_string(deps, ', ')); END IF;
    ELSIF FOUND THEN
        RAISE NOTICE 'DatabaseIntegrityHardening Down: index ak_contract_service_package_id_subscription was not created by this migration; kept';
    END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_service_package_id_subscription__hbuild' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND THEN
        IF r.relkind IS DISTINCT FROM 'i' THEN conflicts := conflicts || 'relation ak_contract_service_package_id_subscription__hbuild: reserved build name used by a non-index relation'::text; END IF;
        deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid);
        IF cardinality(deps) > 0 THEN conflicts := conflicts || ('index ak_contract_service_package_id_subscription__hbuild: used by ' || array_to_string(deps, ', ')); END IF;
    END IF;
    IF cardinality(conflicts) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down refused, nothing was dropped: %', array_to_string(conflicts, '; ');
    END IF;
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installed_asset_replaces_project' AND k.conrelid = 'public.installed_asset'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.installed_asset'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['replaces_asset_id', 'project_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installed_asset_replaces_project changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.installed_asset DROP CONSTRAINT fk_installed_asset_replaces_project RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_onsite_survey_report_appointment_survey' AND k.conrelid = 'public.onsite_survey_report'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.technician_appointment'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['appointment_id', 'survey_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'survey_request_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_onsite_survey_report_appointment_survey changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.onsite_survey_report DROP CONSTRAINT fk_onsite_survey_report_appointment_survey RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_quotation_survey_report' AND k.conrelid = 'public.quotation'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.onsite_survey_report'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'onsite_survey_report_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['survey_request_id', 'id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_quotation_survey_report changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.quotation DROP CONSTRAINT fk_quotation_survey_report RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_technician_appointment_survey_site' AND k.conrelid = 'public.technician_appointment'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.survey_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_technician_appointment_survey_site changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.technician_appointment DROP CONSTRAINT fk_technician_appointment_survey_site RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_dispatch_request_survey_site' AND k.conrelid = 'public.dispatch_request'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.survey_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_dispatch_request_survey_site changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.dispatch_request DROP CONSTRAINT fk_dispatch_request_survey_site RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_subscription_package_pair' AND k.conrelid = 'public.service_subscription'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.contract_service_package'::regclass OR r.condeferrable <> true OR r.condeferred <> true OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_service_package_id', 'id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'subscription_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_subscription_package_pair changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.service_subscription DROP CONSTRAINT fk_service_subscription_package_pair RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_service_package_subscription_pair' AND k.conrelid = 'public.contract_service_package'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.service_subscription'::regclass OR r.condeferrable <> true OR r.condeferred <> true OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['subscription_id', 'id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_service_package_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_service_package_subscription_pair changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.contract_service_package DROP CONSTRAINT fk_contract_service_package_subscription_pair RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_installment_current_attempt_item' AND k.conrelid = 'public.contract_installment'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.payment_attempt_item'::regclass OR r.condeferrable <> true OR r.condeferred <> true OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['current_payment_attempt_id', 'id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['payment_attempt_id', 'contract_installment_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_installment_current_attempt_item changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.contract_installment DROP CONSTRAINT fk_contract_installment_current_attempt_item RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_payment_attempt_contract_owner' AND k.conrelid = 'public.payment_attempt'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_payment_attempt_contract_owner changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.payment_attempt DROP CONSTRAINT fk_payment_attempt_contract_owner RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installed_asset_service_request_project' AND k.conrelid = 'public.installed_asset'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.service_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['service_request_id', 'project_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installed_asset_service_request_project changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.installed_asset DROP CONSTRAINT fk_installed_asset_service_request_project RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_equipment_substitution_project_contract' AND k.conrelid = 'public.installation_equipment_substitution'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.installation_project'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['project_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_equipment_substitution_project_contract changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.installation_equipment_substitution DROP CONSTRAINT fk_installation_equipment_substitution_project_contract RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_schedule_proposal_project_contract' AND k.conrelid = 'public.installation_schedule_proposal'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.installation_project'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['project_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_schedule_proposal_project_contract changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.installation_schedule_proposal DROP CONSTRAINT fk_installation_schedule_proposal_project_contract RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_schedule_proposal_survey_site' AND k.conrelid = 'public.installation_schedule_proposal'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.survey_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_schedule_proposal_survey_site changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.installation_schedule_proposal DROP CONSTRAINT fk_installation_schedule_proposal_survey_site RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_schedule_proposal_contract_owner' AND k.conrelid = 'public.installation_schedule_proposal'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id', 'survey_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_schedule_proposal_contract_owner changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.installation_schedule_proposal DROP CONSTRAINT fk_installation_schedule_proposal_contract_owner RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_cash_receipt_submission_quotation_request' AND k.conrelid = 'public.cash_receipt_submission'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.service_quotation'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['service_quotation_id', 'service_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'request_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_cash_receipt_submission_quotation_request changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.cash_receipt_submission DROP CONSTRAINT fk_cash_receipt_submission_quotation_request RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_cash_receipt_submission_installment_contract' AND k.conrelid = 'public.cash_receipt_submission'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.contract_installment'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_installment_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_cash_receipt_submission_installment_contract changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.cash_receipt_submission DROP CONSTRAINT fk_cash_receipt_submission_installment_contract RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_subscription_project_contract' AND k.conrelid = 'public.service_subscription'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.installation_project'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['project_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_subscription_project_contract changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.service_subscription DROP CONSTRAINT fk_service_subscription_project_contract RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_subscription_contract_owner' AND k.conrelid = 'public.service_subscription'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_subscription_contract_owner changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.service_subscription DROP CONSTRAINT fk_service_subscription_contract_owner RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_collection_case_contract_owner' AND k.conrelid = 'public.contract_collection_case'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_collection_case_contract_owner changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.contract_collection_case DROP CONSTRAINT fk_contract_collection_case_contract_owner RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_collection_case_installment_contract' AND k.conrelid = 'public.contract_collection_case'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.contract_installment'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['installment_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_collection_case_installment_contract changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.contract_collection_case DROP CONSTRAINT fk_contract_collection_case_installment_contract RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_signed_page_set_contract' AND k.conrelid = 'public.contract_signed_page'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.contract_signature_set'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['signature_set_id', 'contract_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_signed_page_set_contract changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.contract_signed_page DROP CONSTRAINT fk_contract_signed_page_set_contract RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_request_suspected_asset_project' AND k.conrelid = 'public.service_request'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.installed_asset'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['suspected_asset_id', 'project_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_request_suspected_asset_project changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.service_request DROP CONSTRAINT fk_service_request_suspected_asset_project RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_request_project_owner' AND k.conrelid = 'public.service_request'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.installation_project'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['project_id', 'customer_user_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'property_site_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_request_project_owner changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.service_request DROP CONSTRAINT fk_service_request_project_owner RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_customer_contract_quotation_owner' AND k.conrelid = 'public.customer_contract'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.quotation'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['quotation_id', 'customer_user_id', 'survey_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_customer_contract_quotation_owner changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.customer_contract DROP CONSTRAINT fk_customer_contract_quotation_owner RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_project_survey_site' AND k.conrelid = 'public.installation_project'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.survey_request'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'property_site_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_project_survey_site changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.installation_project DROP CONSTRAINT fk_installation_project_survey_site RESTRICT';
END
$hardening$;

DO $hardening$
DECLARE r record;
BEGIN
    PERFORM set_config('lock_timeout', '5s', true);
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_project_contract_owner' AND k.conrelid = 'public.installation_project'::regclass INTO r;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    IF r.contype <> 'f' OR r.confrelid <> 'public.customer_contract'::regclass OR r.condeferrable <> false OR r.condeferred <> false OR r.confmatchtype <> 's' OR r.confupdtype <> 'a' OR r.confdeltype <> 'a' OR r.columns IS DISTINCT FROM ARRAY['contract_id', 'customer_user_id', 'survey_request_id']::text[] OR r.principal_columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_project_contract_owner changed since the check; stopped';
    END IF;
    EXECUTE 'ALTER TABLE public.installation_project DROP CONSTRAINT fk_installation_project_contract_owner RESTRICT';
END
$hardening$;

SET lock_timeout = '5s';

DROP INDEX CONCURRENTLY IF EXISTS public.ak_contract_service_package_id_subscription__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_service_package_id_subscription' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'contract_service_package' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'subscription_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_contract_service_package_id_subscription changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_contract_service_package_id_subscription RENAME TO ak_contract_service_package_id_subscription__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_contract_service_package_id_subscription__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_service_subscription_id_package__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_subscription_id_package' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'service_subscription' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'contract_service_package_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_service_subscription_id_package changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_service_subscription_id_package RENAME TO ak_service_subscription_id_package__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_service_subscription_id_package__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_payment_attempt_item_attempt_installment__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_payment_attempt_item_attempt_installment' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'payment_attempt_item' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['payment_attempt_id', 'contract_installment_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_payment_attempt_item_attempt_installment changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_payment_attempt_item_attempt_installment RENAME TO ak_payment_attempt_item_attempt_installment__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_payment_attempt_item_attempt_installment__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_technician_appointment_id_survey__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_technician_appointment_id_survey' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'technician_appointment' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'survey_request_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_technician_appointment_id_survey changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_technician_appointment_id_survey RENAME TO ak_technician_appointment_id_survey__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_technician_appointment_id_survey__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_onsite_survey_report_survey_id__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_onsite_survey_report_survey_id' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'onsite_survey_report' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['survey_request_id', 'id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_onsite_survey_report_survey_id changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_onsite_survey_report_survey_id RENAME TO ak_onsite_survey_report_survey_id__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_onsite_survey_report_survey_id__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_service_request_id_project__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_request_id_project' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'service_request' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_service_request_id_project changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_service_request_id_project RENAME TO ak_service_request_id_project__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_service_request_id_project__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_service_quotation_id_request__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_quotation_id_request' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'service_quotation' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'request_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_service_quotation_id_request changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_service_quotation_id_request RENAME TO ak_service_quotation_id_request__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_service_quotation_id_request__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_contract_installment_id_contract__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_installment_id_contract' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'contract_installment' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_contract_installment_id_contract changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_contract_installment_id_contract RENAME TO ak_contract_installment_id_contract__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_contract_installment_id_contract__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_contract_signature_set_id_contract__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_signature_set_id_contract' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'contract_signature_set' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_contract_signature_set_id_contract changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_contract_signature_set_id_contract RENAME TO ak_contract_signature_set_id_contract__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_contract_signature_set_id_contract__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_installed_asset_id_project__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installed_asset_id_project' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'installed_asset' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'project_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_installed_asset_id_project changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_installed_asset_id_project RENAME TO ak_installed_asset_id_project__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_installed_asset_id_project__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_installation_project_id_contract__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installation_project_id_contract' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'installation_project' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'contract_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_installation_project_id_contract changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_installation_project_id_contract RENAME TO ak_installation_project_id_contract__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_installation_project_id_contract__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_installation_project_id_customer_property__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installation_project_id_customer_property' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'installation_project' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'property_site_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_installation_project_id_customer_property changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_installation_project_id_customer_property RENAME TO ak_installation_project_id_customer_property__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_installation_project_id_customer_property__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_quotation_id_customer_survey__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_quotation_id_customer_survey' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'quotation' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_quotation_id_customer_survey changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_quotation_id_customer_survey RENAME TO ak_quotation_id_customer_survey__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_quotation_id_customer_survey__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_survey_request_id_property_site__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_survey_request_id_property_site' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'survey_request' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'property_site_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_survey_request_id_property_site changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_survey_request_id_property_site RENAME TO ak_survey_request_id_property_site__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_survey_request_id_property_site__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_customer_contract_id_customer__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_customer_contract_id_customer' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'customer_contract' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'customer_user_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_customer_contract_id_customer changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_customer_contract_id_customer RENAME TO ak_customer_contract_id_customer__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_customer_contract_id_customer__hbuild;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_customer_contract_id_customer_survey__hbuild;

DO $hardening$
DECLARE r record; deps text[];
BEGIN
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_customer_contract_id_customer_survey' AND c.relnamespace = 'public'::regnamespace;
    IF NOT FOUND OR NOT (r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening') THEN RETURN; END IF;
    deps := ARRAY(SELECT pg_describe_object(d.classid, d.objid, d.objsubid) FROM pg_depend d
      WHERE d.refclassid = 'pg_class'::regclass AND d.refobjid = r.oid
        AND NOT (d.classid = 'pg_constraint'::regclass AND EXISTS (
            SELECT 1 FROM pg_constraint k WHERE k.oid = d.objid AND k.conname = ANY (ARRAY['fk_installation_project_contract_owner', 'fk_installation_project_survey_site', 'fk_customer_contract_quotation_owner', 'fk_service_request_project_owner', 'fk_service_request_suspected_asset_project', 'fk_contract_signed_page_set_contract', 'fk_contract_collection_case_installment_contract', 'fk_contract_collection_case_contract_owner', 'fk_service_subscription_contract_owner', 'fk_service_subscription_project_contract', 'fk_cash_receipt_submission_installment_contract', 'fk_cash_receipt_submission_quotation_request', 'fk_installation_schedule_proposal_contract_owner', 'fk_installation_schedule_proposal_survey_site', 'fk_installation_schedule_proposal_project_contract', 'fk_installation_equipment_substitution_project_contract', 'fk_installed_asset_service_request_project', 'fk_payment_attempt_contract_owner', 'fk_contract_installment_current_attempt_item', 'fk_contract_service_package_subscription_pair', 'fk_service_subscription_package_pair', 'fk_dispatch_request_survey_site', 'fk_technician_appointment_survey_site', 'fk_quotation_survey_report', 'fk_onsite_survey_report_appointment_survey', 'fk_installed_asset_replaces_project']::text[])
              AND obj_description(k.oid, 'pg_constraint') IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening')));
    IF NOT r.indisvalid OR r.relkind IS DISTINCT FROM 'i' OR r.table_name IS DISTINCT FROM 'customer_contract' OR NOT r.indisunique OR NOT r.indimmediate OR NOT r.full_index OR r.columns IS DISTINCT FROM ARRAY['id', 'customer_user_id', 'survey_request_id']::text[] OR cardinality(deps) > 0 THEN
        RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_customer_contract_id_customer_survey changed or is in use since the check; stopped';
    END IF;
    PERFORM set_config('lock_timeout', '5s', true);
    EXECUTE 'ALTER INDEX public.ak_customer_contract_id_customer_survey RENAME TO ak_customer_contract_id_customer_survey__hbuild';
END
$hardening$;

DROP INDEX CONCURRENTLY IF EXISTS public.ak_customer_contract_id_customer_survey__hbuild;

RESET lock_timeout;

START TRANSACTION;

DO $hardening$
DECLARE r record;
BEGIN
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_project_contract_owner' AND k.conrelid = 'public.installation_project'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_project_contract_owner is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_project_survey_site' AND k.conrelid = 'public.installation_project'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_project_survey_site is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_customer_contract_quotation_owner' AND k.conrelid = 'public.customer_contract'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_customer_contract_quotation_owner is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_request_project_owner' AND k.conrelid = 'public.service_request'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_request_project_owner is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_request_suspected_asset_project' AND k.conrelid = 'public.service_request'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_request_suspected_asset_project is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_signed_page_set_contract' AND k.conrelid = 'public.contract_signed_page'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_signed_page_set_contract is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_collection_case_installment_contract' AND k.conrelid = 'public.contract_collection_case'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_collection_case_installment_contract is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_collection_case_contract_owner' AND k.conrelid = 'public.contract_collection_case'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_collection_case_contract_owner is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_subscription_contract_owner' AND k.conrelid = 'public.service_subscription'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_subscription_contract_owner is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_subscription_project_contract' AND k.conrelid = 'public.service_subscription'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_subscription_project_contract is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_cash_receipt_submission_installment_contract' AND k.conrelid = 'public.cash_receipt_submission'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_cash_receipt_submission_installment_contract is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_cash_receipt_submission_quotation_request' AND k.conrelid = 'public.cash_receipt_submission'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_cash_receipt_submission_quotation_request is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_schedule_proposal_contract_owner' AND k.conrelid = 'public.installation_schedule_proposal'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_schedule_proposal_contract_owner is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_schedule_proposal_survey_site' AND k.conrelid = 'public.installation_schedule_proposal'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_schedule_proposal_survey_site is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_schedule_proposal_project_contract' AND k.conrelid = 'public.installation_schedule_proposal'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_schedule_proposal_project_contract is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installation_equipment_substitution_project_contract' AND k.conrelid = 'public.installation_equipment_substitution'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installation_equipment_substitution_project_contract is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installed_asset_service_request_project' AND k.conrelid = 'public.installed_asset'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installed_asset_service_request_project is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_payment_attempt_contract_owner' AND k.conrelid = 'public.payment_attempt'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_payment_attempt_contract_owner is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_installment_current_attempt_item' AND k.conrelid = 'public.contract_installment'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_installment_current_attempt_item is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_contract_service_package_subscription_pair' AND k.conrelid = 'public.contract_service_package'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_contract_service_package_subscription_pair is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_service_subscription_package_pair' AND k.conrelid = 'public.service_subscription'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_service_subscription_package_pair is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_dispatch_request_survey_site' AND k.conrelid = 'public.dispatch_request'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_dispatch_request_survey_site is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_technician_appointment_survey_site' AND k.conrelid = 'public.technician_appointment'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_technician_appointment_survey_site is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_quotation_survey_report' AND k.conrelid = 'public.quotation'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_quotation_survey_report is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_onsite_survey_report_appointment_survey' AND k.conrelid = 'public.onsite_survey_report'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_onsite_survey_report_appointment_survey is still present'; END IF;
    SELECT k.oid, k.contype, k.confrelid, k.condeferrable, k.condeferred, k.confmatchtype, k.confupdtype, k.confdeltype, k.convalidated,
       ARRAY(SELECT a.attname::text FROM unnest(k.conkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.conrelid AND a.attnum = x.attnum ORDER BY x.ord) AS columns,
       ARRAY(SELECT a.attname::text FROM unnest(k.confkey) WITH ORDINALITY x(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = x.attnum ORDER BY x.ord) AS principal_columns,
       obj_description(k.oid, 'pg_constraint') AS marker
FROM pg_constraint k WHERE k.conname = 'fk_installed_asset_replaces_project' AND k.conrelid = 'public.installed_asset'::regclass INTO r;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: constraint fk_installed_asset_replaces_project is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_customer_contract_id_customer_survey' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_customer_contract_id_customer_survey is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_customer_contract_id_customer_survey__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_customer_contract_id_customer_survey__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_customer_contract_id_customer' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_customer_contract_id_customer is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_customer_contract_id_customer__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_customer_contract_id_customer__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_survey_request_id_property_site' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_survey_request_id_property_site is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_survey_request_id_property_site__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_survey_request_id_property_site__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_quotation_id_customer_survey' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_quotation_id_customer_survey is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_quotation_id_customer_survey__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_quotation_id_customer_survey__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installation_project_id_customer_property' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_installation_project_id_customer_property is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_installation_project_id_customer_property__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_installation_project_id_customer_property__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installation_project_id_contract' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_installation_project_id_contract is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_installation_project_id_contract__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_installation_project_id_contract__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_installed_asset_id_project' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_installed_asset_id_project is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_installed_asset_id_project__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_installed_asset_id_project__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_signature_set_id_contract' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_contract_signature_set_id_contract is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_contract_signature_set_id_contract__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_contract_signature_set_id_contract__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_installment_id_contract' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_contract_installment_id_contract is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_contract_installment_id_contract__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_contract_installment_id_contract__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_quotation_id_request' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_service_quotation_id_request is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_service_quotation_id_request__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_service_quotation_id_request__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_request_id_project' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_service_request_id_project is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_service_request_id_project__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_service_request_id_project__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_onsite_survey_report_survey_id' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_onsite_survey_report_survey_id is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_onsite_survey_report_survey_id__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_onsite_survey_report_survey_id__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_technician_appointment_id_survey' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_technician_appointment_id_survey is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_technician_appointment_id_survey__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_technician_appointment_id_survey__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_payment_attempt_item_attempt_installment' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_payment_attempt_item_attempt_installment is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_payment_attempt_item_attempt_installment__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_payment_attempt_item_attempt_installment__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_service_subscription_id_package' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_service_subscription_id_package is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_service_subscription_id_package__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_service_subscription_id_package__hbuild is still present'; END IF;
    SELECT c.oid, c.relkind, i.indisvalid, i.indisunique, i.indimmediate, (i.indpred IS NULL AND i.indexprs IS NULL) AS full_index, t.relname AS table_name,
       ARRAY(SELECT a.attname::text FROM unnest(i.indkey::int2[]) WITH ORDINALITY k(attnum, ord)
             JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum ORDER BY k.ord) AS columns,
       obj_description(c.oid, 'pg_class') AS marker
FROM pg_class c LEFT JOIN pg_index i ON i.indexrelid = c.oid LEFT JOIN pg_class t ON t.oid = i.indrelid INTO r WHERE c.relname = 'ak_contract_service_package_id_subscription' AND c.relnamespace = 'public'::regnamespace;
    IF FOUND AND r.marker IS NOT DISTINCT FROM 'smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening' THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: index ak_contract_service_package_id_subscription is still present'; END IF;
    IF EXISTS (SELECT 1 FROM pg_class WHERE relname = 'ak_contract_service_package_id_subscription__hbuild' AND relnamespace = 'public'::regnamespace) THEN RAISE EXCEPTION 'DatabaseIntegrityHardening Down: build index ak_contract_service_package_id_subscription__hbuild is still present'; END IF;
END
$hardening$;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261203164330_DatabaseIntegrityHardening';

COMMIT;

