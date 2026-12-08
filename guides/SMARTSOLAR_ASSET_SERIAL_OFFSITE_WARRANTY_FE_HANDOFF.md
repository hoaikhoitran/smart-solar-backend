# SmartSolar — Equipment serials, warranty, off-site repair and after-hours visits (FE handoff, final)

Backend state of 2026-12-09 (release gate): uncommitted working tree on `feat/domain-fk-normalization` (base `2f5f0d5`), migration
`20261208152909_AssetSerialAndOffSiteRepair`. No route, method, request field, response field or enum meaning was removed or renamed. The owner's new
business rules change some **validation outcomes** of existing endpoints; they are marked **(rule change)** in §3.

Envelope everywhere: `{ "isSuccess", "data", "error": { "code", "message", "details" }, "traceId" }`. Times are returned in Asia/Ho_Chi_Minh
(`+07:00`) and stored in UTC; send any offset. HTTP status by code: `*_NOT_FOUND` → 404, `*VALIDATION*` and `AFTER_SALES_REASON_REQUIRED` → 400,
role → 403, everything else (state, duplicates, conflicts) → 409. Reuse the existing screens: no redesign is needed.

---

## 1. Business rules at a glance

| Topic | Rule |
|---|---|
| Contract | Product, model, quantity, price, warranty terms. **Never** lists serials. Unchanged. |
| Serial registration | The assigned technician registers devices individually, as an explicit list, as continuous ranges, or as count-based lots — any mix, in as many requests as needed, ≤ 500 entries per request. Each serial is its own asset. Atomic, idempotent (`Idempotency-Key`), concurrency-safe. |
| Serial required at completion | **(rule change)** A NEW installation is completed only when every installed PANEL and INVERTER has its actual individual serial. A count-only lot is temporary data during the work: completion is refused with `INSTALLATION_SERIALS_REQUIRED` (409) listing the entries still unidentified. Other equipment (cables, meters, accessories) may stay count-only. Historical installations completed with lots stay valid and serviceable; their devices are identified one by one only when needed (§6). No batch codes, no warehouse. |
| Authorized quantity | **(rule change)** For every registration method (individual, list, range, lot), every **correction**, and again at substitution approval and completion: installed PANEL units ≤ contracted PANEL units and installed INVERTER units ≤ contracted INVERTER units. A 13th panel on a 12-panel contract is refused (`INSTALLATION_ASSET_QUANTITY_EXCEEDED`). A correction may never raise a type above its limit, but may always lower a historical over-count (15 → 14 is accepted on a 12-panel contract; 15 → 16 is not). |
| Substitution | Unchanged workflow: a different product is registered *within* the total and stays a pending difference (`INSTALLATION_SUBSTITUTION_APPROVAL_REQUIRED` at completion) until a Manager approves it. A substitution never raises the total and never changes the contract or its money. |
| Warranty start | **(rule change)** The equipment (manufacturer) warranty starts at the customer's acceptance of the installation (the persisted acceptance time, `handoverAt`) for the catalog duration. Unknown durations stay unknown. Historical installations: an owner-approved one-off data backfill (not part of the deployment) dates them from their persisted customer acceptance only; anything without reliable evidence stays null. |
| Replacement warranty | A replacement device continues the original's remaining warranty: same start and end, never a new full period, never extended by repeated replacements. |
| Manufacturer warranty coverage | **(rule change)** A Manager may decide `MANUFACTURER_WARRANTY` (free, authorized at once) for an item whose device has a dated catalog warranty that covered the fault's report time. |
| Lots without serials | On a started visit the technician may identify one actual device of a count-based lot (real serial + 2 photos): lot 100 → 99 + 1 identified; the total never changes. |
| Serial lookup | **(rule change)** Technician / Sales / Manager / Admin search equipment by customer, contract, installation, site, after-sales request or part of a serial (read-only, paged, at least one filter: never an export). Technicians also get the full equipment list with every visit and can check a physical serial. Read access grants no change rights. Customers see only their own equipment. |
| Off-site repair | Pickup receipt (customer acknowledges in the app) → `UNDER_REPAIR` → Manager outcome → reinstallation with serial verification. |
| Repair failed | **(rule change)** `NOT_REPAIRED` (with the manufacturer's evidence and the original device's disposition) starts the replacement automatically: the customer is informed and chooses nothing, nothing is charged, the broken device is not reinstalled. A Manager approves the actual replacement device. |
| After-hours visit | A Manager may authorize a visit outside working hours with a reason; all other checks apply; the existing scheduling interval rule bounds it: the visit may **span** at most `installation.maxAssignmentDays` local days (default 14 — a duration, not a horizon), and must **start** within the planning horizon (365 days). No surcharge, no new working-hour or emergency policy. |
| Working schedules | Technicians cannot change working schedules (only Manager / Admin can, as before). A Manager's change is refused only for active commitments it would push out of working hours; an authorized after-hours visit does not block it. |

