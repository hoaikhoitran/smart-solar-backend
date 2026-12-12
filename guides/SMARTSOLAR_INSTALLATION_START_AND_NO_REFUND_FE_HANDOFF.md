# SmartSolar — Simplified Installation Start & No Refund — FE Handoff (Web + Mobile)

- **Backend:** branch `feat/warranty-extension`, on top of Business V4 (`20f05cf`).
- **Migration:** `20261212060559_SimplifiedInstallationStartAndNoRefund`.
- **Scope:**
  - this change set only;
  - everything else stays as in `SMARTSOLAR_CONTRACT_AND_CASH_PAYMENT_V4_FE_HANDOFF.md` (signing, 30/70, technician cash).
- **Unchanged conventions:**
  - envelope `{ isSuccess, traceId, data, error: { code, message, details, fieldErrors } }`;
  - JSON camelCase;
  - status codes follow `error.code`:
    - `*_NOT_FOUND` → 404;
    - `*VALIDATION*` → 400;
    - `FORBIDDEN` / `AUTH_FORBIDDEN` / `FILE_UPLOAD_NOT_ALLOWED` → 403;
    - retired routes → 410 `ENDPOINT_RETIRED` with `details.replacement`;
    - other business codes → 409.

---

## 1. What changed

| Before | Now |
|---|---|
| After the contract was signed, a **Manager approved the installation readiness** (4 readiness items and an approve/reject decision) before the technician could start | **No Manager readiness approval.** The technician starts when the contract is signed by both parties, the 30 % deposit is verified, the survey is still valid, the legal documents the survey requires are recorded, and the technician **confirms on site** that the site is safe and matches the survey |
| EVN, PCCC and structural documents were mandatory for every project | The **technician's survey** says which legal documents this site needs (`requiredPermits`): only those are required |
| Survey: structure and electrical assessed | Survey also records **fire safety (PCCC)**, construction safety, inverter location and the legal documents; a conditional conclusion must be **confirmed** by the technician before the contract is finalized |
| Failed paid repair → refund computed, Sales settled it; duplicate payment → `REFUND_REQUIRED` + "refund request" | **SmartSolar does not refund in the application.** Money received but not applied is only *recorded* (unapplied ledger); refund screens and routes are retired |

The official flow:
1. survey;
2. technician assessment;
3. quotation;
4. customer agrees;
5. technician finalizes the contract;
6. customer signs;
7. Manager countersigns, or rejects with a reason;
8. 30 % deposit;
9. dispatch / assignment (unchanged);
10. **technician confirms site safety and starts**;
11. completion report and equipment;
12. customer acceptance;
13. 70 % balance;
14. contract complete.

---

## 2. Shared reference

### 2.1 Survey fields (new; `OnSiteSurveyData`, request `OnSiteSurveyRequest`)

| Field | Values | Required to complete |
|---|---|---|
| `structuralSuitability` | `SUITABLE` / `SUITABLE_WITH_CONDITIONS` / `NOT_SUITABLE` | yes (it was already a field; now required at completion) |
| `electricalSuitability` | same | yes |
| `fireSafetySuitability` (**new**) | same — the technician's PCCC assessment, not a legal approval | yes |
| `safetyRequirements` | text ≤ 2000 — construction safety conditions found on site | yes |
| `proposedInverterLocation` | text ≤ 500 | yes |
| `requiredPermits` (**new**) | array of `GRID_CONNECTION_APPROVAL`, `FIRE_SAFETY_APPROVAL`, `STRUCTURAL_ASSESSMENT` (each at most once). `[]` = no legal document needed | yes (`[]` is a valid answer; `null` = not assessed) |
| `installationFeasibility` | `FEASIBLE` / `FEASIBLE_WITH_CONDITIONS` / `NOT_FEASIBLE` | yes |
| `feasibilityReasons` | text — required for `FEASIBLE_WITH_CONDITIONS` / `NOT_FEASIBLE` | conditional |

Consistency rule (400 `VALIDATION_FAILED`, `fieldErrors.installationFeasibility`): an assessment `NOT_SUITABLE` or `SUITABLE_WITH_CONDITIONS` cannot be concluded `FEASIBLE`.

Survey view (`GET …/onsite-survey`) has a new `conditions` object:

```json
"conditions": { "hasConditions": true, "confirmed": false, "confirmedVersion": null, "confirmedAt": null, "confirmedByUserId": null, "note": null }
```

