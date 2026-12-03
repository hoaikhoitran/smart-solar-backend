# 04 — user_account dependency audit

**Audience:** the database owner and backend leads deciding on schema changes. **Source of truth:** the physical catalog of a disposable PostgreSQL 17 migrated to `20261130175622_InstallationMaterialUsageAndRequestKeys` (HEAD `23b54a7`), cross-checked with the EF model snapshot and the handlers. Classifications and evidence per FK are in `03_FOREIGN_KEY_AUDIT.csv`.

## 1. Numbers

- **128** foreign keys reference `user_account`, from **82** tables (of 118 physical tables / 332 FKs). All 128 are indexed; all are `ON DELETE RESTRICT` except 4 identity tables (`refresh_token`, `auth_action_token`, `password_reset_dispatch`, `user_role`: CASCADE).
- By primary category: AUDIT_TRACEABILITY **75**, OWNERSHIP_AUTHORIZATION **17**, ESSENTIAL_BUSINESS **15**, LEGACY_CANDIDATE **13**, INTENTIONAL_DENORMALIZATION **5**, HISTORICAL_SNAPSHOT **2**, REDUNDANT_CANDIDATE **1**.
- By business group:

| Group | FKs | What it represents |
|---|---:|---|
| A. Customer ownership | 13 | who owns the record (authorization); mostly copies of the contract/survey owner |
| B. Sales responsibility | 8 | Sales owner of a request / quotation / task; legacy Sales-led contract owner |
| C. Technician assignment | 11 | technician responsible for an appointment, schedule, visit or installation |
| D. Manager responsibility | 3 | zone manager, project creator, substitution approver |
| E. Identity, security and role extensions | 8 | 1:1 profile extensions, roles, tokens, admin audit target |
| F. Knowledge base / AI usage ownership | 3 | chat sessions, quota reservations and cost ledger per user |
| G. Notification recipients | 3 | the only reader of a notification row; realtime delivery target |
| H. Payment operation actors | 5 | who confirmed cash, collected / reviewed receipts, approved / recorded refunds |
| I. Historical event / revision actors | 8 | actor of an append-only event or revision row |
| J. Creation, modification and decision actors | 55 | created_by / updated_by / decided_by / verified_by … on operational rows |
| L. Retained legacy tables | 11 | FKs of the 10 physical tables no longer mapped by EF (cleanup pending) |

## 2. Answers to the eight questions

1. **Independently meaningful business facts.**
   - **Groups B–J (104 FKs):** every one records a fact no other relationship supplies — actors, assignments, responsibilities, identity extensions, recipients and AI-usage owners. A `created_by` column is not derivable from anything else, so removing any of them loses information.
   - **Group A (13 customer columns):**
     - 3 are independent facts: `refund_record` (payee), `sales_task`, and `payment_attempt` for after-sales items without a contract.
     - 10 are copies of the survey owner (question 2).
2. **The same customer stored repeatedly.** Thirteen tables carry a `customer_user_id`. Only the survey chain (`survey_request → property_site → customer.user_id`) is the origin:
   - **Write-once copies of an immutable parent:** `quotation`, `customer_contract`, `installation_project`, `service_request`, `service_subscription`, `installation_schedule_proposal`, `dispatch_request`, `contract_collection_case`, `payment_attempt` (contract-bound attempts), `iot_device_binding` (documented snapshot).
   - **Independent facts:** `refund_record` (payee; may reference no contract), `sales_task` (request/entitlement optional) and `payment_attempt` for after-sales items (no contract).
   - **Legacy decision actor:** `installation_equipment_substitution`.