---

## 2. New endpoints

| Method | Route | Roles | Purpose |
|---|---|---|---|
| POST | `/api/technicians/me/installation-projects/{projectId}/assets/serial-batch` | Technician (assigned, accepted, project in progress / rework) | Bulk serial registration (list or range). Header `Idempotency-Key` optional. |
| GET | `/api/staff/equipment` | Sales, Manager, Admin | Equipment lookup (read-only, paged). |
| GET | `/api/technicians/me/after-sales/visits/{visitId}/pickup-receipts` | Technician (own visit) | Receipts of the visit's request. |
| POST | `/api/technicians/me/after-sales/visits/{visitId}/pickup-receipts` | Technician (own started repair / rework visit) | Create a pickup receipt → **201**. |
| POST | `/api/technicians/me/after-sales/visits/{visitId}/pickup-receipts/{receiptId}/cancel` | Technician | Withdraw an unacknowledged receipt (`{ "reason" }`). |
| POST | `/api/technicians/me/after-sales/visits/{visitId}/pickup-items/{pickupItemId}/return` | Technician (own started repair / rework visit, same request) | Verify the returned serial and reinstall. |
| POST | `/api/technicians/me/after-sales/visits/{visitId}/device-identifications` | Technician (own started visit) | Identify one device of a count-based lot → **201**. |
| POST | `/api/technicians/me/after-sales/visits/{visitId}/serial-checks` | Technician (own visit) | Compare a physical serial with the installation. |
| GET | `/api/customers/me/after-sales/requests/{requestId}/pickup-receipts` | Customer (own request) | Receipts. |
| GET | `/api/customers/me/after-sales/pickup-receipts/{receiptId}` | Customer (own) | One receipt. |
| POST | `/api/customers/me/after-sales/pickup-receipts/{receiptId}/acknowledge` | Customer (own, pending) | Acknowledge the handover (`{ "note" }` optional). |
| GET | `/api/manager/after-sales/requests/{requestId}/pickup-receipts` | Manager, Admin | Staff view of receipts. |
| PUT | `/api/manager/after-sales/pickup-receipts/{receiptId}/tracking` | Manager, Admin | Reference number + expected return. |
| POST | `/api/manager/after-sales/pickup-items/{pickupItemId}/outcome` | Manager, Admin | `REPAIRED` or `NOT_REPAIRED`. |
| POST | `/api/manager/after-sales/pickup-items/{pickupItemId}/replacement` | Manager, Admin | Approve the actual replacement device. |

## 3. Changed endpoints

