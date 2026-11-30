# FE handoff — Installation equipment, material consumption and idempotent registration (backend, 2026-12-01)

**Status.** All of this is in the local backend working tree on `feat/sales-payment-confirmation`. It is not committed or deployed. The shared server
(`https://160-187-1-242.sslip.io/api`) does not have it until a release that includes migration `20261130175622_InstallationMaterialUsageAndRequestKeys`.

**Envelope.** Every response keeps `{ isSuccess, traceId, data, error: { code, message, details, fieldErrors } }`. The JSON below is copied from real
responses captured in an API test run with synthetic data: a technician cart with 2 panels, 1 inverter, labor, transport and 30 m of cable.

## 1. Final business rules

- **Fixed-price contract.** The signed contract (accepted quotation version) never changes after signing. Actual quantities are operational records:
  - no repricing, no extra charge, no automatic refund, no amendment;
  - the 30/70 deposit and balance amounts never change.
- **Three concepts.**
  1. **Contracted items**: the physical lines of the quotation version the contract was signed on. Read-only.
  2. **Installed assets** (`EQUIPMENT`): panels, inverters, batteries and meters. Registered as serialised devices or whole-unit lots, with
     catalog-governed warranty and after-sales tracking.
  3. **Material consumption** (`MATERIAL`): every other physical product type (cable, connector, mounting material…). The actual quantity used is
     recorded as a decimal with up to 3 places.
- **Classification by catalog `productType` code, never by name.** The catalog field is free text, so an Admin must use these exact codes:

  | Kind | Product type codes |
  |---|---|
  | `EQUIPMENT` | `SOLAR_PANEL`, `INVERTER`, `BATTERY`, `METER` |
  | Service (excluded) | `INSTALLATION_LABOR`, `TRANSPORT`, `OTHER_SERVICE` |
  | `MATERIAL` | any other code |

- **Approval scope is unchanged.** Only panel/inverter differences need a Manager substitution approval before the completion report. Battery, meter and
  material differences never need an approval; material differences are only displayed.
- **Corrections.**
  - Wrong asset rows are corrected in place: 15 → 12 leaves one 12-unit row.
  - Rows registered by mistake are removed. The row is deleted and its full before-image stays in the audit trail.
  - Material records can be corrected or removed; after removal the material is "not recorded" again.
- **Zero vs not recorded.** A material record with quantity `0` means "recorded as not used". No record (`actualQuantity: null`) means "not recorded yet".
- **Duplicate registrations.** `POST …/assets` accepts an optional `Idempotency-Key` header, so a retried request never creates assets twice.

## 2. Endpoints

| Method | Route | New/changed |
|---|---|---|
| GET | `/api/technicians/me/installation-projects/{projectId}/contracted-equipment` | changed: material fields added |
| POST | `/api/technicians/me/installation-projects/{projectId}/assets` | changed: optional header `Idempotency-Key` |
| PUT | `/api/technicians/me/installation-projects/{projectId}/assets/{assetId}` | unchanged since the previous handoff |
| DELETE | `/api/technicians/me/installation-projects/{projectId}/assets/{assetId}?revision=&reason=` | unchanged since the previous handoff |
| POST | `/api/technicians/me/installation-projects/{projectId}/materials` | **new** |
| PUT | `/api/technicians/me/installation-projects/{projectId}/materials/{materialUsageId}` | **new** |
| DELETE | `/api/technicians/me/installation-projects/{projectId}/materials/{materialUsageId}?revision=&reason=` | **new** (no body) |
| GET | `/api/installation-projects/{projectId}/contracted-equipment` | **new**, Manager/Admin, read-only |
| GET | `/api/technicians/me/installation-projects/{projectId}` | unchanged |
| GET | `/api/installation-projects/{projectId}` | unchanged; `events` include the new audit types |

Return values:
- Asset mutations (POST/PUT/DELETE `…/assets…`) return the **technician project view**, the same shape as GET `…/installation-projects/{projectId}`.
- Material mutations return the **contracted-equipment view** shown in §5.

