# Artifact store: configuration, keys, IAM policies and operations

<!-- File: artifact-store.md. Operator and developer guide for the connector framework's artifact store (build-connector-framework D8, threat model
     Q1, Q5, C38, C49, C52). Source of truth for the design is docs/architecture/threat-models/connector-framework.md. No key material or credential
     appears in this document or anywhere in the repository: every key shown is a placeholder. -->

Large results of definition-backed tools (more than 50 records or 64 KiB) are stored as **artifacts**: one encrypted JSON document per result,
`{"columns":[...],"records":[...],"truncated":bool}`. The model gets a summary and an artifact id, and may page the records with the built-in
`read_artifact` tool (50 records per call, 200 records and 256 KiB per agent step). Users download the whole document with
`GET /api/v1/artifacts/{id}/content` (permission `artifacts.download`, project access, audit row before the first byte).

## Who does what

| Host | Writes | Reads | Needs |
|---|---|---|---|
| Runner | encrypts, puts, commits, purges | decrypts for `read_artifact` and `artifactRef` | backend write/read/delete, KEK ring, SQL |
| Platform API | never | decrypts for the download route | backend **read only**, KEK ring, SQL |

The Platform API's dependency graph holds no `IArtifactStore`, no metadata writer and no purge (a test proves it). Its database role is also denied
writes on `artifacts.Artifacts` (role `platform_api_restrictions`).

## Configuration keys (section `Artifacts`)

| Key | Meaning |
|---|---|
| `Artifacts:Backend` | `Local` or `S3`. Unset = artifacts are off on that host (a large result then carries `artifactUnavailable: "ARTIFACT_STORE_NOT_CONFIGURED"`, never the full result). Anything else: the host refuses to start. |
| `Artifacts:Local:Root` | Folder for `Local`. Refused when the environment is `Production` unless `Artifacts:Local:AllowInProduction=true`. |
| `Artifacts:S3:BucketName`, `Prefix`, `Region`, `ServiceUrl`, `ForcePathStyle` | Bucket, key prefix (letters, digits, `.` `_` `-` `/`), region; `ServiceUrl` and `ForcePathStyle` for MinIO or another S3-compatible service. |
| `Artifacts:S3:ServerSideEncryption` | `AES256` (default), `aws:kms` (optional `KmsKeyId`) or `None` (Development only). |
| `Artifacts:S3:AccessKeyId`, `SecretAccessKey` | Static keys, **Development only** (or `AllowStaticKeys=true` as an explicit opt-in). User secrets or environment variables only. |
| `Artifacts:Encryption:KeyEncryptionKeys:{id}` | Base64 of exactly 32 random bytes (not all zero). Any number of ids. |
| `Artifacts:Encryption:ActiveKeyEncryptionKeyId` | The id new writes use. Must name a configured key, or the host refuses to start. |
| `Artifacts:MaxBytesPerTenant` | Tenant quota in plaintext bytes, default 10 GiB. Per artifact 16 MiB, per run 500 artifacts and 512 MiB (platform constants). |
| `Artifacts:PurgeIntervalSeconds` | Runner purge cadence, default 300. |

The tenant retention (1 to 365 days, default 30) is set by a tenant Admin with `PUT /api/v1/artifacts/settings`; lowering it applies to artifacts that
already exist (readers refuse them at once, the purge deletes them).

## Development keys (user secrets, never a file in the repository)

```powershell
# generate a random 32-byte key and store it for the Runner and the Platform API (both need the same ring)
$key = [Convert]::ToBase64String((1..32 | ForEach-Object { Get-Random -Maximum 256 }) -as [byte[]])
dotnet user-secrets set "Artifacts:Encryption:KeyEncryptionKeys:dev1" $key --project src/AgentRunner/AgentPlatform.AgentRunner.Worker
dotnet user-secrets set "Artifacts:Encryption:ActiveKeyEncryptionKeyId" "dev1" --project src/AgentRunner/AgentPlatform.AgentRunner.Worker
dotnet user-secrets set "Artifacts:Backend" "Local" --project src/AgentRunner/AgentPlatform.AgentRunner.Worker
dotnet user-secrets set "Artifacts:Local:Root" "C:\wt-data\artifacts" --project src/AgentRunner/AgentPlatform.AgentRunner.Worker
# repeat the same four values for src/PlatformApi/AgentPlatform.PlatformApi
```

`appsettings*.json` files must never hold a value for `KeyEncryptionKeys`, `AccessKeyId` or `SecretAccessKey`; `NoCommittedArtifactSecrets` fails the build
when one does. Tests generate a random key per run in code.

