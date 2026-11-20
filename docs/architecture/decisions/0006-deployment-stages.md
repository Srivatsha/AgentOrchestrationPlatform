# ADR 0006: Deployment stages and promotion across installations

<!-- File: 0006-deployment-stages.md. Architecture decision record for running the same product as separate installations per stage
     (Dev, UAT and Prod URLs), each with its own tenants and tenant Admins; how an installation declares its stage; how in-app
     environments relate to it; how workflow definitions move between installations (signed, versioned export and import packages);
     and how runners are bound to exactly one installation. Companion to ADR 0005 (execution machines). -->

- **Status:** Accepted in direction (owner, 2026-11-19). Not scheduled: build with `build-deployment-target`, after the AP milestone. Replaces the parked owner discussion "Tenant and environment migration of definitions".
- **Source of truth (owner, 2026-11-19):** "There cant be dev, staging and live tenants in all deployments. Same product is deployed in 3 regions Dev url, UAT url and prod url. In each deployed product, multiple tenants and its respective tenant admin can manage the tenants." "During runner installation, it should be configured to one environment URL only."
- **Related:** ADR 0005 (machines, 3.5, 3.10, 3.12), ADR 0003 (secrets: a vault per installation), spec section 4 (Workflow Registry, promotion), section 20 (identity), `ref.EnvironmentCodes`, chunk `build-deployment-target`.

## 1. Decision in one paragraph

The stage belongs to the **installation**, not to a tenant. The same Swyft build is installed separately per stage, each at its own URL with its own database, vault, sign-in realm and machines. Every installation holds many tenants, each managed by its own tenant Admin, and a tenant such as "Acme" exists independently in each installation. Each installation declares its stage in configuration. Environments inside an installation stay as data: an enterprise installation seeds only its own environment, while a single all-in-one installation (demo lab, pilot, small customer) keeps Dev, Staging and Prod as today. Definitions move between installations by **export and import** of signed, versioned packages; the target installation maps references by name and applies its own approval. **A runner is configured with exactly one installation URL** and can never serve another.

## 2. Today (master, 2026-11-19)

- One installation holds Dev, Staging and Prod as rows of `ref.EnvironmentCodes`. Promotion moves a version between them inside one database (`registry.WorkflowPromotions`), with `RequiresSeparateApprover` per environment.
- The Console header shows an environment badge from `VITE_ENVIRONMENT_NAME`, a build-time Console setting with no server-side meaning.
- Nothing moves definitions between databases. Tenant, project, user, workflow and version ids are database GUIDs, so they differ in every installation.
- Runners are configured with `PlatformApi:BaseAddress` and `CredentialBrokerBaseAddress` (and today a SQL connection string, removed by ADR 0005).

## 3. Decisions

**3.1 The installation declares its stage.**
- One setting per installation, `Deployment:Stage`, with the values `Dev`, `UAT` or `Prod`, plus `Deployment:Name` (for example "Swyft UAT") and its public URL.
- Every host refuses to start without it outside Development. The Platform API serves it to the Console (`session/me` or a public config route), so the header badge comes from the server, not a build variable.
- The stage drives policy, not code paths: Prod refuses shared machines (ADR 0005, 3.12), refuses dev-only sign-in and dev keys, and requires a separate approver on import (3.5).

**3.2 Tenants are per installation.**
- A tenant is created and managed in one installation. The same customer has a separate tenant in each installation it uses, with its own Admins, users, personas, projects, connections, credentials and machines.
- Nothing links tenants across installations automatically. Tenant ids are never compared across installations.
- A tenant Admin in UAT has no rights in Prod unless separately granted there; sign-in realms are separate (3.6).

**3.3 Environments inside an installation stay as data.**
- `ref.EnvironmentCodes` is seeded per installation:
  - **Staged installations** (the three-URL model) seed one environment matching the stage. In-app "promotion" then means "make this version live here", still maker-checker where configured.
  - **All-in-one installations** keep Dev, Staging and Prod, and in-app promotion works as today.
- The Console hides the environment choice wherever an installation has only one environment.
- No code is removed; the difference is seed data and display. The run's environment (ADR 0005, 3.10) is always one of the installation's own rows.

