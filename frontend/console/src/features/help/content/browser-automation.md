# Browser automation

**Browser Automation** lets an agent, or a workflow step, use a website the way a person would: open a page, click, type, read text, read a table, and take a screenshot. It runs a real browser on the platform's Runner, never on your computer and never in the Console.

> **The engine must be switched on.** Browser operations are **Available** only when the platform team has enabled the browser engine on the Runner. If it is off, the operations stay **Planned** and a tool that uses one is refused. Ask the platform team if you see Planned here.

## What the operations do

Find them in **Configure > Connections > Advanced > Built-in catalog > Browser Automation**. Each shows its input and output schema.

- **Session:** open browser, go to a URL, back, forward, refresh, close tab, get the page address, answer a dialog, choose a file to upload, wait for the page to load.
- **Element:** click, type into, set text, hover, check or uncheck, select an item, press a keyboard shortcut, scroll.
- **Reading:** get text, get an attribute, extract a table (with paging by a "next" selector), take a screenshot, check if an element exists, wait for an element.

You point at an element by CSS selector, by its text, by its role and name, or by a test id. These stay **Planned** and cannot be used: run script on a page, read or change cookies and storage, drag and drop, read text from an image, window operations and blocking user input.

## Sessions

A browser session is **one private browser per run** (or one per step, if the connection says so). Runs, projects and tenants never share cookies or storage.

- **Open browser** returns a **session id**. Later steps in the same run use it. If you leave the id out, the one open session of that connection in the run is used.
- A session has an idle time limit and a maximum life. It is closed when the run ends, is cancelled or fails.
- If the Runner restarts, the session is lost. The step then fails and is **not retried**. Start again with **Open browser**; the platform never replays half a session.
- The Runner limits how many browsers run at once. When it is busy a step waits or fails with a clear message.

## Create a Browser connection