3. **Derivable through a stable parent.** Proven derivable (the parent value is immutable and the copy is written once in the same transaction):
   - `installation_project` (via the 1:1 contract), `service_request` (via the project), `service_subscription` (via the contract), `installation_schedule_proposal` (via the contract), `contract_collection_case` (via the installment's contract), `dispatch_request` (2 hops via survey/property), `quotation` (2 hops).

   Derivable does not mean removable: see question 4.
4. **Required for authorization.** These are read on every customer request:
   - **Columns and checks:** `installation_project.customer_user_id` (`InstallationHandlers.cs:828,837`, IoT `IotTelemetryHandlers.cs:139`), `service_request.customer_user_id` (`ServiceCustomerHandlers.cs:33,648`, `AfterSalesUnitOfWork.cs:74`), `customer_contract.customer_user_id` (~50 references), `quotation.customer_user_id`, `payment_attempt.customer_user_id` (`PaymentUnitOfWork.cs:81`), `service_subscription.customer_user_id`, `installation_schedule_proposal.customer_user_id`.
   - **Also authorization-bearing:** notification recipients, identity tables and KB ownership.

   Replacing them with joins would touch every customer endpoint and buys no correctness that integrity hardening cannot give.
5. **Could produce inconsistent ownership.** All the copies in question 2. On a disposable PostgreSQL the database **accepted** a different customer on the project (P01), contract (P05), quotation (P06), service request (P07), contract-bound payment attempt (P10), subscription (P11) and schedule proposal (P20). No application path producing such a row was found: every copy is taken from the parent in the creating transaction, and no handler reassigns these columns or their sources (`property_site.customer_id`, `survey_request.property_site_id`, contract/quotation customer). The gap is at the **database level** (finding F-01).
6. **Must preserve historical identity.**
   - **Actors and snapshots:** all 75 audit actors; `iot_device_binding.customer_user_id` (owner at binding time, `IotEntities.cs:48`); `quotation.sales_user_id`; legacy `customer_contract.sales_user_id`; `installation_equipment_substitution.customer_user_id` (legacy customer decision); `survey_request_event.previous/new_sale_user_id`.
   - **No FK on purpose:** the append-only `contract_access_audit.actor_user_id`.
   - **No FK, intent not documented:** `dispatch_event`, `technician_appointment_event`, `technician_unavailable_period.created_by_user_id`, `rag_usage_daily.user_id`, `user_role.assigned_by` (finding F-10).
7. **A more appropriate domain entity.** Eleven live "technician" columns reference `user_account`, while `installation_assignment`, `technician_working_period` and `technician_zone_membership` reference `technician_profile`. Pointing them at `technician_profile` would let the database enforce "is a technician" (P15: a customer was accepted as `responsible_technician_user_id`). Eligibility is currently validated by the scheduling/installation handlers, so this is a consistency improvement, not a defect fix (finding F-08).

   `customer.user_id` is 1:1 with `user_account` and every ownership column uses the user id. Re-pointing ownership to `customer.id` would rewrite every authorization query with no integrity gain, so it is **not recommended**.
8. **Obsolete or unused.**
   - 11 FKs live on the 10 retained legacy tables (L).
   - `customer_contract.sales_user_id` is written as `NULL` by both current creation paths (`ContractHandlers.cs:96,390`) and is history only.
   - `installation_equipment_substitution.customer_user_id` receives no new writes since 2026-11-18.
   - `user_account.avatar_file_id` (no FK) has **zero** application references.

## 3. FKs to `user_account` eligible for removal

| Kind | Count | FKs |
|---|---:|---|
| Confirmed redundant (`CONFIRMED_REDUNDANT`) | **0** | — |
| Redundant candidate (derivable, low authorization use) | 1 | `contract_collection_case.customer_user_id` |
| Retained legacy schema (drop with the approved cleanup, after a read-only row check and backup) | 11 | the "L" group below |
| Derivable but load-bearing for authorization (keep, harden instead) | 5 | `installation_project`, `service_request`, `service_subscription`, `installation_schedule_proposal`, `dispatch_request` `.customer_user_id` |

**Genuinely eligible for removal now: 0. After an approved legacy cleanup: 11. With targeted normalization: 12.** Nothing in the evidence supports a
large reduction of `user_account` connectors: 75 of them are audit actors that cannot be derived, and the concentration reflects a single identity
table used for every role, which is a reasonable design for this modular monolith.

## 4. Full inventory

### A. Customer ownership (13)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `fk_contract_collection_case_customer` | `contract_collection_case.customer_user_id` | NO | REDUNDANT_CANDIDATE | Option B: harden H8; Option C: drop and join |
| `FK_customer_contract_user_account_customer_user_id` | `customer_contract.customer_user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP + harden H3 |
| `FK_dispatch_request_user_account_customer_user_id` | `dispatch_request.customer_user_id` | NO | INTENTIONAL_DENORMALIZATION | KEEP |
| `fk_installation_equipment_substitution_customer` | `installation_equipment_substitution.customer_user_id` | YES | LEGACY_CANDIDATE | KEEP for history (no new writes) |
| `FK_installation_project_user_account_customer_user_id` | `installation_project.customer_user_id` | NO | INTENTIONAL_DENORMALIZATION | KEEP (authorization hot path, indexed) + harden H1 |
| `fk_installation_schedule_proposal_customer` | `installation_schedule_proposal.customer_user_id` | NO | INTENTIONAL_DENORMALIZATION | KEEP + harden H13 |
| `fk_iot_device_binding_customer` | `iot_device_binding.customer_user_id` | NO | HISTORICAL_SNAPSHOT | KEEP (history) ; optional H17 |
| `FK_payment_attempt_user_account_customer_user_id` | `payment_attempt.customer_user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP + harden H19 (MATCH SIMPLE on nullable contract_id) |
| `FK_quotation_user_account_customer_user_id` | `quotation.customer_user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP; optional trigger T1 |
| `fk_refund_record_customer` | `refund_record.customer_user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `fk_sales_task_customer` | `sales_task.customer_user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `fk_service_request_customer` | `service_request.customer_user_id` | NO | INTENTIONAL_DENORMALIZATION | KEEP + harden H4 |
| `fk_service_subscription_customer` | `service_subscription.customer_user_id` | NO | INTENTIONAL_DENORMALIZATION | KEEP + harden H9 |

### B. Sales responsibility (8)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `FK_customer_contract_user_account_sales_user_id` | `customer_contract.sales_user_id` | YES | LEGACY_CANDIDATE | KEEP (historical rows); stop exposing as an editable field |
| `FK_quotation_user_account_sales_user_id` | `quotation.sales_user_id` | YES | HISTORICAL_SNAPSHOT | KEEP |
| `fk_sales_task_assignee` | `sales_task.assigned_sales_user_id` | YES | ESSENTIAL_BUSINESS | KEEP |
| `fk_service_quotation_sales` | `service_quotation.sales_user_id` | NO | ESSENTIAL_BUSINESS | KEEP |
| `FK_survey_request_user_account_assigned_sale_id` | `survey_request.assigned_sale_id` | YES | ESSENTIAL_BUSINESS | KEEP |
| `fk_survey_request_event_new_sale` | `survey_request_event.new_sale_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_survey_request_event_previous_sale` | `survey_request_event.previous_sale_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_technician_appointment_user_account_assigned_by_sale_user_id` | `technician_appointment.assigned_by_sale_user_id` | YES | AUDIT_TRACEABILITY | KEEP |

### C. Technician assignment (11)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `FK_cross_zone_authorization_user_account_technician_user_id` | `cross_zone_authorization.technician_user_id` | NO | ESSENTIAL_BUSINESS | KEEP; optional retarget to technician_profile |
| `FK_dispatch_proposal_user_account_technician_user_id` | `dispatch_proposal.technician_user_id` | NO | ESSENTIAL_BUSINESS | KEEP; optional retarget to technician_profile |
| `fk_installation_project_responsible_technician` | `installation_project.responsible_technician_user_id` | YES | ESSENTIAL_BUSINESS | KEEP; consider retargeting to technician_profile (F-08) |
| `fk_installation_schedule_proposal_technician` | `installation_schedule_proposal.technician_user_id` | NO | ESSENTIAL_BUSINESS | KEEP |
| `fk_installation_slot_offer_technician` | `installation_slot_offer.technician_user_id` | NO | ESSENTIAL_BUSINESS | KEEP; optional retarget to technician_profile |
| `FK_onsite_survey_report_user_account_technician_user_id` | `onsite_survey_report.technician_user_id` | NO | ESSENTIAL_BUSINESS | KEEP; optional retarget to technician_profile |
| `fk_service_visit_technician` | `service_visit.technician_user_id` | YES | ESSENTIAL_BUSINESS | KEEP; optional retarget to technician_profile |
| `FK_technician_appointment_user_account_assigned_technician_use~` | `technician_appointment.assigned_technician_user_id` | YES | ESSENTIAL_BUSINESS | KEEP; optional retarget to technician_profile |
| `FK_technician_appointment_user_account_reserved_technician_use~` | `technician_appointment.reserved_technician_user_id` | YES | ESSENTIAL_BUSINESS | KEEP; optional retarget to technician_profile |
| `fk_technician_schedule_conflict_technician` | `technician_schedule_conflict.technician_user_id` | NO | ESSENTIAL_BUSINESS | KEEP; optional retarget to technician_profile |
| `FK_technician_unavailable_period_user_account_technician_user_~` | `technician_unavailable_period.technician_user_id` | NO | ESSENTIAL_BUSINESS | KEEP; optional retarget to technician_profile |

### D. Manager responsibility (3)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `fk_installation_equipment_substitution_manager` | `installation_equipment_substitution.manager_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_installation_project_user_account_manager_user_id` | `installation_project.manager_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_operational_zone_responsible_manager` | `operational_zone.responsible_manager_user_id` | YES | ESSENTIAL_BUSINESS | KEEP |

### E. Identity, security and role extensions (8)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `FK_auth_action_token_user_account_user_id` | `auth_action_token.user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `FK_customer_user_account_user_id` | `customer.user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `fk_password_reset_dispatch_user` | `password_reset_dispatch.user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `FK_refresh_token_user_account_user_id` | `refresh_token.user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `FK_technician_profile_user_account_user_id` | `technician_profile.user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `FK_user_account_audit_user_account_actor_user_id` | `user_account_audit.actor_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_user_account_audit_user_account_target_user_id` | `user_account_audit.target_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_user_role_user_account_user_id` | `user_role.user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |

### F. Knowledge base / AI usage ownership (3)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `fk_ai_usage_ledger_user` | `ai_usage_ledger.user_id` | YES | OWNERSHIP_AUTHORIZATION | KEEP |
| `FK_chat_session_user_account_user_id` | `chat_session.user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `FK_rag_usage_reservation_user_account_user_id` | `rag_usage_reservation.user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |

### G. Notification recipients (3)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `fk_after_sales_notification_recipient` | `after_sales_notification.recipient_user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `FK_dispatch_notification_user_account_recipient_user_id` | `dispatch_notification.recipient_user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |
| `FK_scheduling_notification_user_account_recipient_user_id` | `scheduling_notification.recipient_user_id` | NO | OWNERSHIP_AUTHORIZATION | KEEP |

### H. Payment operation actors (5)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `fk_cash_receipt_submission_collected_by` | `cash_receipt_submission.collected_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_cash_receipt_submission_reviewed_by` | `cash_receipt_submission.reviewed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_payment_attempt_confirmed_by` | `payment_attempt.confirmed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_refund_record_approved_by` | `refund_record.approved_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_refund_record_recorded_by` | `refund_record.recorded_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |

### I. Historical event / revision actors (8)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `fk_after_sales_event_actor` | `after_sales_event.actor_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_contract_event_user_account_actor_user_id` | `contract_event.actor_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_installation_event_user_account_actor_user_id` | `installation_event.actor_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_knowledge_document_audience_change_user_account_actor_user_~` | `knowledge_document_audience_change.actor_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_knowledge_publication_approval_user_account_actor_user_id` | `knowledge_publication_approval.actor_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_quotation_event_user_account_actor_user_id` | `quotation_event.actor_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_survey_request_event_actor` | `survey_request_event.actor_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_system_setting_revision_user_account_changed_by` | `system_setting_revision.changed_by` | NO | AUDIT_TRACEABILITY | KEEP |

### J. Creation, modification and decision actors (55)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `fk_ai_usage_ledger_reviewed_by` | `ai_usage_ledger.reviewed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_contract_collection_activity_actor` | `contract_collection_activity.actor_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_contract_collection_case_resolved_by` | `contract_collection_case.resolved_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_contract_signature_set_created_by` | `contract_signature_set.created_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_contract_signature_set_finalized_by` | `contract_signature_set.finalized_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_contract_signature_submission_user_account_reviewed_by_user~` | `contract_signature_submission.reviewed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_contract_signature_submission_user_account_submitted_by_use~` | `contract_signature_submission.submitted_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_contract_signed_page_uploaded_by` | `contract_signed_page.uploaded_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_cross_zone_authorization_user_account_authorized_by_user_id` | `cross_zone_authorization.authorized_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_customer_contract_discarded_by` | `customer_contract.discarded_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_customer_contract_user_account_official_document_confirmed_~` | `customer_contract.official_document_confirmed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_customer_contract_user_account_reviewed_by_user_id` | `customer_contract.reviewed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_disaster_claim_decided_by` | `disaster_claim.decided_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_dispatch_proposal_user_account_proposed_by_user_id` | `dispatch_proposal.proposed_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_dispatch_request_user_account_resolved_by_user_id` | `dispatch_request.resolved_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_file_reference_user_account_uploaded_by_user_id` | `file_reference.uploaded_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_installation_acceptance_user_account_decided_by_user_id` | `installation_acceptance.decided_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_installation_acceptance_user_account_requested_by_user_id` | `installation_acceptance.requested_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_installation_assignment_assigned_by` | `installation_assignment.assigned_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_installation_checklist_item_user_account_verified_by_user_id` | `installation_checklist_item.verified_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_installation_evidence_added_by` | `installation_evidence.added_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_installation_material_usage_recorded_by` | `installation_material_usage.recorded_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_installation_material_usage_updated_by` | `installation_material_usage.updated_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_installation_request_key_actor` | `installation_request_key.actor_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_installation_schedule_proposal_cancelled_by` | `installation_schedule_proposal.cancelled_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_installation_schedule_proposal_created_by` | `installation_schedule_proposal.created_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_installation_slot_offer_created_by` | `installation_slot_offer.created_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_installed_asset_user_account_registered_by_user_id` | `installed_asset.registered_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_iot_device_created_by` | `iot_device.created_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_iot_device_disabled_by` | `iot_device.disabled_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_iot_device_binding_bound_by` | `iot_device_binding.bound_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_iot_device_binding_released_by` | `iot_device_binding.released_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_knowledge_document_user_account_created_by_user_id` | `knowledge_document.created_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_knowledge_document_version_user_account_created_by_user_id` | `knowledge_document_version.created_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_knowledge_document_version_user_account_shared_scope_approv~` | `knowledge_document_version.shared_scope_approved_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_onsite_survey_amendment_user_account_author_user_id` | `onsite_survey_amendment.author_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `FK_onsite_survey_attachment_user_account_added_by_user_id` | `onsite_survey_attachment.added_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_operational_zone_created_by` | `operational_zone.created_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_operational_zone_updated_by` | `operational_zone.updated_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_operational_zone_commune_assigned_by` | `operational_zone_commune.assigned_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_operational_zone_commune_removed_by` | `operational_zone_commune.removed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_product_image_user_account_created_by` | `product_image.created_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_quotation_user_account_closed_by_user_id` | `quotation.closed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_rag_configuration_user_account_activated_by_user_id` | `rag_configuration.activated_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_rag_configuration_user_account_created_by_user_id` | `rag_configuration.created_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_selected_simulation_user_account` | `selected_simulation.selected_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_service_evidence_added_by` | `service_evidence.added_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_service_item_reported_by` | `service_item.reported_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_service_visit_assigned_by` | `service_visit.assigned_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_survey_request_closed_by` | `survey_request.closed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_system_setting_user_account_updated_by_user_id` | `system_setting.updated_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_system_settings_version_user_account_updated_by_user_id` | `system_settings_version.updated_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `FK_technician_appointment_user_account_booked_by_user_id` | `technician_appointment.booked_by_user_id` | NO | AUDIT_TRACEABILITY | KEEP |
| `fk_technician_zone_membership_assigned_by` | `technician_zone_membership.assigned_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |
| `fk_technician_zone_membership_removed_by` | `technician_zone_membership.removed_by_user_id` | YES | AUDIT_TRACEABILITY | KEEP |

### L. Retained legacy tables (11)

| FK | Column | Nullable | Category | Recommendation |
|---|---|---|---|---|
| `FK_installation_milestone_user_account_completed_by_user_id` | `installation_milestone.completed_by_user_id` | YES | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `FK_installation_milestone_evidence_user_account_added_by_user_~` | `installation_milestone_evidence.added_by_user_id` | NO | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `FK_installation_shift_assignment_user_account_technician_user_~` | `installation_shift_assignment.technician_user_id` | NO | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `FK_installation_team_member_user_account_assigned_by_user_id` | `installation_team_member.assigned_by_user_id` | NO | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `FK_installation_team_member_user_account_technician_user_id` | `installation_team_member.technician_user_id` | NO | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `fk_service_area_responsible_manager` | `service_area.responsible_manager_user_id` | YES | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `FK_solar_simulation_user_account_created_by_user_id` | `solar_simulation.created_by_user_id` | NO | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `FK_technician_schedule_recalculation_user_account_technician_u~` | `technician_schedule_recalculation.technician_user_id` | NO | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `fk_technician_service_area_assigned_by` | `technician_service_area.assigned_by_user_id` | YES | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `fk_technician_service_area_removed_by` | `technician_service_area.removed_by_user_id` | YES | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
| `FK_technician_travel_estimate_user_account_technician_user_id` | `technician_travel_estimate.technician_user_id` | NO | LEGACY_CANDIDATE | DROP with the legacy cleanup after a read-only row check and backup (L1) |
