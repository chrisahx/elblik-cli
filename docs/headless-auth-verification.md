# Headless authentication implementation verification

## Completed locally

- Baseline: 48 non-live .NET tests passed before implementation.
- `dotnet test -c Release --filter "Category!=Live"`: 74 passed.
- Python release/installer tests: 16 run, one integration test skipped because
  the release-archive environment variables were not supplied.
- Repository CSharpier format/check on changed C#, respecting generated-file
  ignores: passed.
- Linux x64 standalone publish with the release profile: passed.
- `python3 scripts/release.py smoke /tmp/elblik-headless-publish/elblik --version 0.1.0`:
  passed.
- `bash scripts/smoke-no-dotnet.sh /tmp/elblik-headless-publish/elblik 0.1.0`:
  passed.

## Packaged Debian 13 check (fake API, not live account verification)

Used a Debian 13 slim container with OS runtime prerequisites, no .NET or D-Bus
installation, running the packaged executable as UID 10001. A separate local
HTTPS fixture supplied dummy tokens and charges for a placeholder meter on an
internal Docker network; no real Eloverblik endpoint or account was contacted.
The fixture certificate was trusted only for this check.

Verified:

1. Redirected dummy portal token to `auth set-token`, with no token/key overrides.
2. Automatic file fallback and the human permissions warning.
3. Key length 32 bytes, file mode 0600, dedicated directory mode 0700.
4. From a fresh shell/process, `auth status --json` reported `file-v1`, and
   `charges --meter 000000000000000001 --json` decrypted the saved credentials
   and completed against the fixture.
5. Replacement succeeded without repeating the warning (`warnings: []`).
6. Logout succeeded and removed the original key.

This check caught a dependency on the runtime-private `System.Native` library
that worked under unit tests but failed in the single-file build. Metadata
validation now uses Linux statx / macOS fgetattrlist / Windows handle APIs instead.
The full packaged check and both release smoke commands passed afterward.

## CodeHealth review

Reviewed changed behavioral C# together, including provider selection, auth
lifecycle, commands, path identity, and private-file handling. Extracted native
persistence verification, committed cleanup completion, platform path checks,
handle validation and token input responsibilities. Final analysis reported no
syntax diagnostics, supported metrics/duplication coverage, and zero duplicate
groups. Tests, EF mappings, migrations/snapshots and DI wiring were excluded from
metric refactoring (tests and applicable source were still formatted/tested).

Retained these cohesive warning-level findings rather than splitting security
checks or declarative dispatch just to meet a metric:

- `LocalAuth.SetAsync`: complexity 6, 34 lines; keeps key validation, exchange and
  atomic credential save visibly inside the lock/key-buffer lifetime.
- `PrivateKeyTree.OpenUnixKey`: complexity 6; exclusive/open-existing handling,
  missing-file distinction and safe-handle ownership form one operation.
- `PrivateKeyTree.CreateWindowsDirectory`: 32 lines; explicit ACL construction
  and pinned security-descriptor lifetime remain together.
- `PrivateKeyTree.ValidateWindows`: complexity 7; checks owner, protected ACL,
  exact principal, access type and rights together.
- `FileKeys.ConfigRoot`: complexity 6; cohesive platform location selection.
- `ErrorClassification.Classify`: complexity 13, 45 lines; explicit existing
  exception-to-wire-contract mapping, with additive cleanup/storage diagnostics.

## Still required before release

- Live Debian 13 portal-token login, fresh-process status and charges for an
  actual linked meter, and logout. No live credentials were used locally.
- Real native-vault and legacy-native verification on suitable Windows/macOS/
  Linux hosts, including execution of platform-specific ACL/case checks. Local
  native-provider tests use an injected fake; only Linux platform branches ran.
- Other architecture/OS packaging matrix checks.

No meter linking or other account mutations were performed. No CLI release,
Core source change, Core release, tag, or publication was made.