| Route | Change |
|---|---|
| `POST /api/technicians/me/installation-projects/{projectId}/assets` | **(rule change)** `409 INSTALLATION_ASSET_QUANTITY_EXCEEDED` beyond the authorized quantity (was: accepted, then a substitution approval). Duplicate serials are still reported first. |
| `POST /api/technicians/me/installation-projects/{projectId}/completion-report` | **(rule change)** `409 INSTALLATION_SERIALS_REQUIRED` while any installed PANEL / INVERTER is registered without its serial (`details.unidentified[]`: `assetId`, `assetType`, `quantity`); checked after the substitution and quantity checks. Also `409 INSTALLATION_ASSET_QUANTITY_EXCEEDED` when the registered units exceed the authorized quantity. |
| `POST /api/installation-projects/{projectId}/equipment-substitution/approve` | **(rule change)** `409 INSTALLATION_ASSET_QUANTITY_EXCEEDED` when the registered units exceed the authorized quantity. |
| `PUT /api/technicians/me/installation-projects/{projectId}/assets/{assetId}` (installation asset correction) | **(rule change)** `409 INSTALLATION_ASSET_QUANTITY_EXCEEDED` when the correction (units or type) would raise PANEL or INVERTER units above the authorized quantity; lowering an existing over-count is always accepted. |
| `GET /api/staff/equipment` | **(rule change)** Technician may now call it (was 403). |
| Customer acceptance of the installation | **(rule change)** Sets `warrantyStartsAt` / `warrantyEndsAt` of every catalog-warranted device (start = acceptance time). |
| `POST /api/manager/after-sales/requests/{requestId}/coverage` | **(rule change)** `MANUFACTURER_WARRANTY` is decidable for a device with a dated warranty (was always `AFTER_SALES_MANUFACTURER_WARRANTY_POLICY_PENDING`); refused with `AFTER_SALES_WARRANTY_SOURCE_UNVERIFIED` (no dated verified warranty) or `AFTER_SALES_INVALID_STATE` (ended before the report). |
| `POST /api/manager/after-sales/assets/{assetId}/warranty-activation` | `AFTER_SALES_WARRANTY_ACTIVATION_RECORDED` for devices already dated at acceptance; still used for legacy devices accepted before the policy. |
| `POST /api/manager/after-sales/requests/{requestId}/visits` | New optional `afterHoursAuthorized` (default `false`). |
| `PUT /api/admin/technicians/{technicianUserId}/working-schedule` (Manager, Admin) | A commitment already outside the current working hours (an authorized after-hours visit) no longer blocks the change. |
| `POST /api/technicians/me/after-sales/visits/{visitId}/work-report` | Replacements now copy the original warranty. New refusals `AFTER_SALES_PICKUP_ACKNOWLEDGEMENT_REQUIRED`, `AFTER_SALES_EQUIPMENT_OFF_SITE`. |
| Request cancel / stop / duplicate / completion | New refusal `AFTER_SALES_EQUIPMENT_OFF_SITE` while a device is away. |
| `PUT /api/manager/after-sales/assets/{assetId}` (correction) | Refused with `AFTER_SALES_EQUIPMENT_OFF_SITE` while the device is away. |
| `ServiceRequestView` | New `equipmentPickups` (array, empty when none). |
| `ServiceVisitView` | New `afterHoursReason`. |
| After-sales `AssetView` (warranty view `assets[]`) | New `offSiteStatus` (`"UNDER_REPAIR"` or null) and `offSiteLabel` (`"Đang bảo hành"` / `"Đang sửa chữa"` or null). |
| `POST /api/files/presigned-upload`, purpose `SERVICE_EVIDENCE` | Manager and Admin may upload (manufacturer / workshop evidence). |

---

## 4. Serial registration (technician)

Individual devices and lots — existing endpoint:

```json
POST /api/technicians/me/installation-projects/{projectId}/assets
{ "assets": [ { "assetType": "PANEL", "productId": "…", "manufacturer": "Jinko", "model": "Tiger Neo 550", "serialNumber": "JK000025" } ] }
```

Explicit list or continuous range — new endpoint:

