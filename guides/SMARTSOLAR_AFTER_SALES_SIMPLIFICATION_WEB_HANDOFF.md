# SmartSolar Web — After-sales simplification, automatic warranty entitlement, signed equipment and B2C cleanup (backend 2026-12-14, final)

Scope: Manager / Admin web screens and the customer web pages for after-sales (Flow 3), the warranty-line mapping of installed equipment (§15) and the individual-customer-only (B2C) cleanup (§14). Baseline `42c980e` plus local, uncommitted backend changes. Every route below is implemented. No UI redesign is requested: replace the actions and messages listed, and add the new fields where the screens already show the same information.

Envelope: `{ "isSuccess": true, "data": …, "traceId": "…" }` or `{ "isSuccess": false, "error": { "code", "message", "details" } }`. Times are ISO-8601 in Asia/Ho_Chi_Minh.

## 1. Final business decisions (owner, 2026-12-14)

| # | Decision | Backend behaviour |
|---|---|---|
| 1 | The Manager keeps disaster-claim assessment (factual claim verification). | `POST /api/manager/after-sales/requests/{id}/claim-decision` is unchanged. After it, waiting items are decided automatically. |
| 2 | A finalized free-replacement entitlement is immutable. | It is finalized when NOT_REPAIRED is recorded. A later replacement fact gets 409 `AFTER_SALES_REPLACEMENT_ENTITLEMENT_FINALIZED`. There is no appeal, reopening or override. |
| 3 | The Manager may correct a fact before finalization, with evidence and audit; never grant. | The `policy-facts` route needs `evidenceIds` (≥ 1) and a reason, and is audited as `POLICY_FACT_CORRECTED`. The backend then decides. |
| 4 | Re-evaluation of existing pending requests is explicit. | `POST …/requests/{id}/entitlement-evaluation` (Manager) or the technician's re-evaluation. No background job, migration or bulk change. |
| 5 | An unverified warranty source stays "information missing". | The Manager may record a verified activation date with a document (`assets/{assetId}/warranty-activation`, unchanged). It records a fact only; then re-evaluate. |
| 6 | A free replacement is exactly the original device's catalog product; an inactive (discontinued) product is allowed. | `productId` defaults to the original's; another product → 409. An original without a catalog product, or whose product left the catalog → 409 `AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED` (reported, never substituted). Duplicate serials are refused. See §6. |
| 7 | Warranty activation stays immutable. | Recorded once; no correction workflow. |
| 8 | Installed devices are linked to their warranty lines at the source. | §15: the originating mapping was fixed; there is no manual linking workflow. |
| 9 | Individual customers only (B2C). | §14: customer type, company name, customer tax code and company-representative particulars are removed. |
| 10 | No equipment substitution after signing (historical approvals are audit-only, Option B). The signed equipment (product, type, manufacturer, model, quantity, price, warranty and replacement terms) is immutable. | §16: the Manager approval endpoint was removed. Registration, correction, completion and acceptance enforce exactly the contracted products and quantities; no role can override. Historical records are kept. |
| 11 | Physical equipment must be catalog equipment; labor, transport, services and custom non-equipment lines need no product but never replace equipment. | §18: a technician cart and a contract finalization need at least one catalog equipment line; Flow 3 custom repair quotations are unchanged; historical contracts without catalog lines are reported, not changed. |
| – | The legacy Manager coverage decision is strictly for historical contracts. | Only a contract with no warranty schedule at all. New contracts never use it. |
| – | Chargeable replacement uses Flow 2. | Unchanged: the technician's `replacement-purchase` at the return visit. |

The normal workflow has no Manager approval of warranty or free replacement: the technician submits the diagnosis (affected equipment, fault code, proposed repair method, visit evidence) and the backend decides. Policy-fact confirmations are optional (§3.1).

## 2. Request progress (detail and list, same rule)

The detail routes `GET /api/manager/after-sales/requests/{requestId}` (Manager, Admin) and `GET /api/customers/me/after-sales/requests/{requestId}` (Customer), and the list routes `GET /api/manager/after-sales/requests` and `GET /api/customers/me/after-sales/requests` (paged or not), all return:

```json
{ "status": "AWAITING_QUOTATION", "stage": "REPAIR", "stageStep": 2, "stageDetail": "QUOTATION" }
```

| `status` (unchanged, detailed) | `stage` | `stageStep` | `stageDetail` |
|---|---|---|---|
| SUBMITTED | INSPECTION (Kiểm tra) | 1 | – |
| SCHEDULED / IN_PROGRESS, inspection not reported yet | INSPECTION | 1 | – |
| AWAITING_DECISION | INSPECTION | 1 | ENTITLEMENT_EVALUATION |
| AWAITING_QUOTATION | REPAIR (Sửa chữa) | 2 | QUOTATION |
| AWAITING_CUSTOMER | REPAIR | 2 | CUSTOMER_APPROVAL_AND_PAYMENT |
| READY_FOR_WORK | REPAIR | 2 | READY_TO_START |
| SCHEDULED / IN_PROGRESS after the inspection (repair, off-site, return, replacement installation) | REPAIR | 2 | – |
| REWORK_REQUIRED | REPAIR | 2 | REWORK |
| PENDING_CUSTOMER_ACCEPTANCE | ACCEPTANCE (Nghiệm thu) | 3 | – |
| DISPUTED | ACCEPTANCE | 3 | DISPUTE |
| COMPLETED / NOT_COMPLETED | ACCEPTANCE (done) | 3 | – |
| CANCELLED / CLOSED_DUPLICATE | CLOSED | 0 | – |

- "Inspection reported" means an item was diagnosed or a non-inspection visit exists. The list computes it with one batched lookup per page, so the values are identical to the detail view. Never derive the stage in the client.
- Quotation and payment are conditional sub-steps of "Sửa chữa" (only when `stageDetail` says so).
- Off-site repair is in `equipmentPickups` (unchanged).
- Replace any "Chờ Quản lý duyệt bảo hành" label for AWAITING_DECISION with "Đang đánh giá bảo hành".

## 3. Automatic entitlement (what staff see)

`GET /api/staff/after-sales/requests/{requestId}/diagnosis` (Manager, Admin) returns per item `entitlementOutcome` and `missingInformation`. Request views also carry `items[].entitlementOutcome`.

```json
{ "itemId": "…", "faultCode": "INVERTER_NO_OUTPUT", "coverage": "PENDING", "status": "OPEN", "diagnosisState": "CLASSIFIED",
  "eligibilityResult": "REQUIRES_REVIEW", "evaluation": { "candidates": [ … ], "reasonCodes": [ … ], "explanation": "…", "contractHasWarrantySchedule": true },
  "repairMethod": "ON_SITE", "repairMethodApproved": false,
  "entitlementOutcome": "INSUFFICIENT_INFORMATION",
  "missingInformation": ["MANUFACTURER: EVIDENCE: Ảnh thiết bị, ảnh tem serial… (no visit evidence yet)"] }
```

| `entitlementOutcome` | Meaning | Who acts |
|---|---|---|
| `DECIDED` | `coverage` set: a free warranty (MANUFACTURER_WARRANTY, WARRANTY_EXTENSION, INSTALLATION_WARRANTY, REPAIR_WARRANTY), DISASTER_PROTECTION, or CHARGEABLE (no warranty applies; reasons in `evaluation`). | Nobody. Free items are AUTHORIZED; chargeable items go to the quotation. |
| `INSUFFICIENT_INFORMATION` | Genuinely missing data only: visit evidence the policy requires, the repair method, or a verified warranty start. Also: a device of a NEW contract that is not linked to a warranty-schedule line (message "The device is not linked to a line of the contract's warranty schedule…"). Never charged meanwhile. | The technician; for an unlinked device, the equipment record must be corrected (see §12, unresolved). |
| `DIAGNOSIS_UNRESOLVED` | No registered fault code. This includes an item recorded before structured diagnosis on a contract that has a warranty schedule: the backend marks it `diagnosisState: CORRECTION_REQUIRED` with a review note. | The technician re-diagnoses it with a code. |
| `AWAITING_CLAIM_DECISION` | Disaster protection may apply; the claim is not assessed yet. | Manager: claim decision. |
| `LEGACY_DECISION_REQUIRED` | Historical contract only (no warranty schedule at all). | Manager: legacy decision (§5). |

