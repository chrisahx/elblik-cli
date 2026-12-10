# Plan: automatic saved authentication on headless systems

Make `elblik auth set-token` work on a headless Debian host without Secret Service or a manually provisioned key. Keep the existing portal refresh token flow (secret prompt or redirected stdin), both stateless authentication modes, and `Elblik.Core` unchanged. The SQLite database still stores only the encrypted token payload, not the encryption key.

## 1. Provider selection and compatibility

Elblik already has a string discriminator, `Credential.KeyProvider`. Keep `os-v1` and `external-v1` readable as-is and add `file-v1`; unlike Monta, no migration of an `ExternalKey` boolean is needed. Leave the ciphertext format and token reuse deadlines unchanged. Centralize provider IDs and load/delete dispatch in `TokenKeys`, with a small injectable Latchkey adapter so tests never depend on the machine's vault.

For a **new** credential, under the existing `LocalStore` state lock:

1. If `ELBLIK_ENCRYPTION_KEY` is present, require valid base64 decoding to exactly 32 bytes. An empty or invalid override is an error, not a reason to fall back.
2. Otherwise try to load or create a usable key in the OS vault. An unavailable or locked vault, an unusable entry, or failure to persist the key allows file fallback for new credentials only. Never overwrite an invalid native entry or treat cancellation as vault unavailability.
3. If falling back, reuse a valid orphan file for this database or exclusively create a random 32-byte key. Reject invalid or unsafe orphans and give explicit cleanup guidance; do not silently replace them. Orphan reuse applies when selecting the file provider, not ahead of the explicit override or a working native store.

For **existing** credentials, load only the recorded provider. No fallback, regeneration, re-encryption under another provider, or implicit provider migration. Unknown providers fail closed. Report how to recover (unlock the vault, restore the original key, or deliberately log out and reconfigure with a valid portal token).

**Native key ownership:** Today's `os-v1` uses one vault slot for the user, even across different `ELBLIK_DATA_DIR` values. Keep that slot readable for legacy rows, but do not delete it automatically on logout: other databases may still need it. Document manual removal only after confirming no legacy stores remain. Use a database-scoped slot for new native credentials (`os-v2`) so logout can safely remove it. Do not copy or rotate legacy keys automatically.

## 2. File-key location and protection

On Linux, use `$XDG_CONFIG_HOME/elblik/keys/<store-id>.key` when `XDG_CONFIG_HOME` is absolute and `~/.config/elblik/keys/<store-id>.key` otherwise. The default database stays at `~/.local/share/elblik/elblik.db`. On macOS use `~/Library/Application Support/elblik-cli/keys`; on Windows use `%LOCALAPPDATA%/elblik-cli/keys`. Fail clearly if a suitable absolute user config location cannot be determined. Do not place keys in a custom database directory or allow an override that collapses the separation. No new key-directory switch or commands in this version.

Derive a stable identifier from the canonical absolute database path, not just the directory name or literal `ELBLIK_DATA_DIR`. Use the same path identity for the state lock and key lookup. Normalize ordinary path aliases and handle filesystem case rules; reject ambiguous link/reparse aliases where a consistent identity cannot be guaranteed. Use the same ID for the new native slot. Record the resolved config root for each `file-v1` credential so subsequent reads and logout use its original location even if `XDG_CONFIG_HOME` changes. Derive and validate the dedicated directory and filename rather than accepting an arbitrary file path from SQLite. Document that moving a database changes its store ID.

- Use dedicated user-owned directories (`0700`) and regular key files (`0600`) on Unix, with equivalent current-user-only ACLs on Windows. Set permissions at creation. Reject unsafe existing key paths, ownership, permissions and ACLs; do not chmod unrelated parent directories.
- Refuse links/reparse points in the dedicated key tree and non-regular files (including FIFOs); use no-follow/handle-based checks as needed so a path check followed by a normal open is not the only protection. Reuse safe parts of `PrivateFiles`, but not its `OpenOrCreate` load or permission-repair behavior.
- Create exclusively and flush before encrypting. Load existing keys without creation and validate exactly 32 raw bytes. Coordinate create/read/delete under the state lock; never truncate or overwrite another key. An interrupted creation may leave an orphan; fail safely on a partial file rather than replacing it. Best-effort clean up only a key created by the current failed attempt when it is certain no credential references it.
- Never write key material to logs, JSON, exceptions, or temporary files; clear key buffers where practical.

