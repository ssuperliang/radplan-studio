# Secrets, encryption, certificates and artifact access

**Status:** Implemented by [T1.3.5](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.5-establish-secrets-and-encryption.md) (2026-12-31, in review); builds on [security](security.md) (T1.3.3), [authorization](authorization.md) (T1.3.4) and [artifacts](artifacts.md) (T1.3.2).  
**Sources:** Architecture v0.3 §11, §18–19; TPS-FR-183/184/185; [F1.3 entry review](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/entry-review.md).  
**Threat model:** [docs/security/threat-model.md](../security/threat-model.md).  
**Implementation:** [RadPlan.Security](../../src/BuildingBlocks/RadPlan.Security) (`Secrets`, `Encryption`, `Certificates`, `Artifacts`, `Http`) and [ArtifactEndpoints](../../apps/server/Artifacts/ArtifactEndpoints.cs).

## Secret resolution

Secrets never belong in source control, `appsettings.json` or client bundles. `ISecretResolver` resolves references from mounted files (Docker/Kubernetes secrets) or the process environment and returns a `SecretValue` whose `ToString()` is always `[redacted]`; callers call `Reveal()` only at the point of use. `SecretRedactor.Redact(text, secrets)` removes known secret values from diagnostic text. Errors name the reference, never the value.

| Reference | Resolution |
|---|---|
| `env:NAME` | Environment variable `NAME` (validated variable-name syntax). |
| `file:NAME` | Simple file name under `Secrets:Directory`; path separators and `..` are rejected, and the resolved path must stay inside the directory. Trailing newlines are trimmed. |
| `NAME` (logical) | Mounted file `Directory/NAME` first, then environment variable `EnvironmentPrefix` + upper-cased name with non-alphanumerics replaced by `_`. |

Missing, empty, unreadable or malformed references fail with `SecretResolutionException` (`secret_not_found`, `secret_unreadable`, `secret_reference_invalid`).

## Field encryption (AES-256-GCM) and key rotation

`IFieldEncryption` encrypts individual fields with AES-256-GCM (12-byte random nonce, 16-byte tag). Envelope format: `v1.<keyId>.<nonce>.<ciphertext+tag>` (base64url). The caller supplies an associated-data context (for example record id + field name, `radplan.field.v1:` prefix), so ciphertext copied to a different field or record fails authentication. The key id travels with the ciphertext, allowing old keys to stay in the ring while data is re-encrypted.

- **Key material:** each key id maps to a secret reference (`Encryption:Keys:<id>`), resolved to a base64 value that must decode to exactly 32 bytes. Key ids are limited to 64 letters/digits/`-`/`_`. Key material is never logged or included in errors.
- **Rotation:** `ReEncrypt(envelope, context)` decrypts with the envelope's key and re-encrypts with `Encryption:ActiveKeyId`; legacy ciphertext remains decryptable while its key stays configured. `IFieldEncryption.TryGetKeyId` lets migration jobs find ciphertext still using an old key.
- **Fail closed:** unconfigured encryption (`ActiveKeyId` empty) throws `encryption_unavailable` when used; unknown key ids throw `encryption_key_unknown`; tampered data, wrong context or malformed envelopes throw `decryption_failed`. Configured-but-invalid keys fail startup validation (`FieldEncryptionOptionsValidator`, `ValidateOnStart`) with an actionable message.

## Certificate loading and expiry checks

`ICertificateService` loads a PKCS#12 certificate from `Certificates:CertificateFile` using a password resolved from `Certificates:PasswordReference` (a secret reference). `LoadCertificate()` fails closed (`CertificateException` with stable codes) when the certificate is not configured, the file is missing/unreadable, the password secret is unavailable, the PFX cannot be loaded, no private key is present, or the certificate is expired. `Check(certificate)` reports subject, thumbprint, validity window, `DaysUntilExpiry` and `ExpiresSoon` within `Certificates:ExpiryWarningDays` (0–365, default 30). Error messages never include the password. The expiry window is validated at startup (`CertificateOptionsValidator`, `ValidateOnStart`), and an out-of-range value fails the host with an actionable message.

## Artifact access tokens and download endpoint

Artifacts are downloaded with **both** the user's authenticated session and a short-lived, user- and object-scoped token. Permissions: `artifact.read` (planner, physicist, physician; not admin).