Rate limits: reads use the installation read policy; writes use the installation write policy.

## 3. Authorization matrix

| Actor | contracted-equipment (technician route) | Staff contracted-equipment | Asset / material mutations |
|---|---|---|---|
| Responsible technician, assignment ACCEPTED | ✅ | 403 | ✅ (state rules, §4) |
| Technician, assignment PENDING | ✅ (`canModifyAssets=false`) | 403 | 409 `INSTALLATION_ASSIGNMENT_NOT_ACCEPTED` |
| Technician, assignment COMPLETED (handed over) | ✅ read-only | 403 | 404 `INSTALLATION_PROJECT_NOT_FOUND` |
| Other technician | 404 `INSTALLATION_PROJECT_NOT_FOUND` | 403 | 404 |
| Manager / Admin | 403 | ✅ read-only (`modifyBlockedReason: "FORBIDDEN"`) | 403 |
| Sales / Customer | 403 | 403 | 403 |
| No JWT | 401 | 401 | 401 |

The backend handlers also check the actor: the caller must be the technician of the project's current assignment, re-read inside the transaction.

## 4. Allowed installation states (assets and materials alike)

| Project status | Register / record | Correct | Remove |
|---|---|---|---|
| `PENDING_ASSIGNMENT`, `PENDING_TECHNICIAN_ACCEPTANCE`, `SCHEDULED` | 409 `INSTALLATION_INVALID_STATE` | 409 | 409 |
| `IN_PROGRESS` | ✅ | ✅ | ✅ |
| `REWORK_REQUIRED`, rework assignment accepted | ✅ | ✅ | ✅ |
| `REWORK_REQUIRED`, rework not scheduled yet | 409 `INSTALLATION_REWORK_SCHEDULE_REQUIRED` | 409 | 409 |
| `PENDING_CUSTOMER_ACCEPTANCE` (report submitted) | 409 `INSTALLATION_INVALID_STATE` | 409 | 409 |
| `COMPLETED` (handed over), `CANCELLED` | 404 (assignment closed) | 404 | 404 |

Exception: an idempotent **replay** of an already committed registration answers 200 even after the report froze the project, because the original
registration succeeded. A new registration is still refused.

Use `canModifyAssets` / `modifyBlockedReason` from contracted-equipment to show or hide every add/edit/delete action.

## 5. Contracted vs actual — GET contracted-equipment (200)

