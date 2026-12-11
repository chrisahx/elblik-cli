# Command and data reference

## Command catalogue

Use `--json` for machine-readable reads. It may appear anywhere before an argument separator `--`. Without it commands produce human-facing output. `--help` is available for syntax discovery; `--version` reports the CLI version.

| Command | Required arguments/options | Purpose and available data |
| --- | --- | --- |
| `meters list` | None; optional `--all` | Linked meters by default; `--all` includes eligible unlinked meters. Returns meter ID, type, relation, address subset, reading occurrence, moved-out flag. |
| `meters show <id>` | One positional meter ID | Detailed master data: ID, type, energy unit, reading occurrence, meter number, address, balance supplier, consumer start date. |
| `meters link <id>` | One positional ID; `--yes` for JSON/noninteractive use | Explicit account-relation mutation. Returns per-meter success/error and a source result string. Requires prior user authorization. |
| `meters export` | `--meter <ID>` and `--format csv` | Official master-data CSV. Optional `--output <PATH>`. No JSON export mode. |
| `consumption` | `--meter <ID>` and a date selector | Interval energy readings including production; optional aggregation and CSV export. |
| `consumption summary` | `--meter <ID>` and a date selector | Observed energy totals and highest available interval grouped by meter/unit/business type; retrieval metadata retained. Human/JSON only. |
| `consumption compare` | `--meter <ID>`, `--from`, `--to`, `--against-from`, `--against-to` | Two explicit periods compared with one aggregation. Human/JSON only; no `--year` or `--month`. |
| `charges` | `--meter <ID>` | Current/future-linked subscriptions, tariffs and fees. Optional CSV export. No date selector. |
| `doctor` | None | Independent public API, local authentication metadata and unprobed credential-store checks. |
| `auth status` | None | Optional diagnostic: nonsecret credential source/state and known lifecycle metadata; no network or key-usability probe. |

`auth set-token` and `auth logout` also exist but manage credentials, not energy data. Authentication is assumed configured; do not invoke them as part of these workflows.

There is no CLI facility here for live power telemetry, appliance control, spot-market prices, invoice retrieval, meter unlinking, an implicit default meter, or cross-meter summation.

## Shared options and range limits

- `--meter <ID>`: required for history, summaries, comparisons, charges and master-data exports. Repeat for multiple **distinct** meters. IDs must be exactly 18 ASCII digits and remain strings. `meters show` and `meters link` instead accept one positional ID.
- Date selectors for `consumption` and `consumption summary`: choose **one** of `--from YYYY-MM-DD --to YYYY-MM-DD`, `--year YYYY`, or `--month YYYY-MM`. Dates are required; there is no implicit current period.
- `--year` expands to January 1 through January 1 of the following year. `--month` expands to the first of that month through the first of the next. These are request dates, not a verified assertion of endpoint inclusivity/timezone.
- `--from` must precede `--to`. History starts January 1 five calendar years before the current year. Start cannot be after today; end cannot be after tomorrow. These validation limits use the current Europe/Copenhagen calendar date. Unsupported dates are rejected rather than clamped; a current-year shorthand can be invalid before year-end because its end lies in the future.
- `--aggregation Actual|Quarter|Hour|Day|Month|Year`: default `Hour`; applies to history, summaries and comparisons. `Actual` requests source granularity; inspect returned `resolution` rather than assuming hourly or quarter-hourly intervals.
- JSON history, summaries and comparisons automatically fetch sequential windows split at year boundaries, at most one calendar year per request. No manual chunking is needed for a supported long JSON range.
- Rate-limit/authentication failure stops subsequent windows; later windows explicitly report they were not requested. Other window failures can coexist with successful windows.

## JSON envelope and failure handling

Every `--json` invocation, including parsing errors and help/version, emits one newline-terminated object with camelCase fields and string enums:

```json
{"schemaVersion":1,"complete":true,"data":[],"metadata":null,"errors":[]}
```

The `data` type depends on the command. Nullable fields remain `null`. Help/version use `data.text`. Check `schemaVersion` before applying assumptions about the schema.

Errors contain `code`, `message`, nullable `httpStatus`, `requestId` and `retryAfterSeconds`. Error bodies, stack traces and credentials are omitted. Partial envelopes contain a top-level `partial_results` error, with detailed failures retained in `data`/`metadata`. Per-meter `errorCode` is numeric; failed-window `errorCode` is a safe string. Missing API meter results are represented as explicit failures.

| Exit | Meaning | Agent handling |
| --- | --- | --- |
| 0 | Requests succeeded | Still inspect coverage, warnings, nulls and quality. |
| 1 | API/network/unexpected failure | Inspect structured errors; diagnostic component failures can instead use the partial-result path. |
| 2 | Invalid arguments | Correct syntax, IDs, dates or incompatible options. |
| 3 | Authentication/permission failure | Report the blocker; do not change credentials or link meters automatically. |
| 4 | Per-meter/window or other partial-result failure | Retain successes and report failed/unrequested portions. |
| 130 | Cancellation | Treat retrieval as cancelled; do not claim a completed result. |

