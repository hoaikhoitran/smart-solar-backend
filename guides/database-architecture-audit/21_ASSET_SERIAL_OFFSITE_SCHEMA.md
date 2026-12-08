# 21 — Equipment serial and off-site repair schema (migration `20261208152909_AssetSerialAndOffSiteRepair`)

Generated from the PostgreSQL catalog of a throwaway database migrated to head on 2026-12-08 (uncommitted working tree on `feat/domain-fk-normalization`).
The migration only CREATES two tables; no existing table, column, constraint or row changes, and its Down drops exactly these two tables.

| Measure | Value |
|---|---|
| Physical FKs, freshly migrated database at head | 304 (was 289 at `CustomerDomainForeignKeyNormalization`) |
| Physical FKs, production-derived manifest `20a_physical_fk_manifest.csv` after this migration | 308 (293 + 15) |
| FKs to `user_account` | +1 (`fk_equipment_pickup_item_replacement_approved_by`: the approving Manager / Admin has no profile table) |
| Unvalidated constraints | 0 |

Off-site status, warranty continuation, automatic replacement and lot identification otherwise reuse existing tables (`installed_asset`, `service_evidence`,
`service_coverage_allocation`, `after_sales_event`); the after-hours authorization is an `after_sales_event` (`VISIT_AFTER_HOURS_AUTHORIZED`), not a column.

## Foreign keys (all RESTRICT / NO ACTION, validated, not deferrable)

| Constraint | Table | Column | Null | References |
|---|---|---|---|---|
| `fk_equipment_pickup_item_asset` | `equipment_pickup_item` | `asset_id` | NOT NULL | `installed_asset(id)` |
| `fk_equipment_pickup_item_equipment_photo` | `equipment_pickup_item` | `equipment_photo_evidence_id` | NOT NULL | `service_evidence(id)` |
| `fk_equipment_pickup_item_outcome_evidence` | `equipment_pickup_item` | `outcome_evidence_id` | NULLABLE | `service_evidence(id)` |
| `fk_equipment_pickup_item_receipt` | `equipment_pickup_item` | `receipt_id` | NOT NULL | `equipment_pickup_receipt(id)` |
| `fk_equipment_pickup_item_replacement_approved_by` | `equipment_pickup_item` | `replacement_approved_by_user_id` | NULLABLE | `user_account(id)` |
| `fk_equipment_pickup_item_replacement_asset` | `equipment_pickup_item` | `replacement_asset_id` | NULLABLE | `installed_asset(id)` |
| `fk_equipment_pickup_item_replacement_evidence` | `equipment_pickup_item` | `replacement_evidence_id` | NULLABLE | `service_evidence(id)` |
| `fk_equipment_pickup_item_return_photo` | `equipment_pickup_item` | `return_photo_evidence_id` | NULLABLE | `service_evidence(id)` |
| `fk_equipment_pickup_item_return_serial_photo` | `equipment_pickup_item` | `return_serial_label_evidence_id` | NULLABLE | `service_evidence(id)` |
| `fk_equipment_pickup_item_return_visit` | `equipment_pickup_item` | `return_visit_id` | NULLABLE | `service_visit(id)` |
| `fk_equipment_pickup_item_returned_by` | `equipment_pickup_item` | `returned_by_user_id` | NULLABLE | `technician_profile(user_id)` |
| `fk_equipment_pickup_item_serial_photo` | `equipment_pickup_item` | `serial_label_evidence_id` | NOT NULL | `service_evidence(id)` |
| `fk_equipment_pickup_item_service_item` | `equipment_pickup_item` | `service_item_id` | NOT NULL | `service_item(id)` |
| `fk_equipment_pickup_receipt_request` | `equipment_pickup_receipt` | `request_id` | NOT NULL | `service_request(id)` |
| `fk_equipment_pickup_receipt_visit` | `equipment_pickup_receipt` | `visit_id` | NOT NULL | `service_visit(id)` |

## Check constraints

