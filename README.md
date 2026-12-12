# Elblik

Small .NET 10 SDK and standalone `elblik` CLI for the **Eloverblik Customer API**.
Consumption/production history and tariffs—not live telemetry, appliance control,
or a billing engine. MIT licensed.

## Status

Implementation is pre-release. No assets or NuGet packages have been published
by this task. Date-only API boundary/timezone semantics remain unverified; see
[contract verification](docs/contracts/README.md) and
[implementation status](docs/implementation-status.md). Measurement coverage is
explicitly unknown; summaries report observed quantities, not complete usage.

## Install / update

Once an authorized CLI release exists, on Linux (glibc) or macOS:
```bash
curl -fsSLo install.sh https://raw.githubusercontent.com/chrisahx/elblik-cli/main/install.sh
# Inspect the script before running it:
bash install.sh
# Pin a release / customize:
bash install.sh --version v0.1.0 --install-dir "$HOME/.local/bin"
```
Rerun to update. No sudo or shell-profile changes. Add the directory to PATH.
The installer validates checksums/archive contents and smoke-tests a private
staging bundle before atomically switching the command. Failed updates preserve
the old executable and do not touch auth data. Previous bundles are retained for
running processes. Checksums check integrity, **not signed authenticity**.
Windows: download/extract the matching ZIP and verify SHA256SUMS yourself.

Targets: linux-x64/arm64, osx-x64/arm64, win-x64/arm64. No .NET installation
needed for standalone builds, but normal OS runtime libraries and a writable
native extraction directory are required. No musl/Alpine promise.

Development:
```bash
dotnet tool restore
dotnet test
dotnet run --project src/Elblik.Cli -- --help
```
Standalone publish profile bundles native SQLite libraries without trimming/AOT.

## Command help

Run `elblik --help` for the command overview, then `elblik <command> --help`
(for example, `elblik consumption compare --help`) for options, examples, and
limitations. Help works without credentials or network access. Add `--json` to
receive the help text inside the standard JSON envelope; JSON mode never prompts.
Example meter IDs are placeholders and must be replaced with IDs from
`elblik meters list`, preserving leading zeroes.

## Authentication

1. Sign in to Eloverblik and create a refresh token manually under data sharing.
2. Run `elblik auth set-token` (hidden prompt). There is no browser/OAuth login.
3. `elblik auth status --json` shows source and lifecycle metadata without network
   calls, decryption or token disclosure.
4. Renewal is automatic, before a conservative reuse deadline derived from the
   documented 24h access lifetime. Refresh tokens do not rotate or gain lifetime.
   Replace expired/revoked tokens in the portal and run set-token again.

Never pass secrets as command-line arguments. Noninteractive setup accepts one
line on redirected stdin, e.g. pipe from your secret manager. JSON mode never
prompts. Replacement is validated before working credentials are replaced.

Stateless modes (neither reads/writes local credentials):
- `ELBLIK_ACCESS_TOKEN`: caller-managed access token.
- `ELBLIK_REFRESH_TOKEN`: exchange with in-process access-token reuse.

Setting both is rejected. Unset both before persistent setup. Logout removes
local credentials only; an environment override remains active until unset.

### Local security

EF Core SQLite is **not encrypted**. Only the credential payload (both tokens)
is AES-256-GCM encrypted with fresh nonce and versioned authenticated purpose.
Expiry metadata, key-provider identifier, file config root, and pending-cleanup
markers are plaintext. One credential row, no meter/history cache. Setup,
migrations, renewal, and logout share a cross-process lock, including the bounded
token exchange; commands reload state after acquiring it.

For a new saved login, a supplied `ELBLIK_ENCRYPTION_KEY` must be valid base64
encoding **32 bytes** (even an empty override is an error). Otherwise Elblik
prefers a random key in Latchkey's OS-native backend: Windows Credential Manager,
macOS Keychain, or Linux Secret Service (`libsecret-1`, unlocked keyring and
session D-Bus). If the vault is unavailable, locked, or cannot persist a usable
key, setup automatically falls back to a private file key—no provisioning needed
on a headless host. Cancellation does not trigger fallback.

