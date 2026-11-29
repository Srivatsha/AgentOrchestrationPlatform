# Send an email from a workflow

The **Send email** step sends one email from a workflow: for example to tell the AP team and the requester that a report is ready. The message can be plain text or HTML, and it can carry one file from the run as an attachment. It is sent through a **mailbox connection** that a second person has approved for sending, and that your project is linked to with the **Send email** permission. The workflow never holds a login.

## What has to be set up first

Sending needs three things, each approved by someone other than the person who asked:

1. **The connection can send.** Open a mailbox connection and tick **This connection can send email** (see [Connections](/help/connections#mailbox-connections-sending-email)). You give **Send as** (the From address of every message), the **SMTP server**, and **Port and security**: **587 with STARTTLS** or **465 with TLS**. Port **25 with no security** is allowed only in a Development environment. The change is a new revision, approved by a second person. After approval, **Send a test email to me** in the same block checks the setup by mailing your own address (only yours; you cannot choose a recipient).
2. **The project is linked with Send email.** On the link, under **This project may**, tick **Send email** next to **Read email** (see [Project connections](/help/project-connections#sending-email)). Changing it is approved like any other link change. Removing it needs no approval.
3. **The project's login is in the vault.** The sign-in comes from each linked project's own login, never from the workflow. The platform issues it for this one send, and only for the SMTP server the connection was approved for.

## Add the step

1. In [Workflow Studio](/help/workflow-studio), add a **Send email** step (under **Actions**).
2. **Send from** lists only connections that your project may send from. You pick one by its name; the workflow saves its id. If the list is empty, link a mailbox connection to the project with **Send email** ticked.
3. **To**: addresses, or bindings that bring them, separated by `;`, for example `ap-team@example.com; {{input.requesterEmail}}`.
4. **Subject** and **Message**. **Insert binding** puts a value from an earlier step at the cursor.
5. **Attach file** is **None**, or **A file from this run**: use **Insert binding** to pick a file the run already has, for example the first email attachment or a file an earlier step produced. The file must belong to this run and be at most **10 MB**; a file that is not this run's own is reported as not found. Studio cannot list the run's files while you are still building, because they exist only once it runs.
6. **More options** (closed until you open it): **Cc** and **Bcc**, **Reply to**, **Format** (**Plain text** or **HTML**) and **If sending fails**.

## Limits and safety

- **To, Cc and Bcc together may hold at most 100 addresses.** This is a technical bound, not a policy: there is no recipient list, no domain list and no daily limit. Studio counts the addresses you typed as text and warns above 100; an address that comes from a binding is counted when the step runs.
- Every address must be one plain address. A line break or other control character in an address, the subject or any header is refused. The subject is at most 998 characters after bindings.
- **HTML** messages are cleaned before they are sent: only a small set of formatting tags and `http`, `https` and `mailto` links are kept (no script, event handler, frame, form, style or `javascript:` link), and a plain-text version is always added. A value inserted by a binding into an HTML message is encoded, so it cannot add markup.
- Nothing about the email is retried. See below.

## If sending fails

**If sending fails** is **Stop the run** by default: the run ends **Failed** at this step. Choose **Continue and record the error** and the run carries on along the step's normal path with `sent` set to false and `error` holding the plain reason, so a later step (for example a Decision on `{{nodes.<id>.output.sent}}`) can react.

A send is **never retried automatically**, so a person never gets the same email twice. A re-run of the step after a crash returns the recorded result instead of sending again.

## What the step gives later steps

| Output | Meaning |
| --- | --- |
| `sent` | True when the mail server accepted the message. |
| `messageId` | The Message-Id of the sent message; empty when it was not sent. |
| `recipientCount` | How many addresses in To, Cc and Bcc it went to. |
| `error` | A plain sentence saying why it was not sent; empty when it was sent. It never holds an address, a subject or a secret. |

## See what was sent

Open the step on the [run page](/help/runs#step-details). A **Sent** badge shows the email as it went: **From**, **To** (and **Cc**, **Bcc** and **Reply to** when used), **Subject**, **Attached** (file name and size, or None), the message as text, **Sent at**, **Message id** and the **Login used** (its name, never the password). An HTML message is shown as its source text, never as a live page. A **Not sent** badge shows the plain reason.

If a project is not allowed to send, the step fails with *This project is not allowed to send from* the connection's name. Fix it on the project's link.
