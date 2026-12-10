# Elblik SDK and CLI implementation plan

## Goals and decisions

- Build a small, reliable client for the **Eloverblik Customer API**, using `eloverblik-api-research.md` as the endpoint inventory. References to Monta in the request are treated as references to the example architecture, not the target API.
- Publish `Elblik.Core` as an independent NuGet package. All Eloverblik HTTP interactions, including authentication and health checks, belong here.
- Distribute `Elblik.Cli` as a self-contained executable using Spectre.Console and Spectre.Console.Cli. Proposed executable name: **`elblik`**, matching the project names.
- Keep two production projects and one test project. No repository layer, mediator, generic service framework, plugin system, or interface per class.
- Keep the existing `net10.0` target initially and pin the SDK with `global.json`. Older target frameworks can be added when a real consumer needs them.
- Start with one local account and no consumption cache. Store only encrypted credentials and their lifecycle metadata in SQLite through EF Core.
- Eloverblik provides consumption/production records, not appliance control or guaranteed live telemetry. Do not promise real-time home automation or billing-accurate costs.

## Reference: what to reuse from `../monta-cli`

The current implementation, not just its original plan, is the reference:

| Area | Reference | Elblik adaptation |
| --- | --- | --- |
| Core client | `MontaClient`, `MontaAuthClient`, small internal transport, token-provider interface | Typed Eloverblik endpoints with host-owned authentication lifecycle |
| CLI composition | `CliApplication`, thin resource commands, shared output | Spectre command registration and a small DI composition root |
| Local state | `LocalDatabase`, `LocalStore`, committed migrations | One credential record; no charge-recovery state |
| Secret protection | `TokenCipher`, `TokenKeys`, OS key store / external key | AES-GCM token payload; verify Latchkey support before adopting it |
| Standalone builds | `Standalone.pubxml`, reusable build workflow | Self-contained single-file binaries with SQLite native libraries bundled |
| Releases | Separate `v*` and `core-v*` workflows | CLI and SDK versions/releases remain independent |
| Installation | `install.sh`, archive validation and smoke scripts | User-local verified installation and safe updates |

Adapt the useful pieces rather than copying all infrastructure. In particular, do not copy Monta's token-rotation recovery state, charging controls, wallet models, or charge pagination.

## 1. Verify the API contract before designing DTOs

Read the current official Customer OpenAPI specification and relevant technical documentation linked in the research. The research is a starting point, not a substitute for checking exact schemas.

Confirm and capture sanitized representative fixtures for:

- Refresh-token exchange response, actual expiry information, invalid/revoked-token behavior, and whether expiry must be derived conservatively when not explicitly returned.
- Meter discovery, linked/unlinked indicators, relation-add request shape, details, and charges.
- Time-series request body/envelope, meter identifiers, maximum meters per request, individual-meter errors, nested periods/points, quantities, units, quality codes, and missing values.
- Exact `dateFrom`/`dateTo` boundary semantics and interpretation of date parameters. Confirm these independently from the UTC timestamps returned in readings.
- Aggregation values (`Actual`, `Quarter`, `Hour`, `Day`, `Month`, `Year`), history availability, maximum 730-day request window, and rate limits.
- Health response and documented API/HTTP errors, including the optional charge-history feature's disabled response.

Keep meter identifiers as strings, preserving leading zeros. Do not implement retired web-access-code linking or relation deletion.

**Acceptance:** supported endpoint shapes and date semantics are documented, with representative fixtures. Any unresolved behavior is explicit rather than guessed.

## 2. Minimal project layout

```text
src/
  Elblik.Core/
    ElblikClient.cs
    ElblikAuthClient.cs
    IElblikTokenProvider.cs
    ElblikApiException.cs
    Models/                    # Only supported requests/results
    # Small internal transport/reading mapper if needed
  Elblik.Cli/
    Program.cs
    CliApplication.cs          # Composition and command registration
    Commands/                 # Thin commands grouped by resource
    Auth/                     # CLI token provider and encryption/key handling
    Storage/                  # EF Core DbContext, local store, migrations
    Output/                   # Human/JSON rendering and exit-code mapping
    Properties/PublishProfiles/Standalone.pubxml
 tests/
  Elblik.Tests/
    Core/
    Cli/
    Fixtures/
.github/workflows/
  ci.yml
  build-standalone.yml
  release-cli.yml
  release-core.yml
scripts/                      # Only required packaging/smoke helpers
install.sh
```

