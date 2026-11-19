# Browser automation

**Browser Automation** lets an agent, or a workflow step, use a website the way a person would: open a page, click, type, read text, read a table, and take a screenshot. It runs a real browser on the platform's Runner, never on your computer and never in the Console.

> **The engine must be switched on.** Browser operations are **Available** only when the platform team has enabled the browser engine on the Runner. If it is off, the operations stay **Planned** and a tool that uses one is refused. Ask the platform team if you see Planned here.

## What the operations do

Find them in **Build > Agent Hub > Connectors > Browser Automation**. Each shows its input and output schema.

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

First create a **Browser** definition: in **Connectors > Definitions**, choose **New definition** and set **Engine** to **Browser**, then publish it. Then add a connection to it in **Connections**. Its settings include:

- the **start URL** (the base URL);
- **outbound hosts**: a list of other hosts a page may reach, separated by commas;
- **session mode**: `perRun` (one browser per run) or `perNode` (one per step);
- whether **downloads** are accepted;
- **evidence**: screenshot on failure (on by default), screenshot for every step, and a trace (both off by default);
- an optional **credential scope** for logins (use the target type `Browser`).

Changing the connection follows the usual two-person rule: a second person activates a revision.

## Outbound hosts

Every request the page makes is checked, not only the first address: scripts, images, frames, background calls and redirects. A request to a host that is not allowed, to a private or internal address, or over anything other than http or https is **blocked** and the step can fail. Only the host is logged. Browser extensions are not available, and the browser has no access to files on the Runner.

## Secure text and the allowed-host rule

To sign in, a tool can type a **secure text**: the username or password of a credential scope. In the tool editor (**Tool > Connection from a definition > Type into**) tick **Type a secure value from the connection's credential scope**, then choose **Username** or **Password**.

- You never type the secret. The editor has no box for it. The scope is always the **connection's own scope**; no other scope is accepted.
- The **model never supplies** the value or the reference, and the model no longer sees the `text` argument.
- The value is typed **only on a page whose host is allowed**. Today that is the connection's **start host**, checked at the moment of typing, after any redirects. On any other host, or inside a frame from another site, the step is **refused**.
- Every use and every refusal is recorded in the audit log. The value is never logged, never returned, and never in step details.

## Evidence and masking

A failed step keeps a **screenshot** of the page (if the connection has that on). A run can also keep a screenshot per step and a **trace** if the connection turns them on. In **Runs**, open the step: screenshots appear inline under **Browser evidence**.

- Fields that hold secure text are **masked** in screenshots. If a screenshot cannot be masked safely it is skipped, and the step says so.
- A trace never covers the moment a secure value is typed.
- A trace can hold request headers and cookies, so only **tenant Admins** can download it. Others do not see the link.
- Evidence follows the run's project access. If you cannot reach it, or it expired, you see the same "not available" message.
- Evidence is deleted with its run, or when the retention period ends.

## Limits

- A table read returns at most **1,000 records**; larger results are stored as a file.
- Each operation has a timeout, and so do a step and a session.
- Downloads go to the artifact store only, and have a size limit.
- Pages you read are **untrusted**: text on a page cannot change what a tool is allowed to do.
- **Multi-factor sign-in and CAPTCHA are not supported.** A step that meets one fails with a clear message. Use an account or a route that does not need them.

## Dry runs in Studio

A simulation in [Workflow Studio](/help/workflow-studio) uses a **fake browser**. No real browser starts, no page is opened, and no screenshot is taken; the answers are made up. Only a real run uses a real browser.

See also [Agent Hub](/help/agent-hub), [Connector definitions](/help/connectors) and [Connections](/help/connections).