```json
{
  "isSuccess": true,
  "traceId": "00-2e4abf73f32ebc897a9234843ad60c3a-c27e1fae9fa320db-00",
  "data": {
    "projectId": "cc53ed58-70bc-43ed-a886-f231f2b066b7",
    "contractId": "df078387-0cf2-48bb-ae4d-0b355686d4b5",
    "contractNumber": "HD-20261020-ZKHTAT",
    "quotationId": "6f1f8fe1-7bb4-417f-b362-ab04465c6e75",
    "quotationVersion": 1,
    "quoteNumber": "QT-20261020-KSHYYK",
    "projectStatus": "IN_PROGRESS",
    "revision": 10,
    "canModifyAssets": true,
    "modifyBlockedReason": null,
    "items": [
      {
        "lineNumbers": [1], "productId": "26d70f08-ddfc-409f-9fa9-72f64662b045", "sku": "PNL-ea36ea90c0434431", "name": "Mono 550", "brand": "Jinko", "model": "Tiger Neo",
        "productType": "SOLAR_PANEL", "assetType": "PANEL", "unit": "PCS",
        "contractedQuantity": 2, "installedQuantity": 2, "remainingQuantity": 0, "excessQuantity": 0,
        "warrantyMonths": null, "inCatalog": true, "registrable": true, "registrationLimitation": null, "approvalRelevant": true,
        "trackingKind": "EQUIPMENT", "actualQuantity": 2, "quantityDifference": 0, "materialUsageId": null, "actualRecordedAt": null
      },
      {
        "lineNumbers": [2], "productId": "7b28f0bf-f1a0-45cc-ab6a-185b3fecd673", "sku": "INV-96c2cf45a9be4626", "name": "Hybrid inverter 5 kW", "brand": "Jinko", "model": "Tiger Neo",
        "productType": "INVERTER", "assetType": "INVERTER", "unit": "PCS",
        "contractedQuantity": 1, "installedQuantity": 1, "remainingQuantity": 0, "excessQuantity": 0,
        "warrantyMonths": null, "inCatalog": true, "registrable": true, "registrationLimitation": null, "approvalRelevant": true,
        "trackingKind": "EQUIPMENT", "actualQuantity": 1, "quantityDifference": 0, "materialUsageId": null, "actualRecordedAt": null
      },
      {
        "lineNumbers": [5], "productId": "616de465-76d6-4da5-950f-226c59c742c3", "sku": "T-c5df2180cea74222ac", "name": "Cadivi cable", "brand": "Cadivi", "model": "Cadivi-X",
        "productType": "CABLE", "assetType": "OTHER", "unit": "m",
        "contractedQuantity": 30, "installedQuantity": 0, "remainingQuantity": 4.5, "excessQuantity": 0,
        "warrantyMonths": null, "inCatalog": true, "registrable": false, "registrationLimitation": "RECORDED_AS_MATERIAL", "approvalRelevant": false,
        "trackingKind": "MATERIAL", "actualQuantity": 25.5, "quantityDifference": -4.5,
        "materialUsageId": "35055588-3fb1-4ef6-8472-99ef8d0597be", "actualRecordedAt": "2026-12-01T01:25:52.242586+07:00"
      }
    ],
    "uncontracted": [],
    "excludedLines": [
      { "lineNumber": 3, "name": "Rooftop installation labor", "unit": "JOB", "quantity": 1, "reason": "SERVICE" },
      { "lineNumber": 4, "name": "Delivery within the city", "unit": "TRIP", "quantity": 1, "reason": "SERVICE" }
    ],
    "comparison": { "status": "MATCHES", "differences": [], "fingerprint": "bf1206772bc233d9ae1ab06ab2b441aa", "managerApproval": null, "customerApproval": null, "history": null },
    "uncontractedMaterials": []
  },
  "error": null
}
```

The same cable line **before** anything was recorded:

```json
{ "productType": "CABLE", "unit": "m", "contractedQuantity": 30, "installedQuantity": 0, "remainingQuantity": 30, "excessQuantity": 0,
  "trackingKind": "MATERIAL", "actualQuantity": null, "quantityDifference": null, "materialUsageId": null, "actualRecordedAt": null, "registrationLimitation": "RECORDED_AS_MATERIAL" }
```

Field semantics:

| Field | `EQUIPMENT` | `MATERIAL` |
|---|---|---|
| `contractedQuantity` | signed quantity (decimal, never truncated) | same |
| `actualQuantity` | installed units (assets of that product; after-sales replacements excluded) | recorded consumption; `0` = recorded as not used; **`null` = not recorded** |
| `quantityDifference` | actual − contracted | actual − contracted (e.g. `+5`, `-4.5`); `null` while not recorded |
| `remainingQuantity` / `excessQuantity` | max(0, ±difference) | same; while not recorded: remaining = contracted, excess = 0 |
| `materialUsageId` | `null` | the record to PUT/DELETE; `null` while not recorded |
| `installedQuantity` | units of installation assets | normally 0: materials are not assets |
| `registrable` / `registrationLimitation` | `true`, or `PRODUCT_NOT_IN_CATALOG` / `FRACTIONAL_QUANTITY` | always `false` / `RECORDED_AS_MATERIAL` |
| `approvalRelevant` | `true` for panels and inverters only | `false` |

