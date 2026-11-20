# Threat model: Browser engine on Playwright for .NET (`build-browser-engine`)

<!-- File: browser-engine.md. Full threat model for the Browser engine (ADR 0001; brief .claude/skills/build-browser-engine/SKILL.md):
     a real Chromium driven through Microsoft.Playwright inside the Agent Runner, isolated sessions per run, the catalog's browser operations
     made Available, secure text from credential scopes typed only on allowed hosts, outbound control on every request, evidence
     (screenshots, traces, downloads) in the artifact store, resource limits, installation, and the Studio fake engine. Written by the
     Security Architect BEFORE any code exists. Builders implement against section 8 (controls BE-C01..BE-C56); every control names where it
     is enforced and the exact test that proves it, and reviewers check each row. Section 9 maps the nine threats the Architect asked to be
     settled; section 10 lists the audit events; section 12 lists the decisions that need the owner. Inherits every control of
     connector-framework.md (C1-C52) and threat-model-connector-credentials.md; this document adds BE-controls and never weakens an
     inherited one. -->

- **Status:** final for build, 2026-11-19. A change to a control after build starts goes back through the Security Architect.
- **Inputs read:** `.claude/skills/build-browser-engine/SKILL.md`; ADR 0001; `docs/architecture/threat-models/connector-framework.md`
  (C1-C52); `docs/architecture/threat-models/relational-engine.md` (shape, R30-R32 resolve-validate-pin); `docs/architecture/threat-model-connector-credentials.md`;
  `docs/audit.md` (`IAuditWriter`, `IAuditCoalescingWriter`, required versus best-effort writes); `docs/secrets.md`;
  `docs/connectors/artifact-store.md`; migration `0044` (the 34 BrowserAutomation rows and their input schemas, in particular
  `open_browser.attachIfRunning`, `open_browser.browser` = chrome/edge/firefox, `type_into.secureTextRef.credentialScope`,
  `upload_file.fileRefs`); the `artifacts.Artifacts` table (`RunId NOT NULL`, `CK_Artifacts_ContentType = application/json`);
  `DefinitionToolRuntime` (lease per step, required delivery audit, revoke in `finally`, C19 scope check); `ReadDocumentRuntime`
  (`untrusted: true`, sandboxed worker); `PinnedToolBinding`; `ToolArgumentValidator`; `OutboundUrlAllowlistPolicy`,
  `PrivateNetworkClassifier`, `ConnectorEgressPolicy`; `ConnectorOperationRule.HasRuntime`; `ConnectorCatalogRegistrationHostedService`;
  `ISimulatedConnectorRegistry`.
- **Words:** MUST and MUST NOT are requirements. "Refused" means no browser action is performed, nothing is typed or sent, and a stable
  code with fixed text is returned. "Same not-found" means the answer for a foreign id is byte-identical to the answer for a random id.
  "Secure value" means any field of a secret leased from the Credential Broker for `type_into.secureTextRef`. "Marker" in a test is a
  random 24-character value (`BEMARK-` + 17 random base32 characters) used as the secure value so every sink can be searched for it.
- **Test tags:** **[UNIT]** pure, no browser. **[LIVE]** real pinned Chromium launched by the engine against the local test website
  (below). **[DB]** the platform test database named by `AGENTPLATFORM_TEST_DATABASE`. **[HOST]** the Runner host built by a
  `WebApplicationFactory`/generic-host fixture. With `AGENTPLATFORM_REQUIRE_LIVE=1` a skipped [LIVE] test is a failure; CI sets it.
- **Test website:** `BrowserTestSite`, a Kestrel fixture in `tests/AgentPlatform.BrowserEngine.Tests/Site/` on `127.0.0.1:7801`
  (pages: login form, password + username, cross-origin iframe on `7802`, same-origin iframe, tables with "next" pagination, dialogs,
  file input, download links, slow elements, redirect chains, popups, service-worker registration, WebSocket, WebRTC and preconnect
  probes). **Canaries:** `CanaryListeners` on `127.0.0.1:7810-7819` (TCP accept counters and one UDP datagram counter on `7815`); every
  outbound test asserts the relevant canary counted **zero**. Host names (`allowed.test`, `login.test`, `cdn.test`, `blocked.test`,
  `frame.test`, `metadata.test`, `rebind.test`) are answered by a test `IBrowserHostResolver` inside the engine's egress proxy (the
  browser itself cannot resolve names, BE-C03), so no public DNS and no public internet is used.

## 1. Scope