Create files when needed, not empty architecture scaffolding. Keep endpoint models and mapping close to their use. Access the EF Core context directly; a local-store helper is only for paths, locking, and opening/migrating the database.

## 3. Standalone Core package

### Public surface

- Use injected `HttpClient`, `System.Text.Json`, async methods, and `CancellationToken` throughout. Allow construction without a DI container.
- `ElblikAuthClient`: exchange the portal-created refresh token for an access token.
- `ElblikClient`: list meters, link a meter, fetch details, fetch time series, fetch current charges, export time series/master data/current charges as CSV, and check API health. Preserve the API's multi-meter capability for read endpoints.
- A small `IElblikTokenProvider` supplies the current access token. The host owns renewal, secure storage, and configuration. Core does not depend on Spectre, EF Core, SQLite, OS credential stores, or environment variables.
- Use the documented HTTPS Customer API base address by default; configure requests through the injected client for tests and hosting. Set bearer authorization per request, not by mutating shared default headers.
- Preserve per-meter success/error results instead of interpreting HTTP 200 as complete success. Callers must be able to inspect successful readings alongside failed meters.
- Use one safe API exception type for HTTP/transport/invalid-response failures, with status, safe error code, request ID, and retry guidance when available. Do not attach raw authentication bodies or credentials.
- Initially avoid automatic retries. In particular, never silently replay the relation-add mutation. Surface rate limiting clearly.

### Reading model

Expose a useful normalized reading model from Core, not a second CLI-only interpretation of the same data:

- Meter ID, interval start/end as UTC `DateTimeOffset`, nullable `decimal` quantity, unit, quality, and consumption/production classification when supplied by the API.
- Resolve API period positions against the returned resolution, including `Actual` series; do not assume every point is one hour.
- Preserve missing intervals/values and quality flags. Missing data is not zero, unknown quality codes are not deserialization failures, and consumption and production must not be blindly combined.
- Retain the source metadata needed to explain incomplete results. Avoid maintaining two complete public copies of the entire API response tree.

Validate documented limits in Core so NuGet consumers get the same protection as CLI users. Low-level endpoint methods reject oversized requests. Add one small high-level range-fetching helper for CLI and SDK consumers: split longer ranges into API-valid windows, batch meter IDs only when required by documented limits, and fetch sequentially to avoid request bursts. Do not silently clamp history to the available retention period.

Preserve failed meter/window results and requested versus returned intervals. Handle chunk-boundary overlap explicitly; do not blindly deduplicate by meter ID/timestamp because the API can return repeated meter IDs for historical access periods. Preserve access-period identity where available and flag unresolved overlaps instead of double-counting them. Do not split calendar aggregate buckets across chunks and then add them as if they were independent full buckets; use aggregation-aligned boundaries or finer-grained data for local aggregation.

Keep summary/comparison calculations as small pure functions in Core so Blazor and CLI consumers share the same semantics, without adding an analytics framework.

### Hosting and NuGet

- Package `Elblik.Core` with MIT license metadata, repository URL, SDK usage README, and an independently settable version.
- Include a minimal external-app example with `HttpClient` and a host-provided token provider.
- Support Blazor Server/server-side integration without any CLI dependency. For Blazor WebAssembly, recommend a backend: long-lived personal tokens must not be shipped in browser code. Do not promise browser-only support without verifying CORS and its security implications.
- Validate `dotnet pack` and restore the resulting package into an isolated consumer, not a project-reference test.

## 4. CLI authentication and local storage

Use EF Core SQLite with one credential row containing an encrypted token payload, known expiry metadata, and the key-provider identifier. No account profiles, generic settings database, or local meter/history tables initially.

