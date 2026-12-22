# Replacement purchase without a new survey — Web / Mobile handoff (2026-12-21)

Backend change: `release/final-coding`, not committed. It replaces the survey steps described in
`SMARTSOLAR_ONSITE_REPLACEMENT_PURCHASE_HANDOFF.md`: no survey appointment, no booking, and no compatibility screen for new purchases.
Everything else in that document still applies: damaged-device record, entitlement gating, Flow 2 quotation, contract, payments, installation and acceptance.

## 1. What changed for the user

| Step | Before | Now |
|---|---|---|
| Technician diagnoses, backend evaluates entitlement | same | same |
| Customer agrees to buy | technician opens the purchase **during the started visit only** | during the started visit **or after the inspection was reported with `stayOnSite = false`** (same technician, request not closed) |
| Survey | an accepted survey appointment is created (calendar hold), then a "replacement compatibility" screen (3 criteria + new photo) | **none**: the original installation's completed survey is reused when the purchase opens |
| Quotation cart | after the compatibility screen | **immediately** (`POST api/technician/survey-requests/{surveyRequestId}/quotation`) |
| Customer decision, signatures, 30% deposit, scheduling, installation, acceptance, 70% balance | Flow 2 | unchanged (Flow 2) |
| Original device | REPLACED on acceptance of the new installation | unchanged |

The technician does not repair or install anything during the after-sales visit.

## 2. API contracts

### 2.1 Open a purchase (on-site damaged device)

`POST api/technicians/me/after-sales/visits/{visitId}/damaged-devices/{assetId}/replacement-purchase`

```json
{ "itemId": "…", "customerAgreed": true, "note": "optional", "changesRequired": [] }
```

- `changesRequired` is **new and required**.
  - Send `[]` when the diagnosis shows the replacement needs no structural, electrical or configuration change.
  - Any of `"STRUCTURAL"`, `"ELECTRICAL"`, `"CONFIGURATION"` (case-insensitive) means a new survey is needed, so nothing is opened.
  - Missing, or any other value: `400 AFTER_SALES_VALIDATION_FAILED` with `errors.changesRequired`.
- `visitId` may be the technician's started visit, or (new) their inspection visit that was already **reported/closed**, while its after-sales request is not final. The closed visit is only read, never reopened.
- Success, `200`:

```json
{ "surveyRequestId": "…", "appointmentId": null, "created": true, "originServiceRequestId": "…", "originServiceItemId": "…",
  "originalAssetId": "…", "originalSerialNumber": "…", "originalContractId": "…", "propertySiteId": "…", "requestStatus": "NOT_COMPLETED",
  "surveyReportId": "…", "surveyRequestStatus": "Completed" }
```

  - `appointmentId` is now **nullable**. It is `null` for every new purchase; it is set only when the idempotent call returns a purchase opened before this release.
  - New fields: `surveyReportId` and `surveyRequestStatus`.
  - The call is idempotent per device: it returns `created: false` with the existing purchase, including retries after the request was settled.
- New error: **`409 AFTER_SALES_REPLACEMENT_SURVEY_REQUIRED`**. Nothing is written; the device stays recorded as damaged. Details:

```json
{ "reasons": ["STRUCTURAL_CHANGE_REQUIRED" | "ELECTRICAL_CHANGE_REQUIRED" | "CONFIGURATION_CHANGE_REQUIRED" |
              "ORIGINAL_SURVEY_NOT_FOUND" | "ORIGINAL_SURVEY_INCOMPLETE" | "ORIGINAL_SURVEY_NOT_FEASIBLE"],
  "originalSurveyRequestId": "…|null", "originalReportId": "…|null", "missing": { "roofType": ["Required."] } | null }
```

  Show the reasons in plain words. The replacement then needs a new installation survey, which the customer requests through the normal survey request flow.
