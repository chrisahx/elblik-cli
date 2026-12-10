# Customer API contract verification

Verified against the public sources on 2026-12-10; no personal credentials or
live account data were used. The committed OpenAPI snapshot is verbatim public
documentation, not a generated SDK.

Sources:
- https://api.eloverblik.dk/customerapi/swagger/customerapi-v1.0/swagger.json
- https://www.energinet.dk/media/2l1lmb2z/customer-and-third-party-api-for-datahub-eloverblik-technical-description.pdf
  (Customer sections 1.4–1.7)
- https://docs.eloverblik.dk/en/docs/guides/api

## Confirmed

Default prefix: `https://api.eloverblik.dk/customerapi/api/`.
All supported paths, verbs and response schemas are in the snapshot.

- GET token: refresh bearer; JSON `{"result":"<access token>"}`. No expiry field.
  Technical description says access lifetime 24 hours. Store a conservative
  23-hour **reuse deadline**, not an invented actual expiry. Refresh expiry stays
  unknown; portal tokens must be manually replaced when expired/revoked.
  OpenAPI documents 401 and 403 (non-refresh token); no rotation contract.
- GET meteringpoints/meteringpoints?includeAll=false: `result` array.
  `hasRelation` distinguishes linked meters; true includes eligible CPR/CVR
  matches. IDs are strings, 18 digits. No paging.
- POST relation/add, getdetails, getcharges and all exports share:
  `{"meteringPoints":{"meteringPoint":["000000000000000001"]}}`.
  Details, charges and relation/add return `result` arrays of
  `{id,success,errorCode,result}`. Raw errorText/stackTrace are deliberately
  discarded. Charges return current/future links, not past/future changes.
- POST meterdata/gettimeseries/{dateFrom}/{dateTo}/{aggregation}: same request
  envelope. Per-meter `success/errorCode/id/MyEnergyData_MarketDocument`.
  Preserve repeated meter IDs: deployments can enable historical access periods.
  Each result remains separate; response-local identities are not authorization
  IDs. Retain returned document interval and document mRID.
- Nested `TimeSeries[].Period[].Point[]`: period resolution, UTC timeInterval,
  1-based position, string `out_Quantity.quantity` (up to 3 decimals), string
  `out_Quantity.quality`. Units at `measurement_Unit.name`; businessType
  A01 production, A04 consumption, A64 profiled consumption.
  PT15M, PT1H, P1D, P1M, P1Y, PXD are documented. Actual uses returned resolution.
  Calendar one-point buckets use returned start/end, including 23/25-hour days.
  Unsupported shapes fail safely rather than assume hourly resolution.
- Quality: A01 adjusted (historical), A02 unavailable, A03 estimated, A04 measured,
  A05 incomplete aggregate. Unknown codes are preserved. Missing is not zero.
- Supported aggregations: Actual, Quarter, Hour, Day, Month, Year.
  Maximum request period 730 days; history previous five years + current year.
  Start cannot be after today; end cannot be after tomorrow; dates cannot be equal.
  Retention requests are rejected up front rather than silently clamped.
- Current technical description explicitly removed meter-count/result-count
  limits (revision history). No numeric meter count limit is currently specified,
  so this client does not invent one. Sequential range requests, no retries.
- Public GET isalive returns boolean true; overload can produce 503; cached 60s.
  It does not establish account access.
- Optional historical charge integration: documented disabled response 404.
  Not implemented; never substitute today's tariffs.
- CSV endpoints return text/csv; the OpenAPI does **not** specify delimiter,
  encoding, columns or per-meter failure representation. Bytes are returned
  unchanged. Do not concatenate opaque CSV responses.

Request errors include 20013, 30000–30004, 30008, 30014, 30017.
Per-meter time-series errors include 20003/4, 20008, 20010/11, 30010,
30015/16/18, 40014. All numeric per-meter codes are retained.
HTTP error bodies are never exposed. GUID X-Correlation-ID and Retry-After are
retained when supplied.

## Explicitly unresolved: release acceptance blockers

The published documents do **not** explicitly state dateFrom/dateTo endpoint
inclusivity or the timezone of the input dates. Returned UTC timestamps do not
prove the meaning of date-only input parameters. No authenticated probe was run.
Dates are passed unchanged; CLI calendar shortcuts resolve explicit date pairs
(e.g. 2025-01-01 to 2026-01-01), not a claim of measured UTC boundaries.
Validation uses the Danish current calendar date; measurement interpretation
does not use this as evidence of the API's input timezone.

Range windows meet on calendar-year boundaries, so no month/year bucket is split
at a chunk boundary. Possible shared-boundary overlaps are preserved and flagged,
not deduplicated or summed. Until boundary semantics are verified independently,
coverageComplete and covered-day averages remain unknown/unavailable. This is
not the plan's fully verified date-semantics acceptance gate.

No numeric rate limit is published in these sources. 429 is surfaced with
Retry-After when available; pending windows are explicitly marked unrequested.
Actual revoked-token bodies, official CSV columns, canonical historical access
identity, and live service behavior remain unverified.

Fixtures in tests/Elblik.Tests/Fixtures are **synthetic schema-derived examples**,
not recordings of real accounts. Boundary/DST tests exercise returned intervals,
not unverified request-date semantics.