In scope (this chunk):
1. Engine `Browser` (Chromium by default) on `Microsoft.Playwright`, in a new engine folder (intended: `src/BrowserEngine/AgentPlatform.BrowserEngine.{Domain,Application,Infrastructure,Playwright}`; only `.Playwright` references the package). Registered at Runner start.
2. Sessions (one browser process and one context per session), session handles, idle and maximum lifetime, close at run end, cancel and failure, worker-restart behaviour.
3. The 24 operations made Available (section 7.6); the other 10 stay Planned.
4. Outbound control on every request (egress proxy, launch flags, Playwright options, route checks).
5. Secure text from credential scopes, with the allowed-hosts rule (interim: the connection's start host).
6. Evidence: screenshot on failure, screenshot per step, trace; downloads to the artifact store; uploads from it.
7. Optional saved login state (see E1: recommended deferral; controls BE-C47..BE-C49 apply if it is built).
8. Resource limits, installation (pinned version, browsers folder, container image, CI), the Studio fake engine and Agent Hub display.

Out of scope (must not be built here): inject JavaScript, get or set browser data, drag and drop, OCR, window operations, block user
input, find elements, for each element, set focus, image/anchor/fuzzy targeting; MFA and CAPTCHA; raw CDP, `ConnectOverCDP`, Selenium;
attaching to a running browser; per-tenant host lists and the network egress firewall (`build-network-boundaries`); the scope
allowed-hosts list itself (`build-connection-wizard`).

## 2. Assets

| # | Asset | Why it matters |
|---|---|---|
| BA1 | Secure values (passwords, usernames, tokens leased for `type_into`) | The single most sensitive thing the engine touches; a leak gives standing access to a customer system outside the platform |
| BA2 | The live logged-in browser session (cookies, storage, open pages) | A bearer credential while it lives; reuse by another run, project or tenant is account takeover |
| BA3 | Saved login state (if built) | A long-lived bearer credential at rest |
| BA4 | The Runner host and its network position | The Runner reaches internal networks, the platform SQL Server, the Broker (8443) and cloud metadata; a hostile page that steers the browser there turns it into a pivot (SSRF) |
| BA5 | The Runner process, its file system, its keys (service-token private key) | A browser exploit or a file-picker trick that reads host files or escapes the sandbox compromises every tenant |
| BA6 | Tenant, project and run isolation of sessions, evidence, uploads and downloads | Multi-tenant platform; a crossing is a reportable breach |
| BA7 | Evidence (screenshots, traces, downloads) | Contains customer business data and, for traces, request headers and cookies |
| BA8 | Logs, spans, DTF history, step details, tool outputs | Persist and are widely readable; a secure value there escapes every other control |
| BA9 | The model's context | Untrusted page content reaches it and can steer it (prompt injection) |
| BA10 | Customer systems' integrity and accounts | Browser operations click and submit (side effect Write); a replayed half session or a retried login can double-submit or lock an account |
| BA11 | Runner availability | Browsers are heavy; one tenant or one hostile page must not starve the Runner |

## 3. Actors

| Actor | Trust | Notes |
|---|---|---|
| Tenant Admin (`connectors.manage`, `connectors.publish`) | Trusted within the tenant, not alone | Creates Browser connections (start URL, outbound hosts, credential scope, evidence settings); maker-checker on revisions (C18) |
| Author / Project Owner (`tools.manage`) | Trusted within projects | Builds tools over browser operations, fixes parameters (selectors, `secureTextRef`) |
| Approver (`tools.publish`) | Checker | Must see the fixed parameters, including which credential scope a tool types |
| The model | Untrusted output | Fills model-fillable arguments (URL, selector, text, session id); may be prompt-injected by page content |
| Web page author (any site the browser loads, including an allowed host that is compromised or serves user content) | Hostile | Controls HTML, script, redirects, frames, popups, downloads, dialogs, timing, DNS of its own domain |
| Network attacker / DNS owner | Hostile | DNS rebinding, TLS interception |
| Member of another tenant or project | Hostile | Any session id or artifact id they send is unknown |
| Compromised Platform API | Assumed possible | Must not launch a browser, obtain a secure value, or decrypt saved login state |
| Platform operator | Trusted | Installs browsers, sets `BrowserEngine:*` and `AgentToolkit:AllowedHosts`, runs the container |

## 4. Trust boundaries

```
 [Console] --(TB1 /api/v1, user token)--> [Platform API] --(TB2 SQL)--> [Platform SQL: connectors, agents, artifacts, audit]
                                                                              ^
 [Runner, execution zone] --(TB2 SQL)--------------------------------------------+
   |--(TB3 8443 svc token)--> [Credential Broker]        lease of the secure value, per step
   |--(TB4 Playwright pipe: JSON over stdio)--> [Playwright driver (node, from the package)] --> [Chromium, sandboxed, temp profile]
   |                                                                                               |
   |   [Engine egress proxy, 127.0.0.1:random, per session] <---(TB5 every HTTP/HTTPS/WS request)--+
   |        '--(TB6 resolve once, validate, connect to validated IP)--> [Internet: allowed hosts only]
   |--(TB7 artifact backend)--> [Artifact store]   screenshots, traces, downloads, upload sources
   '--(TB8 LLM Gateway)--> [Model]                  page content as untrusted data
```

| Boundary | What crosses | Rule this chunk depends on |
|---|---|---|
| TB1 | Connection and tool configuration; evidence downloads | Server-side identity (C1), project access (C47), maker-checker (C4, C18); the Platform API never drives a browser (BE-C55) |
| TB3 | A secure value, once per `type_into` step | Lease with the tool version's target and scope (C19), required audit before typing (BE-C21), revoke at step end (BE-C22) |
| TB4 | Every action, every argument (including the secure value) and every result | The driver is a child of the Runner in a kill-on-close job (BE-C41); no debug logging (BE-C27); no trace while a secure value exists (BE-C30) |
| TB5 | All browser network traffic | The browser can reach nothing except the proxy (BE-C02, BE-C03, BE-C04); the proxy is the outbound decision point |
| TB6 | Connections to the internet | Host, port and scheme allow-lists; every resolved address validated; connect to the validated IP (BE-C05..BE-C08) |
| TB7 | Evidence and files | Run-scoped keys, encryption, quotas (C37-C42); content types fixed (BE-C38) |
| TB8 | Page text, table rows, URLs, titles, dialog text | Always marked `untrusted: true` (BE-C51) |

## 5. Data flows

- **DF1 Open.** Tool call `open_browser` (activity) -> `BrowserToolRuntime` loads tool version, connection, active revision by ids and
  run tenant -> capacity check -> audit `browser.session.opened` (required) -> launch Chromium with the fixed profile behind a new
  per-session egress proxy -> navigate to the URL (checked) -> session handle returned in the node output.
- **DF2 Act or read.** Tool call with `sessionId` -> registry lookup bound to tenant, project, run, connection -> action on the current
  page -> result shaped (cap, untrusted marker, artifact for large results).
- **DF3 Secure text.** `type_into` with the tool-fixed `secureTextRef` -> lease from the Broker (tool version's scope) -> resolve the
  target element handle -> check top-level origin host, frame chain and element type at that moment -> suspend tracing -> audit
  `browser.secure_text.used` (required) -> fill on the same handle -> drop the value -> revoke the lease at step end.
- **DF4 Network.** Page, frame, worker, WebSocket, popup, redirect hop, download -> proxy CONNECT or absolute-form request -> policy ->
  resolve once -> validate all addresses -> connect to the validated address, or refuse (coalesced audit, host only).
- **DF5 Evidence.** Screenshot (masked) or trace chunk -> artifact sink (run scope) -> step details carry the artifact id -> Console
  download through `/api/v1/artifacts/{id}/content` with project access.
- **DF6 Files.** Upload: artifact id -> resolver (same tenant, project, run) -> materialised into the session temp folder -> file input.
  Download: browser download event -> size-capped copy into the artifact store -> temp file deleted.
- **DF7 Close.** Explicit close, `closeOnFinish`, node end (per-node mode), run end, cancel, failure, idle, lifetime, Runner shutdown ->
  context and browser closed, process tree killed, temp profile deleted, proxy stopped, audit `browser.session.closed`.
- **DF8 Simulation.** Studio dry run -> `ISimulatedConnectorRegistry` fake browser connector -> canned results; no Playwright anywhere.

## 6. Threats (STRIDE)

Each threat names its STRIDE class (S spoofing, T tampering, R repudiation, I information disclosure, D denial of service, E elevation
of privilege) and the BE-controls (section 8) plus inherited controls that close it.

### 6.1 Outbound and network (DF4)

| # | STRIDE | Threat | Controls |
|---|---|---|---|
| T1 | E, I | DNS rebinding / TOCTOU: a route-level check resolves `rebind.test` to a public address, then the browser's own resolver gets `127.0.0.1` or `169.254.169.254` and connects there | BE-C02, BE-C03, BE-C06 |
| T2 | E | Chromium's implicit proxy bypass for `localhost`, `*.localhost`, `127.0.0.0/8`, `[::1]` lets a page reach Runner-local services directly (Broker 8443, Platform API 5000, SQL) | BE-C02, BE-C04 |
| T3 | E, I | Service workers fetch outside page routes and persist across navigations | BE-C09 |
| T4 | E | WebSockets, WebTransport and QUIC/HTTP3 paths not seen by HTTP route interception | BE-C02, BE-C03, BE-C10 |
| T5 | I, E | WebRTC/STUN/TURN send UDP to private or IP-literal addresses and leak the Runner's local addresses | BE-C10 |
| T6 | I | DNS prefetch, preconnect, `<link rel=prerender/prefetch>`, background browser services (safe browsing, component update, sync, metrics) send traffic or DNS queries outside the policy | BE-C03, BE-C04, BE-C11 |
| T7 | E, I | `file:`, `data:`, `blob:`, `chrome:`, `about:`, `javascript:`, `view-source:` and `ftp:` URLs: reading host files or bypassing the URL check | BE-C12 |
| T8 | E | Popups and new pages (`window.open`, `target=_blank`) escape per-page handlers | BE-C02, BE-C13 |
| T9 | E | Redirect chains: an allowed host 302s to a blocked host, or a private address, at any hop | BE-C02, BE-C05 |
| T10 | E | Frames and subresources (script, image, CSS, font, XHR, beacon, form POST) to blocked hosts | BE-C02, BE-C05 |
| T11 | E, I | Cloud metadata `169.254.169.254`, `fd00:ec2::254`, `100.100.100.200`; IPv4-mapped (`::ffff:169.254.169.254`), IPv4-compatible (`::a9fe:a9fe`), NAT64 (`64:ff9b::a9fe:a9fe`), 6to4 and Teredo embeddings; multicast `ff00::/8` (not refused by today's `PrivateNetworkClassifier`) | BE-C06, BE-C07 |
| T12 | E | Alternate IPv4 encodings: decimal `2130706433`, octal `0177.0.0.1`, hex `0x7f.1`, short `127.1`, trailing dot, IDN homographs of an allowed host | BE-C07, BE-C08 |
| T13 | E | Non-web ports (22, 25, 1433, 8443) reached through CONNECT | BE-C05 |
| T14 | I | TLS errors ignored (`IgnoreHTTPSErrors`) so an interceptor receives the typed password | BE-C14 |
| T15 | E | Another local process, or another session's browser, uses a session's proxy to obtain that session's host policy | BE-C02 |
| T16 | D, I | Downloads written outside the artifact store, unbounded in size, or served back from our origin as HTML/SVG (stored XSS) | BE-C36, BE-C38 |

### 6.2 Secure text (DF3)

| # | STRIDE | Threat | Controls |
|---|---|---|---|
| T17 | E, I | The model chooses `secureTextRef.credentialScope` (it is a free string in migration 0044) and types another scope's secret into a page it controls; or a secure reference is smuggled into another operation | BE-C18, BE-C28 |
| T17a | I | An author stores a literal password in a tool's fixed `text` instead of a scope reference | BE-C29 |
| T18 | I | Secure value typed into a page whose top-level host is not allowed, including after a redirect, a navigation during the step, or into a cross-origin or opaque-origin (sandboxed, `about:blank`, `srcdoc`, `blob:`, `data:`) frame | BE-C19 |
| T19 | I | Secure value typed into a visible non-password element (a search box that ends up in a URL, a field read back later) | BE-C20 |
| T20 | I | Check-then-act race: the page navigates between the host check and the typing | BE-C19 (element-handle binding) |
| T21 | I | Secure value over plain `http` | BE-C19 |
| T22 | I | Playwright traces record the `fill` value and DOM snapshots record input values; screencast frames show typed text | BE-C30 |
| T23 | I | Screenshots (per step, on failure, `take_screenshot`) show the field or a username | BE-C31, BE-C32 |
| T24 | I | Read-back: `get_text`, `get_attribute("value")`, `extract_table` over a field that received a secure value or any `input[type=password]` | BE-C33 |
| T25 | I | Logs, exceptions (Playwright call logs), step details, tool outputs, DTF history, spans, page console messages | BE-C24, BE-C25, BE-C26 |
| T26 | I | `DEBUG=pw:*`, `PWDEBUG`, `DEBUG=pw:protocol` make the driver print every protocol message, including the fill value | BE-C27 |
| T27 | I | Secure value lives on in managed memory, in the session object, in a retry buffer | BE-C22, BE-C23 |
| T28 | I | Page script on an allowed host exfiltrates the value to its own server or another outbound-allowed host | Inherent; bounded by BE-C19 and BE-C05 (residual R1, E5) |
| T29 | R | A secure-text use or refusal without an audit record, or an audit written after typing | BE-C21 |
| T30 | D, T | An automatic retry re-types a password (account lockout) or re-submits a form | BE-C17 |

### 6.3 Sessions and isolation (DF1, DF2, DF7)

| # | STRIDE | Threat | Controls |
|---|---|---|---|
| T31 | E, I | Cookies, storage, cache, HSTS, HTTP auth cache or service workers shared between runs, projects or tenants | BE-C15 |
| T32 | S, E | A session handle guessed, or taken from another run's step details or history, drives someone else's logged-in browser | BE-C16 |
| T33 | E | A tool pinned to connection B drives a session opened by connection A (different host policy and credential scope) | BE-C16 |
| T34 | E | `open_browser.attachIfRunning` attaches to a browser of another run; `edge` uses an unpinned system browser with the host user's profile | BE-C13, BE-C45 |
| T35 | T, D | Worker restart: a later step silently opens a fresh session and acts on a logged-out or different page ("half a session") | BE-C17 |
| T36 | I, D | Orphaned browser processes keep a logged-in session alive after the Runner dies; temp profiles left on disk | BE-C41, BE-C42 |
| T37 | T | Browser actions in orchestration code re-executed on replay | BE-C54 |

### 6.4 Saved login state (if built)

| # | STRIDE | Threat | Controls |
|---|---|---|---|
| T38 | I, E | Stored in clear, reused by another connection or tenant, downloadable by project members, never expiring | BE-C47, BE-C48 |
| T39 | E | Created or cleared by the wrong person; survives a revision change or archive | BE-C49 |

### 6.5 Evidence (DF5)

| # | STRIDE | Threat | Controls |
|---|---|---|---|
| T40 | I | Evidence reachable by non-members or other tenants; different answers for "forbidden" and "missing" | BE-C37 |
| T41 | I | Traces carry request headers, cookies and response bodies; enabled by the model or an author without review | BE-C34, BE-C35 |
| T42 | I, T | Evidence kept beyond the run, unencrypted, or stored outside run scope | BE-C36 |

### 6.6 Host compromise and resource exhaustion

| # | STRIDE | Threat | Controls |
|---|---|---|---|
| T43 | E | Renderer exploit from a hostile page; Playwright's `ChromiumSandbox` defaults to **false** (Playwright passes `--no-sandbox` unless told otherwise) | BE-C39 |
| T44 | E | Launch arguments from configuration (`--no-sandbox`, `--remote-debugging-port`, `--load-extension`, `--disable-web-security`) or `IgnoreDefaultArgs` | BE-C40 |
| T45 | E, I | File picker or upload reads arbitrary host files; uploads from paths in arguments | BE-C43 |
| T46 | I | Permissions (clipboard, camera, microphone, geolocation, notifications), video recording, HAR recording | BE-C14 |
| T47 | D | Many concurrent browsers, memory bombs, popup bombs, infinite pagination, runaway timeouts | BE-C44 |

### 6.7 Supply chain, model, simulation, catalog

| # | STRIDE | Threat | Controls |
|---|---|---|---|
| T48 | T | Floating Playwright version; browsers downloaded at Runner start from the internet; tampered browser binaries; browsers committed to git | BE-C45, BE-C46 |
| T49 | T, E | Page content steers the model (prompt injection) toward other tools or destructive clicks | BE-C51, BE-C52 |
| T50 | E | Studio dry run, or the Platform API, launches a real browser | BE-C55 |
| T51 | E | High-risk operations (inject JavaScript, set browser data) become Available; tools on Planned operations run | BE-C50 |
| T52 | E | Playwright referenced outside the engine project; vendor lock-in spreads | BE-C53 |
| T53 | E | A browser tool without a connection: no start host, no outbound host list, no credential scope binding | BE-C01 |

## 7. Design decisions

### 7.1 Outbound control: an engine-owned egress proxy is the decision point, not route interception

Playwright route interception alone is rejected as the boundary: after `route.ContinueAsync` the browser resolves DNS itself (T1), does
not route WebRTC, DNS prefetch or background services, and follows redirects inside the network stack. The decision:

1. **Per-session forward proxy** (`BrowserEgressProxy`, Infrastructure) on `127.0.0.1:<random port>`, with a per-session random proxy
   credential. The browser is launched with Playwright `Proxy = { Server = "http://127.0.0.1:<port>", Bypass = "<-loopback>", Username,
   Password }`. `<-loopback>` removes Chromium's implicit loopback bypass (T2).
2. The proxy handles `CONNECT host:port` (HTTPS, WSS) and absolute-form `http://` requests (Development and Test only). It never
   terminates TLS. For every request it applies the policy (BE-C05), resolves the host **once**, validates **every** returned address
   (BE-C06), and connects to the validated address. No second lookup exists, so there is no rebinding window.
3. **The browser cannot resolve names at all:** Chromium `--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1` (the proxy is
   addressed by IP literal). Any path that would bypass the proxy also fails to resolve (prefetch, stray direct connection).
4. Route interception (`context.RouteAsync("**/*")`) remains as a **second layer**: scheme checks, per-request host check with the same
   policy object (no DNS), abort with `blockedbyclient`. It is defence in depth; tests prove the proxy alone holds (BE-C02 test runs
   with the route layer disabled through an internal test switch).
5. Network-level egress rules (container NetworkPolicy, Windows firewall) are a further backstop owned by `build-network-boundaries`.

### 7.2 One browser process per session

Each session launches its own browser process (and, if the builder chooses, its own Playwright driver) in a fresh temporary profile,
with exactly one context. Contexts inside one shared browser are not used across sessions: a browser-process bug or a renderer exploit
would then reach other tenants' contexts. Cost: about one second and 150-300 MB per session, bounded by BE-C44.

### 7.3 Secure text procedure (normative order)

1. The `secureTextRef` comes only from the tool's fixed parameters, and its scope must equal the tool version's pinned scope (BE-C18).
2. Resolve the target locator to **one element handle** (strict); the target kind must be a selector (BE-C20).
3. At this moment: the top-level page URL is `https` (http only in Development/Test), its host is on the allowed-hosts source
   (BE-C19); every frame from the element's frame up to the main frame has the same origin as the main frame, and the element's
   document `self.origin` equals it (opaque origin `null` is refused).
4. The element is an `input` of type `password` for a secret field, or a text-like `input` for the `username` field (BE-C20).
5. Stop and save any running trace chunk; tracing stays off for the rest of the session (BE-C30). Mark the element as secure in the
   session (selector and frame) for masking and read-back refusal.
6. Write `browser.secure_text.used` through `IAuditWriter` as **required**; a failed write refuses the step (BE-C21).
7. `ElementHandle.FillAsync` (or `PressSequentiallyAsync`) on **the same handle**. A navigation of the element's document after step 3
   detaches the handle and the fill fails; the document's origin cannot change during its life, so the check stays true for the
   typing (T20).
8. Clear the revealed field buffer, drop the string reference, revoke the lease in `finally` (BE-C22).

### 7.4 Interim allowed-hosts source

`ISecureTextAllowedHostsSource` (Application) returns the allowed hosts for (tenant, connection, revision, scope). Until
`build-connection-wizard` lands its list, the only implementation is `ConnectionStartHostSource`: exactly one host, the host of the
active revision's start URL (`BaseUrl`), IDN-normalised to ASCII, lower case, trailing dot removed, compared exactly (no subdomain
match). When the wizard's list lands, the source is replaced (not chained) by one that reads the scope's list at the moment of typing;
an empty or unavailable list refuses (fail closed). Switching sources is an Architect-reviewed change that re-runs the BE-C19 tests.

> **Superseded (owner decision 2026-11-20, `build-destination-simplification`, not yet merged: `feat/destination-simplification`; connection-wizard.md section 14).** The scope's
> allowed-hosts list will never land: the lists are retired. Decision D4: a secure value is typed only on the **origin of the browser connection's own approved start URL**, checked at the
> moment of typing in every frame as BE-C19 does today (a fixed protection, no list, no setting). The secure value comes from a **Credential asset** named on the tool (a pointer to a vault
> scope, never chosen by the model), leased from the Broker for the run's tenant and project with the connection id and destination, typed and revoked; that replacement of the interim
> `ISecureTextHostGate` (today `ConnectionStartHostGate`, which already enforces the start host) is deliverable 4 and re-runs the BE-C19 tests restated for the asset model. The browser's own
> outbound host list and `AgentToolkit:AllowedHosts` are retired for navigation: only the fixed protections apply (residual R9).
>
> **Built (deliverable 4, not yet merged: `feat/destination-simplification`).**
> - **Tool shape:** `fixedParameters.secureTextRef = { credentialAsset: "<asset name>", field: "username" | "password" }` (field defaults to password). Accepted only fixed and only on
>   `type_into`; a `secureTextRef` in the model's arguments is refused `invalid_arguments` before anything is merged or looked up (the model can neither supply nor override the asset).
>   The retired `{ credentialScope }` shape is refused `SECURE_TEXT_ASSET_REQUIRED` at save, at publish and at run time ("pick a Credential asset"); it is **not mapped** (a stored tool
>   that still names a scope must be edited and republished by a person, under maker-checker).
> - **Save and publish (store, inside the save transaction and again under the publish lock):** the asset is read from `assets.Assets` by name in the caller's tenant, from the tool's
>   project or the shared (tenant) assets, project row winning; another project's asset, a missing one and a non-Credential one are one answer, `SECURE_TEXT_ASSET_NOT_FOUND`; the
>   asset's (target type, scope) must equal the connection Active revision's credential pair (`SECURE_TEXT_SCOPE_MISMATCH`). The Gateway requires access to the tool's project
>   (`IProjectAccessPolicy` through `CallerProjectAccess`) to save or publish a secure text tool, else the same 404.
> - **Run time (`BrowserToolRuntime`):** the asset is resolved for the run's tenant and the run's project (`ICredentialAssetResolver`, Runner `SqlCredentialAssetResolver`, no value column
>   read), must point at the tool's pinned pair, and is audited `browser.secure-text.asset-resolved` (required). The approved origin is derived from the Active revision's start URL
>   (`SecureTextOrigin.TryFromStartUrl`: scheme, host, port; a name host; http only in Development and Test). The current page must already have that origin before any lease (S12).
>   The lease (`BrokerSecureValueLeaser`) names the browser **connection id**; the Broker loads that connection's Active revision in the token's tenant, requires its credential pair to
>   be the asset's and binds the lease to the start-URL destination (D2 refuses a browser lease without a connection). `browser.secure-text.lease-granted` is required (a failure
>   revokes the lease). At the moment of typing the engine asks `SecureTextContext.OriginAllowedAsync` with the page's origin; the runtime re-checks the revision is still active and
>   compares the origin exactly; every frame up to the main frame and the element's own origin must equal it (element-handle binding, opaque and cross-origin frames refused, unchanged).
>   `browser.secure-text.used` (required) precedes the first character; every refusal is `browser.secure-text.refused` with its code. The lease is revoked in `finally` on every path.
> - **Removed:** `ISecureTextHostGate`, `ConnectionStartHostGate`, `ISecureTextHostGateProvider`, `StartHostGateProvider`; `BrowserEngine:AllowedPorts` (ignored, logged once).
> - **Tests (BE-C19 restated):** `SecureTextUnitTests` (guard and approved origin), `ArgumentAndSessionUnitTests` (binding, model cannot supply), `SecureTextRuntimeTests` (asset from
>   another project, missing or non-Credential, scope mismatch, project precedence, stored scope refused, wrong origin before the lease and at typing, no Active revision, required audits,
>   lease names the connection and is revoked after typing and after failure), `SecureTextLiveTests.SameHostOtherPortIsRefused` plus the existing live BE-C19 cases over the origin rule,
>   `BrowserToolValidationTests` (save and publish over the real store), `BrowserRunnerAdapterTests` (leaser and the real SQL resolver).

### 7.5 Tracing

Traces are off by default and can be enabled only per connection revision (maker-checker). A trace is never recorded across a secure
value: the chunk is stopped before the first secure typing and never restarted in that session. Traces are treated as credential-bearing
artifacts (they contain request headers and cookies): download is tenant Admin only (E3).

### 7.6 Operations made Available (24) and kept Planned (10)

Available: `open_browser`, `navigate_to_url`, `go_back`, `go_forward`, `refresh_page`, `close_tab`, `get_page_url`, `handle_dialog`,
`upload_file`, `wait_for_page_load`, `click`, `type_into`, `set_text`, `hover`, `set_checked`, `select_item`, `send_hotkey`, `scroll`,
`get_text`, `get_attribute`, `extract_table`, `element_exists`, `wait_for_element`, `take_screenshot`.
Planned: `inject_javascript`, `set_browser_data`, `get_browser_data`, `block_user_input`, `drag_and_drop`, `ocr_text`,
`window_operation`, `set_focus`, `find_elements`, `for_each_element` (the last three are not named in the brief's Available list; adding
them is an Architect decision and needs a read-back review under BE-C33).

### 7.7 Every browser tool pins a connection

A Browser connection (tenant-level, revisioned, maker-checker, C18) carries: start URL, outbound host list, credential target type
`Browser` and scope, session mode (per run or per node), evidence settings, downloads on or off, saved login state on or off. A browser
tool without a pinned connection is refused at save, publish and run.

## 8. Controls

Test project: `tests/AgentPlatform.BrowserEngine.Tests` (links `tests/Shared/TestDatabase.cs`), plus the AgentRunner, AgentCatalog,
Artifacts and WebApiGateway suites where named. Class names in "Enforced in" are the intended names; a builder may rename, but the
reviewer must find each control at one clearly named place and the test with the named intent.

### 8.1 Configuration and connection binding

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C01 | Every browser tool pins a Browser connection; the runtime loads tool version, connection and **active** revision by ids and the run's tenant; archived, inactive, other-definition or changed-scope connections are refused before any browser action (C19, C20 semantics); a browser tool without a connection is refused at tool save, publish and run with the same message as for a missing connection. | `BrowserToolRuntime` (`src/AgentRunner/.../AgentInvoke/BrowserToolRuntime.cs`), tool save/publish validation in `AgentCatalog` | [DB] `BrowserToolRuntimeTests.RefusesWithoutActiveConnection` (theory: no pin, archived, no active revision, scope changed, foreign tenant id) and `AgentCatalog.Tests/BrowserToolValidationTests.ToolWithoutConnectionRefusedAtSaveAndPublish` |

### 8.2 Outbound control

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C02 | All browser traffic goes through the per-session egress proxy (7.1): Playwright `Proxy` with `Bypass = "<-loopback>"`, a per-session random 32-byte proxy credential, one listener per session on `127.0.0.1` only; requests without the session credential get 407 and are never forwarded. | `BrowserEgressProxy`, `BrowserLaunchProfile` | [LIVE] `EgressProxyTests.NothingBypassesTheProxy` with the route layer **disabled**: page `fetch`, `<img>`, `<script>`, `<iframe>`, form POST, `navigator.sendBeacon`, `new WebSocket`, `window.open`, a 302 chain, and a download, each to `http://127.0.0.1:7810` and `http://localhost:7811` and `http://[::1]:7812`; every canary counts 0. `.ProxyRefusesWithoutSessionCredential` (raw TCP client) and `.ProxyRefusesAnotherSessionsCredential`. |
| BE-C03 | The browser cannot resolve host names: `--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1`; plus `--dns-prefetch-disable`. | `BrowserLaunchProfile` | [UNIT] `BrowserLaunchProfileTests.ResolverRulesAndFlagsPresent`; [LIVE] `EgressProxyTests.PrefetchAndPreconnectDoNotLeak` (`<link rel=dns-prefetch|preconnect|prefetch|prerender>` to `blocked.test` and `127.0.0.1:7813`: canary 0, proxy test resolver never asked for `blocked.test` outside a refused CONNECT). |
| BE-C04 | Background networking is off: `--disable-background-networking`, `--disable-component-update`, `--disable-domain-reliability`, `--disable-sync`, `--no-pings`, `--disable-features=OptimizationHints,MediaRouter,DialMediaRouteProvider,Translate,AutofillServerCommunication,InterestFeedContentSuggestions,CertificateTransparencyComponentUpdater`, `--metrics-recording-only`, safe-browsing off. Requests the proxy still refuses that no page caused are counted, not audited per request. | `BrowserLaunchProfile` | [LIVE] `EgressProxyTests.IdleBrowserMakesNoOutboundAttempts`: open `about:blank`, wait 20 s, the proxy recorded zero CONNECT attempts. |
| BE-C05 | Proxy policy per request (`BrowserEgressPolicy`, pure): scheme https (http and ws only when the environment is exactly Development or Test); port in `BrowserEngine:AllowedPorts` (default 443; 80 added only with http); host matches the connection revision's outbound host list (exact, or leading-dot suffix entry; no `*`) **and** `AgentToolkit:AllowedHosts`; IP-literal hosts never match a name entry. Applied to every CONNECT and every absolute-form request, so every redirect hop, frame, subresource, worker, WebSocket, popup and download is checked. | `BrowserEgressPolicy` (Application), called by `BrowserEgressProxy` and by the route layer | [UNIT] `BrowserEgressPolicyTests` (theory over scheme, port 22/25/1433/8443, exact and suffix match, `*` refused, IP literal versus name entry, Production refuses http). [LIVE] `OutboundBlockingTests` (DoD list): private address, metadata name, disallowed host, redirect from `allowed.test` to `blocked.test` at hop 1 and hop 3, blocked subresource, blocked iframe, blocked popup, blocked WebSocket; each refused with `OUTBOUND_BLOCKED` on navigation or a failed subresource, canary 0. |
| BE-C06 | Resolve once, validate all, pin: the proxy resolves through `IBrowserHostResolver` (production: `IOutboundUrlAllowlistPolicy.ResolveValidatedAddressAsync`), refuses if **any** answer is private or reserved under BE-C07, and connects only to the validated address; no second lookup. | `BrowserEgressProxy` | [LIVE] `EgressProxyTests.RebindingCannotRedirectTheConnection`: test resolver answers `rebind.test` with an address the test classifier treats as public (the test site) on the first call and `127.0.0.1:7814` afterwards; the page loads from the first address only, the resolver is called once per CONNECT, canary 7814 counts 0. `.AnyPrivateAnswerRefuses` (mixed public and private answers). |
| BE-C07 | Address classification for the browser path covers, in addition to `PrivateNetworkClassifier`: IPv4-compatible `::/96`, NAT64 `64:ff9b::/96` and `64:ff9b:1::/48` (embedded IPv4 classified), 6to4 `2002::/16` (embedded IPv4 classified), Teredo `2001::/32`, multicast `ff00::/8`, site-local `fec0::/10`, documentation `2001:db8::/32`, discard `100::/64`, `192.0.0.0/24`, `192.88.99.0/24`; IPv4-mapped handled by mapping first. Implemented as a decorator of `INetworkAddressClassifier` used by the proxy (moving it into the shared classifier is hardening item H1). | `BrowserAddressClassifier` (Application) | [UNIT] `BrowserAddressClassifierTests.RefusesReservedAndEmbedded` (theory incl. `169.254.169.254`, `::ffff:169.254.169.254`, `::a9fe:a9fe`, `64:ff9b::a9fe:a9fe`, `2002:a9fe:a9fe::1`, `fd00:ec2::254`, `100.100.100.200`, `ff02::1`, `fe80::1%3`) and `.AllowsPublic` (`93.184.216.34`, `2606:2800:220:1::`). |
| BE-C08 | URL and host normalisation before any decision: `Uri` parse, `IdnHost` (punycode), lower case, one trailing dot removed, userinfo refused, IP-like hosts in any encoding (decimal, octal, hex, short form) parsed and classified as addresses, never as names; the same normaliser is used by `navigate_to_url`/`open_browser` pre-checks, the proxy and the secure-text host check. | `BrowserUrlNormaliser` (Application) | [UNIT] `BrowserUrlNormaliserTests` (`http://2130706433/`, `http://0177.0.0.1/`, `http://0x7f.1/`, `http://127.1/`, `https://allowed.test./`, `https://user:pw@allowed.test/`, Cyrillic `аllowed.test`); [LIVE] `OutboundBlockingTests.EncodedLoopbackFromPageScript` (the same encodings from in-page `fetch` and navigation: canary 0). |
| BE-C09 | Service workers blocked: `BrowserNewContextOptions.ServiceWorkers = ServiceWorkerPolicy.Block`. | `BrowserLaunchProfile` | [LIVE] `IsolationTests.ServiceWorkerRegistrationFails` (test page registers a worker; `navigator.serviceWorker.register` rejects or is absent; second session sees no worker). |
| BE-C10 | Non-HTTP channels off: `--disable-quic`, `--force-webrtc-ip-handling-policy=disable_non_proxied_udp`, and an init script (all frames, added before any page) that removes `RTCPeerConnection`, `webkitRTCPeerConnection`, `RTCDataChannel` and `WebTransport` from `window`. Firefox (if enabled, E2): `media.peerconnection.enabled=false`, `network.http.http3.enable=false`, `network.dns.disablePrefetch=true`, `network.predictor.enabled=false`, `network.proxy.allow_hijacking_localhost=true`, `network.trr.mode=5`. The tests, not the flag names, are the acceptance criterion. | `BrowserLaunchProfile` | [LIVE] `EgressProxyTests.WebRtcAndWebTransportSendNothing`: test page attempts an `RTCPeerConnection` with `stun:127.0.0.1:7815` and `turn:127.0.0.1:7815`, ICE gathering, and a `WebTransport` to `https://127.0.0.1:7816` (with `serverCertificateHashes`); UDP canary 7815 and TCP canary 7816 count 0; no ICE candidate with a local address is returned to the page. |
| BE-C11 | Prefetch and prerender cannot run ahead of policy: covered by BE-C03 and BE-C05 (every prefetch goes through the proxy); `--disable-features=Prerender2,SpeculationRulesPrefetchProxy` set as hardening. | `BrowserLaunchProfile` | [LIVE] covered by `EgressProxyTests.PrefetchAndPreconnectDoNotLeak` (speculation rules JSON to `127.0.0.1:7817`: canary 0). |
| BE-C12 | Schemes: `open_browser.url` and `navigate_to_url.url` must be `https` (http in Development/Test) after BE-C08, else refused before calling Playwright; after every navigation, `go_back`, `go_forward`, `refresh_page` and popup creation, the page URL must be `http(s)` on an outbound-allowed host or exactly `about:blank`, otherwise the page is closed and the step fails `OUTBOUND_BLOCKED`. `file:`, `data:` (top-level), `chrome:`, `chrome-extension:`, `view-source:`, `javascript:`, `ftp:`, `ws:` as a navigation target are refused. | `BrowserToolRuntime` pre-checks, `PlaywrightBrowserSession.AfterNavigation` | [UNIT] `NavigationTargetTests.RefusesSchemes`; [LIVE] `OutboundBlockingTests.PageCannotReachLocalFiles` (a link to `file:///C:/Windows/win.ini` and a `data:text/html` top-level navigation clicked from an allowed page: URL unchanged or step fails, the file's contents appear in no output). |
| BE-C13 | Popups and new pages: every page in the context is tracked (`context.Page` event), inherits proxy and routes, counts toward the per-session page cap (BE-C44) and is checked by BE-C12 on creation. `open_browser.attachIfRunning = true` is refused `BROWSER_ATTACH_NOT_SUPPORTED`; `incognito` is accepted and has no effect (every session is already isolated). | `PlaywrightBrowserSession`, `BrowserToolRuntime` | [LIVE] `OutboundBlockingTests.PopupToBlockedHost` (canary 0); [UNIT] `OpenBrowserArgumentTests.AttachIfRunningRefused`. |
| BE-C14 | Context options fixed in code: `IgnoreHTTPSErrors = false`, `BypassCSP = false`, `Permissions = []`, no `Geolocation`, no `HttpCredentials`, no `ExtraHTTPHeaders`, no `RecordVideo`, no `RecordHar`, `AcceptDownloads` from the connection revision (default false), `JavaScriptEnabled = true`; no API in the engine sets these from tool arguments or configuration. | `BrowserLaunchProfile` | [UNIT] `BrowserLaunchProfileTests.ContextOptionsAreFixed` (reflects every property of the built `BrowserNewContextOptions`); [LIVE] `EgressProxyTests.InvalidCertificateFails` (test site with a self-signed cert on `7803`: navigation fails, nothing typed). |

### 8.3 Sessions and isolation

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C15 | One browser process and one context per session (7.2), launched with a new random temp profile under `BrowserEngine:WorkRoot`; nothing (cookies, storage, cache, HSTS, auth cache, permissions) is shared between sessions; session mode per run (default) or per node (closed at node end). | `BrowserSessionFactory`, `PlaywrightBrowserSession` | [LIVE] `IsolationTests.NoStateCrossesSessions`: run A (tenant 1) sets a cookie, localStorage, IndexedDB, a cached response and HSTS on `allowed.test`; run B (tenant 1, other project) and run C (tenant 2) open sessions and read none of them; `.PerNodeModeClosesAtNodeEnd`. |
| BE-C16 | Session handle: 128-bit value from `RandomNumberGenerator` (`bs_` + base64url), stored only in the worker's in-memory registry with (tenant, project, run, connection, revision, worker instance). Every call must match all five call-context values; any mismatch or unknown handle returns `BROWSER_SESSION_LOST` with the same text (same not-found). The handle carries no meaning; logs carry only its first 8 characters. | `BrowserSessionRegistry` | [UNIT] `BrowserSessionRegistryTests.HandleIsBoundToContext` (theory: other tenant, other project, other run, other connection, random handle: identical outcome); `.HandlesAreUnique` (100,000 handles, 22 base64url characters after the prefix). |
| BE-C17 | No half sessions, no retried actions: a lost session (worker restart, reaped, closed) fails with `BROWSER_SESSION_LOST`, category non-retryable; the runtime never opens a replacement session implicitly. Browser tool failures are non-retryable once any browser action was dispatched; only `BROWSER_BUSY` (before launch) is retryable. `type_into` with secure text is never retried by any layer. | `BrowserToolRuntime`, `BrowserFailureClassifier`, the activity retry policy for browser calls | [HOST][LIVE] `WorkerRestartTests.SessionLostIsNonRetryable`: open a session, restart the Runner host, the next step fails `BROWSER_SESSION_LOST`, the activity is attempted once, no browser process is launched by that step; [UNIT] `BrowserFailureClassifierTests` (every code mapped; only `BROWSER_BUSY` retryable). |
| BE-C41 | Process containment: the driver and every browser process run in a Windows Job Object with `KILL_ON_JOB_CLOSE` (Linux: the container, with the driver started under `PR_SET_PDEATHSIG` or as a child of a reaper init); closing a session kills the process tree; Runner shutdown closes every session. | `BrowserProcessJob` (Infrastructure, Windows), `BrowserSessionFactory` | [LIVE] `ContainmentTests.BrowserDiesWithTheRunner`: a child test host opens a session and is killed with `Process.Kill`; within 10 s no process whose command line contains that session's profile path exists. |
| BE-C42 | Lifetime: idle timeout (default 5 min, max 30 min), maximum lifetime (default 30 min, max 2 h), close on run end (Completed, Failed, Cancelled, Rejected), node end in per-node mode, and Runner shutdown; a reaper closes expired sessions; at Runner start every leftover profile folder under `WorkRoot` is deleted. Each close writes `browser.session.closed` with the reason. | `BrowserSessionRegistry` reaper, run-end hook in the Runner, `BrowserWorkRootJanitor` | [HOST][LIVE] `SessionLifecycleTests.ClosedOnCancelAndFailure` (DoD), `.IdleAndLifetimeExpiry` (shortened timeouts), `.ProfileFolderDeleted`, `.LeftoverProfilesPurgedAtStart`. |

### 8.4 Secure text

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C18 | `secureTextRef` is accepted only from the tool's **fixed** parameters; a model argument containing `secureTextRef` is refused `invalid_arguments`; the fixed scope must equal the tool version's pinned `CredentialScopeName` (and therefore the active revision's, C19) else `SECURE_TEXT_SCOPE_MISMATCH`; the lease uses the tool version's target type `Browser` and scope, minted for the run's tenant only. `secureTextRef.field` names which leased field to type (`username` or `password`, default `password`); this needs the `type_into` input schema row updated in a migration (Planned data, E4). | `BrowserToolRuntime`, tool save/publish validation (`AgentCatalog`) | [UNIT] `SecureTextArgumentTests.ModelCannotSupplySecureTextRef`, `.FixedScopeMustEqualToolScope`; [DB] `AgentCatalog.Tests/BrowserToolValidationTests.SecureTextRefMustBeFixedAndMatchScope` (save and publish). |
| BE-C19 | Allowed host at the moment of typing (7.3 steps 2-3, 7): top-level page URL `https` (http only in Development/Test), host (BE-C08) on `ISecureTextAllowedHostsSource` (interim `ConnectionStartHostSource`, 7.4); every frame up to the main frame same origin as the main frame and the element's `self.origin` equal to it (opaque `null`, `about:blank`, `srcdoc`, `blob:`, `data:` refused); fill on the same element handle that was checked. Refusals: `SECURE_TEXT_HOST_NOT_ALLOWED`, `SECURE_TEXT_FRAME_NOT_ALLOWED`. | `SecureTextGuard` (Application, decision), `PlaywrightSecureTextTyper` (Playwright) | [LIVE] `SecureTextHostTests`: (a) allowed start host types; (b) `login.test` page not on the list refused; (c) start host 302 to `other.test` (outbound-allowed) then type: refused; (d) cross-origin iframe from `frame.test` refused; (e) sandboxed same-URL iframe refused; (f) `about:blank` popup written by the allowed page refused; (g) page navigates itself 50 ms after the step starts: fill fails or lands on the allowed page only, never on `other.test` (the `other.test` page records zero input events); (h) http in a Production-configured host refused. Each refusal: nothing typed (page-side input event log empty), audit `browser.secure_text.refused` written. |
| BE-C20 | Target restrictions for secure text: target kind must be a selector (strict CSS, text, role/name, test-id); the element must be an `input` of type `password` for the `password` field, or an `input` of type `text`/`email`/`tel` or no type for the `username` field; `contenteditable`, `textarea`, `select`, hidden or disabled inputs refused `SECURE_TEXT_TARGET_NOT_ALLOWED`. | `SecureTextGuard`, `PlaywrightSecureTextTyper` | [LIVE] `SecureTextTargetTests` (password into `input[type=text]` refused, into `textarea` refused, into `contenteditable` refused, username into `input[type=email]` allowed). |
| BE-C21 | Audit before typing: `browser.secure_text.used` (tenant, project, run, node, connection, scope name, target host, field kind, frame depth; never the value, selector text, lease id, vault path or key id) written through `IAuditWriter` as **required** before the fill; a failed write refuses the step `BROWSER_AUDIT_FAILED` and nothing is typed. Every refusal writes `browser.secure_text.refused` with the reason code (best effort; the refusal stands if the write fails). | `BrowserToolRuntime`, `BrowserAuditEvents` (catalog provider) | [DB][LIVE] `SecureTextAuditTests.UsedIsWrittenBeforeTyping` (an audit writer that records the time of the call and a page that records the first input event time: audit first); `.AuditFailureMeansNothingTyped` (throwing writer: page input log empty); `.RefusalIsAudited`; `.AuditRowsHoldNoMarker` (search `audit.AuditEvents` for the marker). |
| BE-C22 | Secure value lifetime: leased per `type_into` step with TTL = step timeout + 30 s margin (Broker clamps), revealed only inside the typer, revealed field buffer cleared in `finally`, never stored on the session, registry, outcome or any field; lease revoked in `finally` on every path (as `DefinitionToolRuntime`). | `BrowserToolRuntime`, `PlaywrightSecureTextTyper` | [DB][LIVE] `SecureTextLeaseTests.LeaseRevokedAtStepEnd` (success, refusal after lease, failure, cancellation: Broker test double records revoke each time); [UNIT] `BrowserSessionStateTests.SessionTypeHoldsNoStringOfSecretShape` (reflection over session and registry types: no field that holds a typed value). |
| BE-C23 | No secure value in any retry or replay buffer: the activity input and output for `type_into` hold the scope name and `{succeeded}` only. | `BrowserToolRuntime` | Covered by BE-C24's sink search over `dt.History`. |

### 8.5 Secrets out of logs, telemetry, errors and outputs

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C24 | Marker search across every sink: after a run that types the marker (success) and a run whose secure typing fails after the lease (element turns disabled), the marker (raw, UTF-16, base64, URL-encoded) appears nowhere in: NLog (memory target, all levels incl. Trace), captured `Activity` tags and events, step details, tool outputs, `dt.History` and `dt.Instances` rows, `audit.AuditEvents`, artifacts (decrypted), trace zips (every entry), screenshots (OCR not required: masked region pixels uniform, BE-C31), the proxy log. | Whole engine | [DB][LIVE] `SecureTextLeakTests.MarkerAppearsInNoSink` (DoD "secure text never appears in logs, traces, screenshots, step details or outputs"). |
| BE-C25 | Errors: every Playwright and proxy exception is caught in the engine and mapped to a fixed code and fixed text by `BrowserErrorMapper`; logs carry the exception type, the code and ids only, never `Message`, the call log, a URL beyond its host, a selector, typed text or page text; no exception (or inner exception) crosses into the activity. | `BrowserErrorMapper`, `BrowserToolRuntime` | [LIVE] `BrowserErrorTests.NoExceptionTextEscapes` (timeouts on fill, click, navigation to a refused host, a selector that matches nothing with a marker in the selector: marker absent from outcome, step details and logs). |
| BE-C26 | No page-side logging: the engine does not log `page.Console`, `page.PageError`, `Request`, `Response`, `Dialog` text or `Download` URLs; blocked requests are logged with host only (BE-C05), coalesced. No span attributes or metric labels carry URLs, hosts of pages, selectors, session handles, scope names, run ids or text; only `TelemetryAttributeNames` codes and counts. | `PlaywrightBrowserSession`, `BrowserEgressProxy`, engine telemetry | [LIVE] `BrowserTelemetryTests.SpansAndLogsHoldNoPageData` (page writes the marker to `console.log`, throws an error containing it, and requests `https://blocked.test/?q=<marker>`: marker and the query absent from logs and captured Activities; host `blocked.test` present once in the coalesced log). |
| BE-C27 | Driver debug output refused: if `DEBUG` contains `pw:` or any of `PWDEBUG`, `PW_LOG`, `DEBUG_FILE` is set in the Runner environment, the Browser engine is **not registered** (operations refused `ENGINE_NOT_AVAILABLE`) and an error is logged; the engine starts the driver with an explicit environment that omits these variables. | `BrowserEngineRegistration` (Runner start), `PlaywrightFactory` | [UNIT] `BrowserEngineRegistrationTests.DebugEnvironmentPreventsRegistration` (theory over the variables); [HOST] `.OperationsRefusedWhenEngineNotRegistered`. |
| BE-C28 | Secure values enter only through `type_into.secureTextRef`: no other operation (`set_text`, `handle_dialog.promptText`, `send_hotkey`, `select_item`) accepts a secure reference, and the runtime never resolves a lease for them. | `BrowserToolRuntime` | [UNIT] `SecureTextArgumentTests.OnlyTypeIntoResolvesSecureText` (a `secureTextRef` object injected into each other operation's arguments or fixed parameters: refused `invalid_arguments`, Broker test double never called). |
| BE-C29 | No literal secrets in browser tools: `SecretLikeContent` (C9) runs over every fixed parameter of a browser tool (`text`, `promptText`, `url` including userinfo and query) at tool save and publish; `url` with userinfo is refused outright. | Tool save/publish validation (`AgentCatalog`) | [DB] `AgentCatalog.Tests/BrowserToolValidationTests.LiteralSecretsRefused` (`password=...` style text, a JWT-shaped value, `https://u:p@allowed.test/`). |

### 8.6 Evidence

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C30 | Trace never spans a secure value (7.5): tracing starts only when the connection revision enables it; before the first secure typing in a session the current chunk is stopped and saved and tracing is not restarted in that session; `Tracing.StartAsync(Screenshots, Snapshots, Sources = false)`. | `BrowserEvidenceRecorder` | [LIVE] `TraceTests.SecureTypingEndsTracing` (trace on; navigate, type marker, click, navigate: the saved trace's action list ends before the fill; marker absent from every zip entry; no trace chunk exists after the typing). |
| BE-C31 | Screenshot masking: after any secure typing in a session, every screenshot of that session (per step, on failure, `take_screenshot`) passes `Mask` with every `input[type=password]` in every frame plus every element marked secure (BE-C19 step 5); if a mask locator cannot be evaluated the screenshot is **skipped** (no unmasked fallback) and the step result says `screenshotSkipped`. `take_screenshot` with a target that is a secure element is refused. | `BrowserEvidenceRecorder` | [LIVE] `ScreenshotMaskTests.SecureFieldsMasked` (username marker typed into a visible text field: the masked rectangle's pixels are the uniform mask colour; failure screenshot after a forced failure masked too); `.MaskFailureSkipsScreenshot`. |
| BE-C32 | Evidence defaults: screenshot on failure on, per step off, trace off; settable only on the connection revision (maker-checker), never by tool arguments or the model. | Connection revision settings, `BrowserEvidenceRecorder` | [DB] `BrowserEvidenceSettingsTests.OnlyRevisionControlsEvidence`. |
| BE-C33 | Read-back refused: `get_text`, `get_attribute`, `extract_table` and `element_exists`' optional value output refuse to return the value property or `value` attribute of any `input[type=password]`, or any value or text of an element marked secure, `READ_BACK_REFUSED`; `get_attribute` names `value`, `defaultValue` on inputs of type password are refused even before any secure typing. | `ReadBackGuard` (Application), Playwright read operations | [LIVE] `ReadBackTests.CannotReadSecureFields` (type marker into password and username fields, then `get_attribute value`, `get_text`, `extract_table` over a form table containing them: refused or the field absent; marker in no output). |
| BE-C34 | Traces and failure screenshots are artifacts in the run scope (C37-C42), retained and purged with the run (C50); trace artifact size capped at the artifact limit (16 MiB), an oversized trace is dropped with `traceDropped`. | `BrowserEvidenceRecorder`, `IResultArtifactSink` | [DB] `EvidenceArtifactTests.StoredInRunScopeAndPurged`. |
| BE-C35 | Trace downloads require tenant Admin in addition to `artifacts.download` and project access (traces carry request headers and cookies), E3; trace artifacts are refused by `read_artifact`. | `ArtifactsController` (WebApiGateway), `ReadArtifactTool` | [DB] `WebApiGateway.Tests/ArtifactDownloadTests.TraceRequiresAdmin` and `AgentRunner.Tests/ReadArtifactToolTests.BinaryArtifactsRefused`. |
| BE-C36 | Downloads: off unless the revision enables them; each download is streamed into the artifact store in run scope, capped at 16 MiB (cancelled, temp file deleted, `DOWNLOAD_TOO_LARGE` above), stored as `application/octet-stream`, the site's file name never used as a path; per-session download count capped; `browser.download.stored` audited. | `BrowserDownloadHandler` | [LIVE] `DownloadTests.DownloadGoesToArtifactStore`, `.OversizeDownloadRefusedAndDeleted` (temp folder empty afterwards), `.DownloadsOffByDefault`, `.DownloadFromBlockedHostNeverStarts` (canary 0). |
| BE-C37 | Evidence links behind project access: step details carry artifact ids only; the download route applies `artifacts.download` + `IProjectAccessPolicy` (Admin for project-less), identical 404 for foreign, missing and inaccessible ids (C47), audit before the first byte (C48). | `ArtifactsController` (existing, extended for new content types) | [DB] `WebApiGateway.Tests/ArtifactDownloadTests.BrowserEvidenceSame404` (non-member, other tenant, random id: byte-identical bodies). |
| BE-C38 | Content types: the artifacts content-type CHECK is widened by migration to exactly `application/json`, `image/png`, `image/jpeg`, `application/zip`, `application/octet-stream`; images are produced only by Playwright and their magic bytes checked before storing; the download route sends `Content-Disposition: attachment; filename="<artifactId>.<ext>"`, `X-Content-Type-Options: nosniff` and `Content-Security-Policy: sandbox` for every non-JSON artifact. | Migration (next free number), `ArtifactsController`, `BrowserEvidenceRecorder` | [DB] `Artifacts.Tests/ContentTypeConstraintTests.OnlyAllowedTypes` (`text/html`, `image/svg+xml` refused by SQL); `WebApiGateway.Tests/ArtifactDownloadTests.BinaryArtifactsServedAsAttachment` (headers asserted for a downloaded HTML file stored by the engine). |

### 8.7 Host protection and resources

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C39 | Sandbox on: `ChromiumSandbox = true` always; `--no-sandbox` never passed outside the documented container case, and the container case runs as non-root `pwuser` with the Playwright seccomp profile so the sandbox stays on there too (no case disables it in this release). | `BrowserLaunchProfile`, container docs | [UNIT] `BrowserLaunchProfileTests.SandboxOn`; [LIVE] `ContainmentTests.BrowserCommandLineHasNoNoSandbox` (reads the launched browser process command lines: no `--no-sandbox`, no `--disable-setuid-sandbox`). |
| BE-C40 | Launch arguments are a constant list in code; configuration can choose only the browser kind, headed (Development only), timeouts and limits; `IgnoreDefaultArgs` and `IgnoreAllDefaultArgs` never used; no `--remote-debugging-port` (Playwright uses the pipe); no `--load-extension`, `--disable-web-security`, `--allow-file-access-from-files`, `--user-data-dir` from outside `WorkRoot`. Headed only when the environment is exactly Development and `BrowserEngine:Headed=true`. | `BrowserLaunchProfile` | [UNIT] `BrowserLaunchProfileTests.ArgumentsAreConstant` (theory over hostile configuration values: ignored), `.HeadedOnlyInDevelopment`; `BrowserArchitectureTests.NoIgnoreDefaultArgs` (source scan). |
| BE-C43 | Uploads only from the artifact store: `fileRefs` are artifact (or run document) ids resolved through the C42 resolver (same tenant, project and run) — a string that is not an id is refused `UPLOAD_NOT_FOUND`; files are materialised into the session temp folder with a random name and the sanitised original name, at most 16 MiB each and 10 per call, deleted after `SetInputFilesAsync`; `browser.file.uploaded` audited (required, before setting the files: data leaves the platform); page-initiated file choosers without an `upload_file` step are cancelled. | `BrowserUploadResolver`, `PlaywrightBrowserSession` | [DB][LIVE] `UploadTests.UploadFromArtifactStore`, `.ForeignRunArtifactRefused` (same not-found), `.PathArgumentRefused` (`C:\Windows\win.ini`, `..\..\x`, `\\server\share`), `.TempFileDeletedAfterUpload`, `.UnrequestedFileChooserCancelled`. |
| BE-C44 | Resource limits with clear categories: concurrent sessions per Runner (default 4), per tenant (default 2), per run (default 2); free-memory floor before launch; pages per session (default 10); per operation timeout (default 30 s, max 120 s), per node and per session lifetime (BE-C42); `extract_table` pages (default 50) plus the 1,000-record cap and artifact handoff (C34, C36); text values cut at 32,768 characters with `truncated`; per-session byte budget through the proxy (default 256 MiB); the job object (BE-C41) carries a memory limit (default 1.5 GiB). Over a limit before launch: `BROWSER_BUSY` (retryable); during a session: `BROWSER_RESOURCE_LIMIT` (non-retryable, session closed). | `BrowserCapacityLimiter`, `BrowserProcessJob`, `BrowserEgressProxy` | [HOST][LIVE] `ResourceLimitTests` (DoD): third session for one tenant `BROWSER_BUSY`; popup bomb stops at the page cap; memory bomb page closes the session with `BROWSER_RESOURCE_LIMIT` and the Runner keeps serving; pagination loop stops at the page cap; 1,000-record cap with artifact handoff. |

### 8.8 Supply chain and installation

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C45 | Pinned and bundled: `Microsoft.Playwright` referenced with an exact version (`Version="[x.y.z]"`) by the engine Playwright project only; browser `chrome` uses Playwright's bundled Chromium for that version (never `Channel = "chrome"` or `"msedge"`, never a system browser or the host user's profile); `edge` refused `BROWSER_NOT_SUPPORTED` (E2); `firefox` refused unless `BrowserEngine:EnableFirefox=true` and its outbound matrix passes (E2). | Engine `.csproj`, `BrowserLaunchProfile` | [UNIT] `BrowserArchitectureTests.PlaywrightVersionIsExact` (parses the csproj); `BrowserLaunchProfileTests.NoChannelAndEdgeRefused`. |
| BE-C46 | Browsers installed, never fetched at run time: the install step (`playwright.ps1 install chromium`, version-locked by the package) runs in the Runner build, dev scripts, CI and the container image; `PLAYWRIGHT_BROWSERS_PATH` points at `BrowserEngine:BrowsersPath` (default a git-ignored folder; enterprise: a pre-downloaded offline folder, optional `PLAYWRIGHT_DOWNLOAD_HOST` mirror at install time only); the engine never calls `Microsoft.Playwright.Program.Main` or any install API; missing browsers mean the engine is not registered. The container image is the official Playwright .NET image of the same version, pinned by digest. | `BrowserEngineRegistration`, `scripts/`, Dockerfile, `.gitignore` | [UNIT] `BrowserArchitectureTests.NoRuntimeInstall` (source scan for `Program.Main`, `install`); [HOST] `BrowserEngineRegistrationTests.MissingBrowsersMeansNotRegistered`; `.gitignore` contains the browsers folder (checked by the same architecture test). |

### 8.9 Saved login state (only if built; E1 recommends deferral)

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C47 | Storage: a dedicated table (not `artifacts.Artifacts`, which needs a run and is downloadable) keyed by (tenant, connection, revision, scope name), envelope-encrypted with the artifact key ring and AAD `browser-login-state|tenant|connection|revision|scope`; cookies and storage filtered at save to origins whose host is on the secure-text allowed hosts; expiry = min(revision setting, 24 h); the Platform API can delete rows but holds no decrypt path for them. | `BrowserLoginStateStore` (Runner), migration | [DB] `LoginStateTests.EncryptedAndBoundByAad` (row moved to another connection fails to decrypt; ciphertext contains no cookie value), `.FilteredToAllowedHosts`, `.ExpiredStateIgnoredAndDeleted`. |
| BE-C48 | Reuse only by the same tenant, connection, revision and scope; never returned to the model, never in step details, never downloadable; load and save audited (`browser.login_state.loaded`, `.saved`). | `BrowserLoginStateStore`, `BrowserSessionFactory` | [DB][LIVE] `LoginStateTests.NotReusedAcrossConnectionsOrTenants`, `.NeverInOutputs`. |
| BE-C49 | Enabled only by a connection revision setting (maker-checker); cleared by `connectors.manage` through a Platform API route (audited `browser.login_state.cleared`), and automatically on revision activation, connection archive and scope change. | Connection revision rules, Platform API connectors routes | [DB] `LoginStateTests.ClearedOnRevisionArchiveAndRoute`, `.ClearRequiresConnectorsManage`. |

### 8.10 Catalog, model, architecture, replay, simulation

| ID | Control | Enforced in | Test that proves it |
|---|---|---|---|
| BE-C50 | Exactly the 24 operations of 7.6 have a runtime: `ConnectorOperationRule.HasRuntime` gains ordinal pairs `BrowserAutomation` + each key (no prefix or wildcard); the Runner's catalog registration marks them Available only when the Browser engine registered in that process; the other 10 stay Planned and are refused at tool save, publish, promotion and run; image, anchor and fuzzy targets refused `TARGET_KIND_NOT_SUPPORTED` at save and run. | `ConnectorOperationRule`, `ConnectorCatalogRegistrationHostedService`, tool validation | [UNIT] `AgentCatalog.Tests/ConnectorOperationRuleTests.BrowserRuntimePairsExact` (all 34 keys enumerated with the expected answer); [DB] `BrowserCatalogTests.PlannedOperationsStillRefused` (DoD: `inject_javascript`, `set_browser_data`, `get_browser_data` refused at save, publish, run). |
| BE-C51 | Page content is untrusted data: every result carrying page-derived content (`get_text`, `get_attribute`, `extract_table`, `get_page_url`, page title, dialog message) has `untrusted: true` at the top level, inline or summary form, as `read_document` does. | `BrowserResultShaper` | [UNIT] `BrowserResultShaperTests.UntrustedAlwaysPresent` (each read operation, inline and artifact summary). |
| BE-C52 | Exfiltration warning (hardening, non-blocking): agent publish warns when one agent version pins a browser tool with a model-fillable `url` or selector and any data-reading tool (C45 pattern). | Agent publish validation | [DB] `AgentPublishWarningTests.BrowserPlusDataToolWarns`. |
| BE-C53 | Only the engine Playwright project references `Microsoft.Playwright` (assembly and package scan of every other `src` project); the Platform API, WebApiGateway and Console hosts reference no BrowserEngine project. | Architecture test | [UNIT] `BrowserArchitectureTests.OnlyEngineReferencesPlaywright`, `.PlatformApiDoesNotReferenceBrowserEngine`. |
| BE-C54 | Replay safety: browser code runs only in activities; no orchestration type references the engine; orchestration holds session handles and results only; any orchestration change is versioned. | Architecture test, Runner orchestration | [UNIT] `BrowserArchitectureTests.NoOrchestrationReference`; [HOST] `BrowserReplayTests.ReplayDoesNotRepeatBrowserActions` (DoD replay determinism: force a replay after two browser steps; the test site records each click once). |
| BE-C55 | Studio and Platform API never run a browser: the simulated registry serves a `SimulatedBrowserConnector` returning canned shapes; dry runs never resolve a Broker lease or touch the network. | `ISimulatedConnectorRegistry` (`AgentToolkit`), Platform API composition | [UNIT] `SimulatedBrowserConnectorTests.ReturnsCannedResultsWithoutPlaywright` (asserts `Microsoft.Playwright` assembly not loaded in the test AppDomain); covered by BE-C53. |
| BE-C56 | Audit coverage: session open (required before returning the handle; on failure the session is closed and the step fails `BROWSER_AUDIT_FAILED`), session close (best effort, always attempted), secure text used/refused (BE-C21), uploads (BE-C43), downloads (BE-C36), outbound refusals coalesced per (session, host) through `IAuditCoalescingWriter`, login state events; every event type registered in the audit catalog with allow-listed attributes. | `BrowserAuditEvents`, `BrowserToolRuntime` | [DB] `BrowserAuditTests.EveryEventWrittenWithAllowedAttributes` (one run exercising each event; rows found with the expected type, outcome and no value, URL path, query, selector or lease id); `.SessionOpenAuditFailureClosesSession`. |

## 9. The nine threats the Architect asked to settle

1. **Outbound bypasses of route interception.** Settled by the egress proxy as the decision point (7.1). DNS rebinding/TOCTOU: BE-C03,
   BE-C06. Service workers: BE-C09. WebSockets: through the proxy (BE-C02, BE-C05). WebTransport and QUIC: BE-C10. WebRTC/STUN: BE-C10.
   Prefetch, preconnect, DNS prefetch, prerender: BE-C03, BE-C11. `file:`, `data:`, `blob:`, `chrome:`, `about:`: BE-C12 (`blob:` and
   `about:blank` do not egress; both are refused for secure text, BE-C19). Popups: BE-C13. Redirects at each hop: BE-C05 (every hop is a
   new proxy request). Downloads: BE-C36. Frames and subresources: BE-C02, BE-C05. Metadata and IPv6 equivalents, IPv4-mapped: BE-C07.
   Decimal/octal encodings: BE-C08.
2. **Secure text leakage.** Traces: BE-C30. Screenshots: BE-C31. Read-back: BE-C33. Page script exfiltration: inherent, bounded by
   BE-C19 and the outbound host list (residual R1, E5). Logs, exceptions, outputs, node details, spans: BE-C24..BE-C26. `DEBUG=pw:*`:
   BE-C27. Memory lifetime: BE-C22 (residual R2). Cross-origin iframe and redirect: BE-C19. Model-chosen scope: BE-C18.
3. **Isolation.** BE-C15 (process and context per session), BE-C16 (unguessable handle bound to tenant, project, run, connection),
   BE-C17 (lost session non-retryable, never replayed), BE-C41/BE-C42 (no orphans).
4. **Saved login state.** BE-C47..BE-C49 if built; recommendation E1 is to defer it.
5. **Evidence.** BE-C32 (defaults, revision-only), BE-C34 (run scope, retention), BE-C35 (traces Admin-only), BE-C37 (project access,
   same 404), BE-C31 (masking), BE-C38 (safe serving).
6. **Host compromise and exhaustion.** BE-C39 (sandbox on), BE-C40 (constant arguments, no extensions), BE-C15 (fresh temp profile),
   BE-C43 (uploads only from the store), BE-C36 (download limits), BE-C41 (job object), BE-C44 (limits and categories).
7. **Supply chain.** BE-C45, BE-C46. Hash verification of offline browser folders is hardening H3.
8. **Prompt injection.** BE-C51 (untrusted marker), BE-C52 (publish warning), and the secure text rules mean an injected instruction
   cannot choose a scope (BE-C18) or a host (BE-C19).
9. **Studio simulation.** BE-C55, BE-C53.

## 10. Audit events (registered in the audit catalog by the engine)

| Event type | Outcome | When | Attributes (allow-listed; never values, URL paths or queries, selectors, lease ids, vault paths, key ids) |
|---|---|---|---|
| `browser.session.opened` | Granted / Error | Before the handle is returned (required) | connectionId, revisionId, browserKind, sessionMode, handlePrefix (8 chars) |
| `browser.session.closed` | Granted | Every close | handlePrefix, reason (explicit, closeOnFinish, nodeEnd, runEnd, cancel, failure, idle, lifetime, resourceLimit, shutdown), durationMs, pageCount, refusedRequestCount |
| `browser.secure_text.used` | Granted | Before typing (required) | connectionId, revisionId, scope name, targetHost, fieldKind, frameDepth |
| `browser.secure_text.refused` | Denied | Every refusal | connectionId, scope name, targetHost (or `none`), reasonCode |
| `browser.outbound.refused` | Denied | Coalesced per (session, host) | handlePrefix, host, port, reasonCode, count |
| `browser.file.uploaded` | Granted | Before `SetInputFiles` (required) | artifactId(s) count, totalBytes, targetHost |
| `browser.download.stored` | Granted / Denied | After store, before the step returns | artifactId, sizeBytes, sourceHost, reasonCode |
| `browser.login_state.saved` / `.loaded` / `.cleared` | Granted / Denied | If built | connectionId, revisionId, scope name, cookieCount, expiresAt |

Tenant, project, run and node go in the typed columns; the caller is the Runner's service principal with the run initiator recorded as
the run's subject, as the delivery audit does today.

## 11. Residual risks

- **R1.** A script on an allowed host can read what is typed into its own page and send it to any host on the connection's outbound
  list. The secure-text host list bounds where typing happens, not where the page sends the value (E5).
- **R2.** The secure value exists as a .NET string and in the Playwright driver (node) process for the duration of one call; the pipe
  between them is local stdio. Not avoidable with Playwright's API.
- **R3.** A compromised allowed site can mislead the agent (prompt injection) and cause Write actions (clicks, submits) within that site.
  Workflow approvals and tool design (fixed selectors) are the controls.
- **R4.** Without a network egress firewall (`build-network-boundaries`), the proxy and launch flags are the only egress controls; a
  browser bug that bypasses its proxy configuration would reach the network directly (host-resolver rules still block names).
- **R5.** Enterprise networks with a mandatory upstream proxy: chaining loses IP pinning (the upstream resolves). Not supported in this
  release; the engine refuses to start if `BrowserEngine:UpstreamProxy` is set (E6).
- **R6.** Masking covers known secure elements and password inputs; text a page copies elsewhere is not masked.
- **R7.** MFA and CAPTCHA are out of scope; a challenge page makes the next step time out. Because secure typing is never retried
  (BE-C17), the engine does not cause account lockout by itself.
- **R9 (owner decision 2026-11-20, not yet merged: `feat/destination-simplification`).** With the outbound host lists retired, a session can navigate to any destination the fixed
  protections allow, including private and intranet addresses (cloud metadata, link-local, the platform's own endpoints and, outside Development, loopback stay refused). Network egress is the
  enterprise network's job. R1 now reads "any host the fixed protections allow" instead of "any host on the connection's outbound list"; secure text stays bound to the approved start origin (D4).
  There is no port list either (`BrowserEngine:AllowedPorts` retired): any port 1 to 65535 the fixed protections allow. A page script on the approved origin can still read a value typed
  into its own field (R1, inherent); the binding keeps the value off every other origin and every other connection's destination.
- **R8.** N5 (frame-origin race in the secure-text check: a sandboxed frame on an allowed host looping `history.pushState` can occasionally be matched as the allowed origin, 2 hits in about 11,400 reads; `PlaywrightBrowserSession.Secure.cs`) is **accepted by the owner as a tracked follow-up (2026-11-19)**. Fix: match frames by identity (a random marker on the target element, the frame chain built from the browser's own parent links), or refuse when any frame's real origin differs from its URL's origin; re-review by the Security Engineer who found it.

## 12. Decisions for the owner (escalations, through the Architect)

- **E1. Saved login state: recommend deferring to a follow-up.** It is a standing bearer credential stored outside the Broker, needs a
  new encrypted table (the artifact table cannot hold it), a clear route and revision rules. Every run can log in with secure text
  instead. If the owner wants it now, BE-C47..BE-C49 are mandatory.
- **E2. Browser kinds.** `chrome` maps to Playwright's bundled, pinned Chromium (not installed Chrome). `edge` would need the system
  Edge (unpinned, auto-updating): recommend refusing it in this release. Firefox only behind a flag after its own outbound test matrix
  passes; WebKit is not offered (not in the schema enum).
- **E3. Traces are credential-bearing** (request headers, cookies, bodies). Recommend: Admin-only download, revision-only enablement,
  off by default. The brief says project access; this is stricter.
- **E4. `type_into` schema change.** `secureTextRef` needs a `field` (`username` or `password`) to say which leased field is typed, and
  the scope must be tool-fixed (BE-C18). This edits a Planned catalog row through a migration; the owner should know the published
  operation shape changes before any tool uses it.
- **E5. Where the secret can go after typing.** The owner's rule bounds the typing page; the form or page can still send the value to
  any host on the connection's outbound list. Recommend: for connections with a credential scope, keep the outbound host list equal to
  the secure-text allowed hosts plus static asset hosts, and say so on the help page. A stricter option (block request bodies to hosts
  outside the secure list after typing) is possible later.
- **E6. Upstream proxies in enterprise networks** are not supported in this release (R5).
- **E7. Outbound host list per connection, deny by default.** "Tenant allowed hosts" do not exist yet; this model uses the connection
  revision's list intersected with the operator's `AgentToolkit:AllowedHosts`. Real sites need their CDN hosts listed. Owner to accept.

## 13. Hardening (follow-ups, non-blocking)

- **H1.** Move BE-C07's extra ranges into the shared `PrivateNetworkClassifier` (the HttpApi engine shares the gap for `ff00::/8`,
  `::/96`, NAT64 and 6to4 embeddings; exploitable there only through DNS of an operator-allowed host).
- **H2.** Per-session CPU rate limit in the job object; cgroup limits per session in containers.
- **H3.** Record SHA-256 of the installed browser archive and verify offline folders against the official archive hashes.
- **H4.** Scan read outputs for the secure value with a per-session keyed hash (catches values a page copied into visible text).

## 14. Sign-off conditions

The Security Architect signs off when every control BE-C01..BE-C56 (BE-C47..BE-C49 only if saved login state is built; BE-C52 may be a
recorded follow-up) has its named test present and passing on `AgentPlatformBrowser` with `AGENTPLATFORM_REQUIRE_LIVE=1`; the inherited
controls the engine touches (C1, C2, C18, C19, C20, C30, C34-C38, C42, C47, C48, C50) still pass; the full AgentRunner, AgentCatalog,
Artifacts and WebApiGateway suites pass; the BE-C19 tests are re-run after the switch to the wizard's allowed-hosts list; E1-E7 are
recorded with the owner's answer or as open; and no test reached the public internet (the test resolver refuses unknown names).
