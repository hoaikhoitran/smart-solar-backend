# SmartSolar — Free replacement policy, technician off-site repair, customer return booking, per-panel package quantity

FE / Mobile handoff (backend branch `feat/warranty-extension`, working tree after `59ee16b`). Every route, field and code below is in the backend code. Changes the
earlier handoffs did not cover are marked **NEW** or **CHANGED**. No endpoint is retired by this change.

- Envelope (unchanged): `{ "isSuccess": true, "traceId": "…", "data": { … }, "error": null }`; on failure
  `{ "isSuccess": false, "data": null, "error": { "code": "…", "message": "…", "details": { … }, "fieldErrors": [ … ] } }`.
- HTTP status: `*_NOT_FOUND` → 404, codes containing `VALIDATION` → 400, `FORBIDDEN` → 403, other business codes → 409.
- JSON is camelCase; enum values are UPPERCASE strings; instants are ISO-8601 (views return the company's local offset, e.g. `+07:00`).
- Realtime (unchanged mechanism): every customer / staff notification listed here is also pushed on SignalR method `realtime` with
  `{ version: 1, eventId, eventType: "NotificationCreated", source: "IN_APP", notificationType, resourceType: "ServiceRequest", resourceId: <requestId>, occurredAt }`.
  Treat it as "refetch": reload the request, its pickup receipts and the notification list. No text or data is in the envelope.

---

## 1. Business rules (what the screens must reflect)

### 1.1 Free replacement: two contractual models
Every policy version and contract warranty line carries `replacementTermsModel`, and the two values are never mixed.

| Model | Where | Free replacement right |
|---|---|---|
| `LEGACY_REMEDY_SCOPE` | Every policy and contract line that existed before this release, and contracts snapshotted from those policy versions | Unchanged previous rule: the item is covered by a warranty whose remedy scope lists `REPLACEMENT`. No replacement period or eligible-fault list is invented, and signed snapshots are not modified |
| `INDEPENDENT` | Policy versions created or edited from this release on, and the contracts snapshotted from them | Explicit replacement period (`replacementDurationMonths`) + replacement-eligible faults. `replacementDurationMonths: null` means the policy **intentionally grants no free replacement** |

INDEPENDENT model details:
- The replacement period is independent of the warranty duration. Both start at the **original warranty start** of the device.
- Only faults marked `replacementEligible` (always COVERED faults) qualify.
- The terms are copied into the contract (signing content, PDF).
- A device is eligible only when **all** of these hold:
  1. It is a contract device with its own manufacturer snapshot.
  2. The snapshot grants a replacement period.
  3. The incident date (the request's report date) is inside the replacement period.
  4. The diagnosis is classified with a replacement-eligible fault.
  5. A Manager confirmed a product / manufacturer defect.
  6. The replacement conditions are satisfied and no replacement exclusion applies (when the snapshot states them).
  7. Evidence exists, and is confirmed sufficient when the policy requires specific evidence.
  8. A Manager approves the actual device.
- What never makes an INDEPENDENT device eligible on its own: being within the warranty period, `REPLACEMENT` in the remedy scope, `MANUFACTURER_WARRANTY`
  coverage, or a failed repair. A failed repair never implies a free replacement under either model.
- Every replacement evaluation says which rule applied: `basis` = `INDEPENDENT_REPLACEMENT_POLICY` or `LEGACY_REMEDY_SCOPE`.

### 1.2 Off-site repair
- **CHANGED:** the assigned technician takes a device off site **without a Manager approval of the repair method**. Every other rule is unchanged:
  - the technician's own started repair / rework visit of the request;
  - the item is `AUTHORIZED` (coverage decided, chargeable work agreed and paid);
  - a structured item's diagnosis is `CLASSIFIED`;
  - the device is the item's own device (or a unit identified from the item's lot) and an active, serialised asset of the installation;
  - the device is not already off site.

  A pickup never authorizes a free replacement or new chargeable work.
- There are three outcomes. Each ends with a **customer-booked** return visit:

| Outcome | What the customer gets back | Closes with |
|---|---|---|
| A. `REPAIRED` | The original device, reinstalled; the original warranty dates are kept | Customer acceptance |
| B. Replacement approved (`REPLACED_BY_MANUFACTURER`) | A new device. **Free** only if eligible (1.1), otherwise a quoted and paid replacement item. A free replacement inherits the original warranty start / end, replacement period and policy snapshot | Customer acceptance; the original becomes `REPLACED` only at acceptance |
| C. `NOT_REPAIRED` + unrepaired return authorized | The original device, **not repaired**. It is marked non-operational and excluded from package sales | Customer **receipt confirmation** (not an acceptance of repaired work) |

- **CHANGED:** `NOT_REPAIRED` no longer starts a replacement automatically. A Manager then does one of:
  - approves a free replacement, when the contract entitles it (legacy rule or INDEPENDENT eligibility);
  - proposes a chargeable replacement;
  - authorizes the unrepaired return.
- No refund exists anywhere.

### 1.3 Return appointment (NEW)
- When a device to return is physically at SmartSolar (`returnReadyAt` set), the customer is notified and **books** a preferred time. Staff then schedule
  the visit with the existing dispatch.
- **One appointment returns several devices.** A booking covers every selected ready device of the request (any receipt). They share `returnBookingId`,
  and one visit returns them all; there is no appointment per panel.
- One active appointment per request:
  - Booking again before a visit is scheduled moves every already-booked device to the new booking. A device is never booked twice.
  - While a visit of the request is scheduled or in progress there is no new booking (`canBookReturn: false`); that visit returns the ready devices.
  - Moving a scheduled visit follows the existing staff rescheduling and the customer's "confirm proposed time".
- Nothing is scheduled automatically. There is no new service request.
- The request cannot be accepted while any device is still off site.

### 1.4 Per-panel packages: quantity and covered devices (disaster protection, warranty extension)
> **SUPERSEDED (2026-12-13, owner decision):** disaster protection covers **every eligible panel** of the contract again (no selection, no partial quantity), and warranty extension is **exactly one panel per order** (renewal supported). The current rules are in [`SMARTSOLAR_CONTRACT_REFINEMENT_WEB_HANDOFF.md`](SMARTSOLAR_CONTRACT_REFINEMENT_WEB_HANDOFF.md) §9–§10 and [`SMARTSOLAR_CONTRACT_REFINEMENT_MOBILE_HANDOFF.md`](SMARTSOLAR_CONTRACT_REFINEMENT_MOBILE_HANDOFF.md) §9–§10.

- **CHANGED:** the default quantity is every **eligible panel unit not already covered by a term of the same kind**. The technician (or customer) may buy
  fewer by selecting the covered panels. A purchase never covers more than the contract's panel quantity. If more eligible units are registered than the
  contract states, the panels must be selected (`selectionRequired`).
- Eligible means ACTIVE, not confirmed non-operational, not REPLACED, not PENDING_ACCEPTANCE. For warranty extension the panel must also be serialised with a
  running catalog manufacturer warranty.
- A count-based lot (no serials) is covered **whole**. To cover part of it, identify the panels first with the existing device identification on a visit.
  A renewal keeps its renewed allocation as it is.
- ~~**CHANGED:** disaster protection no longer forces "all panels" and no longer requires installed = contracted.~~ **Superseded:** every eligible panel; more eligible units than contracted → staff reconciliation.
- ~~**CHANGED:** warranty extension may cover several panels in one order (previously exactly one).~~ **Superseded:** exactly one panel per order.
- The price is always computed by the server: unit price × covered units. Eligibility is re-checked when the payment attempt is created; covered devices
  cannot change after payment. PayOS and the technician's cash confirmation are unchanged.

---

## 2. Web (Admin, Manager, dispatch)

### 2.1 Admin — warranty policy with replacement terms (CHANGED request / response)
`POST /api/admin/warranty/policies` and `PUT /api/admin/warranty/policies/{policyId}` (Admin). New optional fields:
```json
{
  "category": "MANUFACTURER", "productId": "…", "provider": "MANUFACTURER", "providerName": "Jinko",
  "durationMonths": 144, "startRule": "INSTALLATION_ACCEPTANCE",
  "conditions": "…", "exclusions": "…", "requiredEvidence": "Ảnh tem serial, ảnh lỗi",
  "remedyScope": ["REPAIR", "REPLACEMENT", "LABOR"], "sourceReference": "Jinko warranty 2025 §3",
  "faults": [
    { "faultCode": "PANEL_HOTSPOT", "treatment": "COVERED", "replacementEligible": true },
    { "faultCode": "PANEL_GLASS_BREAK", "treatment": "EXCLUDED" }
  ],
  "replacementDurationMonths": 24,
  "replacementConditions": "Lỗi do nhà sản xuất, tem bảo hành còn nguyên",
  "replacementExclusions": "Va đập cơ học, thiên tai",
  "expectedRevision": 1
}
```
Validation (`400 WARRANTY_VALIDATION_FAILED`, `fieldErrors` per field):
- MANUFACTURER: `REPLACEMENT` in `remedyScope` and `replacementDurationMonths` go together. Give both, or omit both for an explicit "no free replacement".
- `replacementDurationMonths` is allowed on MANUFACTURER policies only, 1–600.
- Replacement conditions or exclusions need a replacement duration.
- `replacementEligible: true` is allowed on COVERED faults only, and only with a replacement duration.
- A replacement duration needs at least one replacement-eligible fault.

Omit all replacement fields, and `REPLACEMENT` from the remedy scope, to grant no free replacement.

Creating or editing a version always makes it `INDEPENDENT`. Legacy ACTIVE versions are immutable and keep `LEGACY_REMEDY_SCOPE` until a new version
replaces them.

`PolicyView` (GET, list, create, update, activate) — new fields: `replacementTermsModel`, `replacementDurationMonths`, `replacementConditions`,
`replacementExclusions`; each
`faults[]` item has `replacementEligible`. The Manager activates through the existing `POST /api/manager/warranty/policies/{policyId}/activate`.

### 2.2 Contract warranty schedule (CHANGED view)
`GET /api/contracts/{contractId}/warranty-schedule` (staff), the contract technical review and the signing content all use `ContractWarrantyItemView`. New
fields:
```json
{ "replacementTermsModel": "INDEPENDENT", "replacementDurationMonths": 24, "replacementConditions": "…", "replacementExclusions": "…",
  "replacementEligibleFaults": [ { "faultId": "…", "code": "PANEL_HOTSPOT", "name": "…", "description": null, "treatment": "COVERED", "replacementEligible": true } ] }
```
- `replacementTermsModel: "LEGACY_REMEDY_SCOPE"`: show the previous rule (free replacement when the remedy scope lists REPLACEMENT). There are no
  replacement period or eligible-fault fields.
- `INDEPENDENT` with `replacementDurationMonths: null`: no free replacement was agreed. Show "Không áp dụng".
- Frozen signing snapshots from before this release have no `replacementTermsModel`; read them as legacy.
- `coveredFaults[]` / `excludedFaults[]` items also carry `replacementEligible`.
- The generated contract PDF prints "Đổi mới miễn phí", "Lỗi được đổi mới", "Điều kiện đổi mới" and "Loại trừ đổi mới" for INDEPENDENT lines, and
  "Không áp dụng" for an INDEPENDENT line without a period. Legacy lines show their remedy scope as before.

### 2.3 Manager — replacement eligibility and facts
`GET /api/staff/after-sales/requests/{requestId}/diagnosis`: each item (`ServiceItemDiagnosisView`) has two new fields, `replacementEligibilityResult`
(`ELIGIBLE` | `NOT_ELIGIBLE` | `REQUIRES_REVIEW` | null) and `replacementEvaluation`:
```json
{ "result": "REQUIRES_REVIEW",
  "reasonCodes": ["WITHIN_REPLACEMENT_PERIOD", "FAULT_REPLACEMENT_ELIGIBLE", "DEFECT_CAUSE_UNCONFIRMED"],
  "explanation": "…", "policySnapshotId": "…", "replacementDurationMonths": 24,
  "replacementStartsAt": "2026-01-10T09:00:00+07:00", "replacementEndsAt": "2028-01-10T09:00:00+07:00",
  "withinReplacementPeriod": true, "faultReplacementEligible": true,
  "replacementConditions": "…", "replacementExclusions": "…",
  "missingConditions": ["DEFECT_CAUSE: a Manager confirms, with evidence, that the cause is a product / manufacturer defect"],
  "incidentAt": "…", "evaluatedAt": "…", "basis": "INDEPENDENT_REPLACEMENT_POLICY" }
```
Reason codes:
- `DEVICE_NOT_IN_CONTRACT_SCHEDULE`, `NO_REPLACEMENT_ENTITLEMENT`
- `WITHIN_REPLACEMENT_PERIOD`, `REPLACEMENT_PERIOD_EXPIRED`, `REPLACEMENT_PERIOD_NOT_STARTED`, `WARRANTY_START_NOT_DETERMINED`
- `DIAGNOSIS_UNRESOLVED`, `FAULT_REPLACEMENT_ELIGIBLE`, `FAULT_NOT_REPLACEMENT_ELIGIBLE`
- `DEFECT_CAUSE_UNCONFIRMED`, `NOT_PRODUCT_DEFECT`
- `REPLACEMENT_CONDITIONS_UNCONFIRMED`, `REPLACEMENT_CONDITIONS_NOT_MET`, `REPLACEMENT_EXCLUSIONS_UNCONFIRMED`, `REPLACEMENT_EXCLUSION_ESTABLISHED`
- `REQUIRED_EVIDENCE_MISSING`, `EVIDENCE_UNCONFIRMED`, `EVIDENCE_INSUFFICIENT`
- Legacy basis: `LEGACY_REMEDY_INCLUDES_REPLACEMENT`, `LEGACY_REMEDY_EXCLUDES_REPLACEMENT`, `LEGACY_DEVICE_WITHOUT_SNAPSHOT`, `WARRANTY_COVERAGE_NOT_DECIDED`

Under `LEGACY_REMEDY_SCOPE` there are no replacement facts to confirm. The result before the coverage decision is indicative; after the decision it is final
(warranty coverage + REPLACEMENT in that warranty's remedy scope).

It is re-evaluated at diagnosis, at each fact confirmation, when NOT_REPAIRED is recorded, and again at approval.

Confirm the facts with the existing `POST /api/manager/after-sales/requests/{requestId}/items/{itemId}/policy-facts`:
```json
{ "warrantyType": "MANUFACTURER", "fact": "DEFECT_CAUSE", "outcome": "PRODUCT_DEFECT", "evidenceIds": ["<service evidence id>"],
  "reason": "Ảnh nhiệt cho thấy lỗi cell", "expectedRevision": 12 }
```
| `fact` (NEW values) | `outcome` |
|---|---|
| `DEFECT_CAUSE` | `PRODUCT_DEFECT` (needs `evidenceIds`) / `NOT_PRODUCT_DEFECT` |
| `REPLACE_CONDITIONS` | `SATISFIED` / `NOT_SATISFIED` |
| `REPLACE_EXCLUSIONS` | `NOT_APPLICABLE` / `APPLIES` |
| `EVIDENCE` (existing) | `SUFFICIENT` / `INSUFFICIENT`; for MANUFACTURER it is now also accepted after the coverage decision |

Replacement facts are accepted on an open device item (not DONE / DECLINED) with a classified diagnosis whose coverage is PENDING or `MANUFACTURER_WARRANTY`,
including while the device is off site. They need `warrantyType: "MANUFACTURER"`, and the device's snapshot must be INDEPENDENT with a replacement period
(otherwise 409 `AFTER_SALES_INVALID_STATE`).

**CHANGED** coverage decision for INDEPENDENT contracts only: deciding `MANUFACTURER_WARRANTY` with `repairMethod: "REPLACEMENT"` (on-site free
replacement) returns `409 WARRANTY_REPLACEMENT_NOT_ELIGIBLE` with `details.replacement` unless the replacement evaluation is ELIGIBLE. Decide a repair
method, confirm the missing facts, or decide CHARGEABLE. Legacy contracts are decided exactly as before.

### 2.4 Manager — off-site outcomes
| Method | Route | Role | Body | Effect |
|---|---|---|---|---|
| POST | `/api/manager/after-sales/pickup-items/{pickupItemId}/outcome` | Manager | `{ "repairOutcome": "REPAIRED", "receivedBackAt": null, "note": "…" }` | Device back and **ready to return** (`returnReadyAt` set); customer notified `EQUIPMENT_READY_FOR_RETURN` |
| POST | same | Manager | `{ "repairOutcome": "NOT_REPAIRED", "evidenceFileId": "…", "originalDisposition": "Còn tại xưởng", "note": "…" }` | **CHANGED:** recorded only, no automatic replacement; replacement eligibility refreshed; customer `EQUIPMENT_NOT_REPAIRED`, Managers `EQUIPMENT_NOT_REPAIRED`. Clears any earlier ready / booking |
| POST | `/api/manager/after-sales/pickup-items/{pickupItemId}/replacement` | Manager | see below | Approves the actual device |
| POST | `/api/manager/after-sales/pickup-items/{pickupItemId}/chargeable-replacement` | Manager | `{ "reason": "…" }` | Paid replacement item (quoted, agreed, paid first). Refused (409) when the contract entitles the device to a free replacement (either model) |
| POST | `/api/manager/after-sales/pickup-items/{pickupItemId}/unrepaired-return` | Manager | `{ "reason": "Khách không mua thiết bị thay thế" }` | **CHANGED:** also sets ready-to-return; customer notified to book |
| POST | `/api/manager/after-sales/pickup-items/{pickupItemId}/ready-for-return` **NEW** | Manager | — | Marks a decided device as physically at SmartSolar (e.g. a replacement that arrived later). Idempotent |

Replacement approval body (**CHANGED:** `readyForReturn` added):
```json
{ "manufacturer": "JINKO", "model": "Tiger Neo 580", "serialNumber": "JK2026XYZ", "specifications": "580 Wp, 2278×1134 mm",
  "reason": "Nhà sản xuất đổi mới theo RMA-123", "evidenceFileId": "…", "productId": null, "readyForReturn": true }
```
- Free (`replacementFunding: "WARRANTY"`) only when the contract entitles it, re-checked now:
  - legacy contracts: warranty coverage whose remedy scope lists REPLACEMENT (unstructured legacy items covered by a warranty keep their right);
  - INDEPENDENT contracts: eligibility ELIGIBLE.
- Otherwise the request needs the paid chargeable replacement item (`"PURCHASED"`, `productId` = the sold catalog product), or it fails with
  `409 WARRANTY_REPLACEMENT_NOT_ELIGIBLE`, where `details = { replacementEligibility, basis, reasonCodes, missingConditions }`.
- A free replacement keeps the original's warranty start / end, contract line (and so its replacement period) and lineage. Its warranty is never restarted
  at acceptance, even when the original's start was not recorded yet.
- `readyForReturn: false` means the device is still with the manufacturer; call `ready-for-return` later.
- Duplicate serial → `409 AFTER_SALES_DUPLICATE_SERIAL`. Approval after an unrepaired return was authorized → 409.

### 2.5 Pickup receipts for staff (CHANGED view)
`GET /api/manager/after-sales/requests/{requestId}/pickup-receipts`. Each `items[]` (`PickupItemView`) adds these fields:
```json
{ "replacementFunding": "WARRANTY", "replacementEligibilityResult": "ELIGIBLE",
  "unrepairedReturnAuthorizedAt": null, "unrepairedReturnReason": null,
  "returnReadyAt": "…", "returnBookedAt": "…", "returnPreferredStartsAt": "…", "handedBackAt": null, "returnAcknowledgedAt": null,
  "returnKind": "REPLACEMENT", "canBookReturn": false, "returnReceiptConfirmationRequired": false,
  "returnBookingId": "…", "replacementBasis": "LEGACY_REMEDY_SCOPE", "replacementBlocker": null }
```
- `returnKind`: `REPAIRED_ORIGINAL` | `REPLACEMENT` | `UNREPAIRED_ORIGINAL` | null.
- `replacementBlocker`, only on a NOT_REPAIRED device still off site with nothing decided:

| Value | Meaning |
|---|---|
| `AWAITING_REPLACEMENT_DEVICE` | Entitled (either model; also failures recorded before this release under the previous automatic handling with warranty coverage): record and approve the device |
| `FINANCIAL_ELIGIBILITY_UNRESOLVED` | Chargeable proposal waiting for the customer / payment |
| `RESOLUTION_REQUIRED` **NEW** | Confirm facts, propose a chargeable replacement, or authorize the unrepaired return |

- `replacementRequiredAt` is now history only (no longer written).
- `canBookReturn` is true only for a ready, unbooked device while no visit of the request is scheduled or in progress.
- `reinstalledAt` is null for an unrepaired hand-back; use `handedBackAt`.

### 2.6 Dispatch (Admin) — scheduling a return visit (CHANGED rule)
`POST /api/manager/after-sales/requests/{requestId}/visits` (Admin), existing body `{ technicianUserId, startsAt, endsAt, reason, expectedRevision, … }`.
Use the request's `preferredStartsAt`, which the customer's booking sets.
- When the only remaining work is returning off-site devices and none is booked: `409 AFTER_SALES_RETURN_NOT_BOOKED`.
- A booked return can be scheduled while other items of the request still wait for a decision; the visit purpose is `REPAIR`.
- Notification to Admins when a customer books: `EQUIPMENT_RETURN_BOOKED`.

---

## 3. Mobile

### 3.1 Technician app

**Off-site pickup — CHANGED, no Manager approval.**
`POST /api/technicians/me/after-sales/visits/{visitId}/pickup-receipts` (own IN_PROGRESS repair / rework visit). Body unchanged:
```json
{ "destinationType": "MANUFACTURER", "destinationName": "Jinko Service HCM", "expectedReturnAt": null, "notes": null, "technicianAcknowledged": true,
  "items": [ { "assetId": "…", "serviceItemId": "…", "physicalCondition": "…", "reportedFault": "…",
               "equipmentPhotoFileId": "…", "serialLabelPhotoFileId": "…" } ] }
```
- `AFTER_SALES_REPAIR_METHOD_NOT_APPROVED` is no longer returned here; no Manager approval of the off-site method is needed.
- The customer still acknowledges the receipt before the device leaves.
- Errors:

| Code | When |
|---|---|
| `409 AFTER_SALES_INVALID_STATE` | Item not AUTHORIZED, item without a device, not the diagnosed device, device not active |
| `409 AFTER_SALES_DIAGNOSIS_UNRESOLVED` | Diagnosis not classified |
| `AFTER_SALES_EQUIPMENT_ALREADY_OFF_SITE`, `AFTER_SALES_ASSET_NOT_SERIALISED`, `AFTER_SALES_EVIDENCE_REQUIRED` | Unchanged |

**Return visit — verify the serial.**
1. Visit start: `POST /api/technicians/me/after-sales/visits/{visitId}/start`. **CHANGED:** allowed on a REPAIR visit that only returns a booked device.
2. Verify: `POST /api/technicians/me/after-sales/visits/{visitId}/pickup-items/{pickupItemId}/return`
   ```json
   { "returnedSerialNumber": "JK2026XYZ", "returnPhotoFileId": "…", "serialLabelPhotoFileId": "…", "note": null }
   ```
   - Expected serial: the original for REPAIRED or unrepaired, the Manager-approved serial for a replacement. A mismatch → `409 AFTER_SALES_SERIAL_MISMATCH`
     with `details.expectedSerialNumber` (the attempt is audited).
   - **NEW** `409 AFTER_SALES_RETURN_NOT_READY` while the device is not marked ready.
   - **CHANGED:** an unrepaired device is "handed back", never reinstalled. Its item becomes DECLINED and the device is marked non-operational. Show
     "Trả lại thiết bị chưa sửa được", not "Đã lắp lại".
3. Work report, existing: `POST …/visits/{visitId}/work-report`.
   - Repaired / replaced: the request goes to `PENDING_CUSTOMER_ACCEPTANCE` with outcome `REPAIRED`. The replacement asset waits as `PENDING_ACCEPTANCE`.
   - **CHANGED:** when every item was an unrepaired return, the request goes to `PENDING_CUSTOMER_ACCEPTANCE` with outcome `RETURNED_UNREPAIRED`, or straight to
     `NOT_COMPLETED` if the customer already confirmed receipt. It no longer ends CANCELLED.
   - On-site confirmation (`POST /api/technicians/me/after-sales/requests/{requestId}/completion-confirmation`) is refused for `RETURNED_UNREPAIRED`
     (`409 AFTER_SALES_RETURN_RECEIPT_REQUIRED`).

**Per-panel package order for the customer — NEW.**
1. `GET /api/technicians/me/after-sales/projects/{projectId}/panel-coverage`. Same response as the customer endpoint (3.2); you must be the installation's
   technician (else 404).
2. `POST /api/technicians/me/after-sales/projects/{projectId}/package-orders` → 201:
   ```json
   { "disasterPackageId": "…", "warrantyExtensionPackageId": null, "paymentMethod": "CASH",
     "quantity": 18, "targetAssets": [ { "assetId": "…", "units": 1 } ], "renewsSubscriptionId": null }
   ```
   - Exactly one of `disasterPackageId` / `warrantyExtensionPackageId`.
   - Omit `quantity` and `targetAssets` to cover every eligible panel (the default).
   - ~~To buy fewer, send `targetAssets` naming the covered panels, with `quantity` = Σ units (optional).~~ **Superseded:** disaster protection is never partial (omit `targetAssets`); warranty extension names exactly one panel.
   - Response: `PurchaseView { checkout: PaymentAttemptView, subscriptionIds: [...] }`.
     - ONLINE: show the PayOS checkout to the customer.
     - CASH: collect and confirm with the existing `POST /api/technicians/me/after-sales/projects/{projectId}/package-payments/{attemptId}/cash/confirm`.

### 3.2 Customer app

**Off-site device status.** Existing reads: `GET /api/customers/me/after-sales/requests/{requestId}/pickup-receipts` and
`GET /api/customers/me/after-sales/pickup-receipts/{receiptId}`. Use the new `PickupItemView` fields from 2.5:
- `canBookReturn: true` → show "Đặt lịch hẹn trả / lắp thiết bị".
- `returnKind` → choose the wording (repaired / replacement / returned unrepaired).
- `returnReceiptConfirmationRequired: true` → show "Xác nhận đã nhận lại thiết bị".

**Book the return — NEW.**
`POST /api/customers/me/after-sales/requests/{requestId}/equipment-return-booking`
```json
{ "pickupItemIds": ["…"], "preferredStartsAt": "2026-12-20T09:00:00+07:00", "note": "Gọi trước 30 phút" }
```
- One appointment for one or more ready devices of the request (any receipt). `pickupItemIds` empty or omitted = every ready, unbooked device.
- Devices already booked on an earlier booking (no visit yet) are moved to this one; all share the new `returnBookingId`.
- Response: the request's pickup receipts (`PickupReceiptView[]`).

| Error | When |
|---|---|
| `400 AFTER_SALES_VALIDATION_FAILED` | Missing time, or a time in the past |
| `404 EQUIPMENT_PICKUP_ITEM_NOT_FOUND` | Not an off-site device of this request |
| `409 AFTER_SALES_RETURN_NOT_READY` | Not ready yet |
| `409 AFTER_SALES_RETURN_ALREADY_BOOKED` | A visit of the request is already scheduled or in progress (it returns the ready devices): confirm the proposed time or ask SmartSolar to move it |

After staff schedule the visit, the existing `POST …/requests/{requestId}/confirm-appointment` applies when the time differs from the preferred one.

**After the return.**
- Repaired / replacement: accept or reject with the existing `POST /api/customers/me/after-sales/requests/{requestId}/completion`
  `{ "accept": true, "reason": null, "evidenceFileIds": [] }`.
  - **CHANGED:** refused with `409 AFTER_SALES_RETURN_RECEIPT_REQUIRED` for an unrepaired-only request.
  - On a mixed request, unrepaired devices must be receipt-confirmed first; `details.pickupItemIds` lists them.
- Returned unrepaired: confirm receipt with the existing `POST /api/customers/me/after-sales/pickup-items/{pickupItemId}/return-acknowledgement`
  `{ "note": null }`. When every unrepaired device of an unrepaired-only request is confirmed, the request closes as **`NOT_COMPLETED`** with outcome
  **`RETURNED_UNREPAIRED`**. Never show it as repaired. Nothing is refunded.
- The asset (`AssetView`, e.g. in `GET /api/customers/me/after-sales/installations/{projectId}/warranty`) has new fields `nonOperationalSince` and
  `nonOperationalReason`. Show "Thiết bị không hoạt động"; such panels cannot get packages.

**Per-panel packages (CHANGED rules, same endpoints).**
`GET /api/customers/me/after-sales/contracts/{contractId}/panel-coverage` → `PanelEligibilityView`. New fields:
```json
{ "contractedPanelUnits": 20,
  "excludedPanels": [ { "assetId": "…", "serialNumber": "JK1", "quantity": 1, "status": "ACTIVE", "reason": "NON_OPERATIONAL" } ],
  "kinds": [ { "kind": "DISASTER_PROTECTION", "activePanelUnits": 18, "heldUnits": 0, "availableUnits": 18, "blocker": null,
               "renewableSubscriptionIds": [], "defaultQuantity": 18, "selectionRequired": false } ] }
```
- `defaultQuantity` = `availableUnits` (eligible and not already covered by this kind). It is 0 when `selectionRequired`: more eligible units than the
  contract states, so the panels must be selected.
- `activePanelUnits` now counts eligible units only.
- `excludedPanels[].reason`: `NON_OPERATIONAL` | `PENDING_ACCEPTANCE` | `REPLACED`.

`POST /api/customers/me/after-sales/purchases` (existing body) — **CHANGED** rules:
- Omit `quantity` and `targetAssets` to cover the default (every eligible panel unit not already covered by this kind).
- A lower `quantity` needs `targetAssets`.
- `warrantyExtensionPackageId` may cover several panels (still without `includeContract`, other packages or renewal).

| Error | When |
|---|---|
| `400 SERVICE_PANEL_SELECTION_VALIDATION_FAILED` | Not eligible, a lot covered partially (identify the panels first), above the contract quantity, quantity ≠ Σ units, or more eligible units than contracted without a selection; `details` carries `assetId`, `contractedUnits`, `eligibleUnits` or `lotQuantity` |
| `409 AFTER_SALES_INVALID_STATE` | Warranty extension on a panel without a running warranty; disaster protection when the contract quantity is unknown |
| `409 SERVICE_SUBSCRIPTION_OVERLAP` | A panel became ineligible between the eligibility read and the checkout (re-checked), or overlapping coverage — reload and retry |

---

## 4. Notifications (in-app + SignalR `notificationType`)

| Type | To | When |
|---|---|---|
| `EQUIPMENT_READY_FOR_RETURN` **NEW** | Customer | REPAIRED recorded, or `ready-for-return` |
| `EQUIPMENT_NOT_REPAIRED` **NEW** | Customer, Managers | NOT_REPAIRED recorded |
| `EQUIPMENT_REPLACEMENT_APPROVED` (text changed) | Customer | Replacement approved; asks to book when ready |
| `UNREPAIRED_RETURN_AUTHORIZED` (text changed) | Customer | Unrepaired return authorized; asks to book |
| `EQUIPMENT_RETURN_BOOKED` **NEW** | Admins (dispatch) | Customer booked a return |
| `EQUIPMENT_RETURN_RECEIPT_REQUESTED` **NEW** | Customer | Unrepaired device handed back |
| `ACCEPTANCE_REQUESTED` / `ACCEPTANCE_REMINDER` | Customer | Text asks for receipt confirmation when the outcome is `RETURNED_UNREPAIRED` |

No longer emitted: `EQUIPMENT_REPLACEMENT_INITIATED`, `EQUIPMENT_REPLACEMENT_REQUIRED` (replaced by `EQUIPMENT_NOT_REPAIRED`), and
`EQUIPMENT_RETURNED_TO_COMPANY` (replaced by `EQUIPMENT_READY_FOR_RETURN`). Keep rendering old rows generically.

## 5. Error codes added by this change

- `WARRANTY_REPLACEMENT_NOT_ELIGIBLE` (409)
- `AFTER_SALES_RETURN_NOT_READY` (409)
- `AFTER_SALES_RETURN_ALREADY_BOOKED` (409)
- `AFTER_SALES_RETURN_NOT_BOOKED` (409)
- `AFTER_SALES_RETURN_RECEIPT_REQUIRED` (409)

## 6. Deprecated behaviour and data migration (FE impact)

- Removed gates:
  - Pickup no longer requires a Manager-approved OFF_SITE / REPLACEMENT method (it still requires an AUTHORIZED item with a classified diagnosis).
  - NOT_REPAIRED no longer means "replacement in progress" (a Manager decides; legacy contracts keep their free-replacement right).
  - ~~Disaster protection no longer forces every panel.~~ **Superseded 2026-12-13:** it covers every eligible panel.
  - ~~Warranty extension is no longer limited to one panel.~~ **Superseded 2026-12-13:** one panel per order.
- Migration `20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity` (additive):
  - Every existing policy and contract warranty line becomes `LEGACY_REMEDY_SCOPE`, so contracts keep their previous free-replacement right. No
    replacement terms are invented and signed snapshots are not modified.
  - Off-site devices (acknowledged receipt) whose return was already decided get `returnReadyAt`.
  - If their request already has a scheduled or started repair / rework visit, that visit is kept and recorded as their booking
    (`returnBookingId` = the visit id). Otherwise the customer books in the app after deploy.
  - Devices whose latest outcome was a hand-back unrepaired, and that were not repaired since, are marked non-operational.
- Failed repairs that were "in replacement handling" before deploy keep the previous blocker (`AWAITING_REPLACEMENT_DEVICE` for warranty-covered items).
  The Manager approves the device, which is free under the previous rule.