## S3 credentials (threat model Q1, escalation E3)

The Credential Broker returns lease metadata only and leases need a running run, so no host can take S3 credentials from it in this release.

* **Production:** workload identity only. The store uses web identity (IRSA: `AWS_WEB_IDENTITY_TOKEN_FILE`), an ECS task role, or an instance profile.
  Static keys are refused unless the environment is `Development` or `Artifacts:S3:AllowStaticKeys=true`.
* **Development:** MinIO or any S3-compatible service with static keys from user secrets or the environment.
* **Later:** a `BrokerArtifactCredentialSource` for the Runner when the Broker gains platform leases that return short-lived material (owner decision).

### IAM policy: Runner identity (write, read, delete under the prefix; no `ListBucket`)

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Sid": "ArtifactObjectsReadWriteDelete",
      "Effect": "Allow",
      "Action": ["s3:PutObject", "s3:GetObject", "s3:DeleteObject"],
      "Resource": "arn:aws:s3:::<bucket>/<prefix>tenant/*"
    }
  ]
}
```

### IAM policy: Platform API identity (read only)

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Sid": "ArtifactObjectsReadOnly",
      "Effect": "Allow",
      "Action": ["s3:GetObject"],
      "Resource": "arn:aws:s3:::<bucket>/<prefix>tenant/*"
    }
  ]
}
```

### Bucket policy

Block all public access; deny requests when `aws:SecureTransport` is `false`; deny `s3:PutObject` without server-side encryption
(`s3:x-amz-server-side-encryption` not `AES256` or `aws:kms`). With `aws:kms`, grant each identity use of the key (`kms:GenerateDataKey` for the Runner,
`kms:Decrypt` for both). Objects hold ciphertext only; the data keys are wrapped with the platform KEK and stored in SQL, so a bucket read alone exposes
nothing readable.

## Envelope encryption

Per artifact a random 256-bit data key encrypts the content once with AES-256-GCM (random 96-bit nonce). The data key is wrapped with the active KEK
(AES-256-GCM, same AAD). The AAD is `artifact:v1|tenantId|projectId-or-none|runId|artifactId` (lower-case GUIDs), so a ciphertext moved under another
artifact fails to decrypt. The row stores `KekId`, `WrappedDek`, `DekNonce`, `ContentNonce` and the ciphertext SHA-256. Nothing about the key is in the
object name. The object key is `{prefix}tenant/{tenantId}/project/{projectId|none}/run/{runId}/step/{nodeKey}/{artifactId}.bin`, every segment a GUID.

## Key rotation

1. Add the new KEK to `Artifacts:Encryption:KeyEncryptionKeys` on the Runner and the Platform API, set `ActiveKeyEncryptionKeyId` to it, restart. New
   writes use it; old KEKs stay decrypt-only.
2. Run the command on a Runner host (same configuration as the service). It re-wraps data keys in SQL only; no object is rewritten:

   ```powershell
   dotnet AgentPlatform.AgentRunner.Worker.dll --artifact-kek-counts            # rows per KEK id
   dotnet AgentPlatform.AgentRunner.Worker.dll --rewrap-artifact-keys --max-rows=10000
   ```

   Exit code 0 means every row is on the active key, 1 means rows remain on another key or some rows failed, 2 means bad arguments or no backend.
3. When `--artifact-kek-counts` shows zero rows for the old id, remove that KEK from configuration. A row whose KEK is missing is an error
   (`ARTIFACT_KEY_MISSING`), never a fallback and never plaintext.

## Retention and purge

A Runner hosted service runs under the SQL lease `runner:artifact-purge` (one instance at a time). It deletes the object first (key rebuilt from the row's
GUID columns), then marks the row `Deleted`, in batches of 500, for artifacts past `ExpiresAt` or past `CreatedAt` plus the tenant's current retention,
and for `Pending` rows older than one hour (a crash between put and commit). Readers accept `Committed` rows only and never past the effective expiry.

## Codes

`artifact_not_found` (one answer for every artifact the caller may not read), `ARTIFACT_INTEGRITY`, `ARTIFACT_KEY_MISSING`, `ARTIFACT_TOO_LARGE`,
`ARTIFACT_RUN_QUOTA`, `ARTIFACT_TENANT_QUOTA`, `ARTIFACT_WRITE_FAILED`, `ARTIFACT_STORE_NOT_CONFIGURED`, `ARTIFACT_READ_BUDGET_EXHAUSTED`.