Other fields:
- `uncontracted`: installed assets whose product is not on the contract.
- `uncontractedMaterials`: recorded additional materials. Example:
  ```json
  { "materialUsageId": "d9a6a622-284d-48e6-a581-ce437178f677", "productId": "03b44392-e574-4302-9459-cc5a36ca774e", "sku": "T-0b6090a50a934cabad",
    "name": "Staubli connector", "productType": "CONNECTOR", "unit": "pcs", "actualQuantity": 0,
    "recordedAt": "2026-12-01T01:25:52.247322+07:00", "updatedAt": "2026-12-01T01:25:52.247322+07:00" }
  ```
- `excludedLines`: services (`SERVICE`) and free-text lines (`NO_CATALOG_PRODUCT`). They are never assets or materials.
- `comparison`: the panel/inverter comparison. Materials never change it.

**Decimal handling.** Quantities are JSON numbers with up to 3 decimals (`25.5`, `30.125`). They are stored as `numeric(12,3)` without rounding.
Send numbers, not strings. Display them with the `unit` from the response.

## 6. Material requests

### POST `…/materials` — first record

```json
{ "revision": 8, "productId": "616de465-76d6-4da5-950f-226c59c742c3", "quantity": 35, "note": "Longer route around the chimney" }
```

- `revision` (required): the project revision.
- `productId` (required): either a contracted `MATERIAL` item, or any current catalog product of a material type (an additional material).
- `quantity` (required): ≥ 0, ≤ 1,000,000, at most 3 decimals.
- `note` (optional): ≤ 300 characters, stored in the audit trail.
- The unit is taken from the contracted line, or from the catalog product for an additional material.

200 returns the contracted-equipment view (§5). One record per material and project: a second POST for the same product returns 409
`INSTALLATION_MATERIAL_ALREADY_RECORDED` with `details.materialUsageId`. Switch to PUT.

### PUT `…/materials/{materialUsageId}` — correction

```json
{ "revision": 9, "quantity": 25.5, "reason": "Measured the remaining roll" }
```

`reason` is required (≤ 300). Sending the same quantity again returns 409 `INSTALLATION_MATERIAL_UNCHANGED`. 200 returns the contracted-equipment view.

### DELETE `…/materials/{materialUsageId}?revision=11&reason=Entered%20on%20the%20wrong%20site`

There is no body. The material becomes "not recorded" again (`actualQuantity: null`). 200 returns the contracted-equipment view; repeating the call returns
404 `INSTALLATION_MATERIAL_NOT_FOUND`.

## 7. Asset requests (summary; unchanged since the previous handoff)

- **POST `…/assets`**: `{ "assets": [ { "assetType": "PANEL", "productId": "…", "manufacturer": "Jinko", "model": "Tiger Neo", "quantity": 12, "positionCode": "ROOF" }, { "assetType": "INVERTER", "productId": "…", "manufacturer": "Huawei", "model": "SUN2000", "serialNumber": "HW-0002" } ] }`
- **PUT `…/assets/{assetId}`**: `{ "revision": 8, "assetType": "PANEL", "productId": "…", "manufacturer": "Jinko", "model": "Tiger Neo", "quantity": 12, "serialNumber": null, "positionCode": "ROOF", "reason": "Typed the wrong count" }`.
  Send the full new values; omit `warrantyMonths` (it is catalog-governed).
- **DELETE `…/assets/{assetId}?revision=&reason=`**: protected rows (after-sales lineage, coverage, service records) return 409 `INSTALLATION_ASSET_PROTECTED`.
- Register panels, inverters, batteries and meters as assets. Register materials through §6, not as `OTHER` assets. `OTHER` asset registration still
  works for backward compatibility, but it does not count as material consumption.

## 8. Idempotency-Key (POST `…/assets`)

- **Header:** `Idempotency-Key: <8–100 chars of A–Z a–z 0–9 . _ : ->`. Use a new UUID v4 per user action, generated when the user presses "Save" and
  reused for every retry of that same action.
