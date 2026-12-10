# ElOverblik API research for an AI-agent CLI

Research date: 10 December 2026.

## Recommended API

Use the **Customer API** to retrieve your own electricity consumption and production data. The Third Party API is intended for registered services accessing other customers' data through powers of attorney. [1][3]

Customer API base URL:

```text
https://api.eloverblik.dk/customerapi/api
```

## Authentication

1. Log into ElOverblik and create a refresh token under data sharing.
2. Exchange the refresh token for a data access token using `GET /token`.
3. Use the data access token for subsequent API requests.

The data access token is valid for 24 hours. The portal-created refresh token provides access for up to one year; create a replacement through the portal when necessary. The documented Customer API uses bearer tokens and does not expose an OAuth authorization-code login flow. [1][2][4]

| Request | Header |
| --- | --- |
| `GET /token` | `Authorization: Bearer <refresh-token>` |
| Authenticated data requests | `Authorization: Bearer <access-token>` |

For the CLI, prompt securely for the refresh token, store it in an OS credential store where available, cache the short-lived access token, and keep both tokens out of logs and agent output. These are implementation recommendations.

## Customer API endpoints

All paths below are relative to the Customer API base URL. Meter relations are required before retrieving the associated data. [1]

| Priority | Method | Endpoint | Purpose |
| --- | --- | --- | --- |
| Essential | `GET` | `/token` | Exchange refresh token for access token |
| Essential | `GET` | `/meteringpoints/meteringpoints?includeAll=true` | Discover linked and eligible unlinked meters |
| Setup | `POST` | `/meteringpoints/meteringpoint/relation/add` | Link meters registered to your CPR/CVR |
| Essential | `POST` | `/meterdata/gettimeseries/{dateFrom}/{dateTo}/{aggregation}` | Consumption and production time series |
| Useful | `POST` | `/meteringpoints/meteringpoint/getdetails` | Meter master data |
| Useful | `POST` | `/meteringpoints/meteringpoint/getcharges` | Subscriptions, tariffs and fees |
| Optional | `POST` | `/meteringpoints/meteringpoint/getchargelinkswithcharges` | Charge links, information and series over date intervals; feature dependent |
| Optional | `POST` | `/meterdata/timeseries/export/{dateFrom}/{dateTo}/{aggregation}` | CSV time series |
| Optional | `POST` | `/meteringpoints/masterdata/export` | CSV master data |
| Optional | `POST` | `/meteringpoints/charges/export` | CSV current charges |
| Useful | `GET` | `/isalive` | Health check without authentication |

Source: current Customer OpenAPI specification. [1]

### Time-series parameters and limits

- Dates use `YYYY-MM-DD`.
- Supported aggregation values: `Actual`, `Quarter`, `Hour`, `Day`, `Month`, `Year`.
- Available history covers the previous five years plus the current year.
- Maximum request period: 730 days.
- Inspect individual meter results for errors even when HTTP status is `200`.
- Returned time-series periods use UTC. [1][2]

### Charges and retired endpoints

`getcharges` returns charges linked now or on future dates, but excludes past and future changes to an existing charge. Use the date-interval endpoint `getchargelinkswithcharges` when the required integration is available; its specification includes a `404` response when that feature is disabled. [1]

The current specification marks linking with a web access code and deleting a meter relation as retired. Avoid implementing these from older tutorials. [1]

## Proposed CLI

These commands are a proposed interface, not existing ElOverblik commands.

```bash
eloverblik auth set-token
eloverblik auth status

eloverblik meters list --all --json
eloverblik meters link <id>
eloverblik meters show <id> --json

eloverblik consumption --meter <id> \
  --from 2026-11-01 --to 2026-12-01 \
  --aggregation Hour --json

eloverblik charges --meter <id> --json
eloverblik doctor
```

Recommended behavior for an AI-agent skill:

- Emit stable JSON on stdout and diagnostics on stderr, with meaningful exit codes.
- Refresh access tokens automatically and redact credentials.
- Flatten readings into meter ID, interval start/end, quantity, unit, and quality.
- Preserve UTC timestamps internally and offer `Europe/Copenhagen` display support, including daylight-saving transitions.
- Cache historical data and compute summaries and comparisons locally.
- Keep meter linking as an explicit setup command.

Build authentication, meter discovery/linking, time series, and meter details first. Add charges, CSV exports, and cost estimation afterward.

## Official sources

1. [Customer API OpenAPI specification](https://api.eloverblik.dk/customerapi/swagger/customerapi-v1.0/swagger.json) — endpoint paths, schemas, limits, and retirement notices. [Interactive Swagger UI](https://api.eloverblik.dk/customerapi/index.html).
2. [Energinet: Customer and Third Party API technical description](https://www.energinet.dk/media/2l1lmb2z/customer-and-third-party-api-for-datahub-eloverblik-technical-description.pdf) — token flow and time-series response interpretation. Prefer the current OpenAPI specification where older endpoint descriptions differ.
3. [Third Party API Swagger UI](https://api.eloverblik.dk/thirdpartyapi/index.html) — registration and customer authorization requirements.
4. [ElOverblik API guide](https://docs.eloverblik.dk/en/docs/guides/api) — portal-created digital keys and their lifetime.