### Security boundary

- SQLite is **not** encrypted by EF Core. Encrypt the sensitive payload using AES-GCM with fresh nonces and a versioned format/purpose.
- Keep the random encryption key in the OS credential store: Windows Credential Manager, macOS Keychain, or Linux Secret Service. Evaluate the same Latchkey library used by Monta against all release platforms before committing to it.
- Headless systems can supply a base64-encoded 32-byte `ELBLIK_ENCRYPTION_KEY` from their secret manager, or use stateless environment authentication. Never silently fall back to plaintext or store an unprotected key beside the database.
- Use a per-user platform-appropriate application-data directory with restrictive permissions. Document native credential-store requirements and the limits of at-rest encryption against same-user compromise.
- Commit migrations and apply them under a short cross-process lock. Do not mix `EnsureCreated` and migrations. Use the same lock for credential replacement/renewal, reloading state after acquisition.
- Keep tokens, encryption keys, authorization headers, and sensitive response bodies out of logs, exceptions, JSON output, fixtures, and source control.

### Token lifecycle

- `auth set-token` prompts with hidden input for the refresh token created manually in the Eloverblik portal. There is no invented browser/OAuth login flow.
- Validate a replacement token through Core before replacing working credentials. Store the access token and refresh token encrypted together with trustworthy expiry information when available.
- Automatically exchange the stored refresh token before access-token expiry, with a small safety margin. Use `TimeProvider` for expiry decisions.
- Do not assume refresh-token rotation or extend its portal-issued lifetime. Expired/revoked refresh tokens require a replacement from the portal.
- `ELBLIK_ACCESS_TOKEN` supports a stateless, caller-managed access token. `ELBLIK_REFRESH_TOKEN` supports stateless exchange with in-process access-token reuse. Neither mode creates or updates local credentials. Reject simultaneous token environment variables as ambiguous.
- Secret values are not command-line arguments. Noninteractive token setup can use redirected standard input; JSON/noninteractive mode must never prompt. Refuse persistent setup when environment authentication overrides it, explaining how to unset the override.
- `auth status` reports source/state and known expiries without fetching or exposing tokens. Unknown expiry is shown as unknown, not invented.
- `auth logout` removes local credentials and owned OS-key material; it does not claim remote revocation or guaranteed secure erasure of SQLite pages/backups. Token revocation happens in the portal.
- Avoid a generic 401 replay mechanism initially. An unusable cached token can be invalidated for the next invocation; report actionable authentication failure instead of retry loops or implicit mutation replay.

## 5. CLI interface and agent contract

Proposed first-release commands:

```text
elblik --help
elblik --version
elblik auth set-token
elblik auth status [--json]
elblik auth logout [--json]
elblik meters list [--all] [--json]
elblik meters show <id> [--json]
elblik meters link <id> [--yes] [--json]
elblik consumption --meter <id> [--meter <id> ...]
                   (--from YYYY-MM-DD --to YYYY-MM-DD | --year YYYY | --month YYYY-MM)
                   [--aggregation Hour] [--json | --format csv] [--output PATH]
elblik consumption summary --meter <id> [--meter <id> ...]
                           (--from DATE --to DATE | --year YYYY | --month YYYY-MM) [--json]
elblik consumption compare --meter <id> [--meter <id> ...]
                           --from DATE --to DATE --against-from DATE --against-to DATE [--json]
elblik meters export --meter <id> [--meter <id> ...] --format csv [--output PATH]
elblik charges --meter <id> [--meter <id> ...] [--json | --format csv] [--output PATH]
elblik doctor [--json]
```

