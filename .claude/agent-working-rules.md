# Agent working rules: tools, shells and failures

<!-- File: agent-working-rules.md. Rules for every agent and session working in this repo, derived from an analysis of
     .claude/session-activity.jsonl (2026-09-19 to 2026-11-14: 19,023 tool calls, 569 failures). Each rule names the
     failure it prevents. CLAUDE.md links here; Architects pass these rules to every specialist they dispatch. -->

## What went wrong, by count
- **Shell quoting, heredocs and inline scripts: about 230 failures.** Examples: `cat > file <<'EOF'` with nested quotes, `node -e "..."` and `python - <<EOF` holding quotes or backslashes, and PowerShell syntax sent to Bash (or the reverse). Bash reported "unexpected EOF while looking for matching `'`".
- **Editing without a current read: 92.** "File has not been read yet", "modified since read", and `old_string` not found or not unique. These caused the longest failure streaks, up to 9 failed calls in a row on one file.
- **Wrong or Unix-only paths: 37.** `/tmp/...` resolves to `C:\tmp` for Windows node and Python. `$HOME/...` inside node becomes `C:\c\Users\...`. There were also directories read as files.
- **Tools or programs that aren't available: about 40.** `jq`, `gh`, `rev` and `terraform` aren't installed, and neither is Playwright in temp folders. The Monitor, TaskStop and Edit tools aren't available to every agent.
- **Polling with `sleep`: about 20,** blocked or wasted.
- **SQL connection and switch errors: 16.**
- **Failed retries.** 313 times, the next call after a failure used the same tool again, 57 of those failed again, and 34 re-ran the identical input.

## Rules

### 1. After a failure: diagnose, fix once, then stop
- Read the whole error message and find the cause before running anything else.
- Never re-run the identical command. If nothing has changed, it will fail again.
- Don't cycle through alternatives (another shell, quoting style or tool) hoping one works. Change the one thing the error points at.
- **Two failures on the same step means stop.** Write down what you tried and what the error says, then report it to whoever dispatched you or ask. Don't make a third attempt.
- A tool call the user rejected, or a call blocked by a hook or permission, is a decision, not an error. Don't retry it another way, and don't ask another agent to do it. Report it.

### 2. Multi-line scripts go in a file, never inline
- Anything over one line, or holding quotes, backslashes, `$` or JSON: write it with the **Write** tool to the scratchpad (absolute Windows path), then run `node "<path>"`, `python "<path>"` or `& "<path>"` (PowerShell).
- No heredocs (`cat > x <<'EOF'`) and no multi-line `node -e` or `python -` in the Bash tool.
- In JavaScript, `s.replace(a, b)` treats `$&`, `` $` ``, `$'` and `$1` in `b` as patterns. A `` $` `` once pasted 150 lines of a document into itself. Always use `s.replace(a, () => b)`, or check that `b` holds no `$`.
- To change a JSON file such as the roster, use an anchored **Edit**, or `JSON.parse` → modify → `JSON.stringify`. Never build JSON by string concatenation; it has broken on "bad control character".

### 3. Match the shell
- **Bash tool = Git Bash.** Use POSIX syntax. Git Bash rewrites `/x` arguments, so `git show rev:path` and `sqlcmd -E` get mangled; prefix with `MSYS_NO_PATHCONV=1`, or use PowerShell.
- **PowerShell tool = Windows PowerShell 5.1.** `&&` and `||` don't exist: use `;`, or `if ($?) { ... }`. There's no ternary and no `??`. Pass `-Encoding utf8` when writing files.
- Never use `/tmp`, `~` or `$HOME` in paths handed to Windows programs (node, python, dotnet). Use the absolute scratchpad path.
- Run vitest from an upper-case `C:\...` path in PowerShell. A lowercase `c:\` loads vitest twice ("failed to find the runner").

### 4. Read before you edit, and read again after anything else changes the file
- **Edit** and **Write** need a Read of that file in your own session first. Read again after any script, formatter, git operation or other agent touches the file.
- Copy `old_string` exactly from the latest Read, with enough context to be unique.
- For a large file (over about 25k tokens), Grep for the line, then Read with `offset` and `limit`. Don't Read the whole file.
- Don't Read a directory; use Glob.

### 5. Use only what is installed and available
- **Not installed:** `jq`, `gh`, `rev`, `terraform`. Use node for JSON, `git` for repository work, and PowerShell for Windows process and port work.
- **Docker Desktop** is installed but may not be running. Check with `docker info` once and report; don't loop.
- **Playwright** exists only in `frontend/console` (`npx playwright` from there). Don't `require('playwright')` from a temp folder.
- **Check your own tool list.** Not every agent has Monitor, TaskStop, Edit or Artifact. If a tool isn't listed, use what you have instead of calling it.
- **Grep is ripgrep.** It has no lookahead or lookbehind (`(?!...)`), and literal braces must be escaped.

### 6. Waiting
- No `sleep N` loops. Start long work with `run_in_background` and wait for the completion notice.
- Dispatch specialists **in the foreground, one at a time**. Background specialists have stalled Architects, which then waited for results they never picked up.
- If you schedule a wakeup, pass its required fields: `prompt`, `reason`, `delaySeconds`.

### 7. SQL Server (`.\SRI`)
- Run sqlcmd from PowerShell: `sqlcmd -S '.\SRI' -E -C`.
- Add `-I` (QUOTED_IDENTIFIER) when a table has filtered indexes.
- Never combine `-E` with `-U`/`-P`.
- "Login timeout" or "delay in opening server connection" usually means SQL Server is short of memory. Run `dotnet build-server shutdown`, set `MSBUILDDISABLENODEREUSE=1`, and check for idle `MSBuild.dll` processes. Don't retry in a loop.
- Check the table name in the migration script before querying it (`registry.WorkflowDefinitions`, not `Workflows`; the DbUp journal is `dbo.SchemaMigrationsJournal`).
- **The migration tool:** in a build chunk, every run of `src/DataModel/AgentPlatform.DataModel.Migrations` passes `--connection-string` naming your own database. Without it, the tool migrates the owner's `AgentPlatformDev`. On 2026-11-15 an agent ran `--help` with no connection string; the tool ignored `--help` and migrated `AgentPlatformDev`. The tool now refuses unknown arguments and prints usage for `--help`, but the rule stands: no run without `--connection-string`.

### 8. Builds and processes
- Running services lock build output (MSB3027/MSB3026). Build in your own worktree, or stop only the processes your own session started. Never stop processes by name.
- Use short worktree paths (`C:\wt\<short>`), or you get "Filename too long".
- Look up the real response and contract types in the code before calling an API (for example, the dev token field is `accessToken`, not `token`).
