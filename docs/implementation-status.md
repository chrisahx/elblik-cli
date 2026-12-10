# Implementation and acceptance status

No release tags, GitHub releases, or NuGet publication were performed.
PLAN.md is preserved as the original requested plan, not marked complete.

## Implemented

- .NET 10 SDK/tool pinning; two production projects and one xUnit project.
- Public OpenAPI snapshot and schema-derived synthetic fixtures; supported
  endpoint bodies, per-meter envelopes, known errors and limits documented.
- Independent Core auth/client, normalized UTC readings, sequential calendar
  windows, explicit failures/unrequested windows, overlap preservation,
  observed summaries/comparisons and three opaque official CSV exports.
- Spectre CLI: auth set-token/status/logout, meters list/show/link/export,
  consumption/summary/compare, charges and doctor; cancellation and versioned
  JSON/exit contracts; explicit IDs and mutation confirmation.
- AES-GCM credentials, OS/external key selection, SQLite migrations, private
  paths, cross-process renewal/replacement lock and stateless auth.
- Six-RID standalone profile/build workflow, independent CLI/Core tag workflows,
  protected publication environments, verified staged installer, packaging tests,
  isolated package consumer and user/agent documentation.

## Verified locally

- `dotnet test -c Release`: **47 passing tests**, no live account calls.
- CSharpier format/check on all 37 changed/new C# files, including tests and
  migrations. `git diff --check`, shell syntax checks, Python compilation.
- 16 Python release/installer tests, including the actual Linux x64 archive.
  Tests cover checksums, traversal/link/duplicate archive members, unsafe tags,
  failed update preserving the old executable, and real SQLite auth status.
- `dotnet pack` plus fresh external consumer restored from the actual nupkg,
  using an isolated package source/cache and no project reference.
- Self-contained publishes and archives produced locally for all six RIDs,
  with generated dependency notices and SHA256SUMS. Linux x64 executable runs
  help/version, isolated SQLite auth status and confirmation refusal tests.
- Linux x64 executable also runs in runtime-deps container **without .NET**
  installed, with networking disabled. Artifacts remain outside the repository
  under /tmp, not published assets.

## CodeHealth review

Formatted eligible production files were reviewed together, excluding migrations
and EF model/factory wiring. CliApplication's behavioral option parsing and error
handling were reviewed; its declarative registrations were not metric-refactored.
Tests were formatted/tested, not metric-reviewed. Program contains
cancellation/HTTP composition only.

Meaningful refactors separated point/period mapping, quality/gap analysis,
request construction, doctor components and safe error classification.
Three review/refactoring passes were followed by formatting/build/tests.

The installed CodeHealth CLI did not accept the skill's `--` separator (reported
empty input), so review used explicit positional paths without that separator.
It reports syntax recovery for valid newer C# constructs in Settings,
ReadingMapper and ElblikClient; these compile but metric/duplication coverage
is **incomplete**, not a clean pass. No duplication groups were reported, but
this does not establish absence of duplication.

23 remaining behavioral warning signals were reviewed and retained (plus two
excluded line-count signals in declarative command registration):
- Eight parameter-count warnings: direct SDK/transport/output inputs and the
  explicit CLI test/host seam remain visible; unrelated options bags would
  obscure the small surface.
- Eleven complexity warnings: cohesive validation, quality/bounds checks, error
  mapping, CLI option/error handling and observed-total rules. Splitting each
  predicate or switch arm solely to reduce metrics would obscure constraints
  and safe error handling.
- Four line-count warnings: exhaustive safe error mapping and formatted
  consumption/compare/CLI orchestration. Readable formatting is retained rather
  than compressed to hit a threshold.

This review is not proof of correctness. Remaining warnings and incomplete
measurements are explicitly not represented as a clean CodeHealth result.

## Outstanding acceptance gates / limitations

1. **Contract gate is not fully met:** official documents do not explicitly
   define date-only timezone/inclusivity. Independently confirm these with the
   provider or authorized read-only probes before claiming exact complete-range
   semantics. The implementation preserves returned boundaries, flags overlaps,
   and reports coverage unknown. Fixtures are synthetic, not live recordings.
2. **Coverage-dependent analytics:** averagePerCoveredDay/coveredDays remain
   unavailable, not invented; coverageComplete is null. A04 coarse aggregates
   do not prove underlying coverage. Peak is the highest returned interval,
   never claimed instantaneous power. No Copenhagen display mode.
3. **Credential-store evaluation:** Latchkey 0.1.0 documents native Windows,
   macOS and Linux x64/arm64 with no plaintext fallback. External-key persistence,
   tamper rejection and renewal locking are tested locally. Actual native-store
   round trips on all release platforms remain unverified. Doctor reports
   native-store probing as not performed instead of implying it works.
4. **Distribution gate is only partly runtime verified:** all six artifacts
   cross-publish/package locally, but only Linux x64 executes here. Matching
   CI runners must execute all six, including Windows/macOS permissions and
   native SQLite extraction. GitHub workflows have not been run remotely.
5. Revoked-token live behavior, official CSV columns/encoding and a numeric
   provider rate limit remain unspecified/unverified. No automatic retries,
   hidden clamping or CSV concatenation. Historical tariffs are deferred.
6. Existing tests target important boundaries, not every case in PLAN.md;
   exhaustive live/date-contract, native-store and multi-OS coverage remains.

## Authorized first-release checklist (not executed)

- Resolve the contract/native-store/runtime gates above and review package name,
  repository URL, independent versions, MIT license and generated notices.
- Configure protected `github-release` and `nuget-publish` environments with
  required human approval and appropriate tag restrictions.
- Establish NuGet.org Elblik.Core ownership and a trusted-publishing policy for
  this repository's release-core.yml and nuget-publish environment; set
  `NUGET_USER` and only then opt in with repository variable
  `ELBLIK_NUGET_PUBLISH_ENABLED=true`. No long-lived NuGet API key is committed.
- Obtain explicit user approval before creating a CLI `vX.Y.Z` or SDK
  `core-vX.Y.Z` tag, publishing assets, or authorizing NuGet publication.
- Verify installation from published assets and actual NuGet restore afterward.
  Core releases use latest=false; only stable CLI releases become latest.