- **Decision order:**
  1. A free warranty the snapshot finds ELIGIBLE, in engine order: manufacturer, warranty extension, installation workmanship, repair workmanship.
  2. Disaster protection of an approved claim.
  3. NOT_ELIGIBLE everywhere → CHARGEABLE.
- No confirmation is awaited (§3.1): a covered (not excluded) registered fault inside the signed snapshot's period is ELIGIBLE once any required evidence exists.
- Partial remedies are priced by the server (`payableRemedies`).
- **History:**
  - `ENTITLEMENT_EVALUATED`;
  - `COVERAGE_DECIDED` "(automatic entitlement evaluation)", actor `null`;
  - `POLICY_FACT_CONFIRMED` (technician) / `POLICY_FACT_CORRECTED` (Manager);
  - `FREE_REPLACEMENT_EVALUATED` (at pickup);
  - `FREE_REPLACEMENT_ENTITLED` / `FREE_REPLACEMENT_NOT_ELIGIBLE` / `FREE_REPLACEMENT_INFORMATION_REQUIRED`.
- **Notifications:**
  - customer `COVERAGE_DECIDED`;
  - technician `WARRANTY_INFORMATION_REQUIRED`;
  - Managers `LEGACY_COVERAGE_DECISION_REQUIRED` (historical contracts only).
- **No longer sent to Managers:** `DIAGNOSIS_SUBMITTED`, `SUPPLEMENTARY_ITEM_FOUND`, `DIAGNOSIS_CORRECTED`.

### 3.1 Automatic eligibility without confirmations (delta, 2026-12-14)

- **Inputs:** the signed warranty snapshot, the incident date (request creation), the warranty period, the classified fault against the snapshot's covered / excluded list, and the objectively available evidence (visit evidence rows). Preview (`…/warranty-evaluation`) and submission use the same evaluation.
- **ELIGIBLE / NOT_ELIGIBLE** are returned automatically when these data exist. `CONDITIONS`, `EXCLUSIONS` and `EVIDENCE` confirmations are **no longer gates**; `conditionsSatisfied` stays `null` unless a fact was actually recorded (nothing is assumed).
- **REQUIRES_REVIEW** (→ `INSUFFICIENT_INFORMATION`) only for genuinely missing data: unknown warranty start / unverified source, no visit evidence while the snapshot requires evidence, an inactive or unlinked device, a policy missing at signing, a pending disaster claim.
- **Recorded facts stay optional** (technician `…/facts`, Manager `policy-facts` correction with evidence): they apply only what they establish — `EXCLUSIONS=APPLIES` or `CONDITIONS=NOT_SATISFIED` → NOT_ELIGIBLE; `EVIDENCE=INSUFFICIENT` → missing evidence.
- **Free replacement**, same principle: independent replacement period from the original warranty start, replacement-eligible covered fault and visit evidence → ELIGIBLE; still finalized only when the off-site repair fails (NOT_REPAIRED). `DEFECT_CAUSE`, `REPLACE_CONDITIONS`, `REPLACE_EXCLUSIONS` and `EVIDENCE` confirmations are no longer required; a recorded `NOT_PRODUCT_DEFECT`, `APPLIES`, `NOT_SATISFIED` or `INSUFFICIENT` → NOT_ELIGIBLE. Legacy (`LEGACY_REMEDY_SCOPE`) contracts unchanged.
- **No longer produced** (history only, may appear in stored evaluations): `CONDITIONS_UNCONFIRMED`, `EXCLUSIONS_UNCONFIRMED`, `EVIDENCE_UNCONFIRMED`, `DEFECT_CAUSE_UNCONFIRMED`, `REPLACEMENT_CONDITIONS_UNCONFIRMED`, `REPLACEMENT_EXCLUSIONS_UNCONFIRMED`. Remove any "Quản lý xác nhận / chờ xác nhận dữ kiện" wording.
- **API:** no route, field or error code changed. Unchanged: disaster claim decision, warranty extension, historical contracts (legacy Manager decision), Flow 2 purchases.

## 4. Manager actions

| Action | Route (role) | Contract |
|---|---|---|
| Re-run the evaluation | `POST /api/manager/after-sales/requests/{requestId}/entitlement-evaluation` (Manager) | No body. `data: [ItemEntitlementOutcome]`. 404 `SERVICE_REQUEST_NOT_FOUND`, 409 `AFTER_SALES_INVALID_STATE` (closed request). |
| Correct a fact (before finalization) | `POST /api/manager/after-sales/requests/{requestId}/items/{itemId}/policy-facts` (Manager) | Body as the technician route, `evidenceIds` required (400 `AFTER_SALES_VALIDATION_FAILED` without). Returns the request's diagnosis list. |
| Legacy coverage (historical contract only) | `POST /api/manager/after-sales/requests/{requestId}/coverage` (Manager) | §5. Otherwise 409 `AFTER_SALES_COVERAGE_DECIDED_AUTOMATICALLY`. |
| Assess a disaster claim | `POST /api/manager/after-sales/requests/{requestId}/claim-decision` `{ "approve": true, "reason": null }` | Unchanged, followed by the automatic decision. |
| Record a warranty activation | `POST /api/manager/after-sales/assets/{assetId}/warranty-activation` | Unchanged (verified document, catalog duration only). Then re-evaluate. |
| Ask for a diagnosis correction | `POST /api/manager/after-sales/requests/{requestId}/items/{itemId}/diagnosis-correction` `{ "reason" }` | Unchanged (optional quality control). |
| Factory outcome | `POST /api/manager/after-sales/pickup-items/{pickupItemId}/outcome` (Manager, Admin) | §6. |
| Register the replacement device | `POST /api/manager/after-sales/pickup-items/{pickupItemId}/replacement` (Manager, Admin) | §6. Equipment registration only. |
| Ready for return / unrepaired return | `POST /api/manager/after-sales/pickup-items/{id}/ready-for-return`; `…/unrepaired-return` `{ "reason" }` | Unchanged. |

`ItemEntitlementOutcome`:

```json
{ "itemId": "…", "outcome": "DECIDED", "coverage": "MANUFACTURER_WARRANTY", "explanation": "…", "reasons": ["WITHIN_WARRANTY_PERIOD", "FAULT_COVERED"], "missingInformation": [] }
```

Fact body (both routes):

```json
{ "warrantyType": "MANUFACTURER", "fact": "EXCLUSIONS", "outcome": "NOT_APPLICABLE", "evidenceIds": ["…"], "reason": "Không có dấu hiệu va đập", "expectedRevision": 9 }
```

The Manager never grants coverage or a replacement: no route accepts an entitlement as input.

## 5. Legacy coverage decision (historical contracts only)

```json
POST /api/manager/after-sales/requests/{requestId}/coverage
{ "expectedRevision": 7, "decisions": [ { "itemId": "…", "coverage": "INSTALLATION_WARRANTY", "reason": "Hợp đồng ký trước khi có lịch bảo hành: …", "repairMethod": "ON_SITE" } ] }
```

- Accepted only when the installation contract has no warranty schedule at all (`entitlementOutcome = LEGACY_DECISION_REQUIRED`).
- Same validation as before: warranty windows, verified manufacturer warranty, the single-panel extension, the disaster term, and a reason.
- A new contract (any schedule line) → 409 `AFTER_SALES_COVERAGE_DECIDED_AUTOMATICALLY`, including an unlinked device and an item recorded before structured diagnosis.

## 6. Off-site repair: the Manager records outcomes and manages equipment

### Factory outcome

`POST /api/manager/after-sales/pickup-items/{pickupItemId}/outcome`:

```json
{ "repairOutcome": "REPAIRED", "receivedBackAt": "2026-12-20T09:00:00+07:00", "note": "Thay tụ nguồn" }
{ "repairOutcome": "NOT_REPAIRED", "note": "Hỏng bo mạch", "evidenceFileId": "…", "originalDisposition": "Nhà sản xuất giữ lại theo RMA" }
```

