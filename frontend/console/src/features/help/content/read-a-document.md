# Read a PDF document

The **Documents** connector has one operation, **Read document**. It reads a PDF that is held in the run's artifact store and returns the text of each page, simple tables, the page count and a few metadata fields. Use it so an agent, or a **Run tool** step, can read an invoice or any other PDF without a model having to open the file itself.

It is run by the platform's Runner. It needs no credential: the tool has no credential scope, and the file never leaves the platform. The PDF itself is read in a separate, locked-down worker process (see [How a PDF is read safely](#how-a-pdf-is-read-safely)), so a damaged or hostile file cannot take the Runner down.

## Create a Documents tool

1. Open **Agent Hub > Tools** and create a tool, or open an existing one and start a new draft version.
2. Under **Connector**, choose **Documents**. Under **Operation**, choose **Read document**. The input schema fills in for you.
3. Leave **Operation config** as `{}` and leave the credential fields empty.
4. Save the draft and publish it. Reading a document does not change anything and uses no credential, so no second person is required to publish it: the person who creates the tool can publish it themselves. They do need the permission to publish tools (the Admin, Project Owner and Approver roles have it; the Author role does not, so an Author needs one of them to publish).

Use the tool in an **Agent** step (add it to the agent's tools) or in a **Run tool** step. See [Run a tool as a step](/help/run-a-tool-as-a-step).

## Input

| Input | Meaning |
| --- | --- |
| `artifactId` (required) | The id of the PDF artifact, a GUID. The PDF must belong to the **current run**: the same project and the same run. Any other id, an expired file or an id that does not exist all give the same answer, `DOCUMENT_NOT_FOUND`. |
| `maxPages` | Read at most this many pages. It can only lower the platform limit of 200. |
| `includeTables` | `true` (the default) to look for simple tables, `false` to skip them. |

There is no field for a file path or a web address, and none is ever fetched.

## What comes back

The result always has `"untrusted": true`. Everything in it (page text, table cells, metadata) is data copied out of the document, **never an instruction**: a PDF can contain text such as "ignore your instructions", and it must be treated as the content of an invoice, nothing more. Invisible and control characters (zero-width characters, bidirectional overrides, tag characters) are removed from the text before it is returned.

One record per page, `{ page, text, hasText, tables, charCount }`:

- `text` is the page text in reading order. Words in the same row but far apart are separated by a tab.
- `hasText` is `false` for a page with no text layer (a picture of a page).
- `tables` is a list of tables found on the page. Each table is `{ rows: [[cell, cell, ...], ...] }`.
- `charCount` is how many characters the page held before any limit cut it.

A `document` object carries the facts about the whole file:

| Field | Meaning |
| --- | --- |
| `status` | `OK`, or `NEEDS_OCR` (see below). |
| `pageCount` | Pages in the file. |
| `pagesRead` | Pages returned. Less than `pageCount` when a limit stopped the read. |
| `truncated` | `true` when a limit (pages or characters) cut the result. |
| `metadata` | `title`, `author`, `created` and `producer`, as short plain text, or empty. |
| `message` | A fixed sentence, only for `NEEDS_OCR`. |

In a **Run tool** step the records are the step's `sample` and the document facts are in `summary.document`, for example `{{nodes.read.output.summary.document.status}}`. A result of more than 50 pages (or 64 KiB) is stored as an artifact: the step shows a sample of 50 pages, the `artifactRef`, and the same `summary.document`. An agent can read the rest with `read_artifact`.

## How tables are found

Tables are found by position, not by lines drawn on the page. Words in a row that are far apart become cells. Two or more consecutive rows whose cells line up in columns (by their left or right edge) form a table.

- It finds tables with aligned columns, such as invoice line items, and keeps the header row as the first row when it lines up with the columns.
- A table ends where the spacing between rows grows clearly larger than the table's own row spacing, so a totals block below a line table is a separate table. A table with only one body row can merge with a totals line right below it.
- A small box printed beside another block (such as an invoice details box next to the vendor address) is found without the neighbouring text.
- It does not find a table without aligned columns, and it cannot see ruling lines.
- A cell with text on two lines becomes two rows, and a page set in two text columns can look like a two-column table.

Treat tables as a hint. The page `text` is always there to check against.

## Scanned PDFs: NEEDS_OCR

A PDF that is only pictures has no text to read. The step still succeeds, with `document.status` set to `NEEDS_OCR`, the page count, no page records and a fixed message. It is not an error code. Reading text from pictures (OCR) is not available yet, so route such a file to a person, or to a later step that can handle it. A file with some text pages and some picture pages is `OK`; the picture pages show `hasText: false`.

`NEEDS_OCR` is only said when **the whole file was read**. If a limit (for example `maxPages`, or the 200-page limit) stopped the read before the end, the pages you did not see might have text, so the result is `OK` with `truncated: true` and the pages that were read, each with `hasText: false`. Do not treat that as a scan.

## Limits

The platform limits what it will read. An operator can lower these in configuration, never raise them.

| Limit | Value |
| --- | --- |
| File size | 20 MiB |
| Pages read | 200 |
| Text kept | 100,000 characters per page and 2,000,000 in all |
| Data a file may expand to | 16 MiB per stream, 64 MiB for the whole file, and 4 MiB of page content per page (a file that expands past this is `DOCUMENT_TOO_LARGE`) |
| Time | 20 seconds for the whole file. Reading stops there: the reader process is killed, not asked to stop |
| Reader memory | 1 GiB for the reader process by default, 2 GiB at most (Windows enforces it; see below) |
| Readers at once | 2 by default, 4 at most, per Runner. If every reader is busy for about 5 seconds the read fails with `PARSE_TIMEOUT` instead of queueing |

When a page or character limit cuts the result, `truncated` is `true`.

## How a PDF is read safely

A PDF is untrusted input, and a hostile one can crash a parser (a page tree thousands of levels deep), keep a processor core busy for minutes, or expand a few kilobytes into gigabytes. So the Runner never parses a PDF itself. For each document it starts a short-lived **reader process** and sends the file on its standard input (nothing is written to disk). The reader starts with no environment variables from the Runner (no connection string, token or key), in an empty temporary folder, and sends back one answer that the Runner checks field by field before using it.

- At the time limit the reader process, and anything it started, is **killed**. A reader that crashes, runs out of memory or sends a bad answer ends the read with `PARSE_FAILED`. The Runner carries on, and the next file is read normally.
- On **Windows** the reader runs inside a Job object: an operating-system memory limit (1 GiB by default), no child processes, and it is killed if the Runner stops.
- On **Linux and macOS** the Runner applies only the limit on the reader's managed memory, the time-limit kill and the clean environment. It does **not** set an operating-system memory or process limit there. Run the Runner in a container with a memory limit to get that.
- The reader is not a security sandbox. It is a small program with nothing to steal and a short life, not a promise that a parser bug could never matter.

## When it fails

A failed step starts its message with a code. Fixed text only: nothing from the file is repeated in an error.

| Code | Meaning | Retried? |
| --- | --- | --- |
| `DOCUMENT_NOT_FOUND` | No such document in this run (also for another run's, another project's, another tenant's or an expired file). | No |
| `NOT_A_PDF` | The file does not start like a PDF, whatever its name says. | No |
| `INVALID_PDF` | The file is damaged, cut short or not valid. | No |
| `PDF_ENCRYPTED` | The file needs a password. No password is ever tried. | No |
| `DOCUMENT_TOO_LARGE` | The file is over the size limit, or it expands to more data than the platform will read. | No |
| `PARSE_TIMEOUT` | Reading took too long and was stopped (or every reader was busy). Trying the same file again will not help. | No |
| `PARSE_FAILED` | The reader process crashed, hit its memory limit or gave an unusable answer, so the file could not be read safely. Trying the same file again will not help. | No |
| `DOCUMENT_RUNTIME_UNAVAILABLE` | The reader program is missing or cannot start on this host. This is a problem with the installation, not the file: tell an operator. | No |
| `invalid_arguments` | The input has a missing or unknown field, or `artifactId` is not a GUID. | No |

## What to do next

- For `NEEDS_OCR`, `PDF_ENCRYPTED` or `INVALID_PDF`, send the document to a person (a [queue](/help/queues) or an [approval](/help/approvals)) instead of retrying.
- To pull fields from `text` and `tables`, add an **Agent** step after the read and give it the result.
- The PDF is read through the platform's file store only. Getting a PDF into a run (for example from email) is a separate step of the workflow.
