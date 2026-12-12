# CLI help improvement plan

## Implementation status

Implemented command/group descriptions, examples, argument/option metadata, and
shared help notes. A small Spectre help-provider extension documents the existing
JSON preprocessor and presents applicable inherited options without changing the
parser model. Unsupported summary/comparison flags are omitted from option lists
and explained in notes. Defaults are described inline to save terminal width.

Added offline human/JSON help coverage for all pages and fake-HTTP validation of
rendered examples. README and agent guidance now explain help discovery.
Representative comparison help was reviewed at 60 and 120 columns. All 115 tests
pass, including the original 76 tests; no live account requests were made.

CodeHealth reviewed the new provider/command-view logic and metadata settings.
The existing `ValidateExport` and `Dates` complexity warnings are unchanged;
settings analysis is incomplete because the analyzer cannot parse an existing
empty collection expression. Declarative help content/configuration and tests
are excluded from metric refactoring. CSharpier covers all changed C# files.

## Goal and scope

Make every help page sufficient to understand a command, construct a valid
invocation, and recognize important limitations without first reading the README.
Cover root help, all three command groups, all 12 executable commands, positional
arguments, options, examples, and JSON help. Preserve command behavior, names,
validation, output contracts, and exit codes.

## Findings from the current implementation

- Root help has no descriptions for `auth`, `meters`, or `consumption`.
- All custom options and positional arguments in `Commands/Settings.cs` lack
  descriptions. Required inputs and incompatible combinations are unclear.
- `--json` is processed before Spectre parses arguments, so it is absent from
  generated option lists despite being supported across commands.
- `consumption compare --help` displays only its two baseline options, hiding
  the inherited meter, primary date-range, and aggregation options. Audit summary
  help for the same inherited-option discoverability problem.
- Shared settings expose options that individual commands reject: summary does
  not support CSV; compare also rejects year/month shortcuts.
- Existing command descriptions contain useful caveats but few practical details
  or examples. Current help tests cover only root JSON help/version envelopes.

## 1. Establish a consistent help structure

Use a short, action-oriented description for command listings. Each detailed
page should explain purpose, required inputs, output, important caveats, and at
least one runnable example. Keep detailed security/storage internals in linked
repository documentation rather than overwhelming command listings.

Describe each option with its purpose, input syntax, default where applicable,
repeatability, and relevant constraints. Clearly distinguish required inputs
from optional flags. Use one consistent placeholder 18-digit meter ID and state
that users must replace it; preserve leading zeroes.

First verify the installed Spectre.Console.Cli APIs for branch descriptions,
examples, extended help, and inherited settings. Prefer built-in metadata and
small configuration changes over a custom help renderer.

## 2. Improve root and group help

- Root: describe the CLI as Eloverblik historical consumption/production and
  tariff access, not live monitoring or billing. Describe all command groups.
- `auth`: explain portal-created refresh-token setup, status, and local logout.
- `meters`: distinguish discovery, details, explicit account linking, and export.
- `consumption`: describe the default readings command as well as summary and
  comparison; explain that production readings can also be returned.
- Make `--json` discoverable at root and command level without changing its
  existing preprocessing semantics. Document that it disables prompts and wraps
  help/version text in a single JSON envelope. Do not add a competing parser
  option without verifying compatibility.
- Point users toward `elblik <command> --help` and a minimal first-use workflow.

## 3. Rewrite descriptions and examples for every command