- Unchanged errors:
  - `FREE_REPLACEMENT_APPLICABLE`, `REPAIR_POSSIBLE`, `ENTITLEMENT_UNRESOLVED`, `DIAGNOSIS_UNRESOLVED` and `DAMAGE_NOT_RECORDED` still block the purchase. Warranty and disaster protection never fund a new device.
  - `VISIT_NOT_FOUND` for another technician.
  - `409 AFTER_SALES_INVALID_STATE` when the visit is neither started nor a reported inspection.
  - `409 AFTER_SALES_INVALID_STATE` when the request is already final (COMPLETED, NOT_COMPLETED, CANCELLED, CLOSED_DUPLICATE) and no purchase was opened yet.
    Opening an on-site purchase settles the request itself, so a final request means it was already handled. A retry after the purchase settled the
    request is not refused: it returns the existing purchase with `created: false`.

### 2.2 Open a purchase (irreparable off-site device)

`POST api/technicians/me/after-sales/visits/{visitId}/pickup-items/{pickupItemId}/replacement-purchase`

- **New body, required in practice:** `{ "changesRequired": [] }`. A missing body is accepted by the route but returns `400` for `changesRequired`.
- `visitId` is the return visit. It can be in progress or already reported, provided this device was handed back during it.
- The after-sales request may already be closed. This is the usual case: after the unrepaired device is handed back and the customer confirms it, the
  request is `NOT_COMPLETED` (outcome `RETURNED_UNREPAIRED`), and that is when the customer decides to buy. `COMPLETED` is also accepted. The purchase never
  changes the request (status, outcome and completion time stay as they are).
- Refused with `409 AFTER_SALES_INVALID_STATE` when the request is `CANCELLED` or `CLOSED_DUPLICATE`.
- Why on-site (2.1) and off-site differ after closure: the on-site purchase is what settles its request, while the off-site purchase is gated by the
  returned device's own state and leaves the request untouched.
- Response `ReplacementPurchaseView`: `appointmentId` is now nullable (null for new purchases). New fields: `surveyReportId` and `surveyRequestStatus`.
- Errors are the same as in 2.1, including `AFTER_SALES_REPLACEMENT_SURVEY_REQUIRED`.

### 2.3 Record damage / decline after a reported inspection

These endpoints now also accept the reported inspection visit (same technician, request not final):

- `POST …/visits/{visitId}/damaged-devices`: use the photos already added to that inspection; no new photo is required.
- `POST …/damaged-devices/{assetId}/replacement-purchase/decline`
- `GET …/damaged-devices`

### 2.4 Device view (`GET …/damaged-devices`)

`replacementPurchase` (`ReplacementPurchaseFact`) changes:

- `appointmentId` / `appointmentStatus` are null for new purchases.
- New fields:
  - `surveyReportId`;
  - `surveyReportStatus`;
  - `awaitsSurvey` (bool): `true` only for a purchase opened **before** this release whose survey still waits on its appointment.
- `nextAction` is still `CONTINUE_PURCHASE` for an open purchase.
  - When `awaitsSurvey` is `false`, go to the quotation cart with `surveyRequestId`.
  - When it is `true`, see 2.5.

### 2.5 Purchases opened before this release (legacy, `awaitsSurvey: true`)

Production holds one: survey request `c4c03d47…`, appointment `e4e6cdc7…`. **It is kept and continued through the API after deployment. It is never
deleted or cancelled, and no SQL changes it.** Keep the existing technician compatibility action, simplified:

`POST api/technicians/me/appointments/{appointmentId}/onsite-survey/replacement-compatibility`

```json
{ "changesRequired": [] }
```

- All other fields are now **optional**: the three criteria, `evidenceFileId`, `evidenceCategory`, `notes`, `revision`. The original survey's criteria are reused.
- A criterion sent with any value other than `SUITABLE` returns reassessment reason `CRITERION_NOT_SUITABLE`.
- Success:
  - completes the purchase survey by reuse, including an unfinished draft in place (its start time and photos are kept);
  - the survey request becomes `Completed`;
  - the appointment becomes **CANCELLED** with a reason starting with `SURVEY_REUSED:`. It is never COMPLETED, because no survey took place, and the technician's calendar is released.
