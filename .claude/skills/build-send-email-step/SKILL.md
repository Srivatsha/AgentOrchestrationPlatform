---
name: build-send-email-step
description: Queue step 14 - a "Send email" workflow step that sends one email (plain or HTML, optional run file attachment) through an approved SMTP mailbox connection the project is linked to, with the link's login, audited, never retried.
---

# Build: Send email step

## Tier & dependencies
- Queue step 14 (owner 2026-11-26; mockup approved and decisions made 2026-11-29). Mockup: https://claude.ai/artifact/SS5drhXdJZ4tQKMyifUFTu
- Depends on (all merged to master): project connections (links, migrations 0069-0074), email intake and its MailKit adapter, connection wizard and destination binding, run failure status (step 15, merged ba96114e), platform audit.
- Worktree C:\wt\mail, branch feat/send-email. Step 13 (queue dispatch) holds migrations 0075-0077 on its branch: take the next free number after 0077 when you finish.

## Source of truth
- `docs/platform-status.md`: Email intake, Project connections (and revision 3), Connection wizard, Destination binding sections; Run failure status.
- Code to read first: `src/EmailIntake/AgentPlatform.EmailIntake.MailKit` (adapter seam, MailKitLite/MimeKitLite); `src/AgentRunner/AgentPlatform.AgentRunner.Application/NodeTypes/NodeTypeDescriptorCatalog.cs` and `frontend/console/src/features/studio/nodeTypes.server.json` (Studio must match exactly; descriptor-parity test); `src/AgentCatalog/.../ProjectLinks/*` and `Connectors/Wizard/ConnectionApprovalService.cs` (maker-checker for connections and links); `src/CredentialHosts/*` (CredentialHostRules, destination binding); `src/CredentialBroker/*` PolicyEvaluator and ProjectLinkPolicy; `src/AgentRunner/.../ExternalServices/SqlLinkLoginReader.cs`; the run step details code; `src/Audit` (`IAuditWriter`).
- `planning/component-technical-specification.md` (orchestration, documentation, logging conventions).

## Decisions (owner 2026-11-29)
1. No recipient restriction now: no count cap, no domain list, no daily limit ("can come later"). Only a technical sanity bound: To+Cc+Bcc at most 100 addresses in total, and a header size bound (subject at most 998 characters after binding, total header size bounded). State this bound in the Studio hint, the help page and platform-status. The mockup's 10-recipient and 200-per-day text is superseded; leave the daily-limit field out.
2. SMTP first. Microsoft 365 sending is a follow-up: do not build it, and do not show a "Microsoft 365" send option.
3. HTML bodies supported next to plain text. Minimum safe handling (Security Engineer confirms and may tighten): bindings inserted into an HTML body are HTML-encoded; the author's own template HTML is sanitized by a hand-written allow-list (no script, no event handlers, no iframe/object/form/style tags, no javascript:/data: URLs, links http/https/mailto only), no new library; a plain-text alternative part is always generated; headers (To, Cc, Bcc, Reply-To, Subject, From) are rejected on CR/LF or control characters and never built by string concatenation; every address is validated (single mailbox); attachment file name sanitized.
4. Never retried automatically, ever (no duplicates): the step has no retry policy, and a DTF activity re-run must not re-send (idempotency guard keyed by run id + node id + iteration: if a send was already recorded, return the recorded result without sending). On failure the run stops, unless the author picks "Continue and record the error" (maps to continueOnFailure from step 15). A failed send is an unhandled System failure, never Business.
5. Agents cannot send email as a tool in this chunk.

## Scope and deliverables
### Node type
- [ ] New node type `email.send` in `NodeTypeDescriptorCatalog`, Studio fixture regenerated, parity test passes. Fields: `connectionId` (Send from, saved as id, picked by name), `to` (addresses or bindings separated by `;`), `subject`, `body`, `attachment` (optional: a file that belongs to this run, at most 10 MB; never a path outside the run), `cc`, `bcc`, `replyTo`, `format` (`plain` | `html`), `onFailure` ("Stop the run" default | "Continue and record the error"). Outputs: `sent` (bool), `messageId`, `recipientCount`, `error`. Binding errors fail the step with a plain message.
- [ ] Orchestration: the send is an activity (I/O only in activities); the walk stays deterministic and replay-safe. Version any change to orchestration steps. Replay test: a history with a completed send replays without a second send.

### Mailbox connection (backend and wizard)
- [ ] Mailbox connection gains "This connection can send email": SMTP server, port and security (587 STARTTLS, 465 TLS; 25 with no security only when the environment is Development), "Send as" address. Additive migration (no triggers). The change is a new Pending revision approved by a second person with `connectors.publish`, never the submitter (existing maker-checker, enforced in code and SQL as today). The SMTP host:port becomes the approved destination for the Broker (CredentialHostRules, destination binding: the login is only issued for that destination).
- [ ] "Send a test email to me": sends one fixed test message to the signed-in user's own address only (never a typed address), through the same code path; audited.
- [ ] The login is the connection's existing Credential asset; SMTP uses the same login as IMAP unless a separate login is picked on the link.