- **REPAIRED:** the device is ready to return. The customer gets `EQUIPMENT_READY_FOR_RETURN` and books the reinstallation of the original device (same asset and serial).
- **NOT_REPAIRED:** `evidenceFileId` and `originalDisposition` are required. A repeat returns the current state and changes nothing.
  - The backend finalizes the free-replacement entitlement from the evaluation at the incident date (the report time of the request), never the factory date.
  - The entitlement was already evaluated and stored at pickup.

| Result (`equipmentPickups[].items[]`) | What happens | Next |
|---|---|---|
| Entitled: `replacementFunding: "WARRANTY"`, `replacementBlocker: "AWAITING_REPLACEMENT_DEVICE"` | Customer `FREE_REPLACEMENT_ENTITLED`; Managers `FREE_REPLACEMENT_DEVICE_REQUIRED`. | The Manager registers the physical device. |
| Not entitled (final): `replacementEligibilityResult: "NOT_ELIGIBLE"`, `replacementBlocker: "RESOLUTION_REQUIRED"` | Customer and Managers `EQUIPMENT_NOT_REPAIRED`. | Unrepaired return; a new device through Flow 2 (§7). |
| Information missing: `replacementBlocker: "ENTITLEMENT_INFORMATION_REQUIRED"` | Technician `FREE_REPLACEMENT_INFORMATION_REQUIRED`; customer "đang xác minh điều kiện đổi mới". | The technician records the facts; the path is then decided automatically. |

Recording a failure never grants a replacement, and no Manager input changes the entitlement.

### Register the replacement device (equipment only)

`POST /api/manager/after-sales/pickup-items/{pickupItemId}/replacement`:

```json
{ "productId": "…", "serialNumber": "A2412345678", "specifications": "5 kW, 1 pha", "evidenceFileId": "…",
  "manufacturer": null, "model": null, "reason": null, "readyForReturn": true }
```