- **Scope:** technician + project + operation. The same key on another project, or from another technician, is independent.

| Situation | Result |
|---|---|
| No header | Unchanged behaviour: every call registers (a retried lot creates a second lot) |
| First request with a key | 200, assets created, the key is stored **in the same transaction** |
| Same key + equivalent body (normalised: case/whitespace of type, manufacturer, serial; trimmed model/position) | **200, nothing written**, body = the *current* technician view (same `revision` if nothing else changed) |
| Same key + different body | 409 `INSTALLATION_IDEMPOTENCY_KEY_REUSED` |
| Invalid key format | 400 `INSTALLATION_IDEMPOTENCY_KEY_VALIDATION_FAILED` (`details["Idempotency-Key"]`) |
| Original request failed or rolled back (validation, state, duplicate serial, DB error) | The key was not stored: the retry is processed as a first request |
| Concurrent requests with one key | Exactly one registration; every caller gets 200 with the resulting state |
| After an API restart or on another instance | Same behaviour: the key is stored in PostgreSQL |

Captured behaviour: the first keyed request answered `200` with `revision: 8` and 2 assets. The retry with the same key and body answered `200` with
`revision: 8` and the same 2 assets; nothing was added. The same key with 3 panels instead of 2 answered `409`:

```json
{ "isSuccess": false, "traceId": "…", "data": null,
  "error": { "code": "INSTALLATION_IDEMPOTENCY_KEY_REUSED",
             "message": "This Idempotency-Key was already used for a different registration on this project. Use a new key for a new request.",
             "details": null, "fieldErrors": null } }
```

```json
{ "isSuccess": false, "traceId": "…", "data": null,
  "error": { "code": "INSTALLATION_IDEMPOTENCY_KEY_VALIDATION_FAILED", "message": "The Idempotency-Key header is invalid.",
             "details": { "Idempotency-Key": ["Use 8–100 characters of A–Z, a–z, 0–9, '.', '_', ':' or '-' (a UUID is recommended)."] },
             "fieldErrors": [ { "field": "idempotency-Key", "code": "INVALID_VALUE", "message": "Use 8–100 characters of A–Z, a–z, 0–9, '.', '_', ':' or '-' (a UUID is recommended)." } ] } }
```

There is no replay marker header: a replay looks like a success. Keys are kept indefinitely.

## 9. Revision handling

- Every PUT/DELETE and every material POST requires the project `revision`. Every successful mutation returns the new `revision` (+1); use it next.
- `POST …/assets` does not take a revision (unchanged), but increments it. A replay does not increment it.
- On 409 `INSTALLATION_STALE_REVISION` (`details.currentRevision`), refetch, show the current state and let the user decide. Do not blindly resend.

## 10. Errors and recovery