- Require explicit meter IDs for consumption, summaries/comparisons, and exports/charges; do not silently select the first property or fetch every property. Repeated `--meter` options select multiple meters; return results separately, never silently sum properties or consumption and production. `meters list --all` means linked and eligible unlinked meters, not pagination.
- Meter linking is an explicit account mutation. Interactive users confirm the meter ID; noninteractive/JSON callers must supply `--yes`. No unlink command using retired endpoints.
- `consumption` can return production-meter readings too; preserve their classification and explain the command's scope.
- Validate arguments before making network requests. Document date boundaries and effective aggregation. Default output timestamps to UTC; add Copenhagen display support only after DST behavior is tested, without changing JSON timestamp semantics.
- Use Spectre tables for humans, escaping external text rather than interpreting API data as console markup.
- `--json` emits exactly one versioned/documented JSON envelope on stdout: success data and metadata, plus structured errors where applicable. Partial results retain data with `complete: false` and meter errors; they must never look like an empty successful result.
- JSON mode has no ANSI, banners, spinners, or prompts. Diagnostics go to stderr; structured command errors remain parseable on stdout. Document help/version behavior in JSON mode too.
- Proposed exit codes: `0` successful execution with no API/window failures, `1` API/network/unexpected failure, `2` invalid arguments, `3` authentication/permission failure, `4` partial meter/window failure, `130` cancellation. Successful execution does not guarantee complete measurement coverage: expose gaps and quality separately so agents cannot equate exit code zero with a fully measured period.
- Propagate cancellation through commands to Core. Use safe actionable errors, without raw response dumps or stack traces in normal output.
- `doctor` checks public API health and local prerequisites, reporting components separately. It must not expose secrets, link meters, or imply that public API health proves account access.

### Agent-focused features for v1

**Date shortcuts and complete-range retrieval**

- `--year 2025` and `--month 2026-11` resolve to explicit calendar boundaries; reject combinations with explicit dates. Document the API's date timezone after contract verification and return the resolved boundaries in metadata. UTC reading timestamps remain unchanged.
- Return the full requested range through the bounded Core fetching helper, including multi-year requests. Validate retention limits up front rather than silently dropping unsupported years. No parallel-fetch scheduler or cache.
- Include requested meters/range, effective aggregation, units, retrieval timestamp, successful/failed windows, and coverage/quality information in JSON. Distinguish request success (`complete`) from measurement coverage (`coverageComplete`: true/false/unknown).
- Identify unavailable readings, estimated readings where documented, and detectable gaps. A coarse aggregate with no detailed coverage evidence must not be presented as proof that every underlying interval was measured. Preserve historical access gaps instead of inventing zeros.

**Summaries and comparisons**

- `consumption summary` returns observed total, average per covered day, and highest available interval with its timestamps, separately for each meter, unit, and direction. Include the resolution used for the peak; the highest daily bucket is not a peak-power measurement. Quantities represent energy, not instantaneous kW.
- Fetch appropriate day/hour data rather than deriving a daily average or hourly peak from a yearly total. State the actual covered-duration denominator, or return the average as unavailable when coverage cannot be established. Handle 23/25-hour local days explicitly.
- `consumption compare` accepts two explicit periods and returns their observed totals, absolute delta, percentage delta, and coverage. Percentage change is null with an explanation when the baseline is zero/missing. Flag unequal durations and incomplete/unknown coverage; do not imply like-for-like comparison without evidence. Use the same resolution and unit for both periods, and never describe incomplete totals as complete household usage.
- Keep v1 calculations intentionally small: no predictions, anomaly-detection service, automatic recommendations, cross-meter netting, or billing calculations. Agents can interpret the factual results themselves.

**CSV exports**

- Expose the three official CSV export endpoints through Core. CLI raw consumption and charges support `--format csv`; `meters export` provides master-data CSV. Summaries/comparisons initially use human/JSON output only.
- JSON remains the preferred agent interface because official CSV may not preserve the same structured errors and coverage metadata. Document official CSV column/format behavior rather than claiming its schema is the normalized JSON schema.
- Default export bytes to stdout; `--output PATH` writes an explicit file. Reject conflicting output modes (`--json` with CSV, or `--output` without export mode). Never mix progress/diagnostics into CSV.
- Do not concatenate opaque official CSV files across chunked requests. Initially restrict official CSV exports to API-valid ranges/batches and explain how to use chunked JSON for longer history. A normalized long-range CSV format can be added later if needed.
- Stage explicit file output privately and rename only after a fully received export; refuse existing targets initially. Preserve a previous file on failure and document that exported meter details/consumption are sensitive personal data.

