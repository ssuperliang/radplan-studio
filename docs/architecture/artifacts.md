# Immutable Artifact Store

**Status:** Implemented by [T1.3.2](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.2-implement-immutable-artifact-store.md) (2026-12-31, in review); HTTP delivery and access tokens added by [T1.3.5](../WorkItems/work-items/E1-platform-deployment-and-engineering-foundation/F1.3-persistence-identity-and-security/T1.3.5-establish-secrets-and-encryption.md) ([secrets and encryption](secrets-and-encryption.md)).  
**Sources:** Architecture v0.3 §18–19 (object-store layout, immutable artifacts), §11; TPS-FR-184, TPS-FR-185; AR-004.  
**Implementation:** [src/BuildingBlocks/RadPlan.Artifacts](../../src/BuildingBlocks/RadPlan.Artifacts).  
**Metadata:** `platform.artifacts` via [RadPlanDbContext](../../src/BuildingBlocks/RadPlan.Persistence/RadPlanDbContext.cs) and [ArtifactRepository](../../src/BuildingBlocks/RadPlan.Artifacts/ArtifactRepository.cs).

## Purpose

Large clinical objects (original DICOM instances, volumes, dose grids, meshes, checkpoints) are immutable blobs addressed by their SHA-256 content hash. PostgreSQL stores only metadata and references; bytes live in the artifact store. This task establishes the store abstraction, integrity rules and two interchangeable backends:

- **FileSystem** — local/standalone default; staging and content-addressed directories on one volume so publication is an atomic rename.
- **S3** — S3-compatible object storage (Amazon S3, MinIO, on-prem gateways) using the AWS SDK with path-style addressing and configurable endpoint/region; credentials come from configuration/environment (never source control).

## Invariants

| Rule | How it is enforced |
|---|---|
| Keys are content-addressed and contain no PHI | `ArtifactKeys.FinalKey(hash)` = `sha256/<sha256>/content`; `NormalizeSha256` rejects malformed hashes/path traversal; object-store keys never include patient names/identifiers. |
| Partial uploads are never addressable | `StageAsync` writes to a non-addressable staging area/key while computing SHA-256; only `PublishAsync` verifies the staged bytes again (hash + length) and atomically moves/copies them to the final key. |
| Tampered staging is never published | Staging bytes are re-hashed at publish; mismatch moves staging to quarantine (filesystem) or deletes it (S3) and throws `artifact_integrity_failed`. |
| Corrupt stored blobs are never served | `OpenReadAsync` verifies stored bytes (or downloads/verifies to a temporary file for S3) before returning a stream; failure quarantines the blob and throws. `ArtifactService` marks metadata `quarantined` so later opens fail closed. |
| Corrupt existing content does not block a valid republish | `PublishAsync` verifies existing destination bytes; corrupt destination is moved to quarantine/removed before the verified staged bytes replace it. |
| Publication is idempotent | Publishing identical content returns the same hash; existing valid bytes are reused and staging is discarded. |
| Metadata only exists for published content | `ArtifactService.PublishAsync` stages/publishes first, then upserts `platform.artifacts` (`state=published`). Failed publication leaves no metadata and no addressable object. |
| Published files are read-only on disk | `FileSystemArtifactStore` marks published content read-only (`0440` on Unix, `ReadOnly` attribute on Windows) as defense in depth; integrity is still verified on every open and corruption is quarantined. Tests simulating on-disk corruption restore write permission first, mirroring an external process with filesystem access. |

`platform.artifacts` columns: `sha256` (PK, 64 hex), `byte_length`, `media_type`, `storage_key`, `state` (`published` | `quarantined`), `created_at`. Schema version `1.1.0`; migration `AddArtifactMetadata` is additive and rolls back to the initial platform schema without affecting other data.

## Configuration

`Artifacts` section (`ArtifactStoreOptions`):