## 3. Integrate with the Elblik auth lifecycle

- **`auth set-token`:** Resolve the key before `ElblikAuthClient.ExchangeAsync`; for replacements, also decrypt the existing payload first. Keep lock ownership across selection, validation, exchange and save so concurrent commands cannot change providers mid-operation. Persist provider and encrypted tokens together; a rejected portal token must not alter an existing credential. Keep the network wait bounded by the existing client timeout and cancellation.
- **Read/renew:** Load only the recorded provider and retain the current refresh locking/reload safeguards. `ELBLIK_ACCESS_TOKEN` and `ELBLIK_REFRESH_TOKEN` remain mutually exclusive and stateless: ordinary API calls in either mode must not open SQLite, access Latchkey, or touch the key directory.
- **Output:** On the first successful saved login using a file key, show a human warning that user permissions, not an OS vault, protect the key and that someone with both files can decrypt the tokens. Include a structured success warning (e.g. `file_key_storage`) in JSON without changing the single-object envelope, printing secrets, or adding prompts. Do not repeat the warning on replacement, renewal, or reads. Add nonsecret `keyProvider` to `auth status` when a saved credential exists. Status reads metadata only; update `doctor` to describe the fallback without claiming to probe key usability. Document additive fields in `docs/json-contract.md`.
- **`auth logout`:** Remove the credential and record a nonsecret pending-cleanup marker for owned `file-v1`/`os-v2` keys in the same SQLite transaction. Add a small EF migration for the marker and nullable file-provider config root; leave existing provider values and ciphertext untouched. After commit, delete the associated key while holding the same lock, then clear the marker. Missing keys count as already removed; unsafe paths and other cleanup failures leave the marker intact. Retrying logout works without a credential row, and new persistent setup refuses to proceed until pending cleanup is resolved. Use a stable diagnostic that distinguishes “credentials removed, key cleanup pending” from a rollback; do not claim remote revocation or secure erasure. Never delete external keys or the shared legacy slot. Copy the file-provider config root into the marker so a change of config root cannot clear it by checking a different file.

## 4. Tests and verification

Extend `tests/Elblik.Tests/Cli/AuthTests.cs` and CLI command tests with fake native and HTTP backends, isolated config roots, and temporary real SQLite databases:

- Native preference, unavailable/locked vault, failure to persist, file fallback warning, fresh-process file reuse, and external override validation.
- Legacy database fixtures for `os-v1` and `external-v1` survive the storage migration and still decrypt unchanged payloads. Missing, wrong, corrupted, or unknown keys/providers must not trigger replacements or remote token calls during setup.
- Concurrent setup and refresh (including lock contention during token exchange), path aliases, independent data directories, interrupted/invalid orphans, private modes/ACLs, and unsafe path/file types. Include Windows and Unix coverage where platform checks differ.
- Logout isolation, partial cleanup failures and retry after restart, already-missing keys, and no deletion from external or shared legacy slots. Check crash boundaries around committing a cleanup marker and deleting a key.
- JSON warning/status/logout diagnostics without secrets and no key/DB access for either stateless mode. Status and doctor must not probe native key availability.

Update `README.md` to explain the automatic fallback, its weaker protection, how to back up/restore the original key separately from the database, and how to recover from missing keys or pending cleanup. A separate path is not a security boundary; bundling both artifacts removes the protection against database-only disclosure. Explain downgrade limitations: older binaries cannot use new providers and do not honor pending cleanup.

Run the repository CSharpier/CodeHealth process for changed C#, `dotnet test -c Release --filter "Category!=Live"`, and the CLI packaging workflow's smoke checks (`scripts/release.py smoke` and `scripts/smoke-no-dotnet.sh`). On headless Debian 13 without Secret Service, run the packaged CLI as an unprivileged user: feed the portal token via stdin to `elblik auth set-token`, then from a fresh shell with no key/token overrides check `elblik auth status --json`, read `elblik charges --meter <linked-meter-id> --json`, and log out. Verify the one-time warning, private key permissions, and key removal. Confirm native and external legacy logins on suitable hosts. No meter-linking or other mutating account commands during live verification.

## Delivery order

1. Add provider dispatch and the native test adapter; prove existing rows remain readable.
2. Implement database-scoped native keys and the file-key lifecycle with targeted tests.
3. Integrate setup, renewal, output, and retryable logout with the storage migration.
4. Update docs, format/review, run offline and headless checks, then release the CLI only with explicit approval. No Core release.