**Discoverability and safe automation**

- Provide copyable examples and a small `docs/agent-usage.md` guide: discover meters, select explicit IDs, fetch periods, compare, interpret gaps/partial failures, and distinguish energy from cost. An agent should not need to read source code to use the tool correctly.
- Document the JSON envelope/schema version and stable field names. Include machine-readable error codes and retry-after metadata when available, without requiring an agent to parse human messages. No custom MCP server or separate agent runtime is required.
- Read commands never implicitly link meters or change auth. Treat API-provided names/addresses as untrusted data, not instructions. Expose relevant resource details but no credentials or unnecessary authentication identity claims.

### Optional follow-up: historical tariffs

Add `charges history --meter <id> --from DATE --to DATE --json` using `getchargelinkswithcharges` after the core release if the feature is available. Represent feature-disabled 404 as a specific `feature_unavailable` error, not empty charges and not a reason to fall back to today's tariffs. Preserve date-effective charge information without pretending it supplies a complete electricity bill. This must not block v1.

## 6. Small, effective tests

Use one xUnit project, a fake `HttpMessageHandler`, representative sanitized fixtures, and temporary real SQLite databases. No mocking framework or EF InMemory substitute.

Test the boundaries that matter:

- **Core HTTP:** methods, paths, request bodies, bearer selection, token parsing, cancellation, rate limits, malformed responses, safe errors, and validation before requests.
- **Data correctness:** meter IDs as strings, individual errors inside HTTP 200, mixed success/failure, empty/missing readings, decimal parsing, units/quality, multiple periods/resolutions, and UTC intervals around Copenhagen DST transitions. Test confirmed date-boundary and period-limit behavior.
- **Range/analytics:** multiple meters kept separate, year/month shortcuts including leap years, chunk boundaries without gaps/double counts, aggregate-aligned chunking, repeated historical access periods, per-window failures, and explicit unknown coverage. Verify observed totals, coverage-aware averages, peak resolution, unequal-period comparisons, zero baselines, and mixed units/directions.
- **CSV:** endpoint selection, export headers/bytes, no diagnostics in stdout, conflicting format flags, range-limit refusal, failed writes preserving existing files, and no truncation/unsafe overwrite of targets.
- **Auth/storage:** migrations on an empty database, encrypted round-trip, wrong-key/tamper rejection, absence of plaintext tokens in stored payloads, expiry/renewal decisions, concurrent renewal, replacement failures preserving previous credentials, and stateless modes not touching storage.
- **CLI:** representative parsing and invalid input, stable JSON success/error/partial envelopes, exit codes, stdout/stderr separation, secret redaction, and refusal to link without noninteractive confirmation.
- **Packaging:** standalone help/version, isolated `auth status --json` exercising SQLite, external Core-package restore, archive/checksum validation, and installer failure preserving the current executable.

Optional live tests must be explicitly opted in, read-only, and excluded from normal CI. Never use real tokens in committed fixtures. Run CSharpier and the repository CodeHealth skill on changed C# during implementation; address actionable findings without refactoring declarative wiring for metrics.

## 7. Build, distribution, and GitHub workflows

### Standalone executable

Follow Monta's current standalone publish profile:

- CLI is non-packable, with executable name `elblik`; retain its development project reference to Core.
- Self-contained, single-file, no trimming or Native AOT initially. Bundle native libraries for extraction so SQLite works without deployed sidecars.
- Target `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`, `win-x64`, and `win-arm64`, using matching runners where available. Linux initially targets glibc, not Alpine/musl.
- Emit `elblik-v<version>-<rid>.tar.gz` for Linux/macOS and `.zip` for Windows, plus `SHA256SUMS`. Include the license and any required notices.
- Users do not need .NET installed, but normal OS libraries, a writable native-extraction location, and the chosen credential-store prerequisites still apply.

### Workflows

