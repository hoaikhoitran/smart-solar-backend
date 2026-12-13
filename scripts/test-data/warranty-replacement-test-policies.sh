#!/usr/bin/env bash
# SmartSolar — TEST-ONLY data preparation: independent free-replacement terms for TEST-PANEL-5K, TEST-INVERTER-5K and TEST-BATTERY-5K.
#
# What it does, through the public API only (no SQL, no direct row edits):
#   1. finds each TEST product by SKU and its ACTIVE manufacturer warranty policy;
#   2. creates ONE new DRAFT version of that policy that keeps every warranty term of the active version (duration, start rule, provider,
#      conditions, exclusions, evidence, source, fault list and treatments) and adds:
#        replacementDurationMonths = 2 (the version's start rule — INSTALLATION_ACCEPTANCE — is the start of the period),
#        replacement-eligible faults: PANEL_CELL_HOTSPOT | INVERTER_HARDWARE_ALARM, INVERTER_NO_OUTPUT | BATTERY_BMS_FAULT (only these; every other
#        COVERED fault stays repair-only), replacement conditions and exclusions as agreed by the owner, and REPLACEMENT in the remedy scope
#        (the API requires REPLACEMENT and a replacement period together);
#   3. activates the draft ONLY with --activate and a MANAGER token (the owner must approve activation first).
# The installation workmanship policy is never touched (no independent replacement period for INSTALLATION_WORKMANSHIP).
#
# Idempotent: an ACTIVE version that already has these exact terms is left alone; a DRAFT that already has them is reused (not duplicated);
# a DRAFT with different content stops the script (it is somebody's work in progress: resolve it by hand).
# Stops without changing anything when a TEST product, its active policy or an eligible fault code is missing, or when an eligible fault is not
# already a COVERED fault of the active version (adding warranty scope is an owner decision, not data preparation).
#
# Usage (TEST environment only):
#   SMARTSOLAR_TARGET_ENV=TEST SMARTSOLAR_API_BASE=https://<test-api-host> SMARTSOLAR_ADMIN_TOKEN=<admin jwt> \
#     scripts/test-data/warranty-replacement-test-policies.sh            # dry run: prints what it would do
#   ... --apply                                                           # creates the drafts
#   ... SMARTSOLAR_MANAGER_TOKEN=<manager jwt> ... --apply --activate     # also activates them (after owner approval)
# Requires curl and jq.
set -euo pipefail

APPLY=false
ACTIVATE=false
for arg in "$@"; do
  case "$arg" in
    --apply) APPLY=true ;;
    --activate) ACTIVATE=true ;;
    *) echo "Unknown argument: $arg" >&2; exit 2 ;;
  esac
done

[[ "${SMARTSOLAR_TARGET_ENV:-}" == "TEST" ]] || { echo "Refusing to run: set SMARTSOLAR_TARGET_ENV=TEST (this script is for the TEST environment only)." >&2; exit 2; }
: "${SMARTSOLAR_API_BASE:?Set SMARTSOLAR_API_BASE to the TEST API base URL}"
: "${SMARTSOLAR_ADMIN_TOKEN:?Set SMARTSOLAR_ADMIN_TOKEN (an ADMIN access token of the TEST environment)}"
if $ACTIVATE; then
  $APPLY || { echo "--activate needs --apply." >&2; exit 2; }
  : "${SMARTSOLAR_MANAGER_TOKEN:?--activate needs SMARTSOLAR_MANAGER_TOKEN (a MANAGER access token)}"
fi
command -v jq >/dev/null || { echo "jq is required." >&2; exit 2; }

BASE="${SMARTSOLAR_API_BASE%/}"
REPLACEMENT_MONTHS=2
REPLACEMENT_CONDITIONS="Lỗi do nhà sản xuất được xác nhận; số serial hợp lệ; có đủ bằng chứng; đáp ứng điều kiện đổi mới."
REPLACEMENT_EXCLUSIONS="Hư hỏng do tác động vật lý; thiên tai; ngập nước; sét đánh; tự ý sửa chữa hoặc sửa chữa bởi bên không được ủy quyền."

# SKU → space-separated replacement-eligible fault codes.
declare -a SKUS=(TEST-PANEL-5K TEST-INVERTER-5K TEST-BATTERY-5K)
eligible_for() {
  case "$1" in
    TEST-PANEL-5K) echo "PANEL_CELL_HOTSPOT" ;;
    TEST-INVERTER-5K) echo "INVERTER_HARDWARE_ALARM INVERTER_NO_OUTPUT" ;;
    TEST-BATTERY-5K) echo "BATTERY_BMS_FAULT" ;;
  esac
}

api() { # method path token [body]
  local method="$1" path="$2" token="$3" body="${4:-}"
  local args=(-sS -X "$method" "$BASE$path" -H "Authorization: Bearer $token" -H "Accept: application/json")
  [[ -n "$body" ]] && args+=(-H "Content-Type: application/json" --data-binary "$body")
  local response; response="$(curl "${args[@]}")"
  if [[ "$(jq -r '.isSuccess // false' <<<"$response")" != "true" ]]; then
    echo "API $method $path failed: $(jq -c '.error // .' <<<"$response")" >&2
    return 1
  fi
  jq -c '.data' <<<"$response"
}