- Repeating the call returns the same report.
- The purchase itself (survey request `c4c03d47…`) is not cancelled. It becomes `Completed` and continues in Flow 2 (quotation, signatures, 30%,
  installation, acceptance, 70%). Only its survey **appointment** is closed as CANCELLED (`SURVEY_REUSED:`), because no survey visit took place.
- Alternative when the technician cannot confirm `changesRequired: []`: run the normal full on-site survey on the appointment. It then ends COMPLETED.
- `409 ONSITE_SURVEY_REASSESSMENT_REQUIRED` (with `details.reasons`) means nothing is written and the appointment stays: run the normal full on-site survey on it.
- `GET …/onsite-survey/replacement-basis` works until the purchase is completed. After that the appointment is cancelled and the call returns `ONSITE_SURVEY_APPOINTMENT_NOT_FOUND`.

### 2.6 Survey report view (`OnSiteSurveyView`, all readers)

- `appointmentId` is now **nullable** (null on a reused report).
- New fields:
  - `reusedFromReportId`: the original report;
  - `reusedFromVersion`: the version of the original that was reused.
- Sales and Manager staff can read a reused report. The Sales owner is the survey request's owner, because there is no appointment.

### 2.7 Contract technical-data label

`technicalSurvey.source` gains **`REUSED_ORIGINAL_SURVEY`**. Show it as: "Kế thừa biên bản khảo sát của hệ thống hiện hữu, không khảo sát lại".

The PDF states the same. It never says the survey was re-assessed on site.

`CONFIRMED_ORIGINAL_SURVEY` remains for the purchases completed before this release; `ON_SITE_MEASUREMENT` is unchanged.

### 2.8 Work report: a replacement item needs its replacement device (2026-12-22)

`POST api/technicians/me/after-sales/visits/{visitId}/work-report` (body unchanged: `report`, `results[]`, `replacements[]`, `findingNote`).