- **Free replacement (`replacementFunding` WARRANTY, set by the backend):**
  - The replacement is the **same catalog product as the original device**. `productId` may be omitted (it defaults to the original's); any other product → 409 `AFTER_SALES_REPLACEMENT_PRODUCT_INCOMPATIBLE` (details `productId`, `originalProductId`).
  - Manufacturer and model are the catalog product's; typed values must match it.
  - **Blocker:** if the original device has no catalog product (`details.reason: "ORIGINAL_PRODUCT_UNKNOWN"`) or its product is no longer in the catalog (`"ORIGINAL_PRODUCT_UNAVAILABLE"`) → 409 `AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED`. Nothing is stored and no other product is substituted; report the case to the owner.
  - An inactive (not deleted) catalog product is still the same product and is accepted.
- **Previous-flow paid replacement (PURCHASED):** when `productId` is given, a catalog product of the same equipment type is required.
- **Required for both:** `serialNumber`, `specifications`, `evidenceFileId` (a verified SERVICE_EVIDENCE file uploaded by this Manager). `reason` is optional.
- **Errors:**

  | HTTP | Code | When |
  |---|---|---|
  | 400 | `AFTER_SALES_VALIDATION_FAILED` | Serial or specifications missing; a paid replacement without `productId` and without manufacturer/model |
  | 409 | `AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED` | Free replacement: the original's product is unknown or no longer in the catalog |
  | 409 | `SERVICE_QUOTATION_PRODUCT_UNAVAILABLE` | Paid replacement product not in the catalog |
  | 409 | `AFTER_SALES_REPLACEMENT_PRODUCT_INCOMPATIBLE` | Free: not the original's product. Paid: another equipment type. Both: typed manufacturer/model not the product's |
  | 409 | `AFTER_SALES_DUPLICATE_SERIAL` | Serial already registered, or approved for another device |
  | 409 | `AFTER_SALES_INVALID_STATE` | Serial is the original's, or a replacement / unrepaired return exists |
  | 409 | `WARRANTY_REPLACEMENT_NOT_ELIGIBLE` | Entitlement not ELIGIBLE, or NOT_REPAIRED not recorded yet |
  | 409 | `AFTER_SALES_EVIDENCE_REQUIRED` | Evidence missing |

- **`readyForReturn`:**
  - `true` → the customer gets `EQUIPMENT_REPLACEMENT_APPROVED` (code kept for compatibility; text: "thiết bị thay thế {serial} đã được ghi nhận cho thiết bị {original}; vui lòng đặt lịch hẹn lắp đặt thiết bị thay thế", no approval wording) and books the installation.
  - `false` → later `ready-for-return` sends `EQUIPMENT_READY_FOR_RETURN` ("thiết bị thay thế … đã sẵn sàng; vui lòng đặt lịch hẹn lắp đặt thiết bị thay thế").
- No contract, quotation or payment is created for a free replacement.
- **Return visit:** the technician verifies exactly this serial. The new asset is PENDING_ACCEPTANCE with `productId` = the catalog product, `replacesAssetId` = the old asset, the original warranty dates and contract warranty line, and `replacementFunding` WARRANTY. The old asset keeps its history and becomes REPLACED at the customer's acceptance.

UI wording:
- "Duyệt đổi thiết bị" → **"Đăng ký thiết bị thay thế"** (for a free replacement, show the original device's product read-only: no product picker);
- show `EQUIPMENT_REPLACEMENT_APPROVED` as "Đã có thiết bị thay thế", never "đã duyệt";
- remove "Đề xuất thay thế có phí".

## 7. Chargeable replacement = existing Flow 2 (unchanged)

1. Not repaired and not entitled → the Manager authorizes the unrepaired return.
2. The customer books it.
3. During that visit the technician opens the purchase with `POST /api/technicians/me/after-sales/visits/{visitId}/pickup-items/{pickupItemId}/replacement-purchase` (REPLACEMENT_PURCHASE survey request + on-site survey appointment).
4. Flow 2 continues: survey → quotation → contract → signing → 30/70 payment → installation → acceptance.

There is no Flow 1 restart, no pre-survey, and no purchase, quotation or payment inside after-sales. The original request, contract, asset and history are kept, linked by `originServiceRequestId` / `originPickupItemId`.

## 8. Purchased service packages in the warranty views

Keep three sections: original warranty, independent free replacement, purchased packages. Never merge periods, and never change the signed PDF or the frozen schedule when a package is bought.

| View | Original warranty + free replacement | Purchased packages |
|---|---|---|
| Customer installation warranty `GET /api/customers/me/after-sales/installations/{projectId}/warranty` | `assets[]` (warranty dates per device) | `subscriptions[]` |
| Request detail (customer and staff) `GET …/requests/{requestId}` | `items[]` coverage | **`purchasedPackages[]`** (new) |
| Contract warranty schedule `GET /api/contracts/{contractId}/warranty-schedule`, `GET /api/customers/me/contracts/{contractId}/warranty-schedule` | Frozen snapshot (unchanged) | Not here (the frozen contract view stays the snapshot): use the rows above or the staff list below |
| Staff subscriptions `GET /api/manager/after-sales/subscriptions?contractId=&projectId=&assetId=&kind=&status=`, `…/subscriptions/{id}` | – | `StaffSubscriptionView` (payment verification, customer, covered panels with their original warranty dates) |

Each subscription carries (customer `SubscriptionView` and staff `StaffSubscriptionView`):

```json
{ "subscriptionId": "…", "kind": "WARRANTY_EXTENSION", "packageName": "Gia hạn bảo hành tấm pin 5 năm", "status": "PAID",
  "paidAt": "…", "startsAt": "2031-11-01T00:00:00+07:00", "coverageStartsAt": "2031-11-01T00:00:00+07:00", "endsAt": "2036-11-01T00:00:00+07:00",
  "coverageScope": "PANEL", "coveredUnits": 1, "coveredPanels": [ { "assetId": "…", "serialNumber": "JK123…", "unitCount": 1, "assetStatus": "ACTIVE" } ],
  "renewsSubscriptionId": null, "entitlementState": "NOT_YET_EFFECTIVE", "waitingPeriodEndsAt": null }
```

| `entitlementState` | Label | Rule |
|---|---|---|
| `PENDING_PAYMENT` | Chờ thanh toán | Checkout open. Never shown as cover. |
| `NOT_YET_EFFECTIVE` | Đã mua, chưa hiệu lực | Paid, the term starts later. |
| `WAITING_PERIOD` | Trong thời gian chờ đến {waitingPeriodEndsAt} | Disaster protection before its coverage start. |
| `ACTIVE` | Đang hiệu lực | The only entitlement in force. |
| `EXPIRED` | Hết hạn | Term ended. |
| `INACTIVE` | Không hiệu lực | Checkout expired or cancelled. |

- A package covers only `coveredPanels`:
  - disaster protection: the whole eligible panel set at purchase;
  - warranty extension: one panel.
- Renewal eligibility: `GET /api/customers/me/after-sales/contracts/{contractId}/panel-coverage` (unchanged).

## 9. Messages to remove

- "Chờ Quản lý xác nhận / phê duyệt / quyết định bảo hành".
- "Quản lý đang duyệt đổi mới thiết bị", "Duyệt đổi thiết bị", "Đề xuất thay thế có phí".
- Any reaction to `DIAGNOSIS_SUBMITTED`.

## 10. Errors (new or changed)

| Code | HTTP | When |
|---|---|---|
| `AFTER_SALES_COVERAGE_DECIDED_AUTOMATICALLY` | 409 | Manager coverage on a non-historical contract |
| `AFTER_SALES_REPLACEMENT_ENTITLEMENT_FINALIZED` | 409 | Replacement fact after finalization |
| `AFTER_SALES_REPLACEMENT_PRODUCT_INCOMPATIBLE` | 409 | Free replacement not the original's product; paid replacement of another type; manufacturer/model not the catalog product's |
| `AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED` | 409 | Free replacement whose original product is unknown or no longer in the catalog |
| `SERVICE_QUOTATION_PRODUCT_UNAVAILABLE` | 409 | Paid replacement product not in the catalog |
| `INSTALLATION_ASSET_PRODUCT_VALIDATION_FAILED` | 400 | §15/§16: equipment type and catalog product type differ; manufacturer / model not the catalog product's; a battery / meter without product on a contract with a warranty line for it |
| `INSTALLATION_EQUIPMENT_NOT_CONTRACTED` | 409 | §16: a tracked device whose product is not a contracted product of that type |
| `INSTALLATION_ASSET_QUANTITY_EXCEEDED` | 409 | §16: more units of a product than contracted (now per product, was per type) |
| `INSTALLATION_CONTRACTED_EQUIPMENT_MISMATCH` | 409 | §16: completion report or customer acceptance while the installed equipment is not exactly the contracted products and quantities (`details.differences`) |
| `INSTALLATION_SUBSTITUTION_APPROVAL_REQUIRED`, `INSTALLATION_NO_SUBSTITUTION` | – | **Removed** (no longer produced) |
| `QUOTATION_EQUIPMENT_REQUIRED` | 409 | §18: technician cart issued without any catalog physical equipment line |
| `CONTRACT_EQUIPMENT_REQUIRED` | 409 | §18: contract finalization when its quotation has no catalog physical equipment line |
| `WARRANTY_REPLACEMENT_NOT_ELIGIBLE` | 409 | Free device without an ELIGIBLE entitlement |
| `AFTER_SALES_VALIDATION_FAILED` | 400 | Manager fact without `evidenceIds` |
| `FORBIDDEN` | 403 | Wrong role |
| `SERVICE_VISIT_NOT_FOUND` / `SERVICE_REQUEST_NOT_FOUND` | 404 | Not the actor's visit or request |

## 11. Requests already waiting for a Manager (compatibility)

- No data migration and no automatic bulk change.
- AWAITING_DECISION items stay PENDING until the Manager or technician re-runs the evaluation, or the technician records a fact.
- Facts a Manager confirmed earlier still count.
- An off-site failure recorded earlier without a decided path is resolved by the same rules when the replacement device is registered (nothing is persisted if it is not entitled).
- Evaluations stored before this release lack `contractHasWarrantySchedule`. Until they are re-evaluated, an item whose only question is the missing snapshot shows `INSUFFICIENT_INFORMATION`, not the legacy outcome.

## 12. Unresolved dependencies and inconsistencies

1. **Free replacement without an identifiable product (blocker).** Assets registered before panels and inverters required a catalog product, and older battery / meter rows without one, cannot get a free replacement (`AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED`). Neither can an original whose product was deleted from the catalog. No substitution rule exists, and none was invented: the owner decides these cases outside the system, or by restoring the catalog product.
2. **Devices already registered without a warranty line.** The mapping is fixed for new registrations and corrections (§15). Assets registered before (battery / meter without product, a battery that named a non-battery product) keep their current link. There is no manual linking workflow (owner decision), so such a device stays `INSUFFICIENT_INFORMATION` in after-sales until its row is corrected through the existing installation asset correction (possible only before handover).
3. **Historical substituted devices.** Devices handed over (COMPLETED) under a substitution approved before 2026-12-14 have no warranty-schedule line. They keep their catalog duration dates and stay `INSUFFICIENT_INFORMATION` in after-sales; there is no manual linking and no retroactive change. Open installations under such an approval are now blocked until corrected (§16.4; audit query 2).
5. **Open installations of historical contracts without catalog equipment lines** (custom / legacy lines only) are not validated against a contract (nothing catalog-based to compare) and keep the historical "one panel and one inverter" completion rule. No product mapping is fabricated and the contracts are not changed. Audit query 4 lists them for the owner.
4. **Warranty activation** is recorded once; no correction workflow (owner decision).

## 13. Manual verification scenarios (not executed)

These were not executed; only compilation was run. Use a TEST contract with warranty snapshots (MANUFACTURER with conditions / exclusions / evidence and a replacement period; INSTALLATION_WORKMANSHIP), catalog products of the same and of a different equipment type, and Technician, Manager, Customer accounts.

| # | Scenario | Steps | Expected |
|---|---|---|---|
| 1 | Covered on-site repair | Visit photo, then inspection (`faultCode` covered, `repairMethod` ON_SITE, `stayOnSite`); no fact confirmation (§3.1) | `DECIDED` MANUFACTURER_WARRANTY, AUTHORIZED, READY_FOR_WORK (`stage` REPAIR). "Bắt đầu làm" → "Hoàn thành sửa chữa" → PENDING_CUSTOMER_ACCEPTANCE. No Manager step. |
| 2 | Chargeable on-site repair | Excluded fault or expired warranty | `DECIDED` CHARGEABLE with reasons → AWAITING_QUOTATION → quotation, agreement, payment → READY_FOR_WORK. |
| 3 | Mixed items | One covered + one excluded item | One AUTHORIZED, one quoted. Covered work never priced. |
| 4 | Insufficient evidence | Covered fault, snapshot requires evidence, no visit evidence (or a recorded `EVIDENCE=INSUFFICIENT`) | `INSUFFICIENT_INFORMATION` + `missingInformation`. AWAITING_DECISION, no quotation task, technician notified. |
| 5 | Expired warranty | Incident after the end | MANUFACTURER NOT_ELIGIBLE `WARRANTY_EXPIRED` → CHARGEABLE. |
| 6 | Active warranty, expired replacement period | Method REPLACEMENT | `INSUFFICIENT_INFORMATION` (choose a repair method); with ON_SITE/OFF_SITE → MANUFACTURER_WARRANTY. A later failure → NOT_ELIGIBLE (`REPLACEMENT_PERIOD_EXPIRED`). |
| 7 | Successful factory repair | Pickup → acknowledge → REPAIRED | `EQUIPMENT_READY_FOR_RETURN` → booking → original serial verified → acceptance. |
| 8 | Failed repair, free replacement | Replacement-eligible covered fault inside the replacement period, visit evidence → NOT_REPAIRED (no fact confirmation) | `FREE_REPLACEMENT_ENTITLED`, funding WARRANTY. Register (no `productId` → the original's product) with `readyForReturn` true → customer books → new asset PENDING_ACCEPTANCE, same product, original warranty dates. No payment. |
| 9 | Failed repair, not entitled | Not replacement-eligible fault → NOT_REPAIRED | `FREE_REPLACEMENT_NOT_ELIGIBLE`. Register → 409 `WARRANTY_REPLACEMENT_NOT_ELIGIBLE`. Unrepaired return; Flow 2 purchase at the return visit. |
| 10 | Period ends during factory repair | Report inside the period, NOT_REPAIRED after it | Still entitled (incident date). |
| 11 | Replacement not yet at SmartSolar | Register with `readyForReturn` false, later `ready-for-return` | Customer notified only at `ready-for-return` ("thiết bị thay thế … sẵn sàng"). |
| 12 | Other product | Free replacement with another panel product (same type) | 409 `AFTER_SALES_REPLACEMENT_PRODUCT_INCOMPATIBLE`; nothing stored. |
| 13 | Original product unknown / deleted | Original asset without `productId`; or its product deleted from the catalog | 409 `AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED` (`ORIGINAL_PRODUCT_UNKNOWN` / `ORIGINAL_PRODUCT_UNAVAILABLE`). |
| 14 | Duplicate serial | Register a serial already installed / approved | 409 `AFTER_SALES_DUPLICATE_SERIAL`. |
| 15 | Package states | AWAITING_PAYMENT, queued renewal, waiting period, expired | `entitlementState` PENDING_PAYMENT / NOT_YET_EFFECTIVE / WAITING_PERIOD / EXPIRED, in the installation warranty, `purchasedPackages` and staff list. |
| 16 | Duplicate factory outcome | NOT_REPAIRED twice | Same response; no second event, notification or funding change. |
| 17 | Unauthorized | Another technician's visit; customer on a Manager route | 404 `SERVICE_VISIT_NOT_FOUND`; 403. |
| 18 | Existing waiting request | Pre-release AWAITING_DECISION → `entitlement-evaluation` | Decided by the rules or listed with missing information. |
| 19 | Finalized entitlement | Replacement fact after NOT_REPAIRED | 409 `AFTER_SALES_REPLACEMENT_ENTITLEMENT_FINALIZED`. |
| 20 | Legacy strictly historical | Manager `coverage` on a new contract item; on a contract without any schedule | 409 `AFTER_SALES_COVERAGE_DECIDED_AUTOMATICALLY`; accepted with a reason. |
| 21 | Manager correction without evidence | `policy-facts` without `evidenceIds` | 400 `AFTER_SALES_VALIDATION_FAILED`. With evidence: `POLICY_FACT_CORRECTED`, backend re-decides. |
| 22 | Unverified warranty start | No activation date → record activation (document) → `entitlement-evaluation` | `INSUFFICIENT_INFORMATION` before; decided after. |
| 23 | Unsuccessful work | Work report omitting an item (`findingNote` explains) | Item stays AUTHORIZED, request READY_FOR_WORK, outcome not REPAIRED. |
| 24 | List vs detail stage | A repair visit in progress | List row and detail both `stage` REPAIR, `stageStep` 2. |
| 25 | Battery linking | Contract with a battery line: register a battery without `productId`; with a panel product; with the battery product | 400 / 400 / linked to the battery line with the contractual duration. |
| 26 | Correction relinks | Correct an inverter's `productId` to another contracted inverter | `contractWarrantyItemId` follows the new product (audited in `ASSET_CORRECTED`). |
| 27 | B2C profile | `POST /api/customers/me` with `customerType`, `companyName`, `taxCode`, `note` | 201; only `note` stored; the corporate values are ignored. |
| 28 | Corporate supplement refused | Technician supplement `{ "companyName": "…" }` / `{ "taxCode": "…" }` | 400 "…individual customers only…". |
| 29 | Corporate keys of an existing unsigned draft | Draft with `representativeName` in its supplement → finalize | Key removed before hashing; event `CORPORATE_PARTICULARS_REMOVED` (key names only). Signed contracts untouched. |
| 31 | Non-contracted product | Register a panel of a product the signed quotation does not list | 409 `INSTALLATION_EQUIPMENT_NOT_CONTRACTED` (`assets[i].productId`); nothing stored. |
| 32 | Over the contracted quantity | Contract: 10 × panel P. Register 11 units of P | 409 `INSTALLATION_ASSET_QUANTITY_EXCEEDED` (`product:{P}`). |
| 33 | Other serials of the contracted product | Register 10 serials of P (different units) | Accepted; linked to P's warranty line. |
| 34 | Completion with missing units | 9 of 10 panels, or a contracted battery not registered → completion report | 409 `INSTALLATION_CONTRACTED_EQUIPMENT_MISMATCH` with `differences`. |
| 35 | Wrong manufacturer / model | Register product P with another brand or model text | 400 `INSTALLATION_ASSET_PRODUCT_VALIDATION_FAILED` (`manufacturer` / `model`). |
| 36 | Correction to another product | `PUT …/assets/{id}` to a non-contracted product | 409 `INSTALLATION_EQUIPMENT_NOT_CONTRACTED`; to another contracted product: relinked. |
| 37 | Approval endpoint gone | `POST /api/installation-projects/{id}/equipment-substitution/approve` | 404 (route removed). |
| 38 | Historical approval in flight | Open project with an active pre-release approval and the approved (non-contracted) equipment → completion | 409 `INSTALLATION_CONTRACTED_EQUIPMENT_MISMATCH`; the approval is shown as history only. After correcting to the contracted equipment: accepted. |
| 39 | Manager after-sales asset correction | `PUT /api/manager/after-sales/assets/{id}` changing manufacturer to another brand | 400 `AFTER_SALES_VALIDATION_FAILED` ("fixed by the signed contract"); serial / position / specifications still correctable. |
| 40 | Completed installation with old substitution | Read the installation | Unchanged; `equipmentComparison` shows the historical approval / `NOT_CHECKED_AT_HANDOVER`. |
| 41 | Cart without equipment | Technician cart with only catalog labor / transport / material items → issue | 409 `QUOTATION_EQUIPMENT_REQUIRED`. |
| 42 | Replacement purchase of one inverter (Flow 2) | Cart with one catalog inverter → issue → AGREED → finalize → sign → install the inverter → completion | Accepted at each step; completion needs only the contracted inverter (no panel required). |
| 43 | Unsigned legacy draft without equipment | Finalize a contract whose quotation has only custom lines | 409 `CONTRACT_EQUIPMENT_REQUIRED`; revise the quotation through the cart. |
| 44 | Historical contract without catalog lines, open installation | Register and complete | Unchanged historical behaviour (panel + inverter rows required); listed by audit query 4. |
| 30 | Read-only audit | Run `guides/sql/B2C_CORPORATE_CUSTOMER_AUDIT_READONLY.sql` on a restored backup | Counts and rows the migration would delete; no write possible (READ ONLY transaction). |

## 14. Individual customers only (B2C)

SmartSolar serves individual customers only. The customer-side corporate data was removed from the domain and the API; it is not replaced by any "individual" flag.

**Kept:**
- the customer's name (from the account), CCCD / identity number (contract supplement `identityNumber`), phone, email, addresses / property sites, ownership and account relations;
- SmartSolar's legal identity (company name, tax code, address, authorized signatory: configuration, printed as "Bên A");
- manufacturer and supplier data.

### 14.1 Removed request / response fields

| Endpoint | Removed | Compatibility |
|---|---|---|
| `POST /api/customers/me` (create own customer profile) | `customerType` (`INDIVIDUAL` / `BUSINESS`), `companyName`, `taxCode` | Body is now `{ "note": "…" }`. Older clients that still send the removed fields are **not refused**: unknown JSON members are ignored and nothing is stored. Response unchanged: `{ "customerId": "…" }`. |
| Technician contract supplement `PUT /api/technician/contracts/{contractId}/technical-review/supplement` | Keys `companyName`, `businessName`, `enterpriseName`, `taxCode`, `taxNumber`, `businessRegistrationNumber`, `representativeName` / `Title` / `Position` / `Phone` / `Email` (case, `_` and `-` ignored) | 400 `VALIDATION_FAILED`, `details.supplement`: "'…' cannot be supplemented: SmartSolar contracts with individual customers only…" |
| Contract finalization (`…/technical-review/submit`) | The same keys already present in an unsigned draft | Removed before the content is hashed (event `CORPORATE_PARTICULARS_REMOVED`, key names only). Signed contracts and their frozen snapshots are never changed. |
| Contract PDF and signing content | — | The customer side shows only the individual. The PDF already prints no supplement section and no representative table. |

No list, filter or report endpoint exposed customer type or company data (audited), so no other contract changes.

### 14.2 Frontend changes

- Remove the Individual / Business (Cá nhân / Doanh nghiệp) selector, the customer company name and customer tax code inputs, and any customer-type label, column or filter (customer screens, pre-survey, contract supplement editor, admin lists).
- Remove the contract-supplement suggestions "Tên doanh nghiệp", "Mã số thuế", "Số đăng ký kinh doanh", "Người đại diện" and the representative title / phone / email.
- Keep "Bên A" SmartSolar company identity (name, tax code, address) and manufacturer names.
- Regenerate API types: `CreateCustomerProfileRequest` = `{ note?: string }`; `CustomerType` no longer exists.

### 14.3 Database (not applied)

- Migration **`20261213142632_RemoveCorporateCustomerFields`** (reviewable, NOT applied) drops `customer.customer_type`, `customer.company_name` and `customer.tax_code`.
  - **Data lost:** every non-null value of these three columns.
  - `Down` re-adds them empty; values are not restored.
  - No index, constraint or view depends on them.
- **Read-only audit before approval:** `guides/sql/B2C_CORPORATE_CUSTOMER_AUDIT_READONLY.sql` (READ ONLY transaction, rolled back). It returns:
  - customers by type;
  - non-null counts;
  - the affected rows (account email and name);
  - contracts whose supplement holds corporate keys, split signed / unsigned;
  - column dependencies.
- **Deployment order:** the new build reports not-ready until its migrations are applied, and an older build fails on customer reads once the columns are gone. So apply the migration only when the older build no longer serves the database, and keep a backup of the three columns if the values must be retained.

## 15. Installed equipment ↔ warranty-schedule line (originating mapping)

- **Audit:** at installation (`POST /api/technicians/me/installation-projects/{projectId}/assets` and `…/assets/serial-batch`), each device was linked to the contract's manufacturer warranty line of the same catalog product. Three defects left devices unlinked or wrongly linked:
  1. A BATTERY / METER / OTHER asset could name a product of another equipment type (e.g. a battery named a panel product and took the panel's line).
  2. A battery or meter could be registered without a product, even when the contract had a warranty line for it, so it could never be linked.
  3. `PUT …/assets/{assetId}` changed the product but kept the old line and duration.
- **Fixed** (no manual linking workflow):
  - BATTERY must name a BATTERY product and METER a METER product; OTHER may not name tracked equipment (400 `INSTALLATION_ASSET_PRODUCT_VALIDATION_FAILED`, field `assets[i].productId`).
  - A device of a type the contract has a manufacturer warranty line for must name its catalog product (same 400: "A BATTERY of this contract must reference its catalog product…").
  - A correction relinks to the line of the corrected product and takes its contractual duration (audited as `contractWarrantyItemId: old → new` in `ASSET_CORRECTED`).
- **Unchanged:** panels and inverters already required their product. Legacy contracts without a schedule keep the catalog behaviour. Since §16, a non-contracted tracked product can no longer be registered at all, so every new tracked device has a line.
- **Frontend:** the installation asset form requires the catalog product for battery / meter when the contract has a warranty line for them, and offers only products of the selected equipment type.

## 16. Signed equipment agreement — no post-signing substitution (owner decision 2026-12-14)

Once both parties signed, the equipment is immutable:
- catalog product, equipment type, manufacturer and model;
- contracted quantity, unit and total price;
- frozen warranty and free-replacement terms.

No Technician, Manager or Admin may substitute another product. Other physical units (other serials) of the contracted product are allowed. When the contracted equipment is unavailable, the installation waits; there is no amendment, alternative-product approval or substitution workflow.

### 16.1 Removed

| Removed | Details |
|---|---|
| `POST /api/installation-projects/{projectId}/equipment-substitution/approve` (Manager) | Route, handler `ApproveSubstitutionAsync` and DTO `SubstitutionApprovalRequest` `{ reason, expectedRevision }` deleted. The route now answers 404. |
| Error codes `INSTALLATION_SUBSTITUTION_APPROVAL_REQUIRED`, `INSTALLATION_NO_SUBSTITUTION` | No longer produced; replaced by the codes in §10. |
| Customer notification `EQUIPMENT_SUBSTITUTION_RECORDED` | No longer sent. The code is kept so earlier notifications still display. |
| Comparison status `SUBSTITUTION_APPROVAL_REQUIRED` | Replaced by `CONTRACT_MISMATCH` (no approval exists). |

There was never a technician proposal endpoint or a customer approve/decline endpoint (the customer step was retired on 2026-11-18). Nothing else is writable.

### 16.2 Rules now enforced (all roles; no override)

Contracted equipment = the catalog lines of the signed quotation: panels, inverters, batteries and meters (batteries and meters are new to the check). A legacy contract whose quotation has no catalog equipment lines has nothing to compare and is unchanged.

| Step | Route | Rule | Error |
|---|---|---|---|
| Register | `POST /api/technicians/me/installation-projects/{projectId}/assets`, `…/assets/serial-batch` | Each tracked device names a contracted product of its type | 409 `INSTALLATION_EQUIPMENT_NOT_CONTRACTED` (`assets[i].productId`) |
| | | Units per product ≤ contracted quantity (installed + requested) | 409 `INSTALLATION_ASSET_QUANTITY_EXCEEDED` (`product:{id}`) |
| | | Equipment type = catalog product type; manufacturer and model = the catalog product's (case-insensitive) | 400 `INSTALLATION_ASSET_PRODUCT_VALIDATION_FAILED` (`productId` / `manufacturer` / `model`) |
| | | Linked to the product's warranty line (§15); serials unique as before | 409 `INSTALLATION_DUPLICATE_SERIAL` (unchanged) |
| Correct | `PUT …/assets/{assetId}` | Same rules for the corrected product. A product's total may not rise above its contracted quantity; lowering, or moving back to a contracted product, is allowed (historical data can be repaired). Relinks the warranty line. | Same codes |
| Report completion | `POST /api/technicians/me/installation-projects/{projectId}/completion-report` (existing) | Installed units per contracted product = contracted quantity, and no non-contracted tracked device | 409 `INSTALLATION_CONTRACTED_EQUIPMENT_MISMATCH` (`details.differences: [{ productId, productType, name, contractedQuantity, installedQuantity }]`) |
| Customer acceptance | `POST /api/customers/me/installation-projects/{projectId}/acceptance` (existing) | Same re-check | Same 409 |
| Manager after-sales asset correction | `PUT /api/manager/after-sales/assets/{assetId}` (existing) | For a device with a catalog product, manufacturer / model may only be corrected to the catalog values; serial, position and specifications stay correctable | 400 `AFTER_SALES_VALIDATION_FAILED` |

### 16.3 Read models

- **Installation views** (staff, technician, customer) keep `equipmentComparison` `{ status, differences, fingerprint, managerApproval, customerApproval, history? }`. It covers panels and inverters, as before, so historical fingerprints still match. `status`:
  - `MATCHES`;
  - `NOT_COMPARABLE` (legacy);
  - `CONTRACT_MISMATCH` (new: install the contracted equipment);
  - `SUBSTITUTION_APPROVED` (only on a COMPLETED installation handed over under a historical approval; an open installation that differs is always `CONTRACT_MISMATCH`, and the old approval appears only as `managerApproval` / `history` audit data);
  - `NOT_CHECKED_AT_HANDOVER` (history).
- The completion and acceptance errors list differences for every tracked type.
- Contracted-equipment view (`ContractedEquipmentItemView`): the field `approvalRelevant` keeps its name for compatibility and now means "a difference from the contract blocks the completion". It is true for panels, inverters, batteries and meters. `uncontractedAssets` lists only historical registrations (and OTHER material rows).
- Staff history (`equipmentComparison.history`, `SubstitutionRecordView`) stays readable.

### 16.4 Historical data compatibility

- **Records:** `installation_equipment_substitution` and `installation_equipment_substitution_item` are kept, as are their audit events (`EQUIPMENT_SUBSTITUTION_APPROVED`, `EQUIPMENT_SUBSTITUTION_CUSTOMER_APPROVED`) and notifications. Nothing is deleted or rewritten.
- **Completed installations** are never re-validated (completion and acceptance only run on open projects).
- **Historical approvals are audit-only (owner decision, Option B).** An open installation (not yet accepted by the customer) with an active pre-release approval (`CUSTOMER_APPROVAL_PENDING` / `APPROVED` / `INTERNALLY_APPROVED`) gets no exception: completion and acceptance require exactly the contracted equipment. The record stays readable and unchanged; it is superseded, as before, when the assets change.
- **In-flight installation with a non-contracted device and no approval:** the completion is refused until the device is corrected to a contracted product or removed (existing correction / removal routes).
- **Read-only audit:** `guides/sql/INSTALLATION_SUBSTITUTION_HISTORY_AUDIT_READONLY.sql` lists:
  - substitution records by installation status;
  - open projects that relied on a historical approval (now blocked until corrected);
  - open projects holding non-contracted tracked devices;
  - open installations of historical contracts without catalog equipment lines (unresolved, §18);
  - unsigned contracts the finalization rule now refuses (§18).

### 16.5 Database

- **No schema change and no migration.** The two substitution tables are kept as audit history: they are read by the staff history and comparison views, and a historical record is still superseded when assets change. They no longer authorize anything.
- **Removal:** possible only if the owner accepts losing that audit history. It is a separate, destructive decision; nothing is prepared.

### 16.6 Frontend changes

- Remove the Manager "Duyệt thay thế thiết bị / Approve substitution" action and form, and any substitution-pending banner or badge.
- Show `CONTRACT_MISMATCH` as "Thiết bị lắp đặt khác hợp đồng — cần lắp đúng thiết bị đã ký"; keep the read-only history panel.
- Asset forms:
  - offer only the contract's products of the selected type, with manufacturer / model prefilled read-only from the catalog;
  - show the remaining contracted quantity per product;
  - show the 409 / 400 messages on the fields.
- Completion: show `details.differences`.

## 18. Catalog equipment versus custom lines (owner decision 2026-12-14)

**Audit (Flow 2):**
- **Quotation lines** (`quotation_line.product_id` nullable) come from:
  1. the technician cart, the current flow (`POST /api/technician/quotations/{quotationId}/lines` with a catalog `productId`, so every line has a catalog product);
  2. the automatic generator from the survey bill of materials (catalog lines only). It already refuses to auto-issue without a panel and an inverter (`MISSING_SOLAR_PANEL` / `MISSING_INVERTER`);
  3. the older Sales line editor, which allows free-text custom lines without a product. It has **no API route** (the Sales quotation controller is read-only), so custom lines exist only in historical data.
- **Labor, transport and other services** are quotation header amounts or catalog SERVICE products, never installed. Materials are consumption records, not assets.
- **Classification reused:** `ProductTrackingKinds` (EQUIPMENT = SOLAR_PANEL, INVERTER, BATTERY, METER; MATERIAL; SERVICE). No new entity, table or enum.
- **Gap found:** a cart of services or materials only could be issued, agreed, finalized and signed with no equipment. The installation then had no contracted equipment, so its registrations were not validated (the historical path).
- **Flow 3:** custom repair quotations are untouched.

**Rules (no new contract type):**

| Step | Route | Rule | Error |
|---|---|---|---|
| Issue the technician cart | `POST /api/technician/quotations/{quotationId}/issue` | At least one catalog EQUIPMENT line (panel, inverter, battery or meter). Service and material lines stay allowed; lines without a product never count. | 409 `QUOTATION_EQUIPMENT_REQUIRED` (`details.requiredTrackingKind: "EQUIPMENT"`, `details.equipmentTypes`) |
| Finalize the contract (before any signature) | `POST /api/technician/contracts/{contractId}/technical-review/submit` | Same rule on the contract's quotation (catalog lines only) | 409 `CONTRACT_EQUIPMENT_REQUIRED` (same details) |
| Completion report | `POST …/installation-projects/{projectId}/completion-report` | With catalog equipment: exactly the contracted equipment (§16), which may be a single device for a Flow 2 replacement purchase. Without catalog equipment (historical contracts only): the previous "one panel and one inverter" rule (`Installation:RequirePanelAndInverterAssets`). | §16 codes / `INSTALLATION_ASSETS_REQUIRED` |

- A Flow 2 replacement purchase of a single device (e.g. one inverter) satisfies the rules and completes with that device only.
- Signed contracts are never re-validated. Unsigned drafts are checked at their next finalization.
- **Frontend:**
  - Technician cart: show the 409 at issue ("Thêm thiết bị cần lắp đặt (tấm pin, biến tần, pin lưu trữ hoặc đồng hồ) trước khi phát hành báo giá").
  - Contract finalization: show `CONTRACT_EQUIPMENT_REQUIRED` and lead to a cart revision.
  - The technician view field `requiresPanelAndInverterAssets` now applies only to historical contracts without catalog equipment.

## 17. Deferred test compilation errors (production projects build; the test project does not)

The test project no longer compiles because it uses the removed B2C members. Fix these in the Unit Test phase:
- `tests/SmartSolar.Tests/TestSupport/PreSurveyTestContext.cs` (lines 258–259: `CustomerType = CustomerType.Business`, `CompanyName = …`);
- `tests/SmartSolar.Tests/Unit/PreSurvey/CreateCustomerProfileHandlerTests.cs` (`CustomerType`, `CompanyName`, `TaxCode`, 5-argument command);
- `tests/SmartSolar.Tests/Unit/PreSurvey/PreSurveyCommandValidatorTests.cs` (lines 18–33: command fields and `nameof(…CompanyName/TaxCode)`).

The compiler currently stops at the first file's attribute errors, so the others surface after it is fixed.

Behaviour changes to reconcile in the same phase:
- the Postgres migration-list tests (add `20261213142632_RemoveCorporateCustomerFields` as the latest migration);
- installation tests registering a battery / meter without a product or with a product of another type;
- correction tests that expect the old warranty line;
- off-site tests registering a different product or free-text device as a free replacement;
- **substitution removal (do not compile or no longer valid):**
  - `ApproveSubstitutionAsync`, `SubstitutionApprovalRequired`, `NoSubstitution`, `EquipmentComparisonStatuses.ApprovalRequired`, `SubstitutionApprovalRequest` and the approve route are used in: `Unit/InstallationWorkflow/{ApprovedInstallationPolicyTests, CustomerNotificationTests, InstallationAssetCorrectionTests, InstallationLotRegistrationTests, InstallationMaterialConsumptionTests, InstallationTests, PerPanelServicePackageTests, SerialBatchRegistrationTests}.cs`, `Integration/InstallationWorkflow/{ApprovedPolicyEndpointsTests, InstallationAssetEndpointsTests, PostgresInstallationAssetCorrectionTests, TechnicianLedOnSiteEndpointsTests}.cs`, `Integration/Persistence/{PostgresIntegrityHardeningTests, PostgresPendingSchemaConstraintTests}.cs` and `EndToEnd/TechnicianLedSalesE2ETests.cs`;
  - tests that register non-contracted products, exceed a product's quantity, use another brand / model text, or complete without contracted batteries / meters;
  - tests that expect an in-flight historical approval to authorize completion (Option B removed it);
  - quotation / contract tests that issue or finalize without a catalog equipment line, and completion tests that rely on "one panel and one inverter" for contracts with catalog equipment;
- Manager fact confirmations without evidence;
- the after-sales tests listed earlier (Manager coverage decision, replacement approval reason, `estimatedMinutes`).


## 19. Final business and schema consolidation (delta, backend 2026-12-14, after `2beb9d4`)

Audited against Web `HuuFuoc/smart-solar@2b05bff` (2026-12-13). Nothing here is applied to the client; the files below need the change.

### 19.1 Removed routes

| Route | Replacement |
|---|---|
| `POST /api/manager/after-sales/requests/{requestId}/claim-decision` (Manager) | None — disaster claims are evaluated automatically (§19.2). Now 404. |
| `GET /api/administrative-units/legacy-lookup` (anonymous) | None — current catalog only: `GET /api/administrative-units/provinces`, `GET /api/administrative-units/communes?provinceCode=79&q=…`. Now 404. |

### 19.2 Disaster protection without Manager approval

- The claim is still recorded when the customer reports the fault (`disasterType`, `incidentOccurredAt`): `SUBMITTED`, or `NOT_ELIGIBLE` with `decisionReason` (no covering paid term, uncovered type, waiting period, reported after the term).
- When the technician's diagnosis is evaluated (inspection report, supplementary item, fact, `entitlement-evaluation`, or a historical-contract coverage decision), the backend re-checks the rules and the **visit evidence of the damage**:
  - eligible → `claim.status = APPROVED`, `decidedByUserId = null`, event `CLAIM_ELIGIBLE`; the item gets `DISASTER_PROTECTION` automatically; partial support / limits / reservation at quotation issue / consumption at acceptance are unchanged;
  - not eligible → `NOT_ELIGIBLE` with the reason, event `CLAIM_NOT_ELIGIBLE`; the item continues with the other warranties or as `CHARGEABLE` (quotation);
  - no visit evidence yet → stays `SUBMITTED`; item `entitlementOutcome: INSUFFICIENT_INFORMATION`, `missingInformation: ["DISASTER_PROTECTION: visit evidence (photos) of the damage"]`.
- `AWAITING_CLAIM_DECISION` is no longer produced (history only). Reason `DISASTER_CLAIM_PENDING` now means "visit evidence of the damage is missing".
- Customer notification `CLAIM_DECIDED` is sent by the backend (Vietnamese text states eligible / not eligible with the reason).
- `POST /api/customers/me/after-sales/requests/{requestId}/reconsideration` stays only for claims a Manager **rejected before this release**: it re-evaluates at once by the same rules (no Manager step). New claims are never `REJECTED`.
- Existing `SUBMITTED` / `RECONSIDERATION_REQUESTED` claims are not approved by any migration; they are evaluated at the next evaluation (Manager `POST /api/manager/after-sales/requests/{requestId}/entitlement-evaluation`).
- Errors: `AFTER_SALES_INVALID_STATE` "The disaster-protection claim is not eligible (evaluated automatically)." replaces "Approve the disaster-protection claim first.".

**Web files:** `src/features/after-sales/ClaimDecisionPanel.tsx` (remove approve / reject, show status + `decisionReason` read-only), `src/pages/after-sales-request-page.tsx` (`canDecide` prop), `src/services/managerAfterSalesService.ts` + `src/services/api/endpoints.ts` (`claimDecision`), `src/features/after-sales/structuredRules.ts` (lines 29–32 `*_UNCONFIRMED` as history; line 294 `AWAITING_CLAIM_DECISION` label → history), `src/features/warranty/warrantyDisplay.ts` (`DISASTER_CLAIM_PENDING` → "Chờ ảnh hiện trạng thiệt hại của kỹ thuật viên"), `src/features/after-sales/ReportFaultDialog.tsx` (hint: "hệ thống tự xét hỗ trợ theo gói sau khi kỹ thuật viên kiểm tra"), `src/types/res/*AfterSalesRes.ts` (comments).

### 19.3 Automatic warranty eligibility (from §3.1)

No confirmation of CONDITIONS / EXCLUSIONS / EVIDENCE / DEFECT_CAUSE is awaited. `DiagnosisReview.tsx` `FactDialog` stays as the optional correction (Manager, with evidence); do not present it as a required step.

### 19.4 Free replacement — exact original product

`src/features/after-sales/pickupRules.ts` `replacementBody` is correct: a free replacement sends no `productId`, `manufacturer` or `model` (the backend uses the original's catalog product). The catalog picker in `ManagerPickupPanel.tsx` (lines 271–340) must stay limited to the previous-flow PAID replacement (`!draft.free`); never offer it for a free replacement. Errors: 409 `AFTER_SALES_REPLACEMENT_PRODUCT_INCOMPATIBLE`, 409 `AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED` (`ORIGINAL_PRODUCT_UNKNOWN` / `ORIGINAL_PRODUCT_UNAVAILABLE`: report, no substitute).

### 19.5 Replacement equipment and packages — owner decision 2026-12-14: disaster coverage is CONTRACT-SCOPED

| Case | Coverage |
|---|---|
| Free warranty replacement (same contract) | At the customer's acceptance the applicable existing coverage moves to the accepted replacement panel: the original allocation is ended (`endedAt`, `transferredToAllocationId`) and the same term continues on the replacement (`COVERAGE_TRANSFERRED_ON_REPLACEMENT`). One active allocation per panel; the eligible-panel count is unchanged. |
| Paid replacement through Flow 2 (new contract) | The new equipment belongs to the NEW contract. Nothing moves across contracts. The original's paid coverage stays recorded on the original (history); the original, returned unrepaired, is non-operational and no longer eligible on its contract. The new panel may buy disaster protection under its new contract. |

No cross-contract transfer, refund or compensation workflow exists; do not offer one. Verified by `tests/SmartSolar.Tests/EndToEnd/FinalBusinessRulesVerificationE2ETests.cs` (`A_free_replacement_takes_over_…`, `An_original_returned_unrepaired_keeps_…`).

- Free replacement: the new device stays on the original installation / contract (`replacesAssetId`); at the customer's acceptance the original becomes `REPLACED` and is no longer sellable; the accepted replacement counts for package purchases of that contract; existing per-panel coverage moves to it (no duplicate).
- Purchased equipment (Flow 2 `replacement-purchase`): a new contract / installation; its panels count only for that contract. The original returned unrepaired is non-operational and is never sold a package again.
- Disaster purchase covers every eligible panel of the contract (no `quantity` / `targetAssets`); warranty extension exactly one serialised panel; renewals unchanged.

### 19.6 Administrative catalog

Remove the legacy lookup: `src/features/pre-surveys/LegacyWardLookup.tsx`, `src/features/pre-surveys/legacyLookup.ts`, `src/hooks/useCommunes.ts` (legacy query key), `src/services/administrativeUnitService.ts` (`legacyLookup`), `src/services/api/endpoints.ts` (`legacyLookup`), `src/types/res/administrativeUnitsRes.ts` (`LegacyLookupView`), `src/common/administrativeUnit.ts` (comment). A superseded commune is refused with `ADMINISTRATIVE_LOCATION_SUPERSEDED` ("Choose a current commune.").

### 19.7 One-time maintenance and work report (unchanged, verified)

`ONE_TIME_MAINTENANCE`: inspection → items decided automatically (covered items are authorized, never priced) → technician quotation for chargeable work → customer agreement and payment → work → acceptance. A fault found during maintenance stays an item of the same request. The work report completes only authorized / paid items; an item away off site blocks the report (`AFTER_SALES_EQUIPMENT_OFF_SITE`) until its return is verified.

### 19.8 Database (not applied)

Migration `20261213184650_FinalBusinessAndSchemaConsolidation` drops `administrative_legacy_commune_map` and `administrative_catalog_import` (all rows). SQL: `guides/sql/FINAL_BUSINESS_AND_SCHEMA_CONSOLIDATION_PREFLIGHT_READONLY.sql`, `…_DEPLOY_IDEMPOTENT.sql`, `…_VERIFY.sql`. No other schema change; `disaster_claim` and its history are kept.