- `hasConditions` is true for `FEASIBLE_WITH_CONDITIONS` or any `SUITABLE_WITH_CONDITIONS`.
- `confirmed` is true when there are no conditions, or the technician confirmed them for the **current** survey version. An amendment creates a new version, which must be confirmed again.

### 2.2 Start conditions (new `startConditions` object)

Returned in the staff project view (`GET /api/installation-projects/{projectId}`) and in the technician project view (`GET /api/technicians/me/installation-projects/{projectId}`):

```json
"startConditions": {
  "contractReady": true, "surveyValid": true, "surveyConditionsConfirmed": true,
  "missingDocuments": ["FIRE_SAFETY_APPROVAL"],
  "safetyCheckStatus": null, "safetyCheckedAt": null, "safetyCheckedByUserId": null, "safetyCheckNote": null,
  "blockedReason": "INSTALLATION_CHECKLIST_INCOMPLETE"
}
```

`blockedReason` is the error code the start would answer. Values, checked in this order:

| Code | Meaning | Who acts |
|---|---|---|
| `INSTALLATION_CONTRACT_NOT_PAID` | contract not signed by both parties, or deposit not verified | customer / payment |
| `INSTALLATION_SURVEY_NOT_VALID` | survey `NOT_FEASIBLE` / `NOT_SUITABLE`, or incomplete (contracts signed in the app) | technician amends the survey (before the contract) / contract change process |
| `INSTALLATION_SURVEY_CONDITIONS_NOT_CONFIRMED` | conditional survey not confirmed for its current version | technician |
| `INSTALLATION_CHECKLIST_INCOMPLETE` | a legal document the survey requires is not recorded (`missingDocuments`) | Manager records the document |
| `INSTALLATION_SITE_ISSUE_REPORTED` | the technician reported an unsafe site or a difference with the survey | technician re-assesses |
| `INSTALLATION_SITE_SAFETY_NOT_CONFIRMED` | the technician has not confirmed the site for the current assignment | technician (at the start) |
| `null` | can start | — |

`safetyCheck*` are those of the **current accepted assignment**; a reassignment needs a new confirmation.

### 2.3 Unapplied money (replaces "refunds")

`GET /api/manager/after-sales/unapplied-money?page=1&pageSize=20` (Manager / Admin) — a read-only ledger:

```json
{ "items": [ { "recordId": "…", "amount": 17100000, "reason": "Payment 4711 received but not applied: The contract was already paid by another attempt.",
  "customerUserId": "…", "paymentAttemptId": "…", "paymentAttemptItemId": null, "contractId": null, "subscriptionId": null, "quotationId": null,
  "recordedAt": "2026-12-12T09:00:00+07:00" } ], "page": 1, "pageSize": 20, "totalItems": 1, "totalPages": 1 }
```

- The `status` query parameter and the fields `status`, `approvedAmount`, `refundedAt` and `requestId` were removed.
- Nothing can be resolved here: any settlement with the customer happens outside the system.

### 2.4 Payment status

- A second successful PayOS payment of an already-paid contract is now **`REVIEW_REQUIRED`**, like a wrong amount. Its money appears in the unapplied ledger.
- **`REFUND_REQUIRED` is never written any more.** Old rows can still show it; display it like `REVIEW_REQUIRED` ("Đã nhận, chưa áp dụng").
- Unchanged and still working:
  - cancelling an unpaid attempt (`…/payment/cancel`);
  - expired or failed attempts;
  - a new attempt;
  - duplicate webhooks (no double payment).

---

## 3. Mobile — Technician app

### 3.1 Survey

- Add the inputs of §2.1:
  - fire-safety assessment;
  - construction safety requirements;
  - inverter location;
  - **legal documents needed**: multi-select of the three codes, with an explicit "Không cần giấy tờ" option sending `[]`.
- The same fields are accepted by `PUT …/onsite-survey` (draft) and `POST …/onsite-survey/amendments` (`changes`).
- `POST …/onsite-survey/complete` answers `409 ONSITE_SURVEY_INCOMPLETE`, with `details` naming the missing fields among:
  - `structuralSuitability`, `electricalSuitability`, `fireSafetySuitability`;
  - `safetyRequirements`, `proposedInverterLocation`, `requiredPermits`;
  - `feasibilityReasons`.

**Confirm the conditions** of a conditional survey (before finalizing the contract):

