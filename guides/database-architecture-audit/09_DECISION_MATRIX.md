# 09 — Decision matrix

**Audience:** the project owner approving (or not) a database change. Baseline: **118 tables, 332 FKs, 128 FKs to `user_account`**. Physical
catalog of HEAD `23b54a7`, migration `20261130175622_InstallationMaterialUsageAndRequestKeys`. IDs refer to 05 (findings) and 07 (design).

> **Update 2026-12-03 (final pre-implementation review):** superseded where it conflicts with `10_INTEGRITY_HARDENING_DDL.md`, `11_LIVE_READ_ONLY_PREFLIGHT.md`, `12_FINAL_IMPLEMENTATION_PROPOSAL.md` and `13_LEGACY_CLEANUP_PLAN.md`. The final decisions (APPROVE / DEFER / REJECT / BLOCKED) are in 12 §H.

## 1. Proposed changes

| ID | Entity | Problem | Proposed action | Evidence | Business impact | Risk | Effort | FK count change | Recommendation |
|---|---|---|---|---|---|---|---|---|---|
| H1–H4, H9, H10, H13, H14, H19, H22, H23 + K1–K7 | installation_project, customer_contract, quotation, service_request, service_subscription, installation_schedule_proposal, payment_attempt, dispatch_request, technician_appointment | F-01: copied customer/survey/property values not tied to their parent (authorization data) | Composite FKs to parent alternate keys; NOT VALID → VALIDATE | P01–P07, P10–P12, P19, P20 accepted; Q01–Q16, Q23, Q27–Q28 | None (all write paths already consistent) | Low | 1.5 d | **+11** | **Approve (priority 1)** |
| H5–H8, H11, H12, H16, H18, H24–H26 + K8–K14 | service_request, contract_signed_page, contract_collection_case, cash_receipt_submission, installation_equipment_substitution, installed_asset, quotation, onsite_survey_report | F-02: cross-record references not pinned to the same parent | Composite FKs | P08, P09, P18 accepted; catalog for the rest | None | Low | 1 d | **+11** | **Approve (priority 1)** |
| H15, H17 | installation_schedule_proposal, iot_device_binding | Late-bound project / snapshot owner unconstrained | Composite FKs | catalog; Q27, Q30 | None | Low | 0.25 d | **+2** | Approve with priority 1 |
| H20 | contract_installment | F-03: `current_payment_attempt_id` no FK (dangling accepted) | FK + index (nullable cycle with payment_attempt) | P13 accepted; Q21 | None | Low–Medium (EF save ordering on a cycle; test) | 0.5 d | **+1** | Approve (priority 2) |
| H21 *or* N7 | contract_service_package | F-03: back-pointer `subscription_id` duplicates the authoritative FK, no FK | H21: add FK; or N7: drop the column and derive | P14 accepted; Q24, Q25 | None (N7: provisioning code change) | Low (H21) / Medium (N7) | 0.25 d / 1 d | **+1** (H21) / **0** (N7) | H21 now; N7 with S2 |
| T1 | quotation, dispatch_request | Customer vs survey owner (2 hops) not enforceable by FK | Optional `BEFORE INSERT` trigger, or monitor Q06/Q28 | P06 accepted | None | Medium (trigger maintenance) | 0.5 d | 0 | Optional; monitoring first |
| L1 | 10 legacy tables, 9 columns | F-04: physical schema outside the EF model, `RESTRICT` FKs into live tables | Archive rows found by Q44, then drop | catalog diff; 0 code references; config comments | None (unused) | Low technical, irreversible without export | 1 d | **−28** (−11 to user_account) | **Approve after Q44 and backup (priority 2)** |
| N1, N2 | contract_collection_case | F-05: contract and customer repeat the installment's contract | Drop; compute in `CollectionCaseView` | derivation proven; reads listed in 06 | None if DTO kept | Medium (expand/contract) | 1 d | **−2** (−1 user) | Defer (H7/H8 suffice) |
| N3 | contract_signed_page | F-05: contract repeats the signature set's contract | Drop; filter through the set | P09; reads in 06 | None | Medium | 0.5 d | **−1** | Defer (H6 suffices) |
| N4, N5 | installation_equipment_substitution | F-05: contract / quotation repeat the project's | Drop; compute `quotationId` | catalog; immutable contract.quotation_id | None if DTO kept | Low–Medium | 0.5 d | **−2** | Defer (H16 suffices) |
| N6 | installation_schedule_proposal | F-05: late-bound project repeats the 1:1 project | Drop; compute `projectId` | catalog | **FE reads `projectId`**: must stay computed | Medium | 0.5 d | **−1** | Defer (H15 suffices) |
| N8 | user_account | F-07: `avatar_file_id` unused, no FK | Drop (or FK when the feature exists) | 0 references; P16 | None | Low | 0.25 d | 0 | Approve with L1 |
| R1 | 7 tables | Intentional denormalization of customer / property | Drop 12 columns, join everywhere | 06 §5 | Every customer endpoint touched | High | 2–3 w | **−12** (−5 user) | **Reject** |
| R2 | 11 technician columns | F-06: target `user_account`, not `technician_profile` | Re-point FKs | P15 accepted; Q33 | None | Low–Medium (needs Q33 = 0 live) | 0.5 d | 0 (−11 to user_account) | Optional, after Q33 |
| F-08 actors | dispatch_event, technician_appointment_event, technician_unavailable_period, user_role, rag_usage_daily | FK-less actor columns, intent undocumented | Document, or add FKs after Q45 = 0 | catalog; Q45 | None | Low | 0.5 d | up to +7 | Document now; decide later |