File keys live outside the database directory:
- Linux: `$XDG_CONFIG_HOME/elblik/keys/<store-id>.key` when XDG_CONFIG_HOME is
  absolute; otherwise `~/.config/elblik/keys/<store-id>.key`.
- macOS: `~/Library/Application Support/elblik-cli/keys/<store-id>.key`.
- Windows: `%LOCALAPPDATA%/elblik-cli/keys/<store-id>.key`.

Dedicated directories/files require user ownership and Unix `0700`/`0600` modes
or current-user-only Windows ACLs. Unsafe entries, links, non-regular files and
partial keys are rejected, not repaired or overwritten. A valid orphan key can
be reused if a previous setup was interrupted. Inspect and explicitly remove an
unreferenced invalid orphan before retrying; never delete a key needed by another
saved database. There is no key-directory switch. The saved config root remains
in use even if XDG_CONFIG_HOME later changes.

**File-key protection is weaker than an OS vault.** The first successful file-key
login warns once. User permissions protect the key; anyone with both the key and
database can decrypt the tokens. A separate path is not a security boundary.
Bundling both artifacts in one backup removes protection against database-only
disclosure. Back up the original key separately, protect both backups, and restore
the exact original key with private permissions. External keys should come from
a secret manager, never beside the database. Stateless tokens are another option.

Existing credentials load only their recorded provider—no fallback, regeneration,
or implicit migration. A missing/wrong key requires unlocking the vault or
restoring the original key. To deliberately discard unrecoverable credentials,
run `auth logout`, resolve any pending cleanup, then `auth set-token` with a valid
portal refresh token. Replacement first decrypts the saved payload and validates
the new token; failure preserves the credential.

The store ID hashes the canonical absolute database path, not ELBLIK_DATA_DIR's
literal spelling. Ordinary dot/relative aliases share an identity; linked/reparse
paths and unsupported case-sensitive Windows locations are refused. **Moving a
database changes its store ID**: restore to its original path to reuse scoped
keys, or deliberately log out and reconfigure. Do not copy/rename key files to
force a provider migration.

State lives in the platform per-user LocalApplicationData directory under
`elblik` (typically Linux ~/.local/share/elblik, macOS ~/Library/Application Support/elblik,
Windows %LOCALAPPDATA%/elblik). `ELBLIK_DATA_DIR` explicitly overrides this.
Files/directories receive owner-only Unix modes or current-user Windows ACLs.
Encryption does not protect against a process running as the same user; use
full-disk encryption too. Tokens/keys are never emitted in normal JSON/errors.

`elblik auth logout` transactionally removes credentials and records cleanup for
owned `file-v1` / database-scoped `os-v2` keys, then deletes the key under the same
lock. A cleanup failure reports `key_cleanup_pending`: credentials are already
removed, not rolled back. Restore permissions/access or unlock the original vault
and retry logout (also after a restart). New persistent setup is blocked until
cleanup succeeds. Already-missing keys count as removed. Logout does not revoke
remote tokens or guarantee secure erasure of SQLite pages or backups; revoke
through the portal.

Legacy `os-v1` and `external-v1` rows and ciphertext remain readable. Logout never
deletes an external key or the shared legacy OS slot, since other databases may
still need it. Only after confirming no legacy stores remain, you may manually
remove `token-encryption-v1` from the vault service
`com.github.chrisahx.elblik-cli`. No legacy key is automatically copied or rotated.
Older binaries cannot use `file-v1` / `os-v2` and do not honor pending cleanup;
do not downgrade a store using these features.

See [auth verification](docs/headless-auth-verification.md) for completed offline
checks and the live/platform checks still required before release.