### Project link
- [ ] Project links gain a separate "Send email" permission next to reading; changing it is a new Pending revision approved through the existing link approval path. Removing needs no approval.
- [ ] Run time: the step names the connection, the run's project picks the link. No approved link, or the link does not allow sending: the step fails with "This project is not allowed to send from <connection name>". The Broker (policy evaluator, then ProjectLinkPolicy) issues the link revision's login for this one send only, bound to the approved SMTP destination; the send has its own OperationKey distinct from the read operations. Tenancy rules as everywhere: never trust a client tenant/user/project; project access only through `IProjectAccessPolicy`.

### Sending (adapter seam)
- [ ] Reuse MailKitLite/MimeKitLite behind the EmailIntake.MailKit adapter seam (a send port in Application, implemented in the adapter; Domain/Application/Infrastructure never reference MailKit directly). No new third-party library. Connect only to the approved host:port; certificate validation on; bounded timeouts; credentials only from the Broker lease, never logged.
- [ ] The Message-Id returned from the send is the step's `messageId`.

### Audit and logging
- [ ] `email.sent` through `IAuditWriter`, granted and denied alike (not linked, sending not allowed, login refused): run identity, tenant, project, connection id, link id and revision, recipient count and addresses, outcome and reason. Never the body, attachment content, secrets, tokens, vault paths or key ids. The test-send is audited too.
- [ ] NLog: operational logs carry run id, node id, connection id and recipient count only; never an address value, subject, body or secret (Security Engineer confirms).

### Run page and Studio (UI Dev, after the backend slice)
- [ ] Studio: the "Send email" property panel as in the mockup: Send from (only connections this project is linked to with sending allowed), To, Subject, Message with "Insert binding", Attach file, folded "More options" (Cc, Bcc, Reply to, Format, If sending fails). Hint states the 100-address technical bound.
- [ ] Connection page: "This connection can send email" block (SMTP server, port and security, Send as), approver summary ("Can send email as X through host:port", "The sign-in comes from each linked project's own login, never from the workflow", warning "Approving lets any workflow in a linked project send from this address."). No daily-limit field, no Microsoft 365 option.
- [ ] Project link page: "This project may": Read email, Send email.
- [ ] Run page step details: the email as sent (From, To, Subject, Attached name and size, body, sent at, message id, login used) and a Failed state with the plain reason. HTML shown escaped or sandboxed, never injected live.
- [ ] Help pages for Studio, connections/links and runs under `frontend/console/src/features/help/content/` updated.

### Docs
- [ ] Do NOT edit `docs/platform-status.md`, `docs/implementation-log.md` or `.claude` records; the Architect's final report carries a status-doc draft.

## Definition of done
- [ ] Tests use an in-process fake SMTP listener on a 62xx port (never the owner's demo lab 66xx, never smtp4dev); the real send adapter is exercised end to end against it, not only a fake port: plain, HTML, attachment, Cc/Bcc/Reply-To, auth failure, server refusal, connection refused.
- [ ] Safety tests: CRLF in each header field and in a binding rejected; HTML encoding of bindings; script/event-handler/javascript: stripped from template HTML; address validation; 100-address bound; attachment over 10 MB refused; attachment outside the run refused; a send to a host other than the approved SMTP destination refused (Broker issues nothing).
- [ ] Authorization tests (real Broker policy and link classes): not linked, link without Send permission, link Pending, connection send capability unapproved, wrong tenant, submitter approving their own revision all refused; each writes a denied audit record; a granted send writes one with addresses and no body.
- [ ] No-retry/idempotency test: activity re-run after a recorded send does not send again; a failed send is not retried; failure stops the run (System failure); "Continue and record the error" continues with sent=false and error set.
- [ ] Orchestration test on real DTF: Start - Send email - End, and the For Each then Send email shape from the mockup, with outputs usable by later bindings.
- [ ] Descriptor test and Studio fixture parity pass. Migration applied to OwnerTest with the migration tool and `--connection-string`; additive, no triggers.
- [ ] Console: `npm run build` and `npx vitest run` pass (VITEST_MAX_WORKERS=2) with tests for the step panel, connection block, link permission and run step details.
- [ ] Documentation convention on every touched file; NLog only; Domain/Application/Infrastructure reference graph unchanged; MailKit referenced only from the adapter project.
- [ ] Security Engineer sign-off (mandatory) and QA Engineer acceptance.

## Do not
- Do not add any recipient allow-list, domain list, daily limit or cap beyond the technical bound.
- Do not build Microsoft 365 sending or an agent email tool.
- Do not retry a send anywhere (no retry policy on the node, no DTF activity retry for the send).
- Do not put a login, SMTP password or token in the workflow, step config, logs, audit, outputs or run page; credentials come only from the Broker lease.
- Do not log or audit message bodies, attachment content or secrets.
- Do not write a second membership check or a second maker-checker; reuse the existing ones.
- Do not create tenants, users or databases in tests: use the seeded Dev Tenant (11111111-1111-1111-1111-111111111111) and Acme Corp (11111111-1111-1111-1111-111111111112) and seeded users looked up by name, with uniquely named projects and rows removed at the end. Only AgentPlatformOwnerTest. Never ports 5000, 5173-5180, 8443, 8800, 8844, 5190, 5191, 8890, 8934 or 66xx; use 62xx. Port 8843: check it is free before any AgentRunner test class that needs it; never run the full AgentRunner suite.
- Do not touch C:\wt\qd, C:\wt\m21 or the main folder. Do not edit `.claude/build-status.md` or `.claude/agent-roster.json`. No push, no merge. Commit with plain messages: no Co-Authored-By, no AI/model/tool mention.
