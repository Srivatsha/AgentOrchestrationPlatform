# Start a workflow from an email inbox

An **email intake** reads one folder of a mailbox and turns each message into a **queue item** or a **workflow run**, exactly once. It is how a process that starts with an inbox (supplier invoices, claims) starts on the platform. Each message's allowed attachments are stored as files, and the message text is stored with them.

> **Email content is untrusted data.** Everything in a message, including who it says it is from, comes from a stranger. The platform stores it as text and files; it never renders HTML, follows links, opens a message in a browser or runs anything from it. The Console shows it as plain text. Anything that later reads it, such as an agent step, must treat it as data and never as instructions.

## What you need

- **IMAP over TLS.** The mailbox must offer IMAP over TLS. The connection allows only **implicit TLS** (port 993) or **STARTTLS**; there is no plain option. **Microsoft 365 is not available yet** (the platform shows it as coming soon).
- **Trying it on a development machine.** The AP demo lab offers IMAP over TLS on **127.0.0.1, port 6628** (implicit TLS), with the mailbox login `ap-invoices@demo.local`. Use those values in the connection, and ask your developer to set the lab certificate's pin for the Runner (a development-only setting). Port 6626 in the lab is plain text and is refused.
- **A mailbox login in the vault.** Create the login with **New login** (on the connection's **Projects** tab, or in the wizard), then your vault team stores the mailbox's user name and password in the vault under the entry name the Console shows, as a login of target type **Mailbox**. The secret is never typed into the Console and never shown in it. If the intake runs before the login is stored, it pauses with *The mailbox login is not in the vault yet. Ask your vault team to store it, then start the intake again.*
- **The mail server written in the connection.** There is no allowed-hosts list to keep. The login is sent only to the mail server of a connection revision a second person approved, and only to that server. To test before approval, click **Run test** on the connection's Test step: it submits the draft first as "still setting up" (a second person still has to approve it). Cloud metadata, link-local and the platform's own addresses are always refused; your network's own rules decide the rest.
- **A target in the same project:** a queue (`queues.manage`) or a promoted workflow (`runs.start`) that belongs to the project, not a shared one.
- **Permissions.** Adding the connection needs permission to manage connectors; creating, starting and stopping an intake needs the **intake** permission, which only Admins hold by default.

## Add the mailbox connection

Use the [connection wizard](/help/add-a-connection): **Configure > Connections > + Add connection > Mailbox (email)**.

1. **Details.** A name, the **IMAP server**, the **port** (993 by default), the **security** (implicit TLS or STARTTLS) and the **mailbox login**, picked by name. Leaving this step saves a draft.
2. **Test.** The test runner signs in with the vault login and opens the inbox. **No message is read.** It tells you in plain words what happened, and whether the server accepts **custom keywords** and **MOVE**, which decide how an intake can mark handled messages.
3. **Discover.** **List folders** shows the folder names (at most 200) so you know what you can watch.
4. **Review.** **Submit for approval.** A **second person** with publish rights must approve the connection; you cannot approve your own. It cannot be used by an intake until then.

## Create and start an intake

Open the approved connection, then its **Email intake** tab. Choose the **project** first (an intake belongs to one project). **New intake** asks for:

- **Folder to watch,** such as `INBOX`.
- **After a message is stored:** mark it with a **keyword**, or mark it and **move** it to a folder you name.
- **Filters** (optional): from (an address or `@domain`), subject contains, only messages with an attachment. **Filters are a convenience, not security.** A sender address can be forged, so a filter only saves you from mail you do not want; every message that gets through is still untrusted.
- **Check every** 60 to 86,400 seconds, and **messages per check** (1 to 50).
- **Attachments to keep:** PDF, PNG, JPEG, TIFF, CSV, XLSX.
- **Where each message goes:** a queue (an item is added) or a workflow (a run is started with the message as its input).

A new intake is **Stopped**. **Start** begins reading from the next check. **Stop** asks you to confirm. The tab shows the intake's status in words, the **last check's counts** (listed, stored, refused, skipped) and, for a **Paused** intake, the reason and what to do. A running intake cannot be edited or deleted: stop it first. An intake that has received messages cannot be deleted; stop it instead.

## What happens to each message

1. The platform reads the message through a size-capped stream and takes it apart with strict limits on size, depth and parts.
2. Each attachment is checked against the **allow-list by its content** (not its file name) and against the size limit. Allowed ones are stored as files.
3. The message becomes **one** queue item or run. The same message never becomes two, even if the platform restarts mid-check.
4. The message is marked on the server with the **keyword**, and moved if you chose that, so it is not read again.

Each message shows in **Recent messages** on the intake: its **state** (being read, stored, delivered, refused, skipped, could not be delivered), the **reason** in words, the **sender's domain**, when it was received, and how many attachments were **accepted** and **refused**, with a link to the run or the queues. That list never shows a subject, text, address or file name.

## Attachments: allowed and refused

- Allowed kinds are the ones you tick; the file's real type must match its name and declared type.
- Each attachment can be up to **15 MiB**, and a message keeps at most **20**. A message larger than the message limit (**25 MiB** by default) is refused as a whole.
- A workbook that contains **macros** is always refused. So are calendar invitations, Outlook winmail.dat files, embedded messages and signed or encrypted parts.
- A **refused attachment never refuses the message**: the rest is delivered, and the item lists each refused file with its reason, such as *The file is larger than the size limit.*
- A message that cannot be read safely is **refused** as a whole, marked on the server so it is not retried forever, and listed with its reason. A message that fails three times is set aside.

## Rate limits and the poll floor

An intake never checks more often than **every 60 seconds**, whatever you enter. Per tenant, the platform accepts at most **120 messages a minute** and **500 MiB of attachments an hour**; mail beyond that waits for the next check.

When the tenant already runs as many workflows as it may, stored messages for a workflow **wait** and start once a run finishes; nothing is lost and the intake is not paused. Messages of a **stopped or paused** intake also wait, and do not hold up other intakes.

## Reading a message in the Console

To read a CSV or Excel attachment and loop over its rows, add a **Read table** step and pick **First email attachment** as its file: see [Read a CSV or Excel table](/help/read-a-table).

Open the run whose input came from an email (**Runs**, then the run). The input shows the message as **plain text**: from, subject, received time, the message text, the stored attachments with a **Download** each (you need permission to download artifacts) and the refused ones with their reasons. It carries an **Untrusted content** note, a **Possible duplicate** badge when the same content arrived before, and a **sender check** badge that shows what the receiving mail server reported (SPF, DKIM, DMARC) or **Sender not verified**. Those are facts reported to you, never a decision: a passing check does not make the message safe. Nothing in the message is turned into a link.

## Troubleshooting

- **The intake is Paused:** read the reason on the intake. Common causes are a connection that is no longer active, a queue or workflow that was deleted or moved, a workflow with no promoted version, or the service account losing its permission. Fix the cause, then **Start again**.
- **Start says the connection is not active:** a second person must approve the connection first.
- **The login was not handed to the test runner:** the connection revision was not submitted for approval yet (click **Run test**, which submits it first), or the login is already approved for a different server (get this revision approved first, or test without the login).
- **The check ends with a server mismatch (`HOST_MISMATCH`):** the server the login was approved for is not the one the intake or test was about to contact, so nothing was sent. This happens when the mailbox details changed in between; run the test again, or check the connection's details.
- **The server does not accept keywords:** choose **move to a folder**, or use another server. Test shows what yours supports.
- **Nothing arrives:** check the folder name, the filters and that the intake is **Running**. Messages already marked as handled on the server are not read again.
- **Microsoft 365:** not available yet.
