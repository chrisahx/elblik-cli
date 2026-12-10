# JSON schema version 1

Every --json invocation emits exactly one JSON object followed by newline:
```json
{"schemaVersion":1,"complete":true,"data":[],"metadata":null,"errors":[]}
```
Property names use camelCase; enums are strings. Nullable fields remain null.
Help/version put rendered text in data.text. Command parsing errors also use
this envelope. Human diagnostics do not appear in JSON stdout.

Top-level errors contain code, message, nullable httpStatus, requestId (GUID),
retryAfterSeconds. Error bodies, stack traces and credentials are omitted.
Partial results add partial_results at the top level and retain specifics in
data/metadata. Numeric per-meter errorCode is the API code; failed windows have
a safe string errorCode. Unreturned meters become explicit failed results.

- meters list: data array of meter records (meteringPointId, typeOfMP,
  hasRelation, address subset, reading occurrence, isMovedOut).
- meters show/link/charges: data array {id,success,errorCode,result}.
- auth set-token: data {state,refreshExpiry,warnings}. The additive warnings
  array contains `file_key_storage` only on the first successful saved login
  using a file key; replacement/renewal/reads do not repeat it. No extra envelope
  or prompt is emitted.
- auth status: data {source,state,accessReuseUntil,refreshExpiresAt,expiryBasis,
  keyProvider}. The additive keyProvider is the nonsecret recorded discriminator
  (`os-v1`, `os-v2`, `external-v1`, `file-v1`), or null without a saved credential.
  reuseUntil is not a claimed actual expiry. Environment source has unknown
  expiry and does not open local storage. Status reads metadata only; it never
  requests a token or probes key usability.
- auth logout: success data {state:"local_credentials_removed",
  remoteRevocation:false,secureErasureGuaranteed:false}. Error code
  `key_cleanup_pending` (exit 1) means credentials were removed but owned-key
  cleanup remains recorded; retry logout after restoring access. Setup also
  reports this code while cleanup is pending. This is not a rollback, remote
  revocation, or secure-erasure guarantee.
- Unsafe new file-key storage reports `key_storage_unsafe` (exit 1) with cleanup
  guidance; existing unreadable credentials report `authentication_required`.
- consumption: data {meters,from,to,aggregation,retrievedAt,windows,warnings,
  complete,coverageComplete}. Each window has from,to,results,errorCode,retryAfter,
  complete. Each result has meterId,accessPeriodId,success,errorCode,returnedFrom,
  returnedTo,readings,warnings,sourceDocumentId. Local accessPeriodId values are
  scoped to a response/window, not canonical authorization IDs.
- reading: meterId,accessPeriodId,seriesId,start,end,quantity,unit,quality,
  businessType,resolution. Timestamps are UTC ISO-8601; quantity is decimal or
  null. Missing intervals can be detected through gaps/warnings; absent readings
  are not synthesized as zero.
- summary: data array grouped by meterId/unit/businessType with observedTotal,
  averagePerCoveredDay,coveredDays,highestInterval,coverageComplete,
  unavailableReason. metadata retains the source range, window errors and
  requested/returned intervals. Averages/days are currently null because the
  necessary coverage and date semantics are unverified.
- compare: data array {current,baseline,delta,percentageDelta,
  percentageUnavailableReason,unequalDurations}; metadata includes current and
  baseline retrievals and comparisonCoverage.
- doctor: data is an array of independent component checks, not account proof.

complete refers to request/window success, **not** measurement coverage.
coverageComplete is currently null (unknown), including after exit zero.
unresolved_overlap_do_not_sum means totals for overlapping groups are unavailable.
Date input timezone/inclusivity is unverified. Readings use returned UTC times.

Exit 0 requests succeeded; 1 transport/API/unexpected error; 2 bad arguments;
3 authentication/permission failure; 4 per-meter/window failure; 130 cancelled.
Range transport failures are retained per window (exit 4); initial authentication
failure remains exit 3. CSV has no JSON envelope and conflicts with --json.