```
POST /api/technicians/me/appointments/{appointmentId}/onsite-survey/conditions/confirm
{ "revision": 7, "note": "Đã thay CB tổng, ảnh trong hồ sơ" }
```

- Response: the survey view with `conditions.confirmed = true`. The call is idempotent for the same version.
- Errors:
  - `400 VALIDATION_FAILED`: note missing;
  - `409 INVALID_STATE_TRANSITION`: no conditions, or `NOT_FEASIBLE`;
  - `409 ONSITE_SURVEY_STALE_REVISION`: reload;
  - `404 ONSITE_APPOINTMENT_NOT_FOUND`: not your survey.
- Allowed while the contract draft exists: it changes no survey data.

**Finalize contract** (`POST /api/technician/contracts/{id}/technical-review/submit`) has a new error: `409 CONTRACT_SURVEY_CONDITIONS_NOT_CONFIRMED` (`details.surveyVersion`, `details.confirmedVersion`). Show it with a button to confirm the conditions.

### 3.2 Start the installation (no Manager approval to wait for)

Show `startConditions.blockedReason` from the project view (§2.2). Two actions:

**Start with the on-site confirmation** (one tap, the normal case):

```
POST /api/technicians/me/installation-projects/{projectId}/start
{ "siteSafe": true, "matchesSurvey": true, "note": null }
```

- The body is optional. Without it, a confirmation already recorded for the current assignment is required; otherwise the answer is `409 INSTALLATION_SITE_SAFETY_NOT_CONFIRMED`.
- After an issue was reported, `note` is **required** (how it was resolved); without it the answer is `400 VALIDATION_FAILED`.
- `siteSafe: false` or `matchesSurvey: false` on the start answers `400`: report the issue with the safety check below.
- Response: the technician view with `status: "IN_PROGRESS"`. A repeated start is idempotent.
- Errors: every `blockedReason` code of §2.2 (409), and `404 INSTALLATION_PROJECT_NOT_FOUND` when you are not the technician of the current assignment.

**Report an unsafe site or a difference with the survey** (or re-assess):

```
POST /api/technicians/me/installation-projects/{projectId}/safety-check
{ "siteSafe": false, "matchesSurvey": true, "note": "Xà gồ mục phía Đông", "evidenceFileIds": ["…"] }
```

- `note` is required when unsafe or different.
- `evidenceFileIds` holds up to 10 verified `INSTALLATION_EVIDENCE` photos of yours.
- Effect:
  - `safetyCheckStatus` becomes `ISSUE_REPORTED`;
  - the start is refused with `INSTALLATION_SITE_ISSUE_REPORTED`;
  - Admins and the project's Manager are notified (`SITE_SAFETY_ISSUE_REPORTED`);
  - nothing in the contract or payments changes.
- Re-assessment: the same route with `siteSafe: true, matchesSurvey: true` and a note gives `CONFIRMED`, or start with the confirmation body.
- Only for `SCHEDULED` projects (`409 INSTALLATION_INVALID_STATE` otherwise).
- If the change affects the signed contract, the start stays blocked. The contract change process applies outside this screen; the signed snapshot is never edited.

### 3.3 Cash and payments

Unchanged from V4 (technician cash confirmation). Remove any "refund" wording.

## 4. Mobile — Customer app

- No refund screens: remove any "request a refund" entry point.
- A payment shown as `REVIEW_REQUIRED` (or old `REFUND_REQUIRED`) displays as "SmartSolar đã nhận khoản tiền, đang được đối soát" (no refund promise).
- Installation tracking is unchanged: the customer sees `SCHEDULED` → `IN_PROGRESS` once the technician starts.

---

## 5. Web — Manager

- **Remove the readiness screen** (approve / reject readiness, the 4 readiness items). These routes now answer **410 `ENDPOINT_RETIRED`**:
  - `GET /api/manager/installation-projects/{projectId}/readiness`;
  - `POST /api/manager/installation-projects/{projectId}/readiness`;
  - `GET /api/staff/installation-projects/{projectId}/readiness`.
- Project screen (`GET /api/installation-projects/{projectId}`):
  - show `startConditions` (§2.2);
  - show the checklist, which now holds **only the legal documents**, with `isRequired` set from the survey. Older projects can still list the retired readiness items: show them read-only as history; they never block.