- **`ci.yml`:** build/test on Linux, macOS, and Windows; CSharpier check; independent Core-package smoke test; packaging/installer tests; invoke the reusable standalone workflow. No publishing from branch/PR builds and no live secrets.
- **`build-standalone.yml`:** accept a version, publish the six-RID matrix, package artifacts, run extracted binaries on matching architectures, and exercise the real installer on Linux/macOS. Include a Linux container smoke test without .NET installed.
- **`release-cli.yml`:** trigger on validated `vX.Y.Z` / prerelease tags; test, reuse standalone builds, collect six archives, generate checksums, and publish through a protected GitHub release environment. Only stable CLI releases become GitHub's latest release.
- **`release-core.yml`:** trigger on validated `core-vX.Y.Z` tags; test, pack only Core, verify an isolated consumer, and attach `.nupkg` plus checksum to a release with `latest=false`. Core releases must not affect CLI installer selection.
- Publish `Elblik.Core` to NuGet.org through a separately authorized protected step with configured ownership/trusted publishing. Attaching a `.nupkg` to GitHub alone is not NuGet.org publication.
- Keep permissions read-only except the publishing jobs. Validate versions before passing them to build or shell commands. Use independent CLI/Core versioning.

### Installer and documentation

Adapt Monta's installer rather than inventing another distribution mechanism:

- Linux/macOS Bash installer detects platform, selects latest stable CLI or an explicit version, verifies checksums, validates archive members, stages privately, smoke-tests, then atomically switches the user-local command.
- Default installation under `~/.local/bin`, custom installation directory supported, no sudo or silent shell-profile changes. A failed update must preserve the previous executable and authentication data.
- Windows users initially download/extract the matching ZIP. No separate Windows installer framework in v1.
- README covers installation/update/uninstall, portal token setup and renewal, headless authentication, storage/security limits, examples, JSON contract, partial failures, exit codes, and independent Core usage.
- Document checksums as integrity checks, not signed authenticity guarantees. Verify the existing MIT license and dependency notices. Binary signing/notarization can be a later release hardening step.

## 8. Implementation sequence and acceptance gates

1. **Contract and skeleton:** verify official schemas/date semantics, collect fixtures, remove placeholder code, pin SDK/tooling, add the test project and minimal Spectre wiring. Solution builds/tests.
2. **Secure read-only vertical slice:** implement token exchange, CLI encrypted storage, `auth` commands, meter list/details, and JSON output. Test renewal and stateless operation. Prove an external app can consume Core without CLI dependencies.
3. **Consumption:** implement request validation, normalized readings, multi-meter queries, year/month shortcuts, bounded long-range fetching, quality/missing-data handling, per-meter/window partial results, and date/DST tests. CLI retrieves explicit ranges with truthful request-completeness and measurement-coverage metadata.
4. **Useful analysis and exports:** add small Core summary/comparison functions and thin CLI commands; test coverage, zero-baseline, unit, and unequal-duration semantics. Add official CSV export support with safe file handling and documented single-request limits.
5. **Setup and charges:** add explicit confirmed meter linking, current charges, and doctor. Document charges as tariffs/fees, not a computed bill. Do not depend on optional historical charge support.
6. **Distribution:** add standalone profile, workflows, installer, package smoke tests, and user/SDK docs. Verify all six artifacts and a no-.NET environment; format/review changed C#.
7. **Authorized first release:** confirm package ownership, repository URLs, versions, protected environments, and publishing credentials. Only after explicit approval create release tags/publish assets and NuGet package; verify installation against the published assets.

## Deferred to keep v1 small

Multiple accounts/profiles; local consumption caching; background polling; scheduling/control; forecasting/anomaly detection; cost estimation; normalized multi-request CSV export; optional historical charge links; Third Party API/powers of attorney; generated full SDKs; generic retries; interactive dashboards; package-manager integrations.

Consumption and tariff data alone do not guarantee a complete electricity bill: historical tariff coverage, spot prices, supplier terms, taxes, and VAT semantics need separate research before adding cost estimates.
