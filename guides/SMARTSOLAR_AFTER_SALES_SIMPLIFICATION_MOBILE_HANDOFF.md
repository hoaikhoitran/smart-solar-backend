# SmartSolar Mobile — After-sales simplification, automatic warranty entitlement, signed equipment and B2C cleanup (backend 2026-12-14, final)

Scope: the Technician app and the Customer app for after-sales (Flow 3), installation asset registration (§10) and the individual-customer-only (B2C) cleanup (§11). Baseline `42c980e` plus local, uncommitted backend changes. Every route below is implemented. No UI redesign is requested: change the actions, labels and messages listed, and add the new fields.

Envelope: `{ "isSuccess", "data", "error": { "code", "message", "details" } }`. Times are ISO-8601 in Asia/Ho_Chi_Minh. The Web / Manager side, the final decisions table, the unresolved dependencies and the manual verification scenarios are in `SMARTSOLAR_AFTER_SALES_SIMPLIFICATION_WEB_HANDOFF.md` (§1, §12, §13).

## 1. The rule

The technician submits the diagnosis (affected equipment, registered fault code, proposed repair method, visit photos); the backend decides the warranty and the free replacement automatically. No confirmation of policy conditions, exclusions or evidence is required (2026-12-14), and there is no Manager approval in the normal flow:
- covered work starts at once;
- chargeable work goes to the quotation;
- missing information comes back to the technician and is never charged meanwhile.

A Manager may only correct a fact before finalization (with evidence), assess a disaster claim, record a verified warranty activation, record the factory result and register the physical replacement device.

## 2. Technician: inspection and facts

### 2.1 Report the inspection — "Hoàn thành kiểm tra"

`POST /api/technicians/me/after-sales/visits/{visitId}/inspection`:

```json
{ "report": "Biến tần báo lỗi E031, không phát điện", "noFaultFound": false, "stayOnSite": true,
  "items": [ { "assetId": "…", "description": "Biến tần không phát điện", "diagnosis": "Lỗi bo công suất",
               "faultCode": "INVERTER_NO_OUTPUT", "cause": "Lỗi linh kiện do nhà sản xuất", "repairMethod": "OFF_SITE", "requiredParts": null } ] }
```

- `repairMethod` is `ON_SITE`, `OFF_SITE` or `REPLACEMENT`. It is required for the decision; without it the item is `INSUFFICIENT_INFORMATION`.
- `faultCode` is a registered code (`GET /api/technicians/me/after-sales/diagnostic-faults?scope=…`). An unlisted fault is sent as `"unresolved": true` plus `observedCondition`.
- At least one visit photo must be added first (`POST …/visits/{visitId}/evidence`).
- The backend decides every item immediately. The response is the visit, with `items[].entitlementOutcome`:
  - everything covered → READY_FOR_WORK;
  - something chargeable → AWAITING_QUOTATION;
  - information missing → stays AWAITING_DECISION.

### 2.2 Warranty context

`GET /api/technicians/me/after-sales/visits/{visitId}/warranty-context` returns:
- the devices with their original warranty and replacement terms;
- `requestRevision` (send it as `expectedRevision`);
- `purchasedPackages` (§7);
- per item: `evaluation` (candidates with conditions, exclusions and missing conditions), `replacementEligibilityResult` / `replacementEvaluation`, `entitlementOutcome` and `missingInformation`.

### 2.3 Record a fact (optional)

Optional since 2026-12-14: eligibility never waits for a fact. Do not prompt the technician to confirm CONDITIONS / EXCLUSIONS / EVIDENCE / DEFECT_CAUSE / REPLACE_* before a decision. Record a fact only to report what the inspection established — `EXCLUSIONS=APPLIES`, `CONDITIONS=NOT_SATISFIED`, `DEFECT_CAUSE=NOT_PRODUCT_DEFECT`, `REPLACE_*` against, or `EVIDENCE=INSUFFICIENT` — which makes the item NOT_ELIGIBLE (or missing evidence). Route, body and errors unchanged.

`POST /api/technicians/me/after-sales/visits/{visitId}/items/{itemId}/facts`:

```json
{ "warrantyType": "MANUFACTURER", "fact": "CONDITIONS", "outcome": "SATISFIED", "evidenceIds": ["…"], "reason": "Tem bảo hành nguyên vẹn", "expectedRevision": 5 }
```

| `fact` | `outcome` | Notes |
|---|---|---|
| `CONDITIONS` | `SATISFIED` / `NOT_SATISFIED` | Policy conditions of the snapshot |
| `EXCLUSIONS` | `NOT_APPLICABLE` / `APPLIES` | `APPLIES` → NOT_ELIGIBLE |
| `EVIDENCE` | `SUFFICIENT` / `INSUFFICIENT` | `SUFFICIENT` needs `evidenceIds` (rows of the request's `evidence[]`) |
| `DEFECT_CAUSE` | `PRODUCT_DEFECT` / `NOT_PRODUCT_DEFECT` | Free replacement (MANUFACTURER); `PRODUCT_DEFECT` needs `evidenceIds` |
| `REPLACE_CONDITIONS` | `SATISFIED` / `NOT_SATISFIED` | Free replacement conditions |
| `REPLACE_EXCLUSIONS` | `NOT_APPLICABLE` / `APPLIES` | Free replacement exclusions |

- Response: the warranty context after the automatic decision.
- Errors:
  - 400 `AFTER_SALES_VALIDATION_FAILED`;
  - 400 `AFTER_SALES_REASON_REQUIRED`;
  - 409 `AFTER_SALES_STALE_REVISION` (`details.currentRevision`);
  - 409 `AFTER_SALES_INVALID_STATE` (the item is not open, or the snapshot states no such fact);
  - 409 `AFTER_SALES_REPLACEMENT_ENTITLEMENT_FINALIZED` (final after the failed repair, no reopening);
  - 404 `SERVICE_VISIT_NOT_FOUND`.

### 2.4 Other technician actions

- **Correct the fault or method:** `PUT …/visits/{visitId}/items/{itemId}/diagnosis` `{ "faultCode", "unresolved", "observedCondition", "cause", "diagnosis", "repairMethod" }`.
  - Decided automatically afterwards; earlier facts of the item are superseded.
  - Also used for an item marked `diagnosisState: CORRECTION_REQUIRED` (e.g. an item recorded before structured diagnosis on a contract with a warranty schedule).
- **Re-run the evaluation:** `POST …/visits/{visitId}/entitlement-evaluation` (no body) → `data: [{ itemId, outcome, coverage, explanation, reasons, missingInformation }]`. Use it after a warranty activation was recorded, or for a request created before this release.
- **Preview (nothing stored):** `POST …/visits/{visitId}/warranty-evaluation` `{ "assetId", "faultCode" }`.
- **Fault found during repair:** `POST …/visits/{visitId}/supplementary-items`. Decided automatically; the repair continues.

## 3. Outcome per item

| `entitlementOutcome` | Label (suggested) | Technician action |
|---|---|---|
| `DECIDED` + free `coverage` | "Được bảo hành" | Start the work |
| `DECIDED` + `CHARGEABLE` | "Không thuộc bảo hành" + reasons | Quotation (unchanged) |
| `INSUFFICIENT_INFORMATION` | "Cần bổ sung thông tin" + `missingInformation` | Genuinely missing data only: add visit photos, the repair method, or wait for a verified warranty start (re-run the evaluation). An unlinked device needs an equipment-record correction: report it to the office. |
| `DIAGNOSIS_UNRESOLVED` | "Chưa xác định mã lỗi" | Correct the diagnosis |
| `AWAITING_CLAIM_DECISION` | "Chờ đánh giá yêu cầu bảo vệ thiên tai" | None |
| `LEGACY_DECISION_REQUIRED` | "Hợp đồng cũ — chờ quyết định" (historical contracts only) | None |

Notification: `WARRANTY_INFORMATION_REQUIRED`. Never show "chờ Quản lý duyệt".

## 4. Chargeable work (conditional)

Unchanged:
1. The technician quotes (`POST /api/technicians/me/after-sales/requests/{requestId}/quotations`).
2. The customer agrees and pays.
3. The request becomes READY_FOR_WORK.

Covered and chargeable items can share one request; covered work is never priced.

## 5. Work actions and timing

| Action | Route | Label |
|---|---|---|
| Same-visit repair after an inspection with `stayOnSite` | `POST …/visits/{visitId}/continue-repair` `{ "partsAvailable": true }` | **"Bắt đầu làm"** (was "Sửa luôn") |
| Finish repair / rework | `POST …/visits/{visitId}/work-report` | **"Hoàn thành sửa chữa"** |
| Finish maintenance | `POST …/visits/{visitId}/work-report` | **"Hoàn thành bảo trì"** |
| Finish inspection | `POST …/visits/{visitId}/inspection` | **"Hoàn thành kiểm tra"** |

- **No estimated completion time.** `estimatedMinutes` is accepted from older apps and ignored; remove the input.
- **`continue-repair` needs:**
  - READY_FOR_WORK (409 `AFTER_SALES_PAYMENT_REQUIRED`);
  - parts available (409 `AFTER_SALES_PARTS_UNAVAILABLE`);
  - the visit's reserved interval not ended (409 `AFTER_SALES_REPAIR_TIME_INSUFFICIENT`).
- The actual start is recorded at "Bắt đầu làm"; the actual completion at the work report.
- **Unsuccessful work:** completing a visit does not mean the repair succeeded. `work-report` `results[]` lists only the items actually completed (`{ "itemId", "workResult", "partsUsed" }`; it may be empty), and `findingNote` explains the failure. Items left out stay AUTHORIZED, the request returns to READY_FOR_WORK (another visit or an off-site pickup), and nothing is recorded as repaired.
- **On-site free replacement** (method REPLACEMENT on a covered item), in `work-report.replacements[]`:

  ```json
  { "replacedAssetId": "…", "productId": "…", "serialNumber": "JK2412…", "specifications": "550 W", "manufacturer": null, "model": null }
  ```

  - The free replacement is **the same catalog product as the replaced device**: `productId` may be omitted (it defaults to the original's), and another product is refused. A discontinued (inactive) product is still accepted; only a missing or deleted original product blocks. Manufacturer and model come from the catalog; typed values must match. Show the original's product read-only (no product picker).
  - The serial must not be registered or approved for another device.
  - Errors:
    - 409 `AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED` (`details.reason`: `ORIGINAL_PRODUCT_UNKNOWN` = the original row has no catalog product; `ORIGINAL_PRODUCT_UNAVAILABLE` = the product left the catalog; report it to the office, never substitute);
    - 409 `AFTER_SALES_REPLACEMENT_PRODUCT_INCOMPATIBLE` (another product, or typed manufacturer/model not the product's);
    - 409 `AFTER_SALES_DUPLICATE_SERIAL`.
  - A paid replacement with a `productId` needs a catalog product of the same equipment type (409 `SERVICE_QUOTATION_PRODUCT_UNAVAILABLE` if not in the catalog).
  - The new asset keeps the original warranty dates (WARRANTY funding) and is PENDING_ACCEPTANCE until the customer accepts.

## 6. Off-site repair and replacement

1. **Pickup:** `POST …/visits/{visitId}/pickup-receipts` (AUTHORIZED items only).
   - The free-replacement entitlement of each device is evaluated and stored now, at the incident date.
   - The customer acknowledges with `POST /api/customers/me/after-sales/pickup-receipts/{receiptId}/acknowledge`.
2. **Factory result** (recorded by the Manager), on `equipmentPickups[].items[]`:

   | Result | Customer notification | Next |
   |---|---|---|
   | REPAIRED | `EQUIPMENT_READY_FOR_RETURN` | Book the reinstallation of the original |
   | NOT_REPAIRED, entitled (`replacementFunding` WARRANTY, `replacementBlocker` AWAITING_REPLACEMENT_DEVICE) | `FREE_REPLACEMENT_ENTITLED` | When the replacement (the same product) is registered and at SmartSolar: `EQUIPMENT_REPLACEMENT_APPROVED` ("thiết bị thay thế … đã được ghi nhận…") or `EQUIPMENT_READY_FOR_RETURN` → book the replacement installation |
   | NOT_REPAIRED, not entitled (final) | `EQUIPMENT_NOT_REPAIRED` | Unrepaired return (`UNREPAIRED_RETURN_AUTHORIZED`) |
   | NOT_REPAIRED, information missing (`ENTITLEMENT_INFORMATION_REQUIRED`) | "đang xác minh điều kiện đổi mới"; technician `FREE_REPLACEMENT_INFORMATION_REQUIRED` | The technician records the replacement facts (2.3) |

   - The entitlement date is the incident date: a factory repair that ends after the replacement period keeps the entitlement.
   - A failure never creates the entitlement, and a finalized entitlement never changes.
3. **Customer books:** `POST /api/customers/me/after-sales/requests/{requestId}/equipment-return-booking` `{ "pickupItemIds": [ … ], "preferredStartsAt": "…", "note": "…" }` (items with `canBookReturn: true`).
4. **Return / replacement installation visit:** `POST …/visits/{visitId}/pickup-items/{pickupItemId}/return` `{ "returnedSerialNumber", "returnPhotoFileId", "serialLabelPhotoFileId", "note" }`.
   - Exactly the original serial (repaired / unrepaired) or the registered replacement serial; anything else → 409 `AFTER_SALES_SERIAL_MISMATCH` (audited).
   - For a replacement: a new asset PENDING_ACCEPTANCE with the catalog `productId`, `replacesAssetId` = the old asset, the original warranty dates and line, and `replacementFunding` WARRANTY. The old asset keeps its history.
   - Then "Hoàn thành sửa chữa" and the customer's acceptance.
5. **New device when not entitled — existing Flow 2:** during the unrepaired-return visit, `POST …/visits/{visitId}/pickup-items/{pickupItemId}/replacement-purchase` → `{ "surveyRequestId", "appointmentId", … }`.
   - Continue with the Flow 2 on-site survey → quotation → contract → signing → payment → installation → acceptance.
   - No pre-survey, no purchase inside after-sales, no new payment mechanism.

## 7. Purchased packages (Technician and Customer)

- **Customer:**
  - installation warranty `GET /api/customers/me/after-sales/installations/{projectId}/warranty` → `assets[]` (original warranty per device) and `subscriptions[]`;
  - request detail `GET /api/customers/me/after-sales/requests/{requestId}` → `purchasedPackages[]`;
  - contract warranty schedule `GET /api/customers/me/contracts/{contractId}/warranty-schedule` → original warranty and free replacement (frozen, unchanged).
- **Technician:** warranty context → `purchasedPackages[]`; `GET /api/technicians/me/after-sales/projects/{projectId}/panel-coverage` (sale eligibility).

Each package carries `packageName`, `kind`, `status`, `paidAt`, `startsAt`, `coverageStartsAt`, `endsAt`, `coveredUnits`, `coveredPanels[]` (serial, units, asset status), `renewsSubscriptionId`, **`entitlementState`** and **`waitingPeriodEndsAt`**:

| `entitlementState` | Show as |
|---|---|
| `PENDING_PAYMENT` | Chờ thanh toán |
| `NOT_YET_EFFECTIVE` | Đã mua, chưa hiệu lực |
| `WAITING_PERIOD` | Trong thời gian chờ đến {waitingPeriodEndsAt} |
| `ACTIVE` | Đang hiệu lực |
| `EXPIRED` | Hết hạn |
| `INACTIVE` | Không hiệu lực |

Only ACTIVE is cover in force.

Keep three sections: Bảo hành gốc, Đổi mới miễn phí, Gói dịch vụ đã mua. Never add a package period to the manufacturer warranty, and show only the listed panels:
- disaster protection: the whole eligible panel set;
- warranty extension: one panel.

## 8. Customer app progress and wording

- **Progress:** `stage` / `stageStep` / `stageDetail` on both the request list and the detail (identical values; never compute them in the app). The steps are 1 Kiểm tra → 2 Sửa chữa → 3 Nghiệm thu, with "Báo giá" / "Thanh toán" only when `stageDetail` is QUOTATION / CUSTOMER_APPROVAL_AND_PAYMENT.
- **Items:** `coverage`, `coverageReason`, `entitlementOutcome`, `coveredRemedies` / `payableRemedies`. While `INSUFFICIENT_INFORMATION`, show "Kỹ thuật viên đang bổ sung thông tin bảo hành". Never show a price or "chờ quản lý duyệt" meanwhile.
- **Notifications:** `COVERAGE_DECIDED`, `FREE_REPLACEMENT_ENTITLED`, `EQUIPMENT_NOT_REPAIRED`, `EQUIPMENT_READY_FOR_RETURN`, `EQUIPMENT_REPLACEMENT_APPROVED` (code kept for compatibility; show it as "Đã có thiết bị thay thế — đặt lịch lắp đặt", never "đã duyệt"), `UNREPAIRED_RETURN_AUTHORIZED`.

## 9. Removed / deprecated

- The estimate input of "Sửa luôn".
- "Chờ Quản lý duyệt bảo hành", "Chờ duyệt đổi mới", "Đề xuất thay thế có phí".
- Waiting for a Manager coverage decision.
- Free-text manufacturer/model and any product picker for a free replacement on structured items: it is always the original device's product.

## 10. Technician installation: equipment ↔ warranty line (Flow 2)

Routes:
- `POST /api/technicians/me/installation-projects/{projectId}/assets`;
- `POST /api/technicians/me/installation-projects/{projectId}/assets/serial-batch`;
- `PUT /api/technicians/me/installation-projects/{projectId}/assets/{assetId}` (correction).

- Each device is linked to the contract's manufacturer warranty line of the same catalog product. This is what after-sales evaluates later.
- **New validation** (400 `INSTALLATION_ASSET_PRODUCT_VALIDATION_FAILED`, field `assets[i].productId` / `productId`):
  - a BATTERY asset must name a BATTERY catalog product and a METER asset a METER product (panels and inverters were already checked); an OTHER asset may not name tracked equipment;
  - when the contract has a manufacturer warranty line for the device's equipment type, the device must name its catalog product ("A BATTERY of this contract must reference its catalog product…").
- **Correction:** changing a device's product relinks it to the warranty line of the new product, with that line's contractual duration (audited).

### 10.1 Signed equipment — no substitution after signing (owner decision 2026-12-14)

After both parties signed, the installed equipment is exactly the contract's: catalog product, type, manufacturer, model and quantity. Other serials of the contracted product are fine. If the contracted equipment is missing, the installation waits; nobody can approve another product.

| Step | Rule | Error |
|---|---|---|
| Register (`…/assets`, `…/assets/serial-batch`) | Each panel / inverter / battery / meter names a contracted product of its type | 409 `INSTALLATION_EQUIPMENT_NOT_CONTRACTED` (`assets[i].productId`) |
| | Units per product ≤ contracted quantity | 409 `INSTALLATION_ASSET_QUANTITY_EXCEEDED` (`product:{id}`) |
| | Manufacturer and model = the catalog product's | 400 `INSTALLATION_ASSET_PRODUCT_VALIDATION_FAILED` (`manufacturer` / `model`) |
| Correct (`PUT …/assets/{assetId}`) | Same rules; lowering or moving back to a contracted product is always allowed | Same codes |
| Report completion (`POST …/completion-report`) | Exactly the contracted quantity of every contracted product, nothing else tracked | 409 `INSTALLATION_CONTRACTED_EQUIPMENT_MISMATCH`, `details.differences[]` (`productId`, `productType`, `name`, `contractedQuantity`, `installedQuantity`) |
| Customer acceptance (`POST /api/customers/me/installation-projects/{projectId}/acceptance`) | Same re-check | Same 409 |

- **Removed:** the Manager route `POST /api/installation-projects/{projectId}/equipment-substitution/approve` (now 404) and the codes `INSTALLATION_SUBSTITUTION_APPROVAL_REQUIRED` / `INSTALLATION_NO_SUBSTITUTION`. The customer notification `EQUIPMENT_SUBSTITUTION_RECORDED` is no longer sent; keep displaying old ones.
- **`equipmentComparison.status`** (installation views):
  - `MATCHES`;
  - `NOT_COMPARABLE`;
  - **`CONTRACT_MISMATCH`** (new, replaces `SUBSTITUTION_APPROVAL_REQUIRED`: install the contracted equipment);
  - `SUBSTITUTION_APPROVED` (completed installations only; history);
  - `NOT_CHECKED_AT_HANDOVER`.
- **`approvalRelevant`** on the contracted-equipment list keeps its name; it now means "a difference blocks completion" and is true for panels, inverters, batteries and meters.
- **Historical approvals are audit-only (Option B):** an open installation never gets an exception for a substitution approved before this release. It completes only with exactly the contracted equipment; the old approval is shown as history. Completed installations are untouched.
- **App changes:**
  - product picker limited to the contract's products of the selected type, with manufacturer / model prefilled read-only;
  - show the remaining contracted quantity per product;
  - show the error messages and `differences`;
  - remove any substitution wording;
  - customer app: show `CONTRACT_MISMATCH` as "Thiết bị lắp đặt khác hợp đồng — SmartSolar sẽ lắp đúng thiết bị đã ký".

### 10.2 Catalog equipment in quotations and contracts (Technician app)

- **Issuing the cart** (`POST /api/technician/quotations/{quotationId}/issue`) needs at least one catalog **equipment** line: solar panel, inverter, battery or meter.
  - Labor, transport, services and materials may be added, but alone they are not an installation.
  - Error: 409 `QUOTATION_EQUIPMENT_REQUIRED` (`details.requiredTrackingKind: "EQUIPMENT"`, `details.equipmentTypes`).
- **Finalizing the contract** (`POST /api/technician/contracts/{contractId}/technical-review/submit`) re-checks the same rule on the contract's quotation (409 `CONTRACT_EQUIPMENT_REQUIRED`): revise the quotation through the cart.
- **Replacement purchase of one device** (Flow 2 from an unrepaired return) is valid. Completion then needs only the contracted device; the "one panel and one inverter" requirement now applies only to historical contracts without catalog equipment.
- Flow 3 repair quotations are unchanged.

## 11. Individual customers only (B2C)

SmartSolar serves individual customers only.

- **Customer app — create profile:** `POST /api/customers/me` body is now `{ "note": "…" }`.
  - `customerType`, `companyName` and `taxCode` are removed. Old app versions that still send them are not refused: the values are ignored and not stored.
  - Response unchanged: `{ "customerId" }`.
  - Remove the Cá nhân / Doanh nghiệp selector and the company name / tax code inputs, labels and filters.
- **Technician app — contract supplement** (`PUT /api/technician/contracts/{contractId}/technical-review/supplement`):
  - The keys `companyName`, `businessName`, `enterpriseName`, `taxCode`, `taxNumber`, `businessRegistrationNumber` and `representativeName` / `representativeTitle` / `representativePosition` / `representativePhone` / `representativeEmail` are refused (400 `VALIDATION_FAILED`, `details.supplement`).
  - Remove these suggestions from the supplement editor; keep `identityNumber` (CCCD, 12 digits) and the site / contact particulars.
  - An unsigned draft that still holds such keys loses them automatically at finalization (key names audited). Signed contracts never change.
- **Kept everywhere:**
  - the individual's name (from the account), CCCD, phone, email, addresses and property sites;
  - SmartSolar's own legal identity on the contract (company name, tax code, address, authorized signatory) and manufacturer names.
- Regenerate API types: `CustomerType` no longer exists.

## 12. Warranty source of installed equipment, substitutions and known blockers

- **Warranty source:** a device's warranty in after-sales comes from the contract warranty line of its catalog product, linked at installation (§10).
  - Its dates start at the customer's acceptance with the contractual (or catalog) duration.
  - Purchased packages are separate (§7) and never change it.
- **Substitution is not supported** (§10.1), so every newly installed tracked device is a contracted product with its warranty line.
- **Historical substituted devices** (handed over under an approval made before 2026-12-14) have no warranty line. They keep their catalog duration dates and show `INSUFFICIENT_INFORMATION` in after-sales, with no free replacement and no retroactive change. The apps show the outcome as returned and never compute a warranty.
- **Historical unlinked devices** (registered before the mapping fix) stay `INSUFFICIENT_INFORMATION`. There is no manual linking.
- **Free replacement blocked:** `AFTER_SALES_REPLACEMENT_PRODUCT_BLOCKED` when the original device has no catalog product or its product was deleted. Report it to the office.
- **Warranty activation** is recorded once; there is no correction.

## 13. Database migration and deployment order (B2C)

- Migration `20261213142632_RemoveCorporateCustomerFields` (prepared, NOT applied) drops `customer.customer_type`, `company_name` and `tax_code`. All their values are lost.
- Measure the loss first with `guides/sql/B2C_CORPORATE_CUSTOMER_AUDIT_READONLY.sql` (read-only).
- Apply only after the older API build no longer serves the database, and together with the new backend (which stays not-ready until its migrations are applied).
- The apps need no migration step; old app versions keep working (the removed fields are ignored).

## 14. Manual tests and deferred test errors

- Manual scenarios: Web handoff §13 (44 scenarios, not executed). Mobile-relevant ones are 1–4, 6–14, 17, 23, 25–28, 31–38 and 41–43.
- Backend test project: it does not compile until the Unit Test phase updates the B2C test files and the substitution tests (full list in Web handoff §17). The production projects build.


## 15. Final business consolidation (delta, backend 2026-12-14, after `2beb9d4`)

Audited against Mobile `iNguyenQuocDoan/Smart-Solar-Mobile@40398f8` (2026-12-13). Nothing here is applied to the app.

### 15.1 Disaster protection — no Manager approval

- The customer reports the damage as before (`disasterType`, `incidentOccurredAt`). The technician inspects, records the diagnosis and adds visit photos; the backend then decides the claim automatically:
  - `claim.status` `APPROVED` (eligible; support applied to the repair quotation) or `NOT_ELIGIBLE` (+ `decisionReason`; the repair continues under another warranty or as chargeable work);
  - without visit photos the claim stays `SUBMITTED` and the item is `INSUFFICIENT_INFORMATION` with `missingInformation: ["DISASTER_PROTECTION: visit evidence (photos) of the damage"]`.
- `AWAITING_CLAIM_DECISION` is no longer returned (keep the label only for history). `POST /api/manager/after-sales/requests/{id}/claim-decision` was removed (404).
- Customer: notification `CLAIM_DECIDED` comes from the backend. `POST /api/customers/me/after-sales/requests/{id}/reconsideration` remains only for a claim rejected before this release.

**Files:** `src/lib/diagnosis.ts` (line 119 `DISASTER_CLAIM_PENDING` → "Chờ ảnh hiện trạng thiệt hại"; lines 107–109 `*_UNCONFIRMED` are history labels), `src/lib/notifications.ts` (`CLAIM_DECIDED` → "Đã có kết quả xét hỗ trợ thiên tai tự động").

### 15.2 Technician diagnosis — no approval step

`src/components/visit/DiagnosisForm.tsx` lines 239–243: remove "Quản lý duyệt cách này rồi mới mang thiết bị đi hoặc thay thiết bị." The backend decides the warranty automatically from the submitted diagnosis (equipment, fault code, method, photos); the method is accepted with that decision. Recording facts (`…/items/{itemId}/facts`) stays optional (§2.3).

### 15.3 Free replacement, packages, maintenance

- Free replacement: same catalog product as the original, new serial, original warranty dates, same contract; no payment and no customer choice. Buying new equipment uses the existing `POST …/visits/{visitId}/pickup-items/{pickupItemId}/replacement-purchase` (Flow 2).
- Disaster coverage is CONTRACT-SCOPED (owner decision 2026-12-14): a free replacement takes over the original's coverage at the customer's acceptance (same contract, same term, no duplicate). A panel bought through Flow 2 belongs to its new contract and may buy its own disaster protection there; the original's paid coverage stays recorded on the original (history) and never moves across contracts. No transfer, refund or compensation is offered.
- Packages (unchanged): disaster protection for every eligible panel of the contract (`src/lib/packages/rules.ts` already sends no `quantity` / `targetAssets`), warranty extension exactly one serialised panel, renewal with `renewsSubscriptionId`. `MAINTENANCE` package kinds are history only (`RETIRED_BUNDLED_KIND`).
- One-time maintenance (unchanged): inspection items are decided automatically; chargeable items are quoted with the existing technician quotation; a fault found during maintenance stays on the same request.

### 15.4 Removed

`GET /api/administrative-units/legacy-lookup` (no Mobile usage found).