| Key | Default | Notes |
|---|---|---|
| `Artifacts:Backend` | `FileSystem` | `FileSystem` or `S3`. Unknown values fail startup validation. |
| `Artifacts:RootDirectory` | `data/artifacts` | Filesystem root; for S3, local staging directory. Must be writable. |
| `Artifacts:ServiceUrl` | — | Required for S3; must be absolute; HTTPS required unless `RequireHttps=false` (local evaluation only). |
| `Artifacts:Bucket` | — | Required for S3. |
| `Artifacts:Region` | `us-east-1` | Signing region for S3-compatible stores. |
| `Artifacts:AccessKey` / `Artifacts:SecretKey` | — | Required for S3; inject via environment/secret configuration, never commit. |
| `Artifacts:RequireHttps` | `true` | Refuse plain-HTTP S3 endpoints unless explicitly disabled for local MinIO/testing. |

Startup validation (`ArtifactStoreOptionsValidator`, `ValidateOnStart`) lists every problem (unknown backend, missing endpoint/bucket/credentials, insecure endpoint) and fails boot.

## Access and delivery

Artifacts are not publicly addressable. `POST /api/v1/artifacts/{sha256}/access-tokens` (permission `artifact.read`) issues a short-lived `ArtifactAccessGrant` bound to the current user and artifact hash; `GET /api/v1/artifacts/{sha256}` requires the authenticated session, `artifact.read` and the `X-RadPlan-Artifact-Token` header, then streams bytes from the store's verify-before-serve path with `Cache-Control: no-store`, `Pragma: no-cache` and `X-Content-Type-Options: nosniff`. Missing artifacts return `404 artifact_not_found`; corrupt/quarantined artifacts return `409 artifact_integrity_failed`. Token format, signing-key resolution and validation rules are in [secrets and encryption](secrets-and-encryption.md).

## Tests and boundaries

- [FileSystemArtifactStoreTests](../../tests/integration/RadPlan.Artifacts.Tests/FileSystemArtifactStoreTests.cs): round trip; staged-only content not addressable; tampered stage rejected; corrupt blob quarantined; idempotent publish + corrupt repair; invalid hash rejected.
- [S3CompatibleArtifactStoreTests](../../tests/integration/RadPlan.Artifacts.Tests/S3CompatibleArtifactStoreTests.cs): staging key → copy → cleanup; failed copy leaves nothing addressable; truncated upload rejected; corrupt object quarantined and never served. Uses an in-memory `IS3BlobClient` fake, so no external S3 service is required in CI.
- [ArtifactServiceTests](../../tests/integration/RadPlan.Artifacts.Tests/ArtifactServiceTests.cs): PostgreSQL metadata + filesystem store end-to-end, including corruption marking the artifact `quarantined` (skipped unless `RADPLAN_TEST_POSTGRES` is set; CI sets it).
- [ArtifactsHostTests](../../tests/integration/RadPlan.Server.Tests/ArtifactsHostTests.cs): server DI wiring with real PostgreSQL metadata.
- [SecretAndArtifactHostTests](../../tests/integration/RadPlan.Server.Tests/SecretAndArtifactHostTests.cs): HTTP token issuance/download round trip, token and hash validation failures, admin denial and no-store headers.
- [ArtifactAccessTokenServiceTests](../../tests/integration/RadPlan.Security.Tests/ArtifactAccessTokenServiceTests.cs): token issue/validate, expiry, tamper, subject/artifact mismatch and key failures.

**Release gates (not claimed here):** qualification against the site's S3-compatible provider/MinIO (TLS, bucket policy, SSE, retention/lifecycle), object-lock/immutability policy, large-file bandwidth/timeout targets and backup/restore drills (T1.5.5 tooling and seams covered by the [backup/restore runbook](../engineering/operations-backup-restore.md); site S3 snapshot execution and drills remain release gates). The S3 code path is covered by contract tests with an injected client; live S3 endpoint testing requires infrastructure credentials not present in the build sandbox.