Range transport failures are retained per window and normally produce exit 4; initial authentication failure remains exit 3. Never discard stdout merely because a process exited nonzero. The CLI performs no automatic retries.

## Response resources and field paths

### Meter discovery and details

`meters list`: `data[]` contains:

- `meteringPointId`, `typeOfMP`, `hasRelation`.
- `streetName`, `buildingNumber`, `postcode`, `cityName`.
- `meterReadingOccurrence`, `isMovedOut`.

`meters show`, `meters link`, and JSON `charges`: `data[]` entries are `{id, success, errorCode, result}`. Inspect `success` before using `result`.

For details, `result` contains `meteringPointId`, `typeOfMP`, `energyTimeSeriesMeasureUnit`, `meterReadingOccurrence`, `meterNumber`, `streetName`, `buildingNumber`, `postcode`, `cityName`, `balanceSupplierName`, `consumerStartDate`. Fields can be null; do not invent missing address, supplier or unit information.

### Interval history

`consumption`: `data` is a retrieval object:

- `meters`, `from`, `to`, `aggregation`, `retrievedAt`.
- `windows[]`: `from`, `to`, `results`, nullable `errorCode`, nullable `retryAfter`, `complete`.
- `windows[].results[]`: `meterId`, `accessPeriodId`, `success`, numeric `errorCode`, `returnedFrom`, `returnedTo`, `readings`, `warnings`, `sourceDocumentId`.
- Each reading: `meterId`, `accessPeriodId`, `seriesId`, `start`, `end`, nullable decimal `quantity`, `unit`, `quality`, `businessType`, `resolution`.
- Retrieval-level `warnings`, `complete`, `coverageComplete`.

Inspect all results for each requested meter; multiple historical/access periods can be returned. Readings are UTC ISO-8601 intervals. `accessPeriodId` is local to a response/window. Warnings include `date_boundary_semantics_unverified`, `coverage_unknown`, and, when detected, `unresolved_overlap_do_not_sum`. Gaps are not filled with zeroes.

### Summaries and comparisons

`consumption summary`: `data[]` entries contain `meterId`, `unit`, `businessType`, `observedTotal`, `averagePerCoveredDay`, `coveredDays`, `highestInterval` (a full reading), `coverageComplete`, `unavailableReason`. `metadata` retains the full source retrieval, including windows and errors.

`averagePerCoveredDay`, `coveredDays`, and `coverageComplete` are currently null. `unavailableReason` can be `covered_duration_unknown`, `unresolved_overlap` or `no_readings`. A covered-duration warning does not by itself mean the observed total is unavailable; inspect the nullable total. Groups with unresolved overlap have unavailable totals/highest intervals. No readings is not zero consumption.

`consumption compare`: `data[]` contains `current` and nullable `baseline` summaries, `delta`, `percentageDelta`, `percentageUnavailableReason`, `unequalDurations`. Delta is current minus baseline; percentage uses the baseline as denominator. Reasons include `baseline_missing`, `baseline_zero`, `current_missing`. Metadata includes `current` and `baseline` retrievals and `comparisonCoverage: "unknown_not_proven_like_for_like"`.

### Charges

Successful `charges` results contain `meteringPointId`, nullable arrays `subscriptions`, `tariffs`, `fees`. Metadata has `scope: "current_and_future_links_not_a_bill"`.

- Subscriptions/fees: `priceId`, `name`, `description`, `owner`, `validFromDate`, `validToDate`, `periodType`, decimal `price`, integer `quantity`.
- Tariffs: the same identifying/descriptive/validity fields, plus nullable `prices[]` with `position` and decimal `price` (not the subscription/fee quantity fields).

Validity and period fields are source data, not proof of a historical contract, complete billing components, price currency, tax treatment or a position's local clock hour. Do not silently multiply these values into a purported invoice.

### Diagnostics

`doctor`: `data[]` component checks have `component`, nullable `ok`, `details`, `errorCode`. Public API health is unauthenticated and explicitly does not verify account access. `credential_store` can have `ok:null` and `state:"not_probed"`; unknown is not a successful usability test.

`auth status`: nonsecret source/state, `accessReuseUntil`, `refreshExpiresAt`, `expiryBasis`, `keyProvider`. Metadata is not a remote account-access check or proof that saved keys are usable.

## CSV exports

Only `consumption`, `charges` and `meters export` support `--format csv`. The master-data export requires it. Summary/compare do not support CSV.

- `--output <PATH>` requires CSV and refuses an existing target. Without it, raw CSV bytes go to stdout. Prefer `--output` over shell redirection when you want the CLI's no-overwrite protection.
- `--json` and CSV are mutually exclusive. CSV has no JSON envelope or equivalent per-window structured errors.
- Time-series CSV is a **single request**, limited to 730 days. Long JSON ranges use automatic windows instead; CSV is not automatically chunked.
- Output is the official opaque CSV payload, not a rendering of normalized JSON. Do not assume its columns, encoding, delimiters or unit semantics; inspect the actual file before parsing it.
- File output is staged privately and renamed only after receipt. Protect the resulting personal-data files and do not upload them without authorization.