| Table | Constraint | Definition |
|---|---|---|
| `equipment_pickup_item` | `ck_equipment_pickup_item_not_repaired` | `CHECK (((repair_outcome IS NULL) OR ((repair_outcome)::text <> 'NOT_REPAIRED'::text) OR ((replacement_required_at IS NOT NULL) AND (outcome_evidence_id IS NOT NULL) AND (original_disposition IS NOT NULL))))` |
| `equipment_pickup_item` | `ck_equipment_pickup_item_original_serial` | `CHECK ((length(TRIM(BOTH FROM original_serial_number)) > 0))` |
| `equipment_pickup_item` | `ck_equipment_pickup_item_outcome` | `CHECK (((repair_outcome IS NULL) OR ((repair_outcome)::text = ANY ((ARRAY['REPAIRED'::character varying, 'REPLACED_BY_MANUFACTURER'::character varying, 'NOT_REPAIRED'::character varying])::text[]))))` |
| `equipment_pickup_item` | `ck_equipment_pickup_item_replaced` | `CHECK (((((status)::text = 'REPLACED'::text) = (replacement_asset_id IS NOT NULL)) AND (((status)::text <> 'REPLACED'::text) OR ((repair_outcome)::text = 'REPLACED_BY_MANUFACTURER'::text))))` |
| `equipment_pickup_item` | `ck_equipment_pickup_item_replacement` | `CHECK ((((replacement_serial_number IS NULL) = (replacement_approved_at IS NULL)) AND ((replacement_serial_number IS NULL) = (replacement_evidence_id IS NULL)) AND ((replacement_serial_number IS NULL) = (replacement_approved_by_user_id IS NULL)) AND ((replacement_serial_number IS NULL) = (replacement_reason IS NULL)) AND ((replacement_serial_number IS NULL) = (replacement_manufacturer IS NULL)) AND ((replacement_serial_number IS NULL) = (replacement_model IS NULL)) AND ((replacement_serial_number IS NULL) = ((repair_outcome IS NULL) OR ((repair_outcome)::text <> 'REPLACED_BY_MANUFACTURER'::text)))))` |
| `equipment_pickup_item` | `ck_equipment_pickup_item_returned` | `CHECK ((((status)::text <> ALL ((ARRAY['RETURNED'::character varying, 'REPLACED'::character varying])::text[])) OR ((returned_serial_number IS NOT NULL) AND (return_visit_id IS NOT NULL) AND (return_photo_evidence_id IS NOT NULL) AND (return_serial_label_evidence_id IS NOT NULL) AND (returned_by_user_id IS NOT NULL) AND (reinstalled_at IS NOT NULL) AND (repair_outcome IS NOT NULL))))` |
| `equipment_pickup_item` | `ck_equipment_pickup_item_status` | `CHECK (((status)::text = ANY ((ARRAY['UNDER_REPAIR'::character varying, 'RETURNED'::character varying, 'REPLACED'::character varying, 'CANCELLED'::character varying])::text[])))` |
| `equipment_pickup_receipt` | `ck_equipment_pickup_receipt_acknowledged` | `CHECK ((((status)::text <> 'CONFIRMED'::text) OR (customer_acknowledged_at IS NOT NULL)))` |
| `equipment_pickup_receipt` | `ck_equipment_pickup_receipt_cancelled` | `CHECK (((((status)::text = 'CANCELLED'::text) = (cancelled_at IS NOT NULL)) AND ((cancelled_at IS NULL) OR (customer_acknowledged_at IS NULL))))` |
| `equipment_pickup_receipt` | `ck_equipment_pickup_receipt_destination` | `CHECK (((destination_type)::text = ANY ((ARRAY['COMPANY_WORKSHOP'::character varying, 'MANUFACTURER'::character varying, 'SERVICE_CENTER'::character varying])::text[])))` |
| `equipment_pickup_receipt` | `ck_equipment_pickup_receipt_purpose` | `CHECK (((purpose)::text = ANY ((ARRAY['WARRANTY'::character varying, 'REPAIR'::character varying])::text[])))` |
| `equipment_pickup_receipt` | `ck_equipment_pickup_receipt_status` | `CHECK (((status)::text = ANY ((ARRAY['PENDING_ACKNOWLEDGEMENT'::character varying, 'CONFIRMED'::character varying, 'CANCELLED'::character varying])::text[])))` |