Use the wizard: **Configure > Connections > + Add connection**, then the **Browser (website)** card under **Services**. You do not create a definition first. See [Add a connection](/help/add-a-connection#browser-website).

1. **Details:** a **Name**, the **Start URL** (the page the browser opens first; no `?` query part), **Browser per** (**One per run** or **One per step**), the **Evidence** to keep (**Screenshot when a step fails**, on by default; **Screenshot after every step**; **Record a trace**) and **Accept downloads**.
2. **Sign-in:** pick a **saved login**, **create a login** (**New login**: a name and a kind; your vault team stores the user name and password in the vault, and the page shows where), or choose **No sign-in** for a public site. See [Sign-in: logins by name](/help/add-a-connection#sign-in-logins-by-name).
3. **Test:** **Open start page** opens the page once with no login and tells you in words whether it loaded. A warning shows if the page sent the browser to another site: a login is typed only on the start site.
4. **Review:** **Save draft**, or **Submit for approval**. There is no Discover step and no tool is generated: agents use the connection through the **Web Navigator** template and the browser actions.

A second person with publish rights approves the connection. Changing a live connection follows the same rule: the change is a new draft that a second person approves.

## Where a page may go

Every request the page makes is checked, not only the first address: scripts, images, frames, background calls and redirects. Pages may reach **any address except the fixed protections**: a request to cloud metadata or a link-local address, to one of the platform's own servers (by name or by address), to loopback outside Development, or over anything other than http or https is **blocked** and the step can fail. Private and company-internal addresses are allowed. There is no list of allowed hosts, on the platform or on the connection (the connection's old **outbound hosts** setting has no effect): limiting where traffic may go is your enterprise network's job (firewalls and proxies). Only the host is logged. Browser extensions are not available, and the browser has no access to files on the Runner.

## Secure text: a Credential asset

To sign in, a tool can type a **secure text**: the username or password of a **Credential asset**. A Credential asset is a pointer to a login in the vault, set up once on the [Assets](/help/assets) page (type **Credential**), the same idea as a credential asset in UiPath. It never holds the secret. In the tool editor (**Tool > Connection from a definition > Type into**) tick **Type a secure value from a Credential asset**, then choose the **Credential asset** (the ones in the tool's project and the shared ones are listed) and **Username** or **Password**. The tool saves the asset's name and the field only.

- You never type the secret. The editor has no box for it.
- The **model never chooses** the asset or the reference, never supplies the value, and no longer sees the `text` argument.
- At the moment of typing, the Runner looks up the asset, asks the Credential Broker for the secret for that run's tenant and project, types it, and gives the lease back. The value never reaches the model, the logs, traces or screenshots.
- The value is typed **only on the browser connection's own site**: the origin of its start URL, checked at the moment of typing in every frame, after any redirects. On any other site, or inside a frame from another origin, the step is **refused**, so a hostile page cannot harvest it.
- Using a Credential asset means a different person must publish the tool, as for any tool that uses a credential.
- Every use and every refusal is recorded in the audit log.

## Evidence and masking

A failed step keeps a **screenshot** of the page (if the connection has that on). A run can also keep a screenshot per step and a **trace** if the connection turns them on. In **Runs**, open the step: screenshots appear inline under **Browser evidence**.

- Fields that hold secure text are **masked** in screenshots. If a screenshot cannot be masked safely it is skipped, and the step says so.
- A trace never covers the moment a secure value is typed.
- A trace can hold request headers and cookies, so only **tenant Admins** can download it. Others do not see the link.
- Evidence follows the run's project access. If you cannot reach it, or it expired, you see the same "not available" message.
- Evidence is deleted with its run, or when the retention period ends.

## If the browser cannot start

If the platform cannot start a browser for a step (the Runner is low on memory, the browser fails to launch, or the browser crashes while the agent is using it), the **agent step fails** with a plain message such as "The browser could not be started: the Runner is low on memory (BROWSER_LOW_MEMORY)". The agent is not told, so it does not guess other addresses or report "needs review" around the problem, and the run fails unless the workflow handles the failure.

- Set **Retries** on the step (or an on-failure branch) to try again later. Each retry runs the whole agent again with a fresh browser.
- A real capacity limit (too many browsers open at once) is different: the agent is told to try again later.
- If the agent uses a browser session that does not exist (it was never opened, the id is wrong, or it timed out or was closed earlier), the agent is told to open a new one.
- Page problems (an element is not found, a page does not load, an address is not allowed) still go back to the agent, which can try another way.
- In your agent's instructions, tell it to submit status **failed** when it could not do the task at all, and **needs review** only when the work was done but a person should check it. The starter templates say this.

## If the browser crashes

If the browser closes or crashes while the agent is using it, the platform closes it, does nothing else, and the **agent step fails with a plain message** ("Browser crashed, retrying (attempt 2 of 3)."). It never reopens the browser or replays what was done.

- The step is retried by its own **Max attempts** and **Backoff** settings, so a crash only retries when Max attempts is above 1. Each retry opens a fresh browser and signs in again.
- A step that **already clicked or submitted** (a click, a key press, a file upload, a dialog answer, a ticked box or a chosen item) is **not retried**, because it may have changed the other system and running it again could do it twice. The step fails with a message that says so. **Sign-in clicks count**: the platform cannot tell a sign-in click from a "Pay" click.
- If it is safe to run the step again, tick **Retry after a browser crash, even after a click** in the Agent step's properties. It only matters when Max attempts is above 1.
- On the last attempt, the message says no attempts are left, and repeats the warning when the step had already acted.
- A page that crashes inside a healthy browser is a capacity problem (BROWSER_RESOURCE_LIMIT), not a browser crash, and is handled as described above.

## Limits

- A table read returns at most **1,000 records**; larger results are stored as a file.
- Each operation has a timeout, and so do a step and a session.
- Downloads go to the artifact store only, and have a size limit.
- Pages you read are **untrusted**: text on a page cannot change what a tool is allowed to do.
- **Multi-factor sign-in and CAPTCHA are not supported.** A step that meets one fails with a clear message. Use an account or a route that does not need them.

## Dry runs in Studio

A simulation in [Workflow Studio](/help/workflow-studio) uses a **fake browser**. No real browser starts, no page is opened, and no screenshot is taken; the answers are made up. Only a real run uses a real browser.

See also [Agent Hub](/help/agent-hub), [Connector definitions](/help/connectors) and [Connections](/help/connections).
