START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE service_item_fact_confirmation DROP CONSTRAINT ck_service_item_fact_confirmation_fact;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE service_item_fact_confirmation DROP CONSTRAINT ck_service_item_fact_confirmation_outcome;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item DROP CONSTRAINT ck_equipment_pickup_item_not_repaired;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item DROP CONSTRAINT ck_equipment_pickup_item_returned;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE warranty_policy_fault ADD replacement_eligible boolean NOT NULL DEFAULT FALSE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE warranty_policy ADD replacement_conditions character varying(2000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE warranty_policy ADD replacement_duration_months integer;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE warranty_policy ADD replacement_exclusions character varying(2000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE warranty_policy ADD replacement_terms_model character varying(30) NOT NULL DEFAULT 'LEGACY_REMEDY_SCOPE';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE service_item ADD replacement_eligibility_evaluated_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE service_item ADD replacement_eligibility_json text;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE service_item ADD replacement_eligibility_result character varying(20);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE service_coverage_allocation ADD covered_serial_number character varying(100);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE installed_asset ADD non_operational_reason character varying(1000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE installed_asset ADD non_operational_since timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item ADD handed_back_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item ADD return_booked_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item ADD return_booking_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item ADD return_preferred_starts_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item ADD return_ready_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE contract_warranty_item ADD replacement_conditions character varying(2000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE contract_warranty_item ADD replacement_duration_months integer;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE contract_warranty_item ADD replacement_exclusions character varying(2000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE contract_warranty_item ADD replacement_terms_model character varying(30) NOT NULL DEFAULT 'LEGACY_REMEDY_SCOPE';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE warranty_policy_fault ADD CONSTRAINT ck_warranty_policy_fault_replacement CHECK (NOT replacement_eligible OR treatment = 'COVERED');
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE warranty_policy ADD CONSTRAINT ck_warranty_policy_replacement CHECK ((replacement_duration_months IS NULL AND replacement_conditions IS NULL AND replacement_exclusions IS NULL) OR (category = 'MANUFACTURER' AND replacement_terms_model = 'INDEPENDENT' AND replacement_duration_months BETWEEN 1 AND 600));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE warranty_policy ADD CONSTRAINT ck_warranty_policy_replacement_model CHECK (replacement_terms_model IN ('LEGACY_REMEDY_SCOPE', 'INDEPENDENT'));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE service_item_fact_confirmation ADD CONSTRAINT ck_service_item_fact_confirmation_fact CHECK (fact IN ('CONDITIONS', 'EXCLUSIONS', 'EVIDENCE', 'DEFECT_CAUSE', 'REPLACE_CONDITIONS', 'REPLACE_EXCLUSIONS'));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE service_item_fact_confirmation ADD CONSTRAINT ck_service_item_fact_confirmation_outcome CHECK ((fact = 'CONDITIONS' AND outcome IN ('SATISFIED', 'NOT_SATISFIED')) OR (fact = 'EXCLUSIONS' AND outcome IN ('NOT_APPLICABLE', 'APPLIES')) OR (fact = 'EVIDENCE' AND outcome IN ('SUFFICIENT', 'INSUFFICIENT')) OR (fact = 'DEFECT_CAUSE' AND outcome IN ('PRODUCT_DEFECT', 'NOT_PRODUCT_DEFECT')) OR (fact = 'REPLACE_CONDITIONS' AND outcome IN ('SATISFIED', 'NOT_SATISFIED')) OR (fact = 'REPLACE_EXCLUSIONS' AND outcome IN ('NOT_APPLICABLE', 'APPLIES')));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item ADD CONSTRAINT ck_equipment_pickup_item_not_repaired CHECK (repair_outcome IS NULL OR repair_outcome <> 'NOT_REPAIRED' OR (outcome_evidence_id IS NOT NULL AND original_disposition IS NOT NULL));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item ADD CONSTRAINT ck_equipment_pickup_item_return_booking CHECK ((return_booked_at IS NULL) = (return_preferred_starts_at IS NULL) AND (return_booked_at IS NULL) = (return_booking_id IS NULL) AND (return_booked_at IS NULL OR return_ready_at IS NOT NULL));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE equipment_pickup_item ADD CONSTRAINT ck_equipment_pickup_item_returned CHECK (status NOT IN ('RETURNED', 'REPLACED') OR (returned_serial_number IS NOT NULL AND return_visit_id IS NOT NULL AND return_photo_evidence_id IS NOT NULL AND return_serial_label_evidence_id IS NOT NULL AND returned_by_user_id IS NOT NULL AND (reinstalled_at IS NOT NULL OR unrepaired_return_authorized_at IS NOT NULL) AND repair_outcome IS NOT NULL));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE contract_warranty_item ADD CONSTRAINT ck_contract_warranty_item_replacement CHECK ((replacement_duration_months IS NULL AND replacement_conditions IS NULL AND replacement_exclusions IS NULL) OR (status = 'SNAPSHOTTED' AND category = 'MANUFACTURER' AND replacement_terms_model = 'INDEPENDENT' AND replacement_duration_months BETWEEN 1 AND 600));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    ALTER TABLE contract_warranty_item ADD CONSTRAINT ck_contract_warranty_item_replacement_model CHECK (replacement_terms_model IN ('LEGACY_REMEDY_SCOPE', 'INDEPENDENT'));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN

    UPDATE equipment_pickup_item p
    SET return_ready_at = COALESCE(p.replacement_approved_at, p.unrepaired_return_authorized_at, p.received_back_at, p.updated_at)
    FROM equipment_pickup_receipt r
    WHERE r.id = p.receipt_id AND r.status = 'CONFIRMED' AND p.status = 'UNDER_REPAIR' AND p.return_ready_at IS NULL
      AND ((p.repair_outcome = 'REPAIRED' AND p.received_back_at IS NOT NULL)
           OR (p.repair_outcome = 'REPLACED_BY_MANUFACTURER' AND p.replacement_approved_at IS NOT NULL)
           OR (p.repair_outcome = 'NOT_REPAIRED' AND p.unrepaired_return_authorized_at IS NOT NULL));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN

    UPDATE equipment_pickup_item p
    SET return_booking_id = v.id, return_booked_at = v.created_at, return_preferred_starts_at = v.starts_at
    FROM equipment_pickup_receipt r,
         (SELECT DISTINCT ON (request_id) id, request_id, created_at, starts_at
          FROM service_visit
          WHERE status IN ('SCHEDULED', 'IN_PROGRESS') AND purpose IN ('REPAIR', 'REWORK')
          ORDER BY request_id, starts_at DESC) v
    WHERE r.id = p.receipt_id AND v.request_id = r.request_id AND r.status = 'CONFIRMED'
      AND p.status = 'UNDER_REPAIR' AND p.return_ready_at IS NOT NULL AND p.return_booked_at IS NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN

    UPDATE equipment_pickup_item SET handed_back_at = reinstalled_at
    WHERE status IN ('RETURNED', 'REPLACED') AND handed_back_at IS NULL AND reinstalled_at IS NOT NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN

    UPDATE installed_asset a
    SET non_operational_since = p.reinstalled_at,
        non_operational_reason = left('Off-site repair failed: ' || coalesce(p.unrepaired_return_reason, 'returned unrepaired'), 1000)
    FROM (SELECT DISTINCT ON (asset_id) asset_id, status, unrepaired_return_authorized_at, unrepaired_return_reason, reinstalled_at
          FROM equipment_pickup_item WHERE status IN ('RETURNED', 'REPLACED')
          ORDER BY asset_id, updated_at DESC) p
    WHERE a.id = p.asset_id AND a.status = 'ACTIVE' AND a.non_operational_since IS NULL
      AND p.status = 'RETURNED' AND p.unrepaired_return_authorized_at IS NOT NULL AND p.reinstalled_at IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM service_item si WHERE si.asset_id = a.id AND si.status = 'DONE' AND si.updated_at > p.reinstalled_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity', '8.0.34');
    END IF;
END $EF$;
COMMIT;
