# Glossary

Plain meanings for the words and statuses you see in the Console.

## Run statuses

A run has exactly one of these eight statuses.

- **Queued:** accepted and waiting to be picked up.
- **Dispatched:** handed to a worker, not yet started.
- **Running:** a worker is executing the workflow.
- **Paused:** waiting for a person to approve at an approval step. The run page names who it is waiting on and the deadline.
- **Retrying:** a step failed and is being tried again.
- **Completed:** finished successfully.
- **Failed:** finished with an error. The run page shows the reason that was recorded.
- **Cancelled:** ended on request (someone selected Cancel run), or because an approval was rejected.

Completed, Failed and Cancelled are final: the run will not change again. **Cancellation requested** is not a status. It is a note shown beside the real status while a cancel is in progress.

Colour is never the only signal. Every status is also written out in words.

## Approval statuses

- **Pending:** waiting for a decision.
- **Resolved:** someone approved or rejected it. The decision, who decided and when are kept.
- **Cancelled:** the task was closed without a decision, for example because the run was cancelled.

An approval is **overdue** when it is still pending past its SLA deadline.

## Queue statuses

These apply to work queue items. A failed item also has a category: **Business** (the workflow stopped it on purpose; not retried) or **System** (anything else; retried up to the queue's retries).

- **New:** waiting to be picked up.
- **InProgress:** a worker has taken it.
- **Successful:** processed without error.
- **Failed:** processing failed; the last error is kept.
- **Abandoned:** its worker stopped and it has no retries left. It waits for a person to re-queue it.

## Other terms

- **Workflow:** a graph of steps and the connections between them, built in Workflow Studio.
- **Version:** a saved snapshot of a workflow. Saved versions are never changed. Restoring one makes a new version.
- **Draft:** the work in progress on a workflow, saved automatically.
- **Promote:** make a version the live one in an environment. **Roll back** returns an environment to the version it had before.
- **Environment:** a place a workflow runs, such as Dev, Staging or Prod.
- **Maker-checker:** the rule that some environments need someone other than the version's author to promote it.
- **Trigger:** something that starts a workflow without a person, either a schedule or a webhook.
- **Node or step:** one action in a workflow.
- **SLA:** the deadline for a decision on an approval.
- **Asset:** a named configuration value that workflows look up by name. A credential asset is only a pointer.
- **Tenant:** your organisation's private space. **Project:** a group of related work inside it.
- **Persona:** a named set of permissions assigned to users.
- **Project member:** a person added to a project with a persona. Access to a project follows membership: you see a project only if you are a member, or an Admin.

## Permissions

A permission decides whether you can see a page or use an action. Personas bundle permissions. These are the permissions the Console uses.

- **runs.view:** see the Dashboard and Runs.
- **runs.start:** start a run, and run one again.
- **runs.cancel:** cancel a run.
- **approvals.resolve:** see the Approvals inbox and approve or reject.
- **workflows.view:** open Workflow Studio and Environments, and read workflows and versions.
- **workflows.author:** create and edit workflows, save versions, restore versions, manage triggers, and use the AI chat.
- **workflows.promote:** promote and roll back.
- **projects.manage:** create, edit, archive and restore projects, and manage project members. For an existing project you must also be an Admin or one of its owners.
- **queues.manage:** create queues, add items and re-queue items.
- **assets.manage:** create, edit and delete assets.
- **personas.manage:** assign and revoke personas, and open Users (the list of people with their email). This is the Admin persona.
- **llm.settings.manage:** open Models; set or delete AI provider keys (Admins for the whole tenant, Project Owners for their own projects). Changing the routing table and tenant keys also needs the Admin persona.
- **usage.view:** see LLM usage (tokens and cost) on a project's Usage tab and on Models.

Queues, Assets and Personas are open for reading to everyone in your tenant. Projects show only the ones you are a member of (Admins see all). Their buttons need the permission above.