# The terms this script wants on a version, as a canonical JSON value (used for the idempotency comparison).
wanted_terms() { # policyJson eligibleCodes
  jq -c --argjson months "$REPLACEMENT_MONTHS" --arg cond "$REPLACEMENT_CONDITIONS" --arg excl "$REPLACEMENT_EXCLUSIONS" --arg codes "$2" '
    {model: "INDEPENDENT", months: $months, cond: $cond, excl: $excl, eligible: ($codes | split(" ") | sort)}' <<<"$1"
}
current_terms() { # policyJson
  jq -c '{model: .replacementTermsModel, months: .replacementDurationMonths, cond: .replacementConditions, excl: .replacementExclusions,
          eligible: ([.faults[] | select(.replacementEligible) | .code] | sort)}' <<<"$1"
}

for sku in "${SKUS[@]}"; do
  codes="$(eligible_for "$sku")"
  echo "== $sku (replacement-eligible: $codes)"

  product="$(api GET "/api/admin/products?search=$sku&status=ALL&page=1&pageSize=20" "$SMARTSOLAR_ADMIN_TOKEN" | jq -c --arg sku "$sku" '[.items[] | select(.sku == $sku)] | first // empty')"
  [[ -n "$product" ]] || { echo "   STOP: product $sku not found." >&2; exit 1; }
  product_id="$(jq -r '.id' <<<"$product")"

  for code in $codes; do
    found="$(api GET "/api/admin/warranty/diagnostic-faults?search=$code&page=1&pageSize=50" "$SMARTSOLAR_ADMIN_TOKEN" | jq -r --arg c "$code" '[.items[] | select(.code == $c and .isActive)] | length')"
    [[ "$found" == "1" ]] || { echo "   STOP: active fault code $code is not registered." >&2; exit 1; }
  done

  active="$(api GET "/api/admin/warranty/policies?category=MANUFACTURER&productId=$product_id&status=ACTIVE&page=1&pageSize=5" "$SMARTSOLAR_ADMIN_TOKEN" | jq -c '.items | first // empty')"
  [[ -n "$active" ]] || { echo "   STOP: no ACTIVE manufacturer policy for $sku." >&2; exit 1; }
  echo "   active: v$(jq -r '.version' <<<"$active") ($(jq -r '.policyId' <<<"$active")), model $(jq -r '.replacementTermsModel' <<<"$active"), warranty $(jq -r '.durationMonths' <<<"$active") months"

  want="$(wanted_terms "$active" "$codes")"
  if [[ "$(current_terms "$active")" == "$want" ]]; then echo "   already active with these terms: nothing to do."; continue; fi

  for code in $codes; do
    treatment="$(jq -r --arg c "$code" '[.faults[] | select(.code == $c) | .treatment] | first // "MISSING"' <<<"$active")"
    [[ "$treatment" == "COVERED" ]] || { echo "   STOP: $code is $treatment in the active version (must already be COVERED: adding warranty scope is an owner decision)." >&2; exit 1; }
  done

  draft="$(api GET "/api/admin/warranty/policies?category=MANUFACTURER&productId=$product_id&status=DRAFT&page=1&pageSize=5" "$SMARTSOLAR_ADMIN_TOKEN" | jq -c '.items | first // empty')"
  if [[ -n "$draft" ]]; then
    if [[ "$(current_terms "$draft")" != "$want" ]]; then
      echo "   STOP: a different DRAFT v$(jq -r '.version' <<<"$draft") ($(jq -r '.policyId' <<<"$draft")) exists; resolve it by hand." >&2; exit 1
    fi
    echo "   draft v$(jq -r '.version' <<<"$draft") with these terms already exists: reused."
  else
    body="$(jq -c --argjson months "$REPLACEMENT_MONTHS" --arg cond "$REPLACEMENT_CONDITIONS" --arg excl "$REPLACEMENT_EXCLUSIONS" --arg codes "$codes" '
      ($codes | split(" ")) as $eligible
      | {category, productId, provider, providerName, durationMonths, startRule, conditions, exclusions, requiredEvidence,
         remedyScope: ((.remedyScope + ["REPLACEMENT"]) | unique), sourceReference,
         faults: [.faults[] | {faultCode: .code, treatment, replacementEligible: (.treatment == "COVERED" and (.code as $c | $eligible | index($c)) != null)}],
         replacementDurationMonths: $months, replacementConditions: $cond, replacementExclusions: $excl}' <<<"$active")"
    if ! $APPLY; then echo "   dry run: would create a DRAFT version with: $(jq -c '{durationMonths, startRule, remedyScope, replacementDurationMonths, eligible: [.faults[] | select(.replacementEligible) | .faultCode]}' <<<"$body")"; continue; fi
    draft="$(api POST "/api/admin/warranty/policies" "$SMARTSOLAR_ADMIN_TOKEN" "$body")"
    echo "   created DRAFT v$(jq -r '.version' <<<"$draft") ($(jq -r '.policyId' <<<"$draft"))."
  fi

  if $ACTIVATE; then
    activated="$(api POST "/api/manager/warranty/policies/$(jq -r '.policyId' <<<"$draft")/activate" "$SMARTSOLAR_MANAGER_TOKEN" "{\"expectedRevision\": $(jq -r '.revision' <<<"$draft")}")"
    echo "   ACTIVATED v$(jq -r '.version' <<<"$activated"); the previous version is retired. Only contracts whose warranty schedule is built from now on copy it."
  else
    echo "   not activated (needs owner approval, then --activate with a MANAGER token)."
  fi
done