## Indexes (unique and partial unique indexes enforce the concurrency invariants)

| Table | Index | Definition |
|---|---|---|
| `equipment_pickup_item` | `IX_equipment_pickup_item_replacement_approved_by_user_id` | `CREATE INDEX "IX_equipment_pickup_item_replacement_approved_by_user_id" ON public.equipment_pickup_item USING btree (replacement_approved_by_user_id)` |
| `equipment_pickup_item` | `IX_equipment_pickup_item_return_visit_id` | `CREATE INDEX "IX_equipment_pickup_item_return_visit_id" ON public.equipment_pickup_item USING btree (return_visit_id)` |
| `equipment_pickup_item` | `IX_equipment_pickup_item_returned_by_user_id` | `CREATE INDEX "IX_equipment_pickup_item_returned_by_user_id" ON public.equipment_pickup_item USING btree (returned_by_user_id)` |
| `equipment_pickup_item` | `PK_equipment_pickup_item` | `CREATE UNIQUE INDEX "PK_equipment_pickup_item" ON public.equipment_pickup_item USING btree (id)` |
| `equipment_pickup_item` | `ix_equipment_pickup_item_receipt` | `CREATE INDEX ix_equipment_pickup_item_receipt ON public.equipment_pickup_item USING btree (receipt_id)` |
| `equipment_pickup_item` | `ix_equipment_pickup_item_service_item` | `CREATE INDEX ix_equipment_pickup_item_service_item ON public.equipment_pickup_item USING btree (service_item_id)` |
| `equipment_pickup_item` | `ux_equipment_pickup_item_active_asset` | `CREATE UNIQUE INDEX ux_equipment_pickup_item_active_asset ON public.equipment_pickup_item USING btree (asset_id) WHERE ((status)::text = 'UNDER_REPAIR'::text)` |
| `equipment_pickup_item` | `ux_equipment_pickup_item_equipment_photo` | `CREATE UNIQUE INDEX ux_equipment_pickup_item_equipment_photo ON public.equipment_pickup_item USING btree (equipment_photo_evidence_id)` |
| `equipment_pickup_item` | `ux_equipment_pickup_item_outcome_evidence` | `CREATE UNIQUE INDEX ux_equipment_pickup_item_outcome_evidence ON public.equipment_pickup_item USING btree (outcome_evidence_id) WHERE (outcome_evidence_id IS NOT NULL)` |
| `equipment_pickup_item` | `ux_equipment_pickup_item_replacement_asset` | `CREATE UNIQUE INDEX ux_equipment_pickup_item_replacement_asset ON public.equipment_pickup_item USING btree (replacement_asset_id) WHERE (replacement_asset_id IS NOT NULL)` |
| `equipment_pickup_item` | `ux_equipment_pickup_item_replacement_evidence` | `CREATE UNIQUE INDEX ux_equipment_pickup_item_replacement_evidence ON public.equipment_pickup_item USING btree (replacement_evidence_id) WHERE (replacement_evidence_id IS NOT NULL)` |
| `equipment_pickup_item` | `ux_equipment_pickup_item_replacement_serial` | `CREATE UNIQUE INDEX ux_equipment_pickup_item_replacement_serial ON public.equipment_pickup_item USING btree (replacement_manufacturer, replacement_serial_number) WHERE (replacement_serial_number IS NOT NULL)` |
| `equipment_pickup_item` | `ux_equipment_pickup_item_return_photo` | `CREATE UNIQUE INDEX ux_equipment_pickup_item_return_photo ON public.equipment_pickup_item USING btree (return_photo_evidence_id) WHERE (return_photo_evidence_id IS NOT NULL)` |
| `equipment_pickup_item` | `ux_equipment_pickup_item_return_serial_photo` | `CREATE UNIQUE INDEX ux_equipment_pickup_item_return_serial_photo ON public.equipment_pickup_item USING btree (return_serial_label_evidence_id) WHERE (return_serial_label_evidence_id IS NOT NULL)` |
| `equipment_pickup_item` | `ux_equipment_pickup_item_serial_photo` | `CREATE UNIQUE INDEX ux_equipment_pickup_item_serial_photo ON public.equipment_pickup_item USING btree (serial_label_evidence_id)` |
| `equipment_pickup_receipt` | `IX_equipment_pickup_receipt_visit_id` | `CREATE INDEX "IX_equipment_pickup_receipt_visit_id" ON public.equipment_pickup_receipt USING btree (visit_id)` |
| `equipment_pickup_receipt` | `PK_equipment_pickup_receipt` | `CREATE UNIQUE INDEX "PK_equipment_pickup_receipt" ON public.equipment_pickup_receipt USING btree (id)` |
| `equipment_pickup_receipt` | `ix_equipment_pickup_receipt_request` | `CREATE INDEX ix_equipment_pickup_receipt_request ON public.equipment_pickup_receipt USING btree (request_id)` |
| `equipment_pickup_receipt` | `ux_equipment_pickup_receipt_number` | `CREATE UNIQUE INDEX ux_equipment_pickup_receipt_number ON public.equipment_pickup_receipt USING btree (receipt_number)` |