1. `POST /api/v1/artifacts/{sha256}/access-tokens` — requires authentication and `artifact.read`; returns `ArtifactAccessGrant { token, sha256, expiresAt }`. Tokens are `v1.<payload>.<signature>` (HMAC-SHA256 over the payload with a key resolved from `ArtifactAccess:SigningKeyReference`, minimum 32 bytes; payload binds subject user id, normalized artifact hash, expiry and token id). Lifetime is `ArtifactAccess:TokenLifetimeSeconds` (1–300, default 60). Invalid hashes return `400 validation_failed`; missing key configuration returns `503 service_unavailable` (fail closed); inactive users are denied. `ArtifactAccessOptionsValidator` (`ValidateOnStart`) rejects an empty signing-key reference or an out-of-range lifetime at startup.
2. `GET /api/v1/artifacts/{sha256}` — requires authentication, `artifact.read`, and header `X-RadPlan-Artifact-Token`. Validation checks signature (constant-time), payload shape, subject = current user (`403 forbidden` on mismatch), artifact hash = requested hash (`403 forbidden` on mismatch), and expiry (`401 unauthorized`, actionable detail to request a new token). Missing/malformed/tampered tokens return `401 unauthorized`. Unknown artifacts return `404 artifact_not_found`; corrupt/quarantined artifacts return `409 artifact_integrity_failed` (the store verifies bytes and quarantines before serving).
3. The response streams verified bytes as `application/octet-stream` with `Content-Disposition` absent, `Cache-Control: no-store`, `Pragma: no-cache` and `X-Content-Type-Options: nosniff`.

### No-store cache policy

`UseNoStoreApiCachePolicy()` (registered before authentication in the host pipeline) sets `Cache-Control: no-store`, `Pragma: no-cache` and `X-Content-Type-Options: nosniff` on every `/api` response, including error and challenge responses, so PHI-bearing payloads are never stored by browsers, proxies or shared caches. The download endpoint repeats the headers explicitly as defense in depth.

## Configuration

| Key | Default | Notes |
|---|---|---|
| `Secrets:Directory` | `/run/secrets` | Mounted secret directory for `file:` and logical references. |
| `Secrets:EnvironmentPrefix` | `RADPLAN_` | Prefix for logical-name environment lookups. |
| `Encryption:ActiveKeyId` | empty | Empty disables field encryption (operations fail closed). |
| `Encryption:Keys:<keyId>` | — | Secret reference to a base64 32-byte key; keep old keys during rotation. |
| `Certificates:CertificateFile` | empty | PFX path; empty means certificate loading unavailable. |
| `Certificates:PasswordReference` | — | Optional secret reference for the PFX password. |
| `Certificates:ExpiryWarningDays` | `30` | 0–365; validated at startup. |
| `ArtifactAccess:SigningKeyReference` | `env:RADPLAN_ARTIFACT_ACCESS_KEY` | Secret reference for the HMAC signing key (≥32 bytes); empty rejected at startup. |
| `ArtifactAccess:TokenLifetimeSeconds` | `60` | 1–300; validated at startup. |

## Tests

- [SecretResolverTests](../../tests/integration/RadPlan.Security.Tests/SecretResolverTests.cs): env/file/logical resolution and precedence, newline trimming, traversal/invalid-name rejection, missing-secret errors, redacted `SecretValue` and `SecretRedactor`.
- [FieldEncryptionServiceTests](../../tests/integration/RadPlan.Security.Tests/FieldEncryptionServiceTests.cs): AES-GCM round trip, context binding, tamper/malformed/unknown-key rejection, rotation with legacy decryption, invalid/unavailable configuration fail-closed.
- [CertificateServiceTests](../../tests/integration/RadPlan.Security.Tests/CertificateServiceTests.cs): valid PFX loading with secret password, expiry/expiring-soon checks, missing/wrong password/unconfigured failures.
- [ArtifactAccessTokenServiceTests](../../tests/integration/RadPlan.Security.Tests/ArtifactAccessTokenServiceTests.cs): issue/validate, clock-driven expiry, tamper, subject/artifact mismatch, malformed/missing, unavailable/short key, invalid hash/lifetime.
- [SecretAndArtifactHostTests](../../tests/integration/RadPlan.Server.Tests/SecretAndArtifactHostTests.cs): no-store/nosniff headers on API and error responses, secret-file key resolution, planner token issuance + download bytes/headers, admin `403 forbidden`, missing/tampered/mismatched tokens, `artifact_not_found`, invalid hash `400`, missing signing key `503`, and startup rejection of invalid `ArtifactAccess`/`Certificates` options.
- [SecurityOptionsValidatorTests](../../tests/integration/RadPlan.Security.Tests/SecurityOptionsValidatorTests.cs): artifact access reference/lifetime and certificate expiry-window validation rules.
- `OpenApiContractTests`: artifact routes, `X-RadPlan-Artifact-Token` header parameter, `ArtifactAccessGrant` schema conformance and `bearerAuth` security declarations.

**Release gates (not claimed here):** HSM/KMS custody instead of mounted encryption keys, site TLS certificate provisioning/renewal automation, key-rotation drills against production data volumes, external penetration test, and retention-approved PHI cache/export policy.
