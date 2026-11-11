---
name: build-asset-secrets
description: Tier 8.5 — closes the step-details residual risks: a "secret" option for Text assets whose values are never shown back, and web-address query strings removed from step payloads.
---

# Build: Asset Secrets and Step Payload Hardening

## Tier & dependencies
- Tier: 8.5
- Depends on: `build-run-step-details` (merged `cddd533`), `build-assets-service`, `build-console-module-fixes` (Assets edit)
- Security-sensitive: secrets. The Architect runs on Opus, and `security-agent` is a mandatory reviewer who must **re-review any fix for a blocking finding** before approval.

## Source of truth: owner decisions, 2026-11-11
After the step-details security review (Sentinel-Steps), the owner said yes to both residual-risk fixes:
1. **Text assets get a "secret" option.** A secret value is never shown back after it is saved, anywhere: not in the Assets list or editor, not in the API, and not in run step details.
2. **Web addresses in step payloads lose their query string.** Capability URLs and keys in query strings (`?sig=`, `?appid=`, Slack webhook links) are only partly redacted today.

## Current state (checked by the coordinator on master `aa1eb97`)
- **Assets:** `assets.Assets` (migration 0017) holds `TextValue`, `IntegerValue`, `BoolValue`, `JsonValue` and, for Credential type only, `(CredentialTargetType, CredentialScopeName)` pointers. Types: `AssetsService.Domain/Enums/AssetType.cs` (Text, Integer, Bool, Json, Credential). Credential assets are pointers, never secrets.
- **Binding into runs:** `AgentRunner.Application/Bindings/BindingResolver.cs` resolves `{{assets.*}}` bindings into node `Properties`, and refuses Credential assets. `AgentRunner.Infrastructure/Orchestration/ResolveAssetsActivity.cs` looks the values up once per run and records them in DTF history (a snapshot, for replay), through `SqlAssetValueSource`.
- **Step details:** `GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N` (Gateway, `RunStepDetailsService`, `RunHistoryParser.ExtractStep`) serves input `{"properties":{...},"previousOutput":...}` and output, redacted by `IRunPayloadRedactor` (key-based and pattern-based, recursive into JSON held in strings, fail closed), then cut at 8,000 characters.
- **Residual risks (security review):** a secret Text asset value under an innocuous property name is shown; query-string keys and capability URLs in URL-valued properties are only partly hidden. The Assets API is open to every tenant member for reads.

## Deliverables
- [ ] **Secret flag:** a new migration (next free number at finish; 0036 today) adds `IsSecret BIT NOT NULL DEFAULT 0` to `assets.Assets`, valid only for Text (a check constraint). Domain, application and API carry it. Additive; existing rows stay not-secret.
- [ ] **Write-only value:** for a secret asset, every read (list, get, project tab, search) returns the value as withheld, with a flag the Console uses to show "Secret value hidden". Updating a secret asset may replace the value but never reads it back. Turning the flag off requires entering a new value (so it cannot be used to reveal the old one). Cover both through the Gateway and the Assets service directly.
- [ ] **Masked in step details:** secret values must never reach the Console through step details. Design choice for the Architect, recorded in the ledger:
  - preferred: carry the secret-ness alongside the resolved value so the Gateway can withhold the properties bound to secret assets, without changing what replay sees; or
  - mask by value: the Gateway replaces occurrences of the run's secret asset values in payloads before redaction.
  
  If the chosen design changes orchestration inputs or history shapes, it must be versioned and replay-safe (old histories still replay and still render), with a replay test. Say plainly in the report that DTF history at rest still contains the plaintext value (a known limit, the same as today for any value a node receives), and what would remove it.
- [ ] **Query strings:** in step details input and output, any string that is an absolute `http`/`https` URL keeps its scheme, host and path, and its query string and fragment are replaced with a fixed marker (for example `?[query removed]`). This includes URLs nested in JSON held in strings. Apply it in the redactor chain before the cut, failing closed.
- [ ] **Console:** the Assets create and edit forms get a "Secret" checkbox for Text assets with a one-line explanation; secret rows show "Secret value hidden" and never the value; the step details drawer shows withheld properties as hidden. Help pages `assets.md` and `runs.md` updated.

## Definition of done
- Tests on a real database (`AGENTPLATFORM_TEST_DATABASE`):
  - the migration, including the Text-only constraint;
  - every read path withholds secret values, through the Gateway and the Assets service;
  - the flag can't be turned off without a new value;
  - a run binding a secret asset shows it as withheld in step details, including nested in JSON;
  - URL query strings are removed, including nested ones;
  - old histories still render;
  - replay tests if the orchestration path changed.
- The full Gateway, Assets, Agent Runner and Console suites pass, and `npm run build` passes.
- **Security review (mandatory),** with re-review of any blocking fix before approval.

## Do not
- Do not turn Text secrets into a second secrets store for credentials. Credentials stay with the Credential Broker; the help text says so.
- Do not offer any "reveal" control.
- Do not log secret values, and check that existing asset logging doesn't.

## Isolation
- Branch `feat/asset-secrets` from `master`, worktree `C:\wt\secret`, database `AgentPlatformSecret`, ports 79xx. Follow `CLAUDE.md`'s recipe, including `MSBUILDDISABLENODEREUSE=1` and `dotnet build-server shutdown`.
- Status docs not edited on the branch; ready-to-paste blocks in the report. Help pages edited on the branch.