## The 4-FK difference between a fresh database (304) and the manifest (308) — verified 2026-12-09

Evidence: a read-only query of the production catalog (`BEGIN READ ONLY … ROLLBACK`, `default_transaction_read_only = on`) returned 293 FKs, 87 to
`user_account`, 0 unvalidated, last applied migration `20261204044819_CustomerDomainForeignKeyNormalization` (46 migrations), pickup tables absent. A
freshly migrated database at the same migration has 289. The 4 FKs present only in production:

| Constraint | Source table.column | References | Origin | Expected drift | Deployment impact |
|---|---|---|---|---|---|
| `knowledge_chunk_document_id_fkey` | `knowledge_chunk_openai_1536.document_id` | `knowledge_document.id` | RAG service DDL `src/SmartSolar.RagService/sql/knowledge_chunk.sql` (inline `REFERENCES`, not EF) | yes | none |
| `knowledge_chunk_version_id_fkey` | `knowledge_chunk_openai_1536.version_id` | `knowledge_document_version.id` | same | yes | none |
| `knowledge_chunk_document_id_fkey1` | `knowledge_chunk.document_id` | `knowledge_document.id` | RAG service DDL `knowledge_chunk_local_1024.sql` | yes | none |
| `knowledge_chunk_version_id_fkey1` | `knowledge_chunk.version_id` | `knowledge_document_version.id` | same | yes | none |

Names, tables and referenced tables come from the catalog; the column names come from the RAG DDL (the catalog query did not select the column list —
consistent with the constraint names, but the column attribution is from source, not catalog). The tables are created by the RAG service, so EF never
creates them on a fresh database; this drift is already documented in migration `20261013182132`. No EF migration references them. After this migration
production is expected at 308 (293 + 15) — NOT VERIFIED until the owner applies it; the fresh database is verified at 304.

## Historical warranty commencement (data, not schema) — scripts 22a / 22b

* `22a_historical_warranty_preflight_readonly.sql`: read-only counts. Production result 2026-12-09: 1 asset already dated (kept), 26 assets in 12 projects
  datable from the customer's own persisted acceptance, 4 without reliable evidence, 7 with an unknown or unverified duration, 0 replacements without
  warranty. Nothing is inferred from the deployment date, a staff acceptance or `handover_at` alone.
* `22b_historical_warranty_backfill.sql`: one transaction, idempotent, only rows with no warranty start; executed unchanged twice by
  `PostgresHistoricalWarrantyBackfillTests` on a disposable local database (customer vs staff evidence, unknown duration, `LEGACY_UNVERIFIED`, existing
  dates, replacement continuation, result identical to the application's own calculation). It is NOT part of the migration and has NOT been executed on
  any shared or production database: owner approval and a backup are required.