**3.4 Export and import packages.**
- **Export** (in the source installation, permission `workflows.export`): a package with one workflow version and everything it pins by version (sub-workflows, agents and their versions and contracts, tools, connector definitions and operations), plus a manifest.
- **References by name, never by id or value:** connections, credential scopes, assets, queues and model choices appear by name and type. Secrets, credential values, vault paths, run data and audit records are never exported.
- **Manifest:** package format version, source installation name and stage, source Swyft version, exporter, time, content hashes, and a signature by the source installation's export key (held in its vault, ADR 0003).
- **Import** (in the target installation, permission `workflows.import`, into a tenant and project the importing Admin chooses):
  1. Verify the signature against the trusted source installations configured in the target, and refuse an unknown source.
  2. Check compatibility: refuse a package format or Swyft version newer than the target supports, with a plain message.
  3. Map every named reference to the target project's own connections, scopes, assets and queues. Unmapped references block the import and are listed.
  4. Create new versions in the target (new ids), recording the source package hash and source version on each.
  5. The imported version is not live until approved under the target's own rules (3.5).
- **Ids and tenants from the package are never trusted** (tenancy rule): the target tenant and project come from the importing caller, validated as usual.
- Export and import write audit records in both installations; the import record carries the package hash so the two can be matched.
- **Transport:** a package is a downloaded file, uploaded to the target. A direct installation-to-installation push is not built; networks between stages are often closed on purpose.

**3.5 Approval on import.**
- An import into a Prod-stage installation always needs a second person to approve before the version goes live (the importer cannot approve their own import).
- In Dev and UAT installations this follows the environment's `RequiresSeparateApprover` setting.

**3.6 Each installation is self-contained.**
- Own database, own vault (or vault path prefix), own sign-in realm (a Keycloak realm or IdP client per installation), own service keys, own artifact store, own machines.
- A key, token or machine identity from one installation is never accepted by another: issuers and audiences carry the installation name.

**3.7 A runner is bound to one installation (owner, 2026-11-19).**
- The runner installer takes exactly **one installation URL**. Every other platform address the runner needs (Credential Broker route, LLM route, work routes) is discovered from that installation at enrolment, never configured separately on the machine.
- The enrolment token is issued by that installation and names it. The runner records the installation's name and signing key at enrolment and from then on refuses to send or accept work, tokens or discovery data for any other installation.
- Pointing a runner at a different installation means removing and re-enrolling it; the old machine identity is revoked in its own installation.
- So a machine's stage is always its installation's stage (ADR 0005, 3.10): a Dev machine can never take a Prod run.

## 4. Console changes

1. **Header badge** from the server's `Deployment:Stage` and `Deployment:Name`.
2. **Release:** environment selectors hidden when the installation has one environment; "Promote" reads "Make live" there.
3. **Export** on a workflow version (Release page): downloads the package and shows what it contains and which references the target must map.
4. **Import** (Release): upload, signature and compatibility result, the mapping form for references, then the imported version waiting for approval.
5. **Configure:** trusted source installations (name and public export key), Admin only, every change audited.
6. **Help pages:** Release (export, import, make live), Installations and stages.

## 5. Consequences

- **Good:**
  - Matches how enterprises run: separate networks and data per stage, change management between them, Prod data never in Dev.
  - Platform upgrades reach Dev, then UAT, then Prod; a bad build never hits live tenants first.
  - Machines, keys and Admins of one stage cannot touch another.
  - Small setups keep in-app Dev, Staging and Prod.
- **Cost:**
  - Two ways a version reaches live: in-app promotion (all-in-one) and import (staged). Both end in the same approval step to keep them from drifting.
  - Packages need a format version and compatibility rules maintained with every release.
  - The same customer is configured several times (connections, users, machines per installation); the mapping step at import is where mistakes show up, so it must be clear.

## 6. Open questions for the design review

1. Are agents, tools and connector definitions exported with the workflow (proposed), or imported separately first and referenced by name?
2. On re-import of a newer version of the same workflow, match by workflow name within the target project (proposed) or by a stable package id?
3. Should a UAT tenant Admin be able to export to Prod, or only Prod Admins import (proposed: anyone with `workflows.export` exports; only the target's Admins import)?

## 7. Build order (proposed)

1. **Now (small):** none required for the AP milestone, which runs on one installation.
2. **With `build-deployment-target`:** `Deployment:Stage` and name, server-driven badge, per-stage seed of `ref.EnvironmentCodes`, issuers and audiences carrying the installation name, runner bound to one URL (with ADR 0005).
3. **Then `build-definition-packages`:** export, import, mapping, signatures, compatibility, approval on import, audit on both sides.