| Command | Required help coverage |
| --- | --- |
| `auth set-token` | Create the refresh token in the portal first; hidden interactive prompt or one line on redirected stdin; never pass secrets as arguments; validation before replacement; environment overrides must be unset for persistent setup. |
| `auth status` | Credential source and known lifecycle metadata; no network or credential-validity verification; does not reveal tokens. |
| `auth logout` | Removes local credentials only; does not revoke portal tokens or unset environment overrides; no secure-erasure guarantee. |
| `meters list` | Linked meters by default; `--all` includes eligible unlinked meters; no automatic linking. |
| `meters show <id>` | Fetch details for an explicit meter ID; explain the 18-digit string and leading zeroes; show how to discover IDs. |
| `meters link <id>` | Changes the account relationship; confirmation required, or `--yes` for noninteractive/JSON usage; explicit authorization required. |
| `meters export` | Explicit repeatable meter IDs and required `--format csv`; official master-data CSV to stdout or a new file; sensitive personal data. |
| `consumption` | Explicit meters and one date-selection mode; readings and units, UTC timestamps, Hour default, supported aggregation levels; human/JSON or official CSV; historical retention and CSV range limit. |
| `consumption summary` | Same meter/date/aggregation selection; observed energy totals and highest available interval, not instantaneous peak power or proven complete usage; no CSV. |
| `consumption compare` | Explicit current and baseline date ranges; meters and aggregation; no year/month shortcuts or CSV; separate meters/units/directions; unknown coverage and null percentage for zero/missing baselines. |
| `charges` | Explicit meters; current/future linked tariffs, subscriptions, and fees, not historical bill calculation; human/JSON or official CSV. |
| `doctor` | Public API health and local authentication metadata; credential-key usability and account authorization are not verified; distinguish this from offline `auth status`. |

Provide a normal example for each command and extra examples where workflows
differ: repeated meters, noninteractive linking, secure stdin setup, CSV file
export, and two-period comparison. Never embed real credentials or personal data.
Use date examples within supported retention when validating them.

## 4. Document options and correct misleading command help

Update metadata in `src/Elblik.Cli/Commands/Settings.cs`:

- `<id>` / `--meter`: 18-digit meter identifier, leading zeroes preserved;
  repeat `--meter` for multiple meters; no implicit selection.
- `--all`: include eligible unlinked meters, not pagination.
- `--yes`: skip the account-link confirmation; required when prompts are disabled.
- `--format`: only `csv`; unsupported for summary/compare; required for meter export.
- `--output`: CSV-only destination; stdout when omitted; existing paths refused.
- `--from` / `--to`: YYYY-MM-DD values; both required for explicit ranges.
- `--year` / `--month`: alternative calendar selectors; mutually exclusive with
  each other and explicit dates; unavailable for comparison.
- `--aggregation`: list Actual, Quarter, Hour, Day, Month, Year; default Hour.
- `--against-from` / `--against-to`: required explicit baseline dates.

Ensure subcommand help shows inherited applicable options. If Spectre cannot
represent command-specific restrictions cleanly, use narrowly scoped settings
changes or explicit help notes; do not broaden accepted inputs or redesign the
command tree just to simplify help rendering.

Do not claim verified request-boundary timezone or inclusivity. Preserve the
existing caveat: inspect returned intervals and warnings. Explain previous five
calendar years plus current year retention, sequential structured range fetching,
and the single-request 730-day CSV limit where relevant. Do not imply request
success proves measurement coverage.

## 5. Add regression tests and review rendered help

Extend `tests/Elblik.Tests/Cli/CommandTests.cs`, or add focused help tests:

- Exercise root, all groups, and all 12 executable command help pages in human
  and JSON modes, without credentials or network calls.
- Assert successful exit and useful descriptions, applicable options, required
  inputs, examples, and command-specific limitations.
- Specifically cover inherited options on summary/compare and JSON discovery.
- Ensure help does not require meter/date arguments, prompt, read tokens, or
  create persistent authentication state.
- Retain the single-envelope JSON contract and no-ANSI guarantee.
- Check representative narrow and wide terminal rendering; prefer semantic
  assertions over brittle snapshots of terminal whitespace.
- Reconcile examples with `README.md` and `docs/agent-usage.md`; validate syntax
  with fake HTTP responses rather than live account requests.

After C# changes, run CSharpier and the repository CodeHealth review workflow,
address actionable findings, then run `dotnet test`.

## Completion criteria

Every command has a clear purpose and valid example; every custom argument and
option has a useful description; root groups and JSON mode are discoverable;
subcommand help exposes applicable inherited inputs and explains rejected
combinations. Help remains safe and usable offline, documented limitations are
accurate, and existing behavior and output contracts remain unchanged.
