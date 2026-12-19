# On-site damaged device and replacement purchase: handoff

Backend only. This document covers behavior as implemented on 2026-12-18: migration `20261218075528_OnSiteReplacementPurchaseOrigin`, plus the disaster-protection replacement exclusion (no migration). The [survey shortcut](#survey-shortcut-2026-12-19) of 2026-12-19 needs no migration either. Web and Mobile were not changed; what they need is listed in [Web and Mobile requirements](#web-and-mobile-requirements).

## What it does

During their own **started** after-sales visit, a technician can:

1. Record a damaged device of the visit's installation, identified by the serial read on it.
2. If replacement is necessary and no warranty or partial warranty applies, open a **paid replacement purchase** once the customer agrees. Disaster protection never subsidizes new equipment, so a disaster-damaged device that must be replaced is also bought here, at full price.

A paid replacement is sold **only** through this purchase. The after-sales quotation refuses it (see [Disaster protection replacement exclusion](#disaster-protection-replacement-exclusion)).

The visit can be an inspection (only once its diagnosis is reported and the technician stays on site), a repair, a rework or a one-time maintenance.

The purchase is a normal Flow 2 survey request (`source = REPLACEMENT_PURCHASE`) that leads to a **new, independent contract**:

- No pickup receipt is created.
- No new fault request is created.
- The customer does not book a survey.

The original device and its contract are not changed until the new installation is accepted.

## Technician flow

| Step | Existing or new | Endpoint |
|---|---|---|
| Diagnose the device: fault code, observed condition, cause, `repairMethod` | existing | inspection report, supplementary item, or `PUT /api/technicians/me/after-sales/visits/{visitId}/items/{itemId}/diagnosis` |
| See damaged and diagnosed devices with their next action | **new** | `GET /api/technicians/me/after-sales/visits/{visitId}/damaged-devices` |
| Record the damage | **new** | `POST /api/technicians/me/after-sales/visits/{visitId}/damaged-devices` |
| Customer agrees: open the purchase | **new** | `POST …/visits/{visitId}/damaged-devices/{assetId}/replacement-purchase` |
| Customer declines | **new** | `POST …/visits/{visitId}/damaged-devices/{assetId}/replacement-purchase/decline` |
| Confirm compatibility instead of a full survey | **new (2026-12-19)** | `GET …/appointments/{appointmentId}/onsite-survey/replacement-basis`, then `POST …/onsite-survey/replacement-compatibility` (see [Survey shortcut](#survey-shortcut-2026-12-19)) |
| Continue the purchase | existing Flow 2 | cart, on-site decision AGREED, contract finalization, customer signature, Manager countersignature, 30% deposit, schedule, installation, acceptance, 70% balance |

All new endpoints:

- require the role `TECHNICIAN`;
- accept only the technician's own visit with an ACCEPTED assignment that is IN_PROGRESS;
- return 404 `SERVICE_VISIT_NOT_FOUND` for another technician.

### Request bodies

```jsonc
// POST …/damaged-devices
{ "serialNumber": "PAN-…-001", "itemId": "<service item of this device>",
  "physicalCondition": "Front glass shattered", "reason": "Hit by a falling branch",
  "evidenceIds": ["<evidence id of THIS visit>"] }          // 1–10 photos

// POST …/replacement-purchase
{ "itemId": "<same item>", "customerAgreed": true, "note": "optional" }

// POST …/replacement-purchase/decline
{ "itemId": "<same item>", "reason": "Too expensive this month" }   // reason required
```

### Responses

`DamagedDeviceView` contains:

- `assetId`, `assetType`, `manufacturer`, `model`, `serialNumber`
- `status`: the lifecycle status ACTIVE, PENDING_ACCEPTANCE or REPLACED
- `nonOperationalSince` and `nonOperationalReason`: the technical condition
- `itemId`, `faultCode`, `diagnosisState`, `repairMethod`, `coverage`, `itemStatus`, `replacementEligibilityResult`
- `nextAction`, `purchaseBlockerCode`, `purchaseBlocker`
- `replacementPurchase`: the device's latest purchase, or null

`nextAction` takes one of these values:

| Value | Meaning |
|---|---|
| `RECORD_DAMAGE` | Record the damage first. |
| `COMPLETE_DIAGNOSIS` | Classify the fault with a registered code. |
| `SUPPLY_ENTITLEMENT_FACTS` | Coverage is still PENDING. |
| `REPAIR` | The method is not REPLACEMENT: use the existing repair flow. |
| `FREE_REPLACEMENT` | A warranty or warranty extension covers it: use the existing warranty replacement. |
| `DISASTER_SUPPORTED_WORK` | **Deprecated, never returned.** Kept so older clients still parse it. |
| `AFTER_SALES_QUOTATION` | The item is already quoted, authorized or done in the after-sales request. |
| `OFFER_REPLACEMENT_PURCHASE` | The purchase is allowed. |
| `CONTINUE_PURCHASE` | A purchase is already open. |
| `REPLACED` | The device has been replaced. |
| `NONE` | Nothing to do. |

`OnSiteReplacementPurchaseView` contains:

- `surveyRequestId`, `appointmentId`, `created`
- `originServiceRequestId`, `originServiceItemId`, `originalAssetId`, `originalSerialNumber`, `originalContractId`
- `propertySiteId`, `requestStatus`

### Rules enforced by the backend

**Recording damage** requires:

- the serial belongs to a device of this installation (case-insensitive) and the device is ACTIVE;
- `itemId` is an item of this request on that device, with `diagnosisState` CLASSIFIED or UNRESOLVED;
- the device is not in an off-site repair (UNDER_REPAIR);
- the evidence belongs to this visit.

Effects:

- Sets `nonOperationalSince` (it keeps the first value) and `nonOperationalReason`.
- The device stays ACTIVE and keeps its warranty, repair path and history.
- A damaged device is already excluded from per-panel package eligibility.
- Records the history events `ASSET_DAMAGE_RECORDED` or `ASSET_DAMAGE_UPDATED` on the asset and `DAMAGED_DEVICE_RECORDED` on the request.

**Opening a purchase** requires, in this order:

1. The device is ACTIVE, serialised with quantity 1, not off site, and has no replacement waiting for acceptance.
2. The damage has been recorded.
3. The item is CLASSIFIED with `repairMethod = REPLACEMENT`.
4. Coverage is decided: not PENDING.
5. Coverage is not a warranty, not WARRANTY_EXTENSION, and has no partial-warranty remedies, unless the partial warranty leaves the device itself payable (see below).
6. The item is not QUOTED, AUTHORIZED or DONE.
7. The authoritative free-replacement re-check is not entitled.

A pending disaster claim no longer blocks the purchase, because the claim can never subsidize a replacement.

In practice the purchase is for a **CHARGEABLE** item. Two other cases are also allowed:

- a REPLACEMENT item decided DISASTER_PROTECTION before this version, bought at full price;
- a **partial warranty that leaves the device payable**: `chargeableRemedies` contains `REPLACEMENT`, meaning the covering policy pays the labour of the replacement but not the device. The customer pays for a new device, so it is a commercial sale. When the purchase opens, the history event `WARRANTY_LABOR_NOT_APPLIED` is recorded on the request. The new contract's quotation prices the installation, and Sales or a Manager can honour the covered labour there.

A partial warranty that replaces the device free and leaves only the labour payable (`chargeableRemedies = LABOR`) is a warranty replacement. It stays on the after-sales quotation, for labour only, and is never sold.

Effects:

- Creates the survey request with `status = Scheduled`, `origin_service_request_id`, `origin_asset_id` and `origin_service_item_id`. `origin_pickup_item_id` is null.
- Creates the technician's ACCEPTED, SELF_ACCEPTED pre-survey appointment of 60 minutes. It starts now, or at the technician's next free hour when they already have an appointment then; consecutive devices get consecutive hours. A purchase whose survey is completed early (for example by the compatibility confirmation) frees the rest of its hour, so the next device's appointment can start right away. The full on-site survey may start up to 120 minutes early, which is the existing policy.
- Sets the item to DECLINED, with a `workResult` that names the purchase, so it is never repaired or sold twice.
- Sends the customer the notification `REPLACEMENT_PURCHASE_OPENED`.
- Records the history event `REPLACEMENT_PURCHASE_STARTED` on the request and the asset.
- Idempotent: if the device already has an open purchase from either origin, it is returned with `created = false`.

**Declining** records the audit event `REPLACEMENT_PURCHASE_DECLINED` on the asset and the request. The device stays damaged.

A paid replacement item (REPLACEMENT method, CHARGEABLE or DISASTER_PROTECTION coverage, no partial-warranty remedies, still OPEN) is then closed **DECLINED**, with a `workResult` naming the reason: not repaired, nothing charged. Because such an item can no longer be quoted, leaving it OPEN would block the request forever.

- If the request's visit is still running (IN_PROGRESS or SCHEDULED), its status is unchanged.
- Otherwise the request takes its next status. If nothing is left, it becomes `CANCELLED` (reason: the customer's decline), or `NOT_COMPLETED` / `REPLACEMENT_PURCHASE` when another of its devices was bought.

**Request completion**:

- If the request is IN_PROGRESS or SCHEDULED, its status is unchanged until the technician's work report. Declined items do not block completion, and the device is not reported as repaired.
- If every item of the request ended this way (for example, an inspection waiting on site whose only item is bought), the request becomes `NOT_COMPLETED` with the new outcome `REPLACEMENT_PURCHASE`, its tasks are closed, and the on-site wait ends. A purchase never makes a request CANCELLED or COMPLETED; only a request whose every item was declined, with no purchase, is CANCELLED.
- A request whose only remaining open item is a paid replacement is `READY_FOR_WORK`, never `AWAITING_QUOTATION`: the technician offers the purchase during the visit.

**Repair**: when a work report repairs an item of a damaged device without replacing it (method other than REPLACEMENT), the condition is cleared and `ASSET_OPERATIONAL_AGAIN` is recorded.

## Survey shortcut (2026-12-19)

Once the customer agrees to buy, the technician does **not** repeat the on-site survey. The purchase reuses the existing installation's verified survey and the technician confirms, on site, that the replacement device fits. This applies only to `REPLACEMENT_PURCHASE` survey requests, from either origin:

- **On site**: `POST /api/technicians/me/after-sales/visits/{visitId}/damaged-devices/{assetId}/replacement-purchase` (body above).
- **Off site** (equipment returned unrepaired, during the reinstallation visit): `POST /api/technicians/me/after-sales/visits/{visitId}/pickup-items/{pickupItemId}/replacement-purchase` (no body).

Both return the purchase's `surveyRequestId` and `appointmentId`; everything below uses that `appointmentId`. Normal new-installation surveys are unchanged: both new endpoints answer 409 `ONSITE_SURVEY_NOT_REPLACEMENT_PURCHASE` for any other appointment.

### Navigation (Technician app)

1. **Damaged device → Open purchase** (on site), or **Pickup item → Replacement purchase** (off site). Keep `appointmentId` and `surveyRequestId`.
2. **Compatibility screen**: call `GET …/onsite-survey/replacement-basis`.
   - `canConfirm = true`: show the original survey (read-only) and the confirmation form (step 3).
   - `canConfirm = false` with `reassessmentReasons`: show the reasons and open the **normal on-site survey** screen on the same appointment.
   - `confirmed = true`: the survey is already done; go to step 4.
3. **Upload one photo** of the replacement position (`purpose = ONSITE_SURVEY_EVIDENCE`, existing upload flow), then `POST …/onsite-survey/replacement-compatibility`.
   - 200: go to step 4.
   - 409 `ONSITE_SURVEY_REASSESSMENT_REQUIRED`: show `details.reasons` and open the normal on-site survey screen (start, save, attachments, complete) on the same appointment. Nothing was written.
4. **Quotation cart** for `surveyRequestId` (existing screens): add only the new device, its installation labour and related charges, issue, record the customer's decision AGREED. The response carries the new `contractId`.
5. **Contract** (existing screens): finalize, customer signature, Manager countersignature, 30% deposit, installation schedule, installation start, customer acceptance, 70% balance.

Customer, Sales and Manager screens need no new navigation.

### `GET /api/technicians/me/appointments/{appointmentId}/onsite-survey/replacement-basis`

Role `TECHNICIAN`, the appointment's technician. Response `data` (`ReplacementSurveyBasisView`):

```jsonc
{
  "surveyRequestId": "<purchase request>", "appointmentId": "<purchase appointment>",
  "originalAssetId": "<damaged device>", "originalSerialNumber": "PAN-…-001",
  "canConfirm": true,                       // false when reassessmentReasons is not empty, or the purchase survey is already completed
  "reassessmentReasons": [],                // ORIGINAL_SURVEY_NOT_FOUND | ORIGINAL_SURVEY_INCOMPLETE | ORIGINAL_SURVEY_NOT_FEASIBLE
  "originalSurveyRequestId": "<survey request of the existing installation>",
  "originalReportId": "<its report>", "originalVersion": 2, "originalCompletedAt": "2026-…",
  "originalData": { /* OnSiteSurveyData of the original report; billOfMaterials is always null */ },
  "originalObstacles": [ { "kind": "TREE_SHADE", "description": "…", "heightM": 4.0, "areaM2": null } ],
  "purchaseSurveyStatus": null,             // null | IN_PROGRESS | COMPLETED: the purchase's own survey
  "confirmed": false                        // true once completed by the compatibility confirmation
}
```

The original survey is reusable only if it is COMPLETED, FEASIBLE, has all three criteria (fire safety, structural, electrical) SUITABLE and passes the completion validation. A legacy survey without fire safety, a FEASIBLE_WITH_CONDITIONS / SUITABLE_WITH_CONDITIONS survey, or an unfinished one is never reused or filled in.

### `POST /api/technicians/me/appointments/{appointmentId}/onsite-survey/replacement-compatibility`

Role `TECHNICIAN`, the appointment's technician; the appointment must be confirmed (it is, from the moment the purchase opens). Body:

```jsonc
{
  "changesRequired": [],                    // REQUIRED. [] = no change. Any of STRUCTURAL, ELECTRICAL, CONFIGURATION → 409 REASSESSMENT_REQUIRED
  "fireSafetySuitability": "SUITABLE",      // REQUIRED, re-assessed now: SUITABLE | NOT_SUITABLE
  "structuralSuitability": "SUITABLE",      // REQUIRED, same values
  "electricalSuitability": "SUITABLE",      // REQUIRED, same values
  "feasibilityReasons": null,               // required when any criterion is NOT_SUITABLE
  "evidenceFileId": "<verified ONSITE_SURVEY_EVIDENCE file>", // required unless the purchase survey already has an attachment
  "evidenceCategory": "SITE",               // optional, default SITE (same categories as survey attachments)
  "notes": "Same mounting rail and string connection", // optional, ≤ 1000 characters, appended to the provenance note
  "revision": null                          // only when a purchase-survey draft already exists: its revision
}
```

Response `data`: the purchase's `OnSiteSurveyView` (same shape as `GET …/onsite-survey`), with `status = COMPLETED`, `version = 1`, `revision`, `data`, `obstacles`, `attachments`.

What the backend writes, in one transaction:

| Record | Before | After |
|---|---|---|
| Purchase survey report (`onsite_survey_report` of the purchase request and appointment) | none, or an IN_PROGRESS draft | COMPLETED, version 1, `startedAt` (kept if a draft existed) and `completedAt` = now, technician = caller |
| Its measurements | — | **carried over** from the original report: roof type, material, length, width, usable area, tilt, azimuth, condition, cabinet and connection notes, structural notes, safety requirements, inverter location, layout notes, measured coordinates, obstacles |
| Its criteria and result | — | the three criteria from the body; `installationFeasibility` derived: FEASIBLE, or NOT_FEASIBLE with `feasibilityReasons` |
| Its bill of materials | — | **null**: the original cart and equipment are never copied |
| Its notes | — | provenance, in Vietnamese: "Khảo sát kế thừa … biên bản khảo sát kỹ thuật lần {version} của công trình hiện hữu (hoàn tất ngày …), không đo lại. …", then the technician's notes |
| Attachment | — | the new photo |
| Purchase appointment | ACCEPTED | COMPLETED |
| Purchase survey request | Scheduled | Completed |
| History (`after_sales_event`) | — | `REPLACEMENT_COMPATIBILITY_CONFIRMED` on the report (`SURVEY_REPORT`), the original device (`ASSET`) and, on site, the originating request (`REQUEST`), naming the original report and version |
| Customer notification | — | `SURVEY_NOT_FEASIBLE` only when the result is NOT_FEASIBLE (as after a full survey) |

The original installation's survey, contract, warranty and packages are not changed. Repeating the call after a confirmation returns the same report (200).

When a change is reported or the original cannot be reused, the response is 409 `ONSITE_SURVEY_REASSESSMENT_REQUIRED` and **nothing** is written; the appointment stays ACCEPTED:

```jsonc
{ "isSuccess": false, "traceId": "…", "error": { "code": "ONSITE_SURVEY_REASSESSMENT_REQUIRED", "message": "…",
  "details": { "reasons": ["STRUCTURAL_CHANGE_REQUIRED", "CONFIGURATION_CHANGE_REQUIRED"],
               "originalSurveyRequestId": "…", "originalReportId": "…", "missing": [] } } }
```

`reasons` values: `STRUCTURAL_CHANGE_REQUIRED`, `ELECTRICAL_CHANGE_REQUIRED`, `CONFIGURATION_CHANGE_REQUIRED`, `ORIGINAL_SURVEY_NOT_FOUND`, `ORIGINAL_SURVEY_INCOMPLETE` (`missing` lists the absent assessments), `ORIGINAL_SURVEY_NOT_FEASIBLE`.

The reassessment is the **unchanged** on-site survey on the same appointment: `POST …/onsite-survey/start`, `PUT …/onsite-survey`, `POST …/onsite-survey/attachments`, `POST …/onsite-survey/complete`. A purchase survey completed that way is a normal on-site measurement and can never be relabelled by a later confirmation (409 `ONSITE_SURVEY_ALREADY_COMPLETED`).

### Errors of the two endpoints

| Code | Status | Meaning |
|---|---|---|
| `VALIDATION_FAILED` | 400 | `changesRequired` missing or with an unknown value, a criterion missing or not SUITABLE / NOT_SUITABLE, `feasibilityReasons` missing for NOT_SUITABLE, notes over 1000 characters, invalid category. |
| `ONSITE_APPOINTMENT_NOT_FOUND` | 404 | Not this technician's appointment. |
| `ONSITE_SURVEY_NOT_REPLACEMENT_PURCHASE` | 409 | The appointment is not a replacement purchase: use the normal survey. |
| `ONSITE_SURVEY_REASSESSMENT_REQUIRED` | 409 | Full survey needed; see `details.reasons`. Nothing written. |
| `ONSITE_SURVEY_EVIDENCE_REQUIRED` | 409 | No photo sent and none attached. |
| `ONSITE_SURVEY_ALREADY_COMPLETED` | 409 | The purchase survey was completed by the full survey. |
| `ONSITE_SURVEY_STALE_REVISION` | 409 | A draft exists and `revision` is missing or stale. |
| file errors (`FILE_…`) | 400/404/409 | The photo is not a verified ONSITE_SURVEY_EVIDENCE upload of this technician. |

### Quotation, contract and installation

- **Cart** (unchanged endpoints, `TECHNICIAN`):
  - `POST /api/technician/survey-requests/{surveyRequestId}/quotation` — body `{ "notes": "Replacement panel" }` (optional). The cart starts **empty**: nothing of the original installation's equipment, cart or price is copied.
  - `POST /api/technician/quotations/{quotationId}/lines` — `{ "revision": 1, "productId": "<new device or labour product>", "quantity": 1 }`.
  - `POST /api/technician/quotations/{quotationId}/issue` — `{ "revision": 3 }`.
  - `POST /api/technician/quotations/{quotationId}/on-site-decision` — `{ "decision": "AGREED", "revision": 4, "note": "…" }`; the response has the new `contractId`.
  - A NOT_FEASIBLE purchase survey blocks the cart (409 `QUOTATION_SURVEY_NOT_FEASIBLE`), as for any survey.
- **No service packages on a replacement purchase**: `PUT /api/technician/quotations/{quotationId}/service-packages/{kind}` returns 409 `QUOTATION_SERVICE_PACKAGE_INCOMPATIBLE`. The quotation carries only the new device, its installation and related charges, and the original contract's warranty or disaster package is never transferred.
- **Contract**: a new, independent 30/70 contract on the purchase's survey request, through the existing finalize, customer signature, Manager countersignature, deposit, schedule, installation start (`POST /api/technicians/me/installation-projects/{projectId}/start`) and acceptance (`POST /api/customers/me/installation-projects/{projectId}/acceptance`). The survey facts in the contract carry `technicalSurvey.source = "CONFIRMED_ORIGINAL_SURVEY"` (otherwise `ON_SITE_MEASUREMENT`), and the contract PDF adds one row, "Cơ sở số liệu khảo sát", stating that the existing installation's survey was reused and confirmed on site. Contracts with an on-site measurement, and all historical PDFs, are unchanged. The pricing presentation of 2026-12-19 (single **TỔNG GIÁ TRỊ HỢP ĐỒNG**) applies.
- **Original device**: stays damaged (ACTIVE with `nonOperationalSince`) until the new installation is accepted, then becomes REPLACED ([Finalization](#finalization)). Duplicate-purchase prevention, warranty entitlement and the disaster replacement exclusion are unchanged.

## Finalization

When the customer **accepts the new installation** whose project comes from the purchase's survey request, in the same transaction:

- The original device becomes `REPLACED`, but only if it is still ACTIVE.
- The history event `REPLACED_BY_PURCHASE` is recorded on the asset, naming the new contract, project, survey request and the new serials of the same type.

The original keeps its serial, warranty, damaged condition and records on the original contract. **Nothing is transferred** to the new device: the new device has its own contract and warranty, and `replaces_asset_id` is null.

A purchase that is withdrawn, closed or unpaid never restores the original's working condition. After a withdrawal or closure, a new purchase can be opened.

This finalization also applies to purchases opened from the off-site pickup flow.

## Error codes

All are 409 unless stated otherwise.

| Code | Status | Meaning |
|---|---|---|
| `AFTER_SALES_VALIDATION_FAILED` | 400 | Missing or invalid fields, or `customerAgreed` is not true. |
| `AFTER_SALES_REASON_REQUIRED` | 400 | A decline was sent without a reason. |
| `SERVICE_VISIT_NOT_FOUND` | 404 | The visit is not this technician's. |
| `AFTER_SALES_ASSET_NOT_FOUND` | 404 | The serial or asset is not a device of this installation. |
| `SERVICE_ITEM_NOT_FOUND` | 404 | The item is not of this request or not on this device. |
| `SERVICE_EVIDENCE_NOT_FOUND` | 404 | The evidence is not from this visit. |
| `AFTER_SALES_INVALID_STATE` | 409 | The visit is not started, the device is not active, or a replacement is pending. |
| `AFTER_SALES_DAMAGE_NOT_RECORDED` | 409 | Record the damage first. |
| `AFTER_SALES_DIAGNOSIS_UNRESOLVED` | 409 | The diagnosis is not classified. |
| `AFTER_SALES_REPAIR_POSSIBLE` | 409 | The repair method is not REPLACEMENT. |
| `AFTER_SALES_ENTITLEMENT_UNRESOLVED` | 409 | Coverage is PENDING, free replacement requires review, or a disaster claim is pending. |
| `AFTER_SALES_FREE_REPLACEMENT_APPLICABLE` | 409 | A warranty, extension or partial warranty applies. |
| `AFTER_SALES_DISASTER_PROTECTION_APPLICABLE` | 409 | **Deprecated, never returned.** Disaster protection no longer blocks a purchase. |
| `AFTER_SALES_DISASTER_REPLACEMENT_EXCLUDED` | 409 | **New.** DISASTER_PROTECTION was decided for a REPLACEMENT item. Disaster protection supports repair costs only. |
| `AFTER_SALES_REPLACEMENT_REQUIRES_PURCHASE` | 409 | **New.** An after-sales quotation priced a paid replacement item, or a whole device (SOLAR_PANEL, INVERTER, BATTERY, METER) as a part, on any item. Use the replacement purchase. |
| `AFTER_SALES_PARTS_REQUIRE_CATALOG_PRICING` | 409 | **New.** A Sales (free-amount) quotation priced parts. Parts are priced from the catalog by the technician. |
| `AFTER_SALES_VALIDATION_FAILED` (field `customComponents`) | 400 | A custom component of kind PARTS. Custom components are LABOR or TRANSPORT. |
| `AFTER_SALES_REPAIR_METHOD_NOT_APPROVED` | 409 | A work report swapped a device without an approved replacement item, or a historical paid or warranty legacy item, for it. |
| `AFTER_SALES_REPLACEMENT_PURCHASE_EXISTS` | 409 | The item is already sold in the after-sales request. |
| `AFTER_SALES_EQUIPMENT_OFF_SITE` | 409 | The device is under an off-site repair. |
| `AFTER_SALES_ASSET_NOT_SERIALISED` | 409 | The unit must first be identified from its lot. |

## Disaster protection replacement exclusion

Gói bảo vệ thiên tai hỗ trợ chi phí sửa chữa thiết bị bị hư hỏng do thiên tai trong phạm vi quyền lợi đã đăng ký. Gói không hỗ trợ chi phí mua thiết bị mới để thay thế.

The repair benefit is unchanged: the same percentage, per-incident and term limits, reserved at issue, consumed at acceptance and released on close. Manufacturer and other warranty free replacements are unchanged.

### Entitlement

- **Automatic coverage**: for a REPLACEMENT item, an approved or pending disaster claim plays no part. The item is decided on its warranties, and otherwise becomes CHARGEABLE, with the exclusion stated in the coverage reason.
- **Structured coverage check**: DISASTER_PROTECTION is refused for a REPLACEMENT item (`AFTER_SALES_DISASTER_REPLACEMENT_EXCLUDED`). CHARGEABLE is allowed for a REPLACEMENT item even while an approved claim applies.
- **Manager legacy decision**: DISASTER_PROTECTION with `repairMethod = REPLACEMENT` is refused with the same code.
- **Notifications and eligibility text** state that the support never applies to new replacement equipment.

### Quotation and pricing

Both the technician-priced and the Sales after-sales quotations share one issue path, which enforces the following. No reviewer check is needed.

- **Paid replacement items** are refused (`AFTER_SALES_REPLACEMENT_REQUIRES_PURCHASE`). A paid replacement item is an OPEN item with the REPLACEMENT method and coverage CHARGEABLE, DISASTER_PROTECTION, or a partial warranty with `REPLACEMENT` payable. Such an item no longer has to be priced; the other repairs of the request are quoted normally.
- **Whole devices**: a whole-device catalog component (SOLAR_PANEL, INVERTER, BATTERY, METER as PARTS) is refused with the same code on **every** item, diagnosed or legacy, whatever its status.
- **Custom components** are LABOR or TRANSPORT only. A custom PARTS component is refused (400 `AFTER_SALES_VALIDATION_FAILED`, field `customComponents`). Every physical part is a catalog product, classified by its product type code, never by its name.
- **Sales free amounts** cannot be classified, so a Sales quotation prices labour and transport only. `partsAmount > 0` is refused (409 `AFTER_SALES_PARTS_REQUIRE_CATALOG_PRICING`). This applies to diagnosed items, legacy items and maintenance without inspection. Parts are priced by the technician of the request from the catalog.
- **Disaster support** is computed on repair costs only. Whole-device components and the whole line of a historical replacement-sale item are subtracted before the percentage and limits apply.
- **Historical versions**: when a new version supersedes an open quotation issued before this release, it may keep only what that version already carried:
  - the same whole-device product for the same item, at no more units;
  - a Sales parts amount no higher than before (only when the open version was issued by Sales);
  - disaster support on equipment, capped at the equipment amount the superseded version carried, and only if it had disaster support.

  A version issued after this release cannot add any of these, so these cases only ever extend a pre-release sale.
- **Never recomputed**: accepted and paid quotations, signed contracts and purchased terms. Accepting, paying and cash confirmation never re-run these checks, so an open historical version can still be accepted and paid as issued.

### Device swaps in the work report

A device replacement in a work report needs a linked item of the request on that device, on **every** request:

- a diagnosed item with the approved REPLACEMENT method, AUTHORIZED or DONE (unchanged); or
- a **legacy** (undiagnosed) item, AUTHORIZED or DONE, that is either covered by a free warranty (the previous warranty replacement) or paid in a quotation whose line for it sold the device (a whole-device component, or Sales parts amounts). New versions can no longer price either, so only historical sales qualify.

Otherwise the report is refused (409 `AFTER_SALES_REPAIR_METHOD_NOT_APPROVED`). This covers requests with legacy items only and maintenance without inspection, which previously skipped the check.

### Package descriptions and contracts

- An Admin saving a DISASTER_PROTECTION package gets the disclosure appended once. A description that already states the exclusion is kept as written. The free text is shortened if needed to keep the 2000-character limit; the disclosure is never cut.
- Package views (catalog list and detail) show the disclosure for rows saved before this version. The stored text is not rewritten.
- A new quotation's package snapshot carries the disclosure. Snapshots already issued are not rewritten.
- Newly generated contract terms (clause 3.4) and payment-plan package clauses (clause 8) append the disclosure when a disaster package is bundled. Signed contracts keep their frozen terms.
- No package description is seeded in code: existing catalog rows are admin data, and they already say "Hỗ trợ 50% chi phí sửa chữa đủ điều kiện", so no stored benefit is reduced.

## Contract presentation (2026-12-19)

The contract now shows a single total. This is a presentation change only: no amount, field or calculation changed.

- **Price summary**: the separate "Giá trị cung cấp và lắp đặt" row is gone. The summary shows the subtotal (Tạm tính), discount, tax, the bundled packages (Gói dịch vụ kèm theo, only when bundled) and one authoritative **TỔNG GIÁ TRỊ HỢP ĐỒNG** that includes the packages. Equipment lines keep their quantity, unit price and amount.
- **Clauses** (template `CONTRACT-TEMPLATE-VI-2026-12-19`):
  - 3.2 states the total once: "Tổng giá trị hợp đồng là … VNĐ, đã bao gồm chiết khấu và thuế (nếu có)", plus "và các gói dịch vụ kèm theo tại khoản 3.3" when a package is bundled.
  - 3.3 is now "Gói dịch vụ kèm theo (tính theo tấm pin)", listing each package without the installation subtotal.
  - 3.4 and the disaster replacement exclusion are unchanged, and so are the 30/70 installments in article 4.
- **Which contracts**: the change applies to new 30/70 contracts, including independent replacement purchase contracts. An unsigned draft gets the new text when the technician finalizes it, and the event `CONTRACT_TEMPLATE_UPGRADED` is recorded.
- **Historical documents**: signed or approved text, frozen signing snapshots, document hashes and stored PDFs are never rewritten. The PDF renderer (`contract-pdf-v5`) drops the row only for text carrying the new clause 3.2, so earlier text keeps its row even if it is ever rendered again. A GENERATED PDF is never rendered again.
- **API**: unchanged. `totalAmount`, `installationTotal`, `servicePackagesTotal`, the pricing snapshot (`subtotal`, `discountAmount`, `taxAmount`, `totalAmount`, `servicePackagesTotal`, `grandTotal`), the package commitments and the installments keep their names and values.

## Customer and Manager

- **Customer**: receives the notification `REPLACEMENT_PURCHASE_OPENED`, then follows the usual Flow 2 screens: quotation, contract signature, deposit, installation acceptance and balance. The existing contract is untouched.
- **Customer device view** (`GET /api/customers/me/after-sales/installations/{projectId}/warranty`): each asset row now has two new optional fields.
  - `replacedByAssetId`: the device that replaced this one.
  - `replacementPurchase`: the device's latest replacement purchase from **either origin**. Its fields are `surveyRequestId`, `origin` (`ON_SITE` or `OFF_SITE`), `status`, `isOpen`, `originServiceRequestId`, `originPickupItemId` (null for ON_SITE), `originServiceItemId`, `appointmentId`, `appointmentStatus`, `quotationId`, `quotationStatus`, `contractId`, `contractNumber`, `contractStatus` and `openedAt`.

  The row keeps its serial, status, damaged condition (`nonOperationalSince`, `nonOperationalReason`), warranty and off-site state.
- **Manager**: countersigns the new contract through the existing contract review. No new Manager endpoint exists.

## API and data changes for clients

- **New outcome**: `ServiceRequest.outcome = "REPLACEMENT_PURCHASE"`, with status `NOT_COMPLETED`.
- **New asset event**: `REPLACED_BY_PURCHASE`.
- **Changed `ReplacementPurchaseFact`** (used in pickup-item views):
  - `pickupItemId` is now **nullable**: it is null for a purchase opened on site, so clients must not assume a pickup;
  - new fields `assetId` and `serviceItemId`.
- **Changed `AssetView`**: trailing optional fields `replacedByAssetId` and `replacementPurchase` (`AssetReplacementPurchaseView`). They are additive, so older clients ignore them.
- **Survey shortcut (2026-12-19, additive)**: new endpoints `GET …/onsite-survey/replacement-basis` and `POST …/onsite-survey/replacement-compatibility`; new codes `ONSITE_SURVEY_NOT_REPLACEMENT_PURCHASE` and `ONSITE_SURVEY_REASSESSMENT_REQUIRED`; new value `CONFIRMED_ORIGINAL_SURVEY` of `technicalSurvey.source` in contract content; `PUT …/service-packages/{kind}` now returns `QUOTATION_SERVICE_PACKAGE_INCOMPATIBLE` on a replacement purchase cart. No schema change.
- **New error codes**: `AFTER_SALES_DISASTER_REPLACEMENT_EXCLUDED`, `AFTER_SALES_REPLACEMENT_REQUIRES_PURCHASE` and `AFTER_SALES_PARTS_REQUIRE_CATALOG_PRICING`. A custom component of kind PARTS now returns 400. Deprecated and no longer returned: `AFTER_SALES_DISASTER_PROTECTION_APPLICABLE` and nextAction `DISASTER_SUPPORTED_WORK`.
- **Changed decline behavior**: a declined paid replacement item becomes DECLINED.
- **Changed request routing**: a request left only with a paid replacement is READY_FOR_WORK.
- **Database**: the table `survey_request` changed as follows:
  - New columns: `origin_asset_id` and `origin_service_item_id`, both uuid, nullable, with restrict FKs to `installed_asset` and `service_item`.
  - New filtered unique index `ux_survey_request_open_replacement_purchase_asset`: one open purchase per device, across both origins.
  - Changed check `ck_survey_request_replacement_origin`:
    - a purchase needs both the request and the device, and the pickup is optional;
    - other sources carry no origin.
  - New trigger `trg_survey_request_fill_replacement_origin`: fills the device and item from the pickup when an older API inserts a pickup-based purchase. If the device already has an open on-site purchase, it raises a plain error instead of a unique violation, so the older code never retries forever.
  - **Down** refuses while an on-site purchase (no pickup) exists.

## Known limitations

- An older API build still running during the rollout does not mark the original REPLACED at acceptance, because finalization lives in the new code. Accepting a purchase installation on an old pod leaves the original ACTIVE, which needs a manual fix.
- **Disaster exclusion during rollout**: an older API pod still serves the old rules. It can quote a replacement with disaster support until every pod runs this build. Roll out quickly, or pause after-sales quotations during the switch.
- **Legacy items that must be replaced**: an OPEN legacy item cannot be re-diagnosed once its coverage is decided, so it cannot reach the replacement purchase. Quote its repair or labour, or the technician adds a supplementary diagnosed item for the device during a visit and offers the purchase. Live data on 2026-12-18 has one such item, still awaiting a decision.
- **Service lines are not classified**: a technician or Sales user could type a device price as LABOR or TRANSPORT. The backend cannot tell this from the amount. The device swap still cannot be registered without an approved replacement item, so the device registry stays correct. A cap or Manager review for high labour amounts would be a later policy decision.
- **Maintenance without inspection** is priced by Sales for labour and transport only. A maintenance that needs parts needs an inspection visit, whose technician prices them from the catalog.
- **Covered labour on a partial-warranty sale** is not applied automatically on the new contract. It is recorded as `WARRANTY_LABOR_NOT_APPLIED`, and Sales or a Manager honours it on the new quotation if the business wants to.
- **Catalog prerequisite**: repair materials that are not whole devices (breaker, cable, connector, junction box…) must exist as priced catalog products before rollout, because custom PARTS is no longer accepted.
- **Historical data** (Supabase, read-only check on 2026-12-18):
  - one REPLACEMENT / CHARGEABLE item is DONE, and seven quotations carry disaster support;
  - one open quotation exists, ACCEPTED, issued by Sales with parts, on a legacy disaster item. It can be accepted and paid as issued, and re-priced by Sales at no more parts;
  - one legacy item is AUTHORIZED and paid;
  - custom PARTS appears only in one PAID quotation;
  - no item has a partial warranty with the device payable, no off-site replacement proposal exists, and no request is waiting for a quotation.

  None of this needs a data fix: the rules apply only when a quotation is issued or a device is swapped.

- **Survey shortcut during rollout**: an older API pod does not know the two new endpoints (404). Until every pod runs this build, the technician can still complete the normal on-site survey.
- **Survey shortcut and later amendments**: the purchase survey is a copy taken at confirmation. An amendment of the original survey made afterwards does not change it.
- **Unclaimed queue**: a purchase survey request is visible in the Sales unclaimed queue like any request (unchanged role permissions). Sales does not need to act on it; the technician completes it.

## Web and Mobile requirements

- **Technician app (survey shortcut)**:
  - After opening a purchase (on site or off site), go to the compatibility screen (`replacement-basis`) instead of the full survey; show the original survey read-only and ask for `changesRequired`, the three criteria and one photo.
  - On 409 `ONSITE_SURVEY_REASSESSMENT_REQUIRED` or `canConfirm = false`, show the reasons and open the existing on-site survey screen on the same appointment.
  - Hide the service-package picker on a replacement purchase cart and handle 409 `QUOTATION_SERVICE_PACKAGE_INCOMPATIBLE`.
- **Contract screens**: show `technicalSurvey.source = CONFIRMED_ORIGINAL_SURVEY` as "Kế thừa khảo sát hệ thống hiện hữu, xác nhận tại chỗ". Unknown values must not break parsing.
- **Technician app**:
  - Stop showing `DISASTER_SUPPORTED_WORK`. A disaster-damaged device that must be replaced shows `OFFER_REPLACEMENT_PURCHASE`.
  - Show `AFTER_SALES_REPLACEMENT_REQUIRES_PURCHASE` from the quotation screen with a shortcut to the damaged-device screen.
  - Never offer whole devices (SOLAR_PANEL, INVERTER, BATTERY, METER) as repair parts in the catalog picker.
  - Remove PARTS from the custom-component kind picker (LABOR and TRANSPORT only), and handle 400 on `customComponents`. Physical parts are chosen from the catalog.
  - For a partial warranty with `REPLACEMENT` payable, show `OFFER_REPLACEMENT_PURCHASE`; with `LABOR` payable, show the warranty replacement.
  - Handle 409 `AFTER_SALES_REPAIR_METHOD_NOT_APPROVED` on a work report that swaps a device without an approved replacement item.
- **Sales / quotation screens**:
  - Do not require pricing paid replacement items: REPLACEMENT method with CHARGEABLE or DISASTER_PROTECTION coverage (no remedies), or a partial warranty with `REPLACEMENT` payable.
  - Remove or disable `partsAmount` (labour and transport only), and handle 409 `AFTER_SALES_PARTS_REQUIRE_CATALOG_PRICING` and `AFTER_SALES_REPLACEMENT_REQUIRES_PURCHASE`.
  - When re-pricing a historical version, do not raise its parts amount.
- **Quotation display**: historical versions can still contain `components[].source = CUSTOM` with `kind = PARTS`, or Sales parts amounts. Show them read-only, and do not re-submit them unchanged when re-pricing.
- **Manager**: handle `AFTER_SALES_DISASTER_REPLACEMENT_EXCLUDED` on legacy coverage decisions.
- **Customer app / web**:
  - Show `replacementPurchase` on the device row (origin, status, link to the quotation / contract) and the replaced-by device.
  - Do not assume `pickupItemId` is set.
  - Display the disaster package description as returned (it includes the disclosure). The text "hỗ trợ chi phí sửa chữa" must not be presented as covering a new device.
- **Admin package form**: the disclosure is appended on save, so show the saved description back to the Admin.
- **Contract preview and signing screens (Web and Mobile)**:
  - Remove the "Giá trị cung cấp và lắp đặt" display row. Show the subtotal, discount, tax, bundled packages (if any) and one "TỔNG GIÁ TRỊ HỢP ĐỒNG" taken from the contract's `totalAmount`. Keep the 30% / 70% amounts from the installments.
  - Keep reading every pricing field: `installationTotal` and the pricing snapshot's `totalAmount` are still returned and must not be dropped from models or calculations, only from the display.
  - Show the contract text (`terms`) as returned. Earlier contracts still contain the old clause 3.3 wording, and that text is correct as signed.