Rule: when `results` reports an item with a structured diagnosis and repair method `REPLACEMENT` as done, the item's device must be replaced in one
of three ways:
- **In this report:** `replacements` contains an entry with `replacedAssetId` = the item's device. For a warranty (free) replacement, `productId` may
  be omitted (it is the original's catalog product). The existing checks still apply: approved method, device of this installation, same catalog
  product for a free replacement or a compatible one for a purchased replacement, a unique serial and the device's units.
- **Already registered under the same request:** by an earlier report (a rework visit after a dispute), or at the verified return of an off-site
  manufacturer replacement. Do not send it again; a second device for the same original is refused.
- **Repaired off site after all:** the device came back from the off-site repair as `REPAIRED` and was reinstalled. It is marked operational
  again.

Otherwise the whole report is refused and **nothing changes**: no item, visit, request or device state.

```http
HTTP/1.1 409 Conflict
```
```json
{
  "isSuccess": false,
  "traceId": "…",
  "data": null,
  "error": {
    "code": "AFTER_SALES_REPLACEMENT_DEVICE_REQUIRED",
    "message": "Item <itemId>: its device <serial> is not replaced. Add the replacement device to this report (replacements: catalog product and serial number), or leave the item out of the report when the device could not be replaced (the item stays authorized for another visit). Nothing was changed.",
    "details": { "items": [ { "itemId": "…", "assetId": "…", "serialNumber": "BD003" } ] },
    "fieldErrors": null
  }
}
```

- `details.items` lists every refused item; `serialNumber` is null for a device without a serial.
- **Unsuccessful work:** when the replacement device is not available, leave that item out of `results`. The item stays `AUTHORIZED`, other items
  are reported normally, and the request goes back to `READY_FOR_WORK` for another visit. It is never offered for acceptance.
- **Retries:** a repeated report after a successful one is refused (the visit is closed), and no second replacement device is registered.
- **Unchanged:** items recorded before structured diagnosis, ordinary on-site repairs, off-site repairs, disaster protection (repair only) and the
  replacement purchase (new contract) are not affected.
- **Serial uniqueness is now case-insensitive** for every after-sales replacement (`409 AFTER_SALES_DUPLICATE_SERIAL`). The installation stores
  manufacturer and serial upper-cased, while the catalog brand is mixed-case. `jk900001` therefore clashes with a registered `JK900001` of the same
  manufacturer.

## 3. UI to retire or correct (Web and Mobile; nothing else changes)

**Mobile technician**

1. Remove the "replacement compatibility" screen from the **new** purchase path, along with:
   - the three-criteria form;
   - the new-photo requirement;
   - any "survey appointment" card, booking or calendar entry shown after opening a purchase.

   After opening, go straight to the quotation cart using `surveyRequestId`.
2. Add a mandatory confirmation to both purchase dialogs (on-site and off-site): "Thiết bị thay thế không cần thay đổi kết cấu, đấu nối điện hay cấu hình hệ thống".
   - Send `changesRequired: []` when confirmed.
   - Otherwise send the selected changes. The backend refuses, and you show the "cần khảo sát mới" message.
3. Show the purchase action (and decline) on an inspection that was already reported, not only while waiting on site.
4. Keep the compatibility action **only** when `replacementPurchase.awaitsSurvey === true`, as a one-tap "Dùng biên bản khảo sát gốc" with `changesRequired: []`.
5. Handle `appointmentId: null` everywhere: purchase result, device view, survey view.
6. The customer's agreement to the quotation is recorded by the technician, as today: on-site decision, in person or by phone. The customer's in-app contract signature remains their own consent.
7. Work report of a replacement item (2.8): require the replacement device (product + serial, scanned from the label) before the item can be
   ticked done. Offer "Chưa thay được thiết bị" to leave the item out of the report. On `AFTER_SALES_REPLACEMENT_DEVICE_REQUIRED`, highlight
   `details.items` and keep the form; nothing was saved.

**Web (Sales / Manager / customer)**

1. Do not show a survey appointment or a "survey scheduled" status for replacement purchases. Their survey request is `Completed` from the start.
2. Survey detail: when `reusedFromReportId` is set, show "Kế thừa từ biên bản khảo sát gốc (lần N)" with a link to the original report, and no appointment block.
3. Contract preview: support the label `REUSED_ORIGINAL_SURVEY`.

Generated API clients: `appointmentId` changed from `string` to `string | null` in the purchase views and in `OnSiteSurveyView`. The new fields are additive.

## 4. Deployment order

The migration `20261221153405_ReplacementSurveyReuse` is approved as designed but **not applied**. It is additive and backward compatible. The API does
not migrate at startup, so the schema change is applied by hand in the Supabase SQL Editor:

- `guides/SMARTSOLAR_REPLACEMENT_SURVEY_REUSE_MIGRATION.sql`: step 0 (read-only preflight), step 1 (one guarded transaction), step 2 (read-only
  verification).
- `guides/SMARTSOLAR_REPLACEMENT_SURVEY_REUSE_MIGRATION_ROLLBACK.sql`: only if the release is withdrawn. It refuses once a reused report exists.

Read-only preflight on Supabase, 2026-12-22:
- the database is at `20261218075528_OnSiteReplacementPurchaseOrigin`;
- 19 survey reports, none without an appointment or a survey request;
- the new objects do not exist yet;
- 308 public FKs, 310 expected after step 1. The 4 FKs on `knowledge_chunk*` are not managed by the EF migrations, so locally the count is 304 → 306.

1. Apply the migration (step 1 of the SQL file; approval required). The current API keeps working on the migrated schema.
2. Deploy the API. Its `/health/ready` answers `503 SCHEMA_NOT_READY` until the migration is present, so step 1 must come first.
3. Release the clients.

Between steps 2 and 3, older apps keep working:
- They will not send `changesRequired`, so they receive a `400` telling them to send `[]`.
- They still read `appointmentId` as possibly present.
- An older Mobile app that ticks a replacement item done without its device gets `409 AFTER_SALES_REPLACEMENT_DEVICE_REQUIRED` (2.8), and nothing
  is saved. Ask technicians to add the device or leave the item out until they update.

**Risk until every old API instance is gone:** the older API maps a survey report's appointment as required, so it fails to load a reused report (appointment null). Such reports exist only once the new API opens a purchase. Do not run old and new API instances side by side for long.