## 2. Implementation scenarios (counts calculated from the changes above)

| Scenario | Contents | Tables | FKs | FKs → user_account | Unique keys added | API / FE change | Effort | Recommendation |
|---|---|---:|---:|---:|---:|---|---|---|
| **Baseline** | — | 118 | 332 | 128 | — | — | — | — |
| **1. Minimal integrity hardening** | H1–H26 (+K1–K14) | 118 | **358** | 128 | 14 | none | ~3 d | **Recommended** |
| 1 + L1 (+N8) | the above + legacy cleanup | **108** | **330** | **117** | 14 | none | ~4 d | **Recommended path** |
| **2. Targeted normalization** | L1 + N1–N8 + the 20 still-relevant hardening FKs | 108 | **318** | **116** | 13 | DTO fields computed; expand/contract | ~8–10 d | Not needed now |
| **3. Comprehensive refactoring** | S2 + R1 + R2 (11 hardening FKs remain) | 108 | **297** | **100** | 8 | broad DTO and query changes | 2–3 w | Not recommended |

Calculation notes:

| Scenario | Calculation |
|---|---|
| S1 | +26 FKs |
| L1 | −28 FKs, −11 to `user_account`, −10 tables |
| S2 | 332 − 28 (L1) − 6 (N1–N6) + 20 (H\* minus H6, H7, H8, H15, H16, H21, made unnecessary by the drops) |
| S3 | 318 − 12 (R1) − 9 (H2, H4, H9, H11, H12, H14, H17, H22, H23 made unnecessary); FKs to `user_account`: 116 − 5 (R1) − 11 (R2 re-points) |

S1 counts keep the existing single-column FKs. Each composite subsumes some of them, and they could be dropped later without loss.

## 3. Verdict

The evidence supports **INTEGRITY HARDENING ONLY**, plus a separately approved cleanup of retained legacy schema:
- The relational model is sound.
- The confirmed problems are enforcement gaps and dead schema, not a wrong normalization.
- The only defensible FK reduction is the 28 legacy FKs.

Targeted normalization is optional and can follow later at low risk. Comprehensive refactoring is not justified.

## 4. Decisions needed from the owner

1. Approve S1 (H1–H26, K1–K14) as one additive migration, after Q01–Q34 return 0 rows on each live database (read-only).
2. Approve L1 + N8 after Q44 on each live database, with an archive of any legacy rows and a verified backup.
3. Choose H21 (FK on the back-pointer) now, or N7 (drop it) later.
4. Decide on T1 (trigger) vs monitoring with Q06 / Q28.
5. Decide on R2 (technician FK targets) after Q33 on live data.
6. Document or constrain the F-08 actor columns.