```json
POST /api/technicians/me/installation-projects/{projectId}/assets/serial-batch
Idempotency-Key: 0b9f3c1e-6d4a-4f7e-9a51-2c7d8e1f0a33

{ "assetType": "PANEL", "productId": "…", "manufacturer": "Jinko", "model": "Tiger Neo 550",
  "range": { "prefix": "JK", "start": "000001", "end": "000100", "suffix": null }, "positionCode": "Roof A" }

{ "assetType": "PANEL", "productId": "…", "manufacturer": "Jinko", "model": "Tiger Neo 550",
  "serialNumbers": ["JK000025", "JK000031", "JK000047"] }
```

Input rules for the UI (let the technician choose individual, list or range for each box of equipment):

* exactly one of `serialNumbers` / `range`; ≤ 500 serials per request; register more in further requests;
* `start` / `end`: digits only, **same number of digits** (keep leading zeros), `end ≥ start`, ≤ 18 digits; `prefix` / `suffix` ≤ 40 of letters, digits, `- _ / .`;
* serials are trimmed and upper-cased; repeated serials in one request are refused; each serial ≤ 100 characters;
* show "100 serials: JK000001 … JK000100" before sending; use a range only for devices physically installed;
* show the remaining authorized quantity (contracted minus registered units, from the technician view's `equipment` comparison);
* a lot (`quantity > 1`, no serial) of panels or inverters is only a placeholder: before "Report completion", show the unidentified entries and let the
  technician replace each lot by its serials (delete the lot, register the list or range). `INSTALLATION_SERIALS_REQUIRED` `details.unidentified[]` lists them.

Response 200: the existing technician installation view; each device is one entry of `assets[]` (`quantity: 1`, `serialNumber`, catalog `warrantyMonths`).

| Error | HTTP | When |
|---|---|---|
| `INSTALLATION_SERIAL_BATCH_VALIDATION_FAILED` | 400 | list / range shape; `details` names the field (`range.end`, `serialNumbers[3]`, …) |
| `INSTALLATION_ASSET_QUANTITY_EXCEEDED` | 409 | `details`: `{ "type:PANEL": ["Authorized 100, already registered 98, requested 5."] }` |
| `INSTALLATION_DUPLICATE_SERIAL` | 409 | a serial already registered anywhere; nothing of the request is stored |
| `INSTALLATION_IDEMPOTENCY_KEY_REUSED` | 409 | same key, different request |

---

## 5. Equipment lookup and serial checks

### Staff (Technician, Sales, Manager, Admin; read-only)

```http
GET /api/staff/equipment?projectId=…&assetType=PANEL&page=1&pageSize=100
GET /api/staff/equipment?serial=000025
GET /api/staff/equipment?customerUserId=…   |  ?contractId=…  |  ?propertySiteId=…  |  ?requestId=…   (fault, warranty or maintenance request)
```

At least one of `serial` (≥ 3 characters, part of a serial, case-insensitive), `customerUserId`, `contractId`, `projectId`, `propertySiteId`, `requestId`
is required (never an unrestricted export). Always paged: `page` (default 1), `pageSize` (default 20, max 100). A 500-panel roof = 5 requests of 100.

```json
{ "items": [ {
    "assetId": "…", "productId": "…", "productName": "Jinko Tiger Neo 550W", "assetType": "PANEL", "manufacturer": "JINKO", "model": "Tiger Neo 550",
    "serialNumber": "JK000025", "quantity": 1, "positionCode": "Roof A",
    "projectId": "…", "contractId": "…", "contractNumber": "HD-2026-0001", "customerUserId": "…", "customerName": "Nguyễn Văn A", "propertySiteId": "…",
    "registeredAt": "2026-12-01T10:00:00+07:00", "handoverAt": "2026-12-05T16:00:00+07:00",
    "warrantyMonths": 144, "warrantySource": "CATALOG_PRODUCT", "warrantyStartsAt": "2026-12-05T16:00:00+07:00", "warrantyEndsAt": "2038-12-05T16:00:00+07:00",
    "status": "ACTIVE", "offSiteStatus": null, "replacesAssetId": null, "replacedByAssetId": null, "serviceRequestId": null } ],
  "page": 1, "pageSize": 100, "totalItems": 101, "totalPages": 2 }
```

`quantity > 1` with `serialNumber: null` is a count-based lot. `replacesAssetId` / `replacedByAssetId` give the lineage (original ↔ replacement). No batch /
lot reference is stored (see the limitations in the release report). Errors: `400 AFTER_SALES_VALIDATION_FAILED` (no criterion, short serial, unknown
`assetType`), `400 VALIDATION_FAILED` (paging). Customer → 403. Technician, Sales, Manager, Admin → allowed (read-only).

### Technician

* The visit view `GET /api/technicians/me/after-sales/visits/{visitId}` (inspection, repair, maintenance) already returns **every registered device** of
  the installation in `assets[]` (one request). Do not ask the customer for serials the system already has; let the technician select devices from it.
* The installation view `GET /api/technicians/me/installation-projects/{projectId}` lists the project's devices during installation.
* Serial check against the physical label (any own visit):

```json
POST /api/technicians/me/after-sales/visits/{visitId}/serial-checks
{ "serialNumber": "jk000025", "manufacturer": null }
→ { "result": "MATCH", "serialNumber": "JK000025", "asset": { "assetId": "…", "serialNumber": "JK000025", "status": "ACTIVE", "offSiteStatus": null, … } }
→ { "result": "OTHER_INSTALLATION", "serialNumber": "…", "asset": null }   // never processed here; recorded in the request history
→ { "result": "NOT_REGISTERED", "serialNumber": "…", "asset": null }       // identify it from a lot, or report it; recorded in the history
```

Routine maintenance does not require serial checks; removal, replacement and return always verify serials (§7).

### Customer

`GET /api/customers/me/after-sales/installations/{projectId}/warranty` → `assets[]` (serial, model, status including `REPLACED` history,
`replacesAssetId`, warranty dates, `offSiteStatus` / `offSiteLabel`), plus the installation views and pickup receipts. Another customer's project → 404.

---

## 6. Identify one device of a count-based lot (technician)

```json
POST /api/technicians/me/after-sales/visits/{visitId}/device-identifications
{ "lotAssetId": "…", "serialNumber": "JK000025", "devicePhotoFileId": "…", "serialLabelPhotoFileId": "…" }
→ 201 { "device": { "assetId": "…", "serialNumber": "JK000025", "quantity": 1, … }, "remainingLot": { "assetId": "…", "quantity": 99, … } }
```

Own **started** visit; the row must be an active count-based lot (no serial) of the request's installation; two different verified `SERVICE_EVIDENCE`
photos; the serial must not exist for that manufacturer. The device keeps the lot's product, warranty, position and installation date; per-panel coverage
follows the panel. The last unit is identified in place (`remainingLot: null`). Then pick the device up normally (a diagnosis made on the lot covers it).
Errors: `AFTER_SALES_LOT_IDENTIFICATION_INVALID` (409), `AFTER_SALES_DUPLICATE_SERIAL` (409), `AFTER_SALES_EVIDENCE_REQUIRED` (409),
`AFTER_SALES_VALIDATION_FAILED` (400), `AFTER_SALES_STALE_REVISION` (409, raced — reload), `SERVICE_VISIT_NOT_FOUND` (404).

---

## 7. Off-site warranty / repair

### Pickup receipt (technician, own started repair visit, authorized items only)

```json
POST /api/technicians/me/after-sales/visits/{visitId}/pickup-receipts
{ "destinationType": "MANUFACTURER", "destinationName": "Jinko Solar Vietnam service center", "expectedReturnAt": "2026-12-28T17:00:00+07:00",
  "notes": "Customer present", "technicianAcknowledged": true,
  "items": [ { "assetId": "…", "serviceItemId": "…", "physicalCondition": "Glass intact, frame scratched", "reportedFault": "Hot spot",
               "equipmentPhotoFileId": "…", "serialLabelPhotoFileId": "…" } ] }
```

Only the devices actually taken (1–50), each a registered serialised device of the installation; `destinationType`: `COMPANY_WORKSHOP` · `MANUFACTURER` ·
`SERVICE_CENTER`. The receipt (`PickupReceiptView`) carries the receipt number, request, customer, project, site address, technician, pickup time,
derived `purpose` (`WARRANTY` / `REPAIR`), destination, the device list with original serials, condition, fault, photo evidence ids, acknowledgments and
notes. It is `PENDING_ACKNOWLEDGEMENT` until the customer acknowledges (`POST …/pickup-receipts/{id}/acknowledge`); the technician cannot close the visit
before (`AFTER_SALES_PICKUP_ACKNOWLEDGEMENT_REQUIRED`) but may withdraw the receipt. Pickup never transfers ownership; acknowledged pickup facts never
change. Photos open through the existing evidence signed-URL endpoints.

### Item fields

```json
{ "pickupItemId": "…", "assetId": "…", "serviceItemId": "…", "manufacturer": "JINKO", "model": "Tiger Neo 550", "originalSerialNumber": "JK000025",
  "physicalCondition": "…", "reportedFault": "…", "equipmentPhotoEvidenceId": "…", "serialLabelEvidenceId": "…",
  "status": "UNDER_REPAIR", "label": "Đang bảo hành", "coverage": "INSTALLATION_WARRANTY",
  "repairOutcome": null, "receivedBackAt": null, "progressNote": null, "replacement": null,
  "returnedSerialNumber": null, "returnPhotoEvidenceId": null, "returnSerialLabelEvidenceId": null, "reinstalledAt": null, "replacementAssetId": null,
  "replacementRequiredAt": null, "outcomeEvidenceId": null, "originalDisposition": null, "replacementBlocker": null }
```

Item status: `UNDER_REPAIR` → `RETURNED` (original back) / `REPLACED` (approved replacement installed); `CANCELLED` with a withdrawn receipt. No transport
states. Labels: `Đang bảo hành` when the item's coverage is a warranty, else `Đang sửa chữa`. Do not confuse warranty validity (dates) with a device
currently being processed under warranty (label).

### Manager

Tracking: `PUT /api/manager/after-sales/pickup-receipts/{receiptId}/tracking` `{ "manufacturerReference", "expectedReturnAt", "expectedRevision" }`.

Repaired: `POST /api/manager/after-sales/pickup-items/{pickupItemId}/outcome` `{ "repairOutcome": "REPAIRED", "receivedBackAt": "…", "note": "…" }`.

**Repair failed — automatic replacement** (upload the manufacturer's / workshop's document as `SERVICE_EVIDENCE` with the Manager's account first):

```json
POST /api/manager/after-sales/pickup-items/{pickupItemId}/outcome
{ "repairOutcome": "NOT_REPAIRED", "note": "Cells dead", "evidenceFileId": "…", "originalDisposition": "Retained by the manufacturer under RMA-881" }
```

→ `replacementRequiredAt` is set and `replacementBlocker` is `AWAITING_REPLACEMENT_DEVICE` (warranty-covered item) or `FINANCIAL_ELIGIBILITY_UNRESOLVED`
(chargeable / disaster-support item: who pays for a replacement is not defined — the case stays internal, nothing is approved or charged). The customer
gets the notification `EQUIPMENT_REPLACEMENT_INITIATED` and **has nothing to choose or pay**. Repeating the same call changes nothing. The broken device is
not reinstalled (`AFTER_SALES_INVALID_STATE` on return). Evidence and disposition are required (`409 AFTER_SALES_EVIDENCE_REQUIRED`,
`400 AFTER_SALES_VALIDATION_FAILED`).

Approve the actual replacement device (warranty-covered items only):

```json
POST /api/manager/after-sales/pickup-items/{pickupItemId}/replacement
{ "manufacturer": "Jinko", "model": "Tiger Neo 550", "serialNumber": "JK900001", "specifications": "550 W mono", "reason": "Manufacturer RMA", "evidenceFileId": "…" }
```

Refused: missing evidence / reason, a serial already registered or approved elsewhere (`AFTER_SALES_DUPLICATE_SERIAL`), the original serial or a second
approval (`AFTER_SALES_INVALID_STATE`), a non-warranty item (`409 AFTER_SALES_REPLACEMENT_FUNDING_UNRESOLVED`).

### Return and reinstallation (technician, on the reinstallation repair visit)

```json
POST /api/technicians/me/after-sales/visits/{visitId}/pickup-items/{pickupItemId}/return
{ "returnedSerialNumber": "JK000025", "returnPhotoFileId": "…", "serialLabelPhotoFileId": "…", "note": "Tested OK" }
```

The serial must be the original (outcome `REPAIRED`) or exactly the approved replacement. Otherwise `409 AFTER_SALES_SERIAL_MISMATCH` with
`details { expectedSerialNumber, returnedSerialNumber }`: nothing changes and the attempt is recorded. Show "Serial không khớp", keep the device as away,
and never offer to edit the original serial. A replacement becomes a new asset (`PENDING_ACCEPTANCE`, `replacesAssetId` = original, same warranty
dates); the customer's final acceptance activates it and keeps the original as `REPLACED` history. Then report the item with the existing work report;
the customer accepts or disputes as today. Several devices return independently; the request reaches `PENDING_CUSTOMER_ACCEPTANCE` only when every item
is reported, and it cannot be completed, cancelled or stopped while a device is away (`AFTER_SALES_EQUIPMENT_OFF_SITE`).

---

## 8. Warranty display

* `warrantyStartsAt` = the customer's acceptance of the installation; `warrantyEndsAt` = start + catalog months. Null = unknown (no catalog duration,
  or accepted before the policy without reliable acceptance evidence): show "Chưa xác định", never compute dates in the app. Dates may appear on
  historical devices after the owner runs the historical backfill; the UI needs no change for it.
* A replacement shows the same `warrantyEndsAt` as the device it replaced.

## 9. After-hours visits

```json
POST /api/manager/after-sales/requests/{requestId}/visits
{ "technicianUserId": "…", "startsAt": "2026-12-18T22:00:00+07:00", "endsAt": "2026-12-19T01:00:00+07:00",
  "reason": "Clinic without power", "expectedRevision": 3, "afterHoursAuthorized": true }
```

Without the flag a night interval is refused as before (`409 AFTER_SALES_TECHNICIAN_UNAVAILABLE`, `details.reason = OUTSIDE_WORKING_HOURS`). With it:
`reason` is required (`400 AFTER_SALES_REASON_REQUIRED`); the interval follows the existing scheduling rule (`400 AFTER_SALES_VALIDATION_FAILED`, e.g.
"An assignment may span at most 14 local days." for the duration, "…within 365 days" for a start beyond the planning horizon); leave, other commitments plus buffer, zone and account checks still apply (`details.reason`
`TECHNICIAN_ON_LEAVE`, `TECHNICIAN_SCHEDULE_CONFLICT`, …). Crossing midnight is fine. `visits[].afterHoursReason` shows the authorization; the technician
still accepts or declines. Inside working hours the flag changes nothing.

## 10. Working schedules

Only Manager / Admin edit working schedules (`PUT /api/admin/technicians/{id}/working-schedule`); Technician and Sales → 403 (no self-service exists).
A change is refused with `409 TECHNICIAN_HAS_CONFLICTING_APPOINTMENTS` only for active commitments it would push out of working hours; completed and
cancelled visits never block it, and an authorized after-hours visit (already outside working hours) is not invalidated.

---

## 11. Role permissions

| Role | Read | Write |
|---|---|---|
| Customer | own equipment, serials, warranty, receipts, replacement history | acknowledge own pickup; accept / dispute (existing) |
| Technician | assigned installations and visits (full equipment list), serial checks, staff equipment lookup | register serials on assigned in-progress installations; identify, pick up and verify returns on own started visits |
| Sales | staff equipment lookup | nothing on equipment (quotations / payments unchanged) |
| Manager / Admin | staff equipment lookup, receipts (staff view) | outcome, replacement approval, tracking, corrections, after-hours authorization, working schedules |

## 12. New error codes

| Code | HTTP | Meaning |
|---|---|---|
| `INSTALLATION_SERIAL_BATCH_VALIDATION_FAILED` | 400 | bulk input invalid |
| `INSTALLATION_ASSET_QUANTITY_EXCEEDED` | 409 | beyond the authorized quantity (registration, correction, approval, completion) |
| `INSTALLATION_SERIALS_REQUIRED` | 409 | completion with a panel / inverter still registered without its serial |
| `EQUIPMENT_PICKUP_RECEIPT_NOT_FOUND` / `EQUIPMENT_PICKUP_ITEM_NOT_FOUND` | 404 | unknown or not yours |
| `AFTER_SALES_EQUIPMENT_ALREADY_OFF_SITE` | 409 | the device is already in an active pickup |
| `AFTER_SALES_EQUIPMENT_OFF_SITE` | 409 | step blocked while a device is away |
| `AFTER_SALES_ASSET_NOT_SERIALISED` | 409 | a lot without serial cannot be picked up (identify the device first) |
| `AFTER_SALES_SERIAL_MISMATCH` | 409 | returned serial is neither the original nor the approved replacement |
| `AFTER_SALES_PICKUP_ACKNOWLEDGEMENT_REQUIRED` | 409 | the visit's receipt is not acknowledged |
| `AFTER_SALES_REPLACEMENT_FUNDING_UNRESOLVED` | 409 | replacement of a non-warranty item: funding undefined |
| `AFTER_SALES_LOT_IDENTIFICATION_INVALID` | 409 | not an active count-based lot of this installation |

## 13. Migration and deployment prerequisites

* One additive migration `20261208152909_AssetSerialAndOffSiteRepair`: creates `equipment_pickup_receipt` and `equipment_pickup_item` only (15 foreign
  keys, 12 checks, 19 indexes; see `guides/database-architecture-audit/21_ASSET_SERIAL_OFFSITE_SCHEMA.md`). No existing table, column or row changes; Down
  drops the two tables. Physical FKs: 304 on a freshly migrated database, 308 in the production-derived manifest (293 + 15); `user_account` FKs 87 → 88. The 4-FK
  difference is the RAG service's own `knowledge_chunk*` foreign keys (created by `src/SmartSolar.RagService/sql`, not by EF), verified in the production
  catalog — expected, no FE or deployment impact.
* Backward compatible with the currently deployed build (it never reads the new tables).
* Behaviour changes visible after deployment (compatibility impacts for the FE):
  * completion needs a serial for every panel / inverter — an installation in progress with lots must register serials before completion;
  * the quantity limit now also applies to corrections;
  * Technicians may open the staff equipment search (hide nothing new for other roles);
  * warranty start at acceptance (new acceptances); historical devices stay null until the optional backfill
    (`guides/database-architecture-audit/22a` read-only preflight, `22b` backfill; owner approval and backup required, never run by the deployment);
  * manufacturer-warranty coverage, automatic replacement on `NOT_REPAIRED`.
* No new endpoint, request field or response field in this release-gate round; only the outcomes listed above.
* Apply only with the owner's approval and a fresh backup; deploy the API after the migration; regenerate only the affected FE contract types.