| HTTP | Code | When | Recovery |
|---|---|---|---|
| 400 | `VALIDATION_FAILED` | missing `revision`, reason/note > 300, asset field shape | show `fieldErrors` |
| 400 | `INSTALLATION_MATERIAL_QUANTITY_VALIDATION_FAILED` | negative, > 1,000,000, > 3 decimals, missing | field error on `quantity` |
| 400 | `INSTALLATION_MATERIAL_PRODUCT_VALIDATION_FAILED` | service, tracked equipment ("register it as an installed asset"), unknown/deleted uncontracted product, missing `productId` | field error on `productId` |
| 400 | `INSTALLATION_ASSET_QUANTITY_VALIDATION_FAILED` / `INSTALLATION_ASSET_PRODUCT_VALIDATION_FAILED` | asset rules | field errors |
| 400 | `INSTALLATION_IDEMPOTENCY_KEY_VALIDATION_FAILED` | bad header | fix the key generator |
| 401 | `AUTH_UNAUTHORIZED` | no/invalid JWT | re-login |
| 403 | — | wrong role | hide the action |
| 404 | `INSTALLATION_PROJECT_NOT_FOUND` | not the responsible technician / assignment closed | back to the list |
| 404 | `INSTALLATION_ASSET_NOT_FOUND` / `INSTALLATION_MATERIAL_NOT_FOUND` | unknown, already removed, or other project | refetch |
| 409 | `INSTALLATION_STALE_REVISION` | revision changed | refetch, retry with the user |
| 409 | `INSTALLATION_REASON_REQUIRED` | missing reason (installation convention: 409) | ask for a reason |
| 409 | `INSTALLATION_INVALID_STATE` | not started / frozen after the report | disable editing, show `error.message` |
| 409 | `INSTALLATION_ASSIGNMENT_NOT_ACCEPTED` / `INSTALLATION_REWORK_SCHEDULE_REQUIRED` | assignment rules | prompt accordingly |
| 409 | `INSTALLATION_MATERIAL_ALREADY_RECORDED` | second POST for the product | switch to PUT `details.materialUsageId` |
| 409 | `INSTALLATION_MATERIAL_UNCHANGED` / `INSTALLATION_ASSET_UNCHANGED` | same values | close the form |
| 409 | `INSTALLATION_DUPLICATE_SERIAL` | serial taken | field error |
| 409 | `INSTALLATION_ASSET_PROTECTED` | after-sales history | read-only |
| 409 | `INSTALLATION_IDEMPOTENCY_KEY_REUSED` | same key, different body | new action → new key |
| 409 | `INSTALLATION_SUBSTITUTION_APPROVAL_REQUIRED` | completion with unapproved panel/inverter differences (existing) | wait for the Manager |

Captured examples:
- `{"code":"INSTALLATION_MATERIAL_QUANTITY_VALIDATION_FAILED","message":"The material quantity is invalid.","details":{"quantity":["Use at most 3 decimals."]}, …}`
- `{"code":"INSTALLATION_MATERIAL_PRODUCT_VALIDATION_FAILED","message":"The product is not a physical material of this installation.","details":{"productId":["Product d06af2a4-… is a service, not a physical material."]}, …}`
- `{"code":"INSTALLATION_MATERIAL_ALREADY_RECORDED","message":"This material is already recorded on the project; correct the existing record.","details":{"materialUsageId":"35055588-…"}, …}`
- `{"code":"INSTALLATION_INVALID_STATE","message":"The completion report is waiting for its acceptance: installed equipment and materials are frozen. A Manager returns the report to rework to reopen corrections.", …}`

## 11. Audit trail (Manager/Admin `events[]`)

Captured:

```json
{ "eventType": "ASSETS_REGISTERED", "detail": "3 units in 2 entries: PANEL ×2 (2 by count), INVERTER ×1 (1 serial); key 6f1c7a0e-2b9d-4c55-9f0e-0c1d2e3f4a5b" }
{ "eventType": "MATERIAL_RECORDED", "detail": "material 35055588-…; product 616de465-…; rev 8→9; actual 35 m (contracted 30 m); note: Longer route around the chimney" }
{ "eventType": "MATERIAL_CORRECTED", "detail": "material 35055588-…; product 616de465-…; rev 9→10; quantity: 35 → 25.5 m; reason: Measured the remaining roll" }
{ "eventType": "MATERIAL_REMOVED", "detail": "material d9a6a622-…; product 03b44392-…; rev 11→12; was: 0 pcs (uncontracted); recordedAt=…; recordedBy=…; reason: Entered on the wrong site" }
```

`ASSET_CORRECTED` and `ASSET_REMOVED` are unchanged. Show `detail` as plain text; long details continue in rows prefixed `[1/2] `.

## 12. Integration recipes

- **Form initialisation.** GET contracted-equipment.
  - For each `EQUIPMENT` item with `registrable` and `remainingQuantity > 0`, propose an asset lot line.
  - For each `MATERIAL` item, propose an "actual used" input prefilled **empty**. Never prefill with the contracted quantity: the technician must
    confirm a real value.
  - The technician must confirm every value; nothing is saved by loading.