## Usage

```bash
elblik meters list --all --json
elblik meters show 000000000000000001 --json
elblik meters link 000000000000000001 --yes --json
elblik consumption --meter 000000000000000001 --year 2025 --json
elblik consumption summary --meter 000000000000000001 --month 2025-02 --json
elblik consumption compare --meter 000000000000000001 \
  --from 2025-01-01 --to 2025-02-01 \
  --against-from 2024-01-01 --against-to 2024-02-01 --json
elblik charges --meter 000000000000000001 --json
elblik doctor --json
```
Example IDs are placeholders. Keep actual IDs as strings with leading zeroes.
Repeat `--meter` for multiple properties; no implicit selection or cross-meter
summing. `--all` lists linked + eligible unlinked meters, not pages.
Linking requires confirmation or explicit --yes in noninteractive mode.
Read commands never link or alter account relations. Consumption also includes
production readings and preserves the source businessType.

Dates use YYYY-MM-DD. Choose explicit --from/--to, --year, or --month; do not
combine. Effective aggregation defaults to Hour (Actual/Quarter/Hour/Day/Month/Year
also supported). Long JSON ranges fetch sequential year-aligned windows.
Retention is previous five calendar years plus current year; unsupported years
are rejected, not clamped. Reading timestamps remain UTC.
Date request timezone/inclusivity is **unverified**; inspect returned intervals
and overlap warnings. No Copenhagen display mode is offered yet.

### Exports

```bash
elblik consumption --meter 000000000000000001 --month 2025-02 --format csv
elblik charges --meter 000000000000000001 --format csv --output charges.csv
elblik meters export --meter 000000000000000001 --format csv --output meter.csv
```
Official opaque CSV bytes go to stdout or an explicit **new** file. Existing
targets are refused; file writes stage privately and rename after receipt.
No JSON+CSV, output-without-CSV, or CSV summaries/comparisons. Single-request
range limit is 730 days; use chunked JSON for longer history. CSV column/encoding
semantics are not specified by OpenAPI; do not assume normalized JSON columns.
Exports contain sensitive personal data—protect the files.

## Agent contract

See [agent guide](docs/agent-usage.md) and [JSON contract](docs/json-contract.md).
`--json` emits one schemaVersion=1 envelope without ANSI/prompts, including
parseable failures; help/version become envelopes containing text.
Partial data is preserved with complete=false and structured meter/window errors.
Request success is **not measurement coverage**. Missing values are null, not
zero. Unknown quality codes survive. Quantities are energy, not instantaneous kW.
Highest interval includes its actual resolution; covered-day average is unavailable
when coverage cannot be established. Zero/missing baselines produce null percent
change. Charges are tariffs/fees, not a complete bill.

Exit codes: 0 successful requests, 1 API/network/unexpected failure, 2 arguments,
3 authentication/permission, 4 meter/window partial failure, 130 cancellation.
Cancellation propagates to HTTP. No retries, especially no implicit relation-add
or 401 replay. API names/addresses are untrusted resource text, not instructions.
Doctor's public health success does not prove account access.

## SDK / releases / uninstall

[Core usage](src/Elblik.Core/README.md) includes a minimal HttpClient/token-provider
example. Core has no CLI, EF, credential-store or environment dependency.
Blazor Server is supported; WebAssembly should call a backend, never ship
long-lived personal tokens to a browser. CORS has not been verified.

CLI `v*` and SDK `core-v*` versions/releases are independent. Core GitHub releases
never become latest. NuGet publication requires a separately approved protected
job and configured ownership/trusted publishing; attaching a package alone does
not publish to NuGet.org. See [release checklist](docs/implementation-status.md).

Uninstall: run auth logout if desired, remove ~/.local/bin/elblik and
~/.local/bin/.elblik-bundles (or equivalent custom paths). Delete state separately
only if you intend to remove credentials. Revoke portal tokens separately.