- **Record a legal document** (unchanged route, Manager):

  ```
  PUT /api/installation-projects/{projectId}/checklist/{itemId}
  { "revision": 5, "isRequired": true, "status": "SATISFIED", "evidenceFileId": "<verified PROJECT_DOCUMENT>", "note": "Giấy phép PCCC số …" }
  ```

  Errors:
  - `409 INSTALLATION_PREREQUISITE_MANDATORY`: a document the survey requires cannot be made optional;
  - `409 INSTALLATION_PREREQUISITE_EXEMPTION_NOT_AUTHORIZED`: `NOT_APPLICABLE` without an approved rule;
  - `400 INSTALLATION_EXEMPTION_EVIDENCE_REQUIRED`;
  - `400 INSTALLATION_CHECKLIST_WAIVER_REASON_REQUIRED`.
- Contract review and countersignature are unchanged (V4). The signing package can now list the blocker `SURVEY_CONDITIONS_NOT_CONFIRMED`.
- Notifications:
  - new: `SITE_SAFETY_ISSUE_REPORTED` (Admins and the project's Manager);
  - removed: `INSTALLATION_READINESS_APPROVED` and `INSTALLATION_READINESS_REJECTED`.

## 6. Web — Sales / Admin / dashboards

- **Remove the refund screens.** These routes now answer **410 `ENDPOINT_RETIRED`** (`details.replacement` names the unapplied ledger):
  - `GET /api/sales/after-sales/refunds`;
  - `POST /api/sales/after-sales/refunds/{refundId}/settle`;
  - `POST /api/sales/after-sales/pickup-items/{pickupItemId}/financial-review`.
- A failed paid repair is recorded (event `PAID_REPAIR_NOT_COMPLETED`; Admins are notified):
  - the pickup item shows `financialResolutionStatus: "UNRESOLVED_PAID_REPAIR"`, read-only;
  - older items can show `REFUND_PENDING`, `REFUNDED`, `NO_REFUND_DUE` or `REQUIRES_FINANCIAL_REVIEW` as history;
  - nothing blocks the request's closure any more.
- Sales can no longer upload `PAYMENT_EVIDENCE` (`403 FILE_UPLOAD_NOT_ALLOWED`); only the Admin can, for legacy 100 % cash.
- Dashboards:
  - `GET /api/admin/after-sales/dashboard`: metrics `refunded` and `net_collected` are **removed**. `collected_total` = applied + unapplied.
  - `GET /api/admin/after-sales/dashboard/overview`: `refundRecordsByStatus` is replaced by **`unappliedPayments`** `{ "key": "UNAPPLIED_PAYMENTS", "count": 1, "amount": 17100000 }`.
  - `GET /api/admin/finance/overview`: the `refunded` bucket is **removed**; `unapplied` stays.
- Paid work cancellation stays refused (`409 AFTER_SALES_PAID_CANCELLATION_UNSUPPORTED`). The message now says that SmartSolar does not support refunds in the application.

---

## 7. Retired / changed routes

| Route | Now |
|---|---|
| `GET` / `POST /api/manager/installation-projects/{id}/readiness`, `GET /api/staff/installation-projects/{id}/readiness` | 410 → use `startConditions` |
| `GET /api/sales/after-sales/refunds`, `POST …/refunds/{id}/settle`, `POST …/pickup-items/{id}/financial-review` | 410 → unapplied ledger (read only) |
| `POST /api/technicians/me/installation-projects/{id}/start` | optional body `{ siteSafe, matchesSurvey, note }`; new 409 codes (§2.2) |
| **new** `POST /api/technicians/me/installation-projects/{id}/safety-check` | site safety check / issue report |
| **new** `POST /api/technicians/me/appointments/{appointmentId}/onsite-survey/conditions/confirm` | confirm conditional survey |
| `GET /api/manager/after-sales/unapplied-money` | `status` filter and refund fields removed |

## 8. Checklist

- **Mobile technician:**
  - add the new survey inputs, including the legal documents multi-select;
  - add the conditions confirmation;
  - replace "waiting for Manager readiness" with the start conditions;
  - one-tap **Start (site safe)**;
  - add **Report site issue** with photos.
- **Mobile customer:** no refund wording; `REVIEW_REQUIRED` shown as reconciliation.
- **Manager web:**
  - remove readiness approval;
  - documents-only checklist driven by the survey;
  - show `startConditions`;
  - handle the new notification.
- **Sales / Admin web:**
  - remove refund screens;
  - unapplied ledger read-only;
  - dashboard fields updated;
  - no Sales payment-evidence upload.