- **Save a material.** If `materialUsageId` is null → POST; otherwise PUT with a reason. To go back to "not recorded" → DELETE.
- **Save equipment.** POST `…/assets` with a fresh `Idempotency-Key` per action. On timeout or network error, retry with the **same key and body**.
- **Edit/delete equipment.** As in the previous handoff.

## 13. Query invalidation

There is **no realtime event** for asset or material changes: SignalR signals only notification rows, and these operations create none. After a successful
mutation:

- Asset mutations: replace the technician detail cache (`technicianInstallationKeys.detail(projectId)`) with the returned `data`, and invalidate the
  project's contracted-equipment query and `technicianInstallationKeys.list()`.
- Material mutations: replace the contracted-equipment cache with the returned `data`, and invalidate `technicianInstallationKeys.detail(projectId)`
  (its `revision` changed).
- Manager screens refetch the project and its contracted-equipment on their existing polling or on navigation.

## 14. Substitution approval (unchanged)

- Only panels and inverters. A correction or removal that changes their counts or products supersedes the active Manager approval (kept as history). A
  remaining difference then needs a new approval; a match needs none.
- Edits that don't change the comparison keep the approval: position, model text, manufacturer, batteries, meters, OTHER assets and **all material
  records**.

## 15. FE E2E checklist

- [ ] Contract with 30 m cable: contracted-equipment shows the cable as `MATERIAL`, `actualQuantity: null`; labor/transport under `excludedLines`.
- [ ] Record 35 m → difference `+5`; no approval prompt; contract total and installments unchanged.
- [ ] Correct to 25.5 m (reason) → difference `-4.5`, shown exactly; no refund shown.
- [ ] Record a connector with 0 → shown as "0 used", not as "not recorded".
- [ ] Record an additional catalog material → appears under `uncontractedMaterials` with its catalog unit; delete it → gone.
- [ ] Second POST for the same material → 409, UI switches to edit.
- [ ] Quantity `-1` or `1.2345` → field error.
- [ ] 12 panels contracted: register 15, edit to 12 → one row, `MATCHES`, completion allowed.
- [ ] Register equipment, drop the network after sending, retry with the same key → no duplicate rows.
- [ ] Reuse a key with another body → 409 shown; a new action uses a new key.
- [ ] After the completion report → every edit hidden; a direct call gives 409. Manager returns to rework and schedules it; after acceptance, edits work.
- [ ] Handed-over project → read-only; assets and materials unchanged.
- [ ] Manager project page → read-only contracted-equipment with the material differences.

## 16. Migration and deployment

- **Migration:** `20261130175622_InstallationMaterialUsageAndRequestKeys`. Additive only:
  - `installation_material_usage`: `numeric(12,3)`, unique (project, product), check quantity 0–1,000,000, FKs `RESTRICT`.
  - `installation_request_key`: unique (actor, project, operation, key), operation check.
  - RLS enabled on both, like every application table.
  - No existing table, column or row changes.
- **Rehearsed** on a disposable PostgreSQL: up, down (both tables dropped), up again. The full PostgreSQL test suite applies every migration.
- **Rollback:** `Down` drops both tables, losing recorded material consumption and idempotency keys. Assets, contracts and payments are untouched. An older
  API build ignores the new tables, so a code rollback without a schema rollback is safe.
- **Rolling-deploy compatibility:** the older API build still running against the shared database does not use the new tables, and no column it reads
  changed. Applying the migration before or during the rollout is safe.
- **Order:**
  1. Back up and apply the migration to the target database (with explicit approval; never automatic).
  2. Rebuild and deploy the API image. No new environment variables.
  3. Release the FE.
- **Catalog data:** materials are recognised only by `productType` (§1). Before go-live, check that the production catalog uses `SOLAR_PANEL`,
  `INVERTER`, `BATTERY` and `METER` for tracked equipment; any other non-service type will be treated as a material.
