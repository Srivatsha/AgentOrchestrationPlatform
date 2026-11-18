# Read a PDF document

The **Documents** connector has one operation, **Read document**. It reads a PDF that is held in the run's artifact store and returns the text of each page, simple tables, the page count and a few metadata fields. Use it so an agent, or a **Run tool** step, can read an invoice or any other PDF without a model having to open the file itself.

It runs inside the platform's Runner. It needs no credential: the tool has no credential scope, and the file never leaves the platform.

## Create a Documents tool

1. Open **Agent Hub > Tools** and create a tool, or open an existing one and start a new draft version.
2. Under **Connector**, choose **Documents**. Under **Operation**, choose **Read document**. The input schema fills in for you.
3. Leave **Operation config** as `{}` and leave the credential fields empty.
4. Save the draft and publish it. Reading a document does not change anything and uses no credential, so no second person is required to publish it (you still need the permission to publish tools).

Use the tool in an **Agent** step (add it to the agent's tools) or in a **Run tool** step. See [Run a tool as a step](/help/run-a-tool-as-a-step).

## Input

| Input | Meaning |
| --- | --- |
| `artifactId` (required) | The id of the PDF artifact, a GUID. The PDF must belong to the **current run**: the same project and the same run. Any other id, an expired file or an id that does not exist all give the same answer, `DOCUMENT_NOT_FOUND`. |
| `maxPages` | Read at most this many pages. It can only lower the platform limit of 200. |
| `includeTables` | `true` (the default) to look for simple tables, `false` to skip them. |

There is no field for a file path or a web address, and none is ever fetched.

## What comes back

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

- It finds tables with aligned columns, such as invoice line items.
- It does not find a table without aligned columns, and it cannot see ruling lines.
- A cell with text on two lines becomes two rows, and a page set in two text columns can look like a two-column table.

Treat tables as a hint. The page `text` is always there to check against.

## Scanned PDFs: NEEDS_OCR

A PDF that is only pictures has no text to read. The step still succeeds, with `document.status` set to `NEEDS_OCR`, the page count, no page records and a fixed message. It is not an error code. Reading text from pictures (OCR) is not available yet, so route such a file to a person, or to a later step that can handle it. A file with some text pages and some picture pages is `OK`; the picture pages show `hasText: false`.

## Limits

The platform limits what it will read. An operator can lower these in configuration, never raise them.

| Limit | Value |
| --- | --- |
| File size | 20 MiB |
| Pages read | 200 |
| Text kept | 100,000 characters per page and 2,000,000 in all |
| Time | 20 seconds for the whole file |

When a page or character limit cuts the result, `truncated` is `true`.

## When it fails

A failed step starts its message with a code. Fixed text only: nothing from the file is repeated in an error.

| Code | Meaning | Retried? |
| --- | --- | --- |
| `DOCUMENT_NOT_FOUND` | No such document in this run (also for another run's, another project's, another tenant's or an expired file). | No |
| `NOT_A_PDF` | The file does not start like a PDF, whatever its name says. | No |
| `INVALID_PDF` | The file is damaged, cut short or not valid. | No |
| `PDF_ENCRYPTED` | The file needs a password. No password is ever tried. | No |
| `DOCUMENT_TOO_LARGE` | The file is over the size limit, or it expands to more data than the platform will read. | No |
| `PARSE_TIMEOUT` | Reading took too long and was stopped. Trying the same file again will not help. | No |
| `invalid_arguments` | The input has a missing or unknown field, or `artifactId` is not a GUID. | No |

## What to do next

- For `NEEDS_OCR`, `PDF_ENCRYPTED` or `INVALID_PDF`, send the document to a person (a [queue](/help/queues) or an [approval](/help/approvals)) instead of retrying.
- To pull fields from `text` and `tables`, add an **Agent** step after the read and give it the result.
- The PDF is read through the platform's file store only. Getting a PDF into a run (for example from email) is a separate step of the workflow.
