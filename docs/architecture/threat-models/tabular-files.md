# Threat note: tabular file reading (`build-tabular-file-reading`)

<!-- File: tabular-files.md. Threat note for build-tabular-file-reading (brief .claude/skills/build-tabular-file-reading/SKILL.md, D1-D10): the
     file.read_table activity node that turns a CSV or .xlsx artifact (an email attachment or a file the run downloaded) into rows for a For Each,
     the pure BCL parser component src/TabularFiles, the Development-only --dev-read-table command and, only if the owner approves it, the Studio
     preview route in the Platform API. Written by the Security Engineer (tabular files) at design review, before any code exists. Controls are
     numbered TF-C01..TF-C26; every row names where it is enforced and the test that proves it. Residual risks are TF-R1..TF-R10. The amendments
     that changed the brief are SE-T01..SE-T25 in brief section D10. Inherits connector-framework.md (C1-C52, the artifact store), email-intake.md
     (EI-C22..EI-C27, residual R-E4) and never weakens them. Style follows email-intake.md and queue-consumer.md. -->

- **Status:** design review, 2026-11-27, branch `feat/tabular-file-reading` from master `77404a88`. No code exists yet. Any change to a control
  after build starts goes back to the Security Engineer.
- **Inputs read:** the brief; `CLAUDE.md`; `docs/audit.md`; `email-intake.md` (EI-C22..EI-C27, R-E4); code: `ReadDocumentRuntime.ReadAsync`
  (scoping, step 2), `XlsxInspector`, `ArtifactModels.cs` (`ArtifactMetadata`, `ArtifactContentTypes`), `IIntakeArtifactReadPolicy` and
  `SqlIntakeArtifactAccess.MayReadAsync`, `RelationalRunnerAudit` and `RunnerAuditEventTypes`, `NodeExecutionActivity` (executors receive
  `CancellationToken.None`), `WorkflowOrchestration.ControlFlow.cs` (`ExecuteForEachAsync` reads the previous output directly; `RetainOutput`),
  `BindingResolver` (`MaxRetainedOutputBytes` = 256 KiB, `MaxResolvedValueBytes` = 64 KiB), `RunHistoryParser`/`DurableTaskRunTraceSource` (the
  run page parses the whole DTF history), `BrowserArtifactKind`/`SinkBackedEvidenceStore` (trace = `application/zip`, download = octet-stream),
  target framework `net8.0`.
- **Words:** MUST / MUST NOT are requirements. "Same not-found" = the identical `FILE_NOT_FOUND` code, text, category and audit shape for every
  unreachable case. "Hostile fixture" = a file built in code by the test builders (no binary fixture). Test tags: **[DB]** real SQL Server named by
  `AGENTPLATFORM_TEST_DATABASE` (OwnerTest only); **[DTF]** in-process orchestration test in the style of `DataFlowDtfTests`.

## 1. Scope

In scope: the `file.read_table` executor and its scoping, the CSV and xlsx readers, every cap of D6/D10, output shaping into DTF history, audit, logs,
the dev command, and the conditions under which the D9 preview route may be built. Out of scope: any writer of CSV or spreadsheet files (Send email
attachments, exports: later chunks, see TF-R4), the agent-facing `read_table` tool operation, uploads, the relational engine's own binding of
`{{item.x}}` values (relational-engine.md R7, parameters only).

## 2. Assets

| # | Asset | Why it matters |
|---|---|---|
| TA1 | Tenant and project boundary around artifacts | An attachment of another run, project or tenant read by this step is a data leak. |
| TA2 | Runner host availability | One hostile file must not exhaust memory or CPU of the process that runs every tenant's workflows (an activity that crashes the process is re-delivered by DTF, so a crash can repeat). |
| TA3 | Platform API host availability (preview only) | The one API host; a parse there competes with every Console request. |
| TA4 | Orchestration history (DTF on SQL Server) | Node outputs are stored in history, replayed on every episode and parsed by the run page; oversized outputs slow every run of the instance. |
| TA5 | Integrity of the rows | The rows drive ERP entries and payments; a reader that silently drops, reorders or invents values misleads the workflow. |
| TA6 | Audit trail | Proof of which run read which attachment. |
| TA7 | Credential-bearing artifacts | A Playwright trace (`application/zip`) holds cookies and headers; it must never be parsed or echoed. |

## 3. Actors and trust boundaries

Actors: **external sender** (chooses every byte of an emailed CSV/xlsx); **hostile web site** (chooses every byte of a browser download); **workflow
author** (configures the step; trusted for intent, not for ids; chooses the preview file); **project member** (sees the run page with the rows).

| Boundary | What crosses | Rule |
|---|---|---|
| TB1 Orchestrator -> activity | the node's properties with `ArtifactId` already resolved | the orchestrator does no I/O; tenant and run from the validated run context only |
| TB2 Activity -> SQL / artifact store | the artifact row, the run's project, the intake grant, the plaintext bytes | one scoping rule (TF-C01); no byte read before the row passes |
| TB3 Bytes -> parser | up to 16 MiB of untrusted bytes | everything in TF-C03..TF-C15 applies; the parser is pure (no I/O, no clock) |
| TB4 Parser -> node output -> DTF history | rows as JSON | capped (TF-C13), `untrusted:true`, values stay data |
| TB5 Rows -> later steps | `{{item.x}}` into queries, agent task input, portal entries | data only: parameters in queries (relational R7); prompt injection is residual TF-R3 |
| TB6 Console -> Platform API preview (only if approved) | one local file plus options | TF-C23 |

## 4. Threats

| # | Threat | Closed by |
|---|---|---|
| TT1 | Reading another run's, project's or tenant's file by guessing or binding a foreign artifact id; learning that it exists | TF-C01, TF-C02, TF-C19 |
| TT2 | Parsing a credential-bearing trace zip or echoing its contents | TF-C02 |
| TT3 | Zip bomb with honest headers (deflate ratio, nested size) | TF-C04, TF-C05 |
| TT4 | Zip bomb with lying central-directory sizes (R-E4) | TF-C05 |
| TT5 | Entry-count / central-directory flood that exhausts memory before any count check (ZipArchive materialises every entry) | TF-C04 |
| TT6 | Path traversal, absolute or drive-letter names, duplicate or case-colliding part names (parser differential) | TF-C04, TF-C06 |
| TT7 | XML entity attacks: DTD, billion laughs, external entity / XXE, external DTD, processing instructions | TF-C08 |
| TT8 | Huge shared-string tables, attacker counts used to pre-allocate, a single huge string or token | TF-C09, TF-C11, TF-C15, TF-R2 |
| TT9 | Very long cells, rows, many columns, millions of empty rows, row numbers jumping to 1,048,576 | TF-C11, TF-C12 |
| TT10 | CSV with an unterminated quote swallowing the file, a million delimiters, NUL-laden or mis-encoded text | TF-C12 |
| TT11 | CPU exhaustion (pathological number formats, regex backtracking, slow decompression) | TF-C10, TF-C14 |
| TT12 | Concurrent hostile reads multiplying memory | TF-C14, TF-C15 |
| TT13 | Oversized output bloating DTF history, breaking later `{{nodes.<id>.output...}}` bindings, or the run page | TF-C13 |
| TT14 | Macro, encrypted, binary, strict or legacy workbook treated as data, or executed | TF-C07, TF-C16 |
| TT15 | Formula / CSV injection: `=HYPERLINK(...)`, `=cmd|...` cells executed now or when re-exported later | TF-C16, TF-R4 |
| TT16 | Cell values, header or sheet names, file names leaking into logs, spans, metrics or the audit chain; bidi/control characters in error texts | TF-C17, TF-C18, TF-C19 |
| TT17 | Library exception text (paths, internals) reaching the author or the model | TF-C17, TF-C24 |
| TT18 | Unaudited read of an email attachment; audit outage hiding reads | TF-C19 |
| TT19 | Non-deterministic orchestration (parse in orchestrator code), replay divergence | TF-C20 |
| TT20 | Step writes files or artifacts (disk spill, temp files) | TF-C21 |
| TT21 | Dev command reachable outside Development | TF-C22 |
| TT22 | Preview route: unauthenticated or cross-project use, DoS of the API host, disk spill of the upload, file name logged | TF-C23 |
| TT23 | Number edge cases (NaN, Infinity, 1e400) crash JSON serialisation inside the activity | TF-C13 |

## 5. Decisions

### 5.1 In-process parsing in the Runner (no worker process)

Accepted, with conditions. PDF reading runs in a worker process because PdfPig is a third-party parser over a recursive object graph with
allocation the platform does not control. Here every byte path is BCL (`System.IO.Compression` over the runtime's zlib, `XmlReader`) or code we write;
the controls make the worst case computable: plaintext 16 MiB held once, shared strings at most 8,000,000 characters (16 MiB UTF-16 plus object
overhead for at most 200,000 entries), output at most 256 KiB, one XML token at most the part's character cap (TF-R2), no recursion over input
structure, a 30 s deadline, and a process-wide gate of at most 2 concurrent reads (TF-C14). The peak per read is bounded at roughly 150 MiB in the
hostile worst case and a few MiB for real files; two concurrent reads stay well inside a Runner's budget. The remaining risk (a BCL defect, or an
allocation path the tests miss, crashing the Runner) is TF-R1. **If TF-C15's allocation tests cannot be met, the parse moves to a worker process as
PDF did; that is a new slice and a new control, never an improvisation.**

### 5.2 Output cap: 256 KiB, not 1 MiB

No cap exists today between an activity's `NodeResult.OutputPayloadJson` and DTF history: `NodeExecutionActivity` returns the executor's result as-is
and DTF stores it in the `TaskCompleted` event. `loop.foreach` reads `previousOutputPayloadJson` directly (`ExecuteForEachAsync`), so a For Each right
after the step would loop at any size. But: (a) `BindingResolver.Retain` drops any output above `MaxRetainedOutputBytes` (256 KiB), so after the loop a
step that references `{{nodes.<read>.output.rowCount}}` (the "send an email with the counts" step of the owner's workflow) fails with "above the
262144-byte limit"; (b) a plain activity right after the step receives the whole output again as `NodeContext.PreviousOutputPayloadJson` in its
`TaskScheduled` input, doubling the bytes in history; (c) every orchestration episode replays the full history, and a 500-iteration loop has
hundreds of episodes; (d) the run page parses the whole history on every view. 256 KiB holds 500 rows of about 10 short columns (an AP invoice
table) and keeps the step's output referenceable everywhere. The cap is measured on the serialised UTF-8 bytes, incrementally (TF-C13).

### 5.3 Audit: Granted required, Denied and Error best effort

A successful read releases attachment content into a run, the same class of action as `artifacts.artifact.downloaded` (required). Following
`docs/audit.md` section 2 (a grant treats a failed write as a failed action; a denial must still be returned), the Granted record is written before the
rows are returned and a failed write fails the step with `FILE_UNAVAILABLE` and no rows. Denied and Error records are best effort (logged by exception
type, refusal returned unchanged). Denied = the policy refusals (`FILE_NOT_FOUND`, `FILE_UNSAFE`, `FILE_MACROS`, `FILE_ENCRYPTED`); Error = every
other code. Category `artifacts` (no `runner` category exists; the read is an artifact content read, next to `artifacts.artifact.downloaded`).

### 5.4 Preview route (D9): acceptable only with TF-C23; owner decides

The uploader is an authenticated author choosing their own file, not an external sender, and the parser is the same pure code with the same caps,
nothing is stored or forwarded, and the Platform API holds no artifact writer (C49 stays green: the preview needs only `ITabularFileReader`). The new
risk is availability of the one API host and an upload path that ASP.NET would by default spill to temp files. With TF-C23 (own gate of 1, 15 s
deadline, streamed multipart with no `IFormFile` and no disk, per-user and per-tenant rate limits, file name never read) the residual is TF-R9 and
acceptable. Without TF-C23 the route MUST NOT be built. The no-preview alternative has no new surface at all; it is the owner's call.

## 6. Controls

| Id | Control | Where | Test(s) |
|---|---|---|---|
| TF-C01 | **One scoping rule.** `RunArtifactScope` (AgentRunner.Infrastructure/AgentInvoke) holds exactly the predicate of `ReadDocumentRuntime.ReadAsync` step 2: tenant from the validated run context; run's project from `IRunAttributionReader`; artifact is this run's (`IntakeMessageId is null && RunId == run`) or an intake artifact `IIntakeArtifactReadPolicy.MayReadAsync` allows; project equal. Unknown run (`InvalidOperationException`) = not found; no intake policy composed = intake artifacts unreachable. A SQL failure or timeout during scoping is `FILE_UNAVAILABLE` (Transient), never "found". `ReadDocumentRuntime` uses the same helper. Every unreachable case returns the same `FILE_NOT_FOUND` (code, text, category, audit shape) | `RunArtifactScope`, `ReadTableNodeExecutor` | `RunArtifactScopeTests.EveryUnreachableCase_SameAnswer` (foreign tenant, other run, other project, expired, Pending, Deleted, random id, intake artifact without grant, intake artifact with null policy); `ReadDocumentRuntimeTests` green; [DB] `ReadTableScopingTests.OwnRunArtifact_Read`, `.AttachmentOfRunsOwnMessage_Read`, `.SameAttachment_OtherRun_OtherProject_OtherTenant_IdenticalNotFound`, `.ScopingSqlFailure_Unavailable_NeverRead` |
| TF-C02 | **Type and size gate before any byte.** `application/zip` (trace), `image/png`, `image/jpeg` = `FILE_NOT_FOUND` (same as missing, never read); `application/pdf`, `image/tiff`, `application/json` = `FILE_NOT_A_TABLE`; only `text/csv`, the xlsx type and `application/octet-stream` reach `ReadPlaintextAsync`. `SizeBytes` over the cap = `FILE_TOO_LARGE` before reading. `ArtifactId` parsed strictly (trimmed, optional `artifact:` prefix, GUID format `D`, not empty) else `FILE_NOT_FOUND` | `ReadTableNodeExecutor` | `ReadTableNodeExecutorTests.ZipTrace_NotFound_ReaderNeverCalled` (fake reader counts calls), `.Json_Pdf_Png_NotATable_NoRead`, `.OverSize_Refused_NoRead`, `.ArtifactIdForms` |
| TF-C03 | **Format sniffing.** Order: OLE2 signature `D0 CF 11 E0 A1 B1 1A E1` (then a linear byte search for the UTF-16LE name `EncryptedPackage`: found = `FILE_ENCRYPTED`, else `FILE_LEGACY_XLS`; **no compound-file parser**); zip local header `50 4B 03 04` (or an empty-archive `50 4B 05 06` = `FILE_INVALID`) = xlsx path; `%PDF-` in the first 1,024 bytes, PNG, JPEG, TIFF, GIF signatures = `FILE_NOT_A_TABLE`; else CSV. For an intake artifact the stored (already sniffed, EI-C22) type is authoritative: a sniff that disagrees is `FILE_INVALID`. A declared `Format` that disagrees is `FILE_INVALID` | `TabularFormatSniffer` (Domain) | `TabularFormatSnifferTests.Matrix` (xls, encrypted OOXML in OLE2, zip, empty zip, pdf, png, csv, text/csv with zip bytes, Format mismatch) |
| TF-C04 | **Central-directory pre-scan, hand-written and bounded, before `ZipArchive` is constructed** (`ZipArchive` materialises every central entry before any count can be checked, and checks the EOCD count only afterwards). Locate the EOCD within the last 65,557 bytes; central directory must lie inside the file and be at most 1 MiB; walk at most 1,001 headers (each signature checked; a 1,001st = `FILE_UNSAFE`); per entry: method 0 or 8 only (Deflate64, LZMA, others = `FILE_INVALID`); general-purpose bits 0 (encrypted) and 6 (strong encryption) = `FILE_ENCRYPTED`; zip64 extended values read and held to the same caps; names (raw bytes decoded as UTF-8 when bit 11, else CP437 restricted to ASCII) refused `FILE_UNSAFE` when empty, over 260 characters, containing NUL or any char below 0x20, `\`, `:`, a leading `/`, an empty, `.` or `..` segment; **duplicate names compared OrdinalIgnoreCase = `FILE_UNSAFE`**; declared total uncompressed at most 64 MiB; declared ratio at most 100. `ZipArchive` is then used only to open the allow-listed entries | `ZipPreScan` (Domain) | `ZipPreScanTests.EntryFlood_1001_RefusedBeforeZipArchive` (allocation delta < 8 MiB), `.LyingEocdCount_Refused`, `.CentralDirectoryOutsideFile_Invalid`, `.Deflate64_Invalid`, `.EncryptedBit0_And_StrongBit6`, `.Zip64_ValuesCapped`, `.Traversal_Absolute_Drive_Backslash_Nul_Control_DotSegments`, `.DuplicateAndCaseCollidingNames_Unsafe`, `.DeclaredTotalAndRatio` |
| TF-C05 | **Actual bytes are counted, declared sizes never trusted (R-E4).** Every entry stream is wrapped in a counting stream that stops at the part cap (sheet 48 MiB, `sharedStrings.xml` 24 MiB, `styles.xml` 4 MiB, `workbook.xml` and each rels part 1 MiB, `[Content_Types].xml` 256 KiB), at the running total of 64 MiB actual across parts, and at 100 times the entry's compressed length once more than 1 MiB has been read; each `Read` also checks the deadline. Exceeding any = `FILE_UNSAFE`. Entries are opened one at a time in `ZipArchiveMode.Read` over a read-only stream (lazy inflate), never in Update mode, never extracted | `CountingEntryStream` (Domain) | `CountingEntryStreamTests.HonestBomb_StoppedAtRatio`, `.LyingSmallLength_RealHugeData_StoppedAtPartCap` (central and local sizes say 1 KiB), `.LyingLargeLength_RealSmall_ReadsFine`, `.RunningTotalAcrossParts`, `.DataDescriptorEntries_Read`, `.SmallRepetitivePart_NotRefusedBelowFloor`, `.DeadlineInsideRead` |
| TF-C06 | **Part allow-list and relationship resolution.** Only `[Content_Types].xml`, `_rels/.rels`, the officeDocument target, its rels, and from those rels only the `worksheet`, `sharedStrings` and `styles` relationship types are ever opened. A followed relationship with `TargetMode="External"`, a URI scheme, `?`, `#`, `\`, or a path that leaves the package after one percent-decoding is `FILE_UNSAFE`; a package-absolute target (`/xl/worksheets/sheet1.xml`) is resolved from the package root (allowed, real producers write it); relative targets resolve against the source part's folder. Lookup by normalised name, OrdinalIgnoreCase (OPC part names are case-insensitive; TF-C04 already refused collisions). External links, connections, query tables, embeddings, ActiveX, drawings and sheet rels are never opened | `XlsxPackage` (Domain) | `XlsxPackageTests.ExternalTargetOnFollowedRel_Unsafe`, `.TargetEscapesPackage_Unsafe`, `.PackageAbsoluteTarget_Resolved`, `.PercentEncodedTraversal_Unsafe`, `.UnlistedPartsNeverOpened` (a counting archive wrapper records opened names) |
| TF-C07 | **Refused workbook kinds.** `FILE_MACROS`: `xl/vbaProject.bin`, `vbaProjectSignature*.bin`, any part under `xl/macrosheets/` or `xl/intlMacrosheets/`, or a `macroEnabled` main content type; `FILE_BINARY_WORKBOOK`: `xl/workbook.bin` or the binary main content type; `FILE_STRICT_XML`: the `http://purl.oclc.org/ooxml/spreadsheetml/main` namespace; `FILE_ENCRYPTED`, `FILE_LEGACY_XLS` per TF-C03/C04. Checked from the pre-scan names and `[Content_Types].xml` before any sheet is read | `XlsxTableReader` | `XlsxRefusalTests.Xlsm_ByPart`, `.Xlsm_ByContentType`, `.MacroSheet_Refused`, `.Xlsb`, `.Strict`, `.Ole2Xls`, `.Ole2Encrypted` |
| TF-C08 | **XML hardening.** Every `XmlReader` is created over the counting stream with `DtdProcessing = Prohibit`, `XmlResolver = null`, `MaxCharactersFromEntities = 1024` (**0 means unlimited**), `MaxCharactersInDocument` = the part's cap (non-zero), `CheckCharacters = true`, `IgnoreProcessingInstructions`, `IgnoreComments`, `CloseInput = true`. A `<!DOCTYPE` in the part's prolog (sniffed in the first 4 KiB) is `FILE_UNSAFE`; any other `XmlException` is `FILE_INVALID`. No `XmlDocument`, `XDocument.Load/Parse`, `XPathDocument`, `XslCompiledTransform` or `DataSet.ReadXml` over input | `SafeXml` (Domain) | `XmlHardeningTests.BillionLaughs_Unsafe_NoExpansion`, `.ExternalEntity_Unsafe_NoResolverCall` (a throwing resolver is never reachable: settings asserted), `.ExternalDtd_Unsafe`, `.DoctypeInEveryPart` (theory over content types, workbook, rels, styles, shared strings, sheet), `.ProcessingInstructionIgnored`, `.InvalidChars_Invalid`; `TabularArchitectureTests.NoDomXmlApis` |
| TF-C09 | **Shared strings.** At most 200,000 `si` entries and 8,000,000 characters in total (refused `FILE_UNSAFE` beyond); one string longer than 32,767 characters is kept as a too-long marker (only its length is counted, not its text beyond the cap) and the cell that uses it is `CELL_TOO_LONG`; `rPh` runs are skipped; an index out of range is `FILE_INVALID`. **No collection is pre-sized from `count`/`uniqueCount` or any other attribute** | `SharedStringTable` (Domain) | `SharedStringTests.Over200000_Unsafe`, `.Over8MChars_Unsafe`, `.UniqueCountMaxInt_NoPreallocation` (allocation delta < 4 MiB), `.LongString_CellTooLong`, `.IndexOutOfRange_Invalid` |
| TF-C10 | **Styles and number formats.** `cellXfs` at most 65,000 entries, `numFmts` at most 1,000, a format code at most 255 characters; a cell style index out of range is `FILE_INVALID`. The date-format test is a hand-written linear scanner (quotes, brackets, escapes). **No `Regex` over untrusted text anywhere in TabularFiles** unless `RegexOptions.NonBacktracking` with a match timeout | `NumberFormatClassifier` (Domain) | `NumberFormatTests.BuiltInAndCustomDates`, `.ElapsedTimeNotDate`, `.QuotedAndEscapedLetters`, `.OverlongCode_Invalid`, `.CellXfsFlood_Unsafe`; `TabularArchitectureTests.NoBacktrackingRegex` |
| TF-C11 | **Cells, rows, columns (xlsx).** A cell at most 32,767 characters (`CELL_TOO_LONG`); a reference beyond column 16,384 or row 1,048,576 is `FILE_INVALID`; cells beyond column 200 are never materialised; a non-empty cell beyond the header's width is `ROW_COLUMN_COUNT` (as CSV); `row r` strictly increasing and cell references strictly increasing within a row, else `FILE_INVALID`; implicit gap rows are counted arithmetically, never allocated; at most 100,000 row elements (plus emitted implicit rows when `SkipEmptyRows = false`) scanned, then `TABLE_TOO_MANY_ROWS`; reading stops as soon as `MaxRows + 1` data rows are seen; `dimension`, `spans` and `cols` are never used to size anything | `XlsxSheetReader` (Domain) | `XlsxCapsTests.Cell32768_TooLong`, `.Column201`, `.CellBeyondXFD_Invalid`, `.DuplicateOrDescendingRefs_Invalid`, `.RowJumpTo1048576_NoAllocation`, `.Rows100001Empty_TooManyRows`, `.StopsAtMaxRowsPlusOne` (counting stream shows the sheet was not read to the end) |
| TF-C12 | **CSV.** Decoded as a stream (strict `UTF8Encoding(false, true)`, UTF-16 by BOM, UTF-16 without BOM = LE, windows-1252 by `CodePagesEncodingProvider.Instance.GetEncoding(1252)` with **no `Encoding.RegisterProvider` call**, so XML encoding declarations cannot reach code pages); a NUL in UTF-8 or windows-1252 text is `FILE_ENCODING_UNKNOWN`; field splitting stops at the 201st field (`TABLE_TOO_MANY_COLUMNS` in the header, `ROW_COLUMN_COUNT` in data) without allocating the rest; cell text beyond 32,767 characters is counted, not buffered; a record over 1 MiB of characters is a whole-file `FILE_INVALID` (an unterminated quote; never skippable); delimiter detection reads at most the first 64 KiB | `CsvTableReader` (Domain) | `CsvCapsTests.MillionDelimiters_StopsAt201` (allocation delta < 8 MiB), `.UnterminatedQuote_WholeFile_NotSkippable`, `.Record1MiBPlus_Invalid`, `.Utf16LeWithoutBom_NulRefused`, `.InvalidUtf8_EncodingUnknown`, `.Windows1252_NoGlobalProvider` (in the TabularFiles test process `Encoding.GetEncoding(1252)` still throws after a read; the Runner host may already hold a provider registered by MimeKit, which is harmless, but our code never registers one) |
| TF-C13 | **Output budget.** At most 500 rows, at most 100 `skipped` entries, and at most **256 KiB** of serialised UTF-8 JSON (`TABLE_TOO_LARGE`), measured incrementally while writing (a counting `IBufferWriter` that aborts at the cap), never by building the whole document first. Numbers are finite (a value that does not parse as a finite double is `CELL_TYPE_MISMATCH`), written invariant round-trip; `NaN`/`Infinity` never reach `Utf8JsonWriter`. `_xHHHH_` decoding that yields a lone surrogate becomes U+FFFD. No artifact is written | `TableJsonShaper` (Application) | `TableJsonShaperTests.Cap256KiB_ExactBoundary`, `.EscapingCountedNotCharacters` (control characters as `\u0000`), `.Aborts_WithoutMaterialising` (500 rows x 200 columns x 32,767 characters: allocation delta < 32 MiB), `.NaN_Infinity_1e400`, `.LoneSurrogate`; [DTF] `ReadTableDtfTests.ReadThenForEach_ThenStepReferencesRowCount` |
| TF-C14 | **Time and concurrency.** The executor creates its own 30 s `CancellationTokenSource` (the activity passes `CancellationToken.None`) and links it into the parse; checked at least every 1,000 cells and in every counting-stream `Read`; expiry = `TABLE_READ_TIMEOUT` (ToolFailure, not retried). A process-wide gate allows at most 2 concurrent reads in the Runner (configuration may lower to 1, never raise); the wait (at most 60 s) is outside the parse deadline; a wait that expires is `FILE_UNAVAILABLE` (Transient) | `ReadTableNodeExecutor`, `TableReadGate` | `TableReadTimeoutTests.InjectedToken_Timeout`, `.SlowNonCellContent_Timeout` (huge `extLst`), `TableReadGateTests.ThirdReadWaits`, `.GateTimeout_Unavailable`, `.ConfigCannotRaise` |
| TF-C15 | **Memory bound.** The plaintext array is held once (no copy; `MemoryStream(bytes, writable:false)`), the sheet and shared strings are parsed straight from the entry stream, and no part is copied into a buffer except `[Content_Types].xml`, rels and `workbook.xml` (each at most 1 MiB by TF-C05) | Domain readers | `AllocationBoundTests.HostileCorpus` (theory over every hostile fixture: allocated bytes per read < 512 MiB and the read ends within the deadline), `.RealisticWorkbook_Under64MiB` |
| TF-C16 | **Values stay data.** No formula is evaluated (`<f>` is ignored, only `<v>` is used); cells starting `=`, `+`, `-`, `@`, tab or CR pass through unchanged as text; the output carries `untrusted:true`; the Console renders rows as plain text. Any later writer of CSV or spreadsheet output MUST neutralise leading `= + - @ \t \r` (prefix `'`) and quote every field: recorded as TF-R4 and in the help page | `XlsxSheetReader`, `CsvTableReader`, Console | `ValueFidelityTests.FormulaCells_CachedValueOnly`, `.LeadingFormulaCharacters_Unchanged`, `.UntrustedFlagAlwaysPresent`; vitest run-page test renders `=HYPERLINK(...)` as text (T4) |
| TF-C17 | **Error texts.** Every failure is a stable code plus fixed text (D4). File-derived text inside a message (sheet names, column names, the 40-character excerpt) passes a sanitiser that removes C0/C1 controls, bidi overrides and isolates and zero-width characters, then cuts per D4. Never a library exception message, path, file name, artifact key or stack | `TableReadCodes`, `TableTextSanitizer` | `TableReadCodesTests.EveryCodeHasFixedText`, `.BidiAndControlInSheetName_Stripped`, `.NoExceptionTextEverEscapes` (fault-injected exceptions with a marker message; marker absent from every outcome) |
| TF-C18 | **Logs and telemetry.** NLog only; at every level: artifact id, run, node, format, sizes, counts, codes and durations; never a cell value, header, sheet name, file name or error text with file-derived parts; no span attribute or metric label carries them | executor, dev command | `ReadTableLogTests.MemoryTarget_AllLevels_NoMarker` (marker in a cell, header, sheet name and file name); `ArchitectureTests.NoConsoleWriteLine` |
| TF-C19 | **Audit.** `runner.file.table-read`, category `artifacts`, through `IAuditWriter` with the Runner's service client (`AuditCallerContextBuilder.ForService`). Granted is **required** and written before the result is returned (failure = `FILE_UNAVAILABLE`, no rows); Denied (`FILE_NOT_FOUND`, `FILE_UNSAFE`, `FILE_MACROS`, `FILE_ENCRYPTED`) and Error (every other code) are best effort. ReasonCode = the D4 code. Typed: tenant, the **run's** project, run, node, duration. On `FILE_NOT_FOUND` the only attribute is the requested `artifactId` (no source kind, message id, format or size, so the record cannot tell a foreign artifact from a missing one); otherwise `artifactId`, `sourceKind`, `intakeMessageId` (email only), `format`, `sizeBytes`, `rowCount`, `columnCount`, `skippedCount`, `truncated`. Never a file name, sheet name, header or value | `TableReadAudit` (+ event type provider) | `TableReadAuditTests.Granted_WrittenBeforeResult`, `.GrantedWriteFails_NoRows_Unavailable`, `.DeniedWriteFails_RefusalUnchanged`, `.NotFound_SameShapeForForeignAndMissing`, `.OutcomeMapping_EveryCode`; [DB] `ReadTableScopingTests.AuditRowsWritten` (scans every column for the markers) |
| TF-C20 | **Activity only, deterministic orchestration.** All I/O and parsing in `ReadTableNodeExecutor`; the orchestrator only resolves `ArtifactId`; no orchestration change and no version bump; not added to `SubWorkflowAllowedNodeTypes`; only `FILE_UNAVAILABLE` is Transient | executor, `NodeBindings` | `NodeTypeDescriptorTests` (fixture), `ReadTableNodeExecutorTests.OnlyUnavailableIsTransient`, `SubWorkflowAllowListTests` unchanged; full AgentRunner suite (replay tests) |
| TF-C21 | **Read-only.** The executor and the TabularFiles component have no dependency on `IArtifactWriter`, `IResultArtifactSink` or any file system API; nothing is written to disk | csproj, DI | `TabularArchitectureTests.NoFileSystemOrWriter` (reflection over the TabularFiles assemblies and the executor's constructor) |
| TF-C22 | **Dev command.** `--dev-read-table` works only when `IHostEnvironment.EnvironmentName == "Development"` exactly; logs counts and codes only, never the local path or file name | `DevTableReadCommand` | `DevTableReadCommandTests.OutsideDevelopment_Refused`, `.LogsNoPathOrName` |
| TF-C23 | **Preview route (only if the owner approves D9).** User principals only; `workflows.author` in a project the caller reaches (`IProjectAccessPolicy`, same 404); request size enforced before buffering (17 MiB on this endpoint only); multipart read with `MultipartReader` into bounded memory, exactly two sections (options JSON at most 16 KiB, file at most 16 MiB), **no `IFormFile`, no form binding, no temp file**; the `filename` of the part is never read or logged; a Platform API gate of 1 concurrent preview (429 `PREVIEW_BUSY` after 5 s), 15 s parse deadline; rate limits 20 per user and 60 per tenant per minute (429 `PREVIEW_RATE_LIMITED`); response: 20 rows, each value cut at 1,000 characters, `application/json`, `nosniff`; audited `table.preview.read` (best effort; Granted/Denied with size, format, counts); C49 stays green (no artifact writer) | WebApiGateway controller + Application service | `TablePreviewHttpTests.ServicePrincipal_Refused`, `.NonMember_404`, `.NoAuthorPermission_403`, `.OverSize_413_BeforeBuffering`, `.NoTempFiles` (temp folder unchanged), `.FileNameNeverLogged`, `.RateLimit`, `.Busy_429`, `.NothingStored` (no artifact or row written); `ArtifactRoutesHttpTests` C49 test green |
| TF-C24 | **Exception mapping.** One guarded parse call: `InvalidDataException`, `IOException`, `XmlException`, `DecoderFallbackException`, `FormatException`, `OverflowException`, `NotSupportedException`, `ArgumentException`, `InvalidOperationException` and any other non-fatal exception = `FILE_INVALID` (type name logged only); `OperationCanceledException` from the deadline = `TABLE_READ_TIMEOUT`; the activity never throws because of file content | `TabularFileReader` (Application) | `TabularFileReaderTests.FaultInjection_EveryExceptionMapped` |
| TF-C25 | **No third-party code, dependency rule.** TabularFiles Domain and Application: no `PackageReference`, no `ProjectReference` beyond Application -> Domain; only BCL | csproj | `TabularArchitectureTests.NoPackages`, `.DependencyRule` |
| TF-C26 | **Test fixtures generated in code.** Every hostile fixture is built by `TestXlsxBuilder`/hostile builders (raw zip bytes written by hand where `ZipArchive` cannot produce them: lying sizes, duplicate names, bit 6, Deflate64 method id); no binary hostile fixture is committed | tests | review at acceptance |

## 7. Audit actions

| Action | Host | Category | Outcome / required | Attributes (allow-listed) |
|---|---|---|---|---|
| `runner.file.table-read` | Runner | artifacts | Granted **required** before the result; Denied / Error best effort (TF-C19) | `artifactId`, `sourceKind` (`Run`/`EmailAttachment`), `intakeMessageId`, `format`, `sizeBytes`, `rowCount`, `columnCount`, `skippedCount`, `truncated` |
| `table.preview.read` (only with D9) | Platform API | artifacts | Granted / Denied, best effort | `projectId`, `format`, `sizeBytes`, `rowCount`, `columnCount`, `skippedCount` |

## 8. Failure modes

| Failure | Behaviour | Control |
|---|---|---|
| Artifact store unreachable | `FILE_UNAVAILABLE` (Transient), Error audited best effort | TF-C01 |
| Scoping SQL fails | `FILE_UNAVAILABLE`, nothing read | TF-C01 |
| Audit store down | Granted cannot be written: `FILE_UNAVAILABLE`, no rows | TF-C19 |
| Hostile file | refused with a fixed code, Denied or Error audited, no rows | TF-C03..C12 |
| Runner busy with two reads | third waits up to 60 s, then `FILE_UNAVAILABLE` | TF-C14 |
| Read longer than 30 s | `TABLE_READ_TIMEOUT`, not retried | TF-C14 |
| Output over 256 KiB | `TABLE_TOO_LARGE` with the hint (Columns, Max rows) | TF-C13 |

## 9. Residual risks

- **TF-R1. In-process parsing.** A defect in the runtime's zlib or `XmlReader`, or an allocation path the allocation tests miss, could crash the Runner
  process; DTF would re-deliver the activity. Bounded by TF-C04..C15; no OS-level memory limit applies to this parse (unlike PDF). Revisit (worker
  process) if a crash is ever observed or TF-C15 cannot be met.
- **TF-R2. Single large XML token.** `XmlReader` buffers a whole start tag or attribute value; within a 48 MiB sheet part that can be tens of millions of
  characters (about 100 MiB transient). The ratio cap forces such a token to be mostly incompressible, so it must fit in the 16 MiB file. Accepted with
  the gate of 2.
- **TF-R3. Prompt injection through cell values.** Rows feed agent task input and a portal agent's entries; `untrusted:true` is a label, not an
  enforcement (email-intake.md Q4). Mitigated by approved connections, tool least privilege and human approvals, not by this chunk.
- **TF-R4. CSV / formula injection on later export.** This chunk writes no file. Any later writer (Send email attachments, exports) MUST neutralise
  leading `= + - @ \t \r` and quote fields (TF-C16); its own threat note must cite this.
- **TF-R5. Parser differential.** The reader follows the central directory; Excel may follow local headers. A crafted file can show a human
  different content than the workflow reads. TF-C04 removes duplicate and colliding names (the common trick); local-versus-central name mismatch is not
  checked. Integrity, not confidentiality; approvals are the backstop.
- **TF-R6. OLE2 classification by byte search.** A legacy `.xls` that contains the text `EncryptedPackage` is reported as encrypted; both answers are
  refusals.
- **TF-R7. Cell values and names in run data.** Rows, header texts and file-derived parts of error messages live in DTF history, the run page and (via
  the queue consumer) queue item errors, visible to whoever may view the run. Same visibility as the file itself; never in logs or audit.
- **TF-R8. History cost.** Even at 256 KiB, the payload is replayed on every episode of the run; a 500-item loop with a long body multiplies it.
  Bounded; DTF history compaction is not available here.
- **TF-R9. Preview surface (built, T3b 5d2e0c2d).** Parsing untrusted bytes in the Platform API host; bounded by TF-C23 (gate 1, 15 s, rate limits).
  **TF-C23 status at acceptance review (2026-11-27): every SE-T20 condition is met and tested; Needs Revision on three small items outside SE-T20**
  (a truncated multipart body is a 500 `UNHANDLED_EXCEPTION`, not a 400; the 408 upload deadline has no test; the 403 test does not assert the
  `access.authorization.denied` row). Probed by the reviewer: chunked 40 MiB body without Content-Length = 413 and the gate free afterwards; header
  count, header length, preamble and epilogue floods = 400; the multipart reader honours the upload-deadline token while the body stalls (unit
  level; not verified under Kestrel); the gate is released after an exception and after a client abort; removing the form value-provider factories
  makes the form pipeline consume the body (mutation: `NoTempFiles`, `Csv_Preview_Contract_Headers_AndAudit` and the filter unit test fail), so that
  deviation is load-bearing and covered.
- **TF-R14. Preview deviations accepted at acceptance review (2026-11-27).** (a) The gate is taken before the body is read, so at most one 16 MiB
  upload is buffered per process; the price is that the gate is held for the upload (at most 30 s) plus the parse (at most 15 s), so one author
  inside the per-user limit can keep the preview busy for every tenant of the process (about 2 previews a minute suffice). Availability of the
  preview only, never of the host; every attempt is audited. Follow-up if observed: a per-user gate-hold budget or a shorter upload deadline.
  (b) The gate and the limits are per process: N Platform API instances allow N concurrent previews and N times 20/60 per minute (one instance
  today). (c) A missing `workflows.author` is audited only as `access.authorization.denied` (the policy refuses before the action, as on every
  route). (d) Granted is required (stricter than the best effort the control asked for). (e) Options above 16 KiB are 400, not 413. (f) A request
  the client aborts with an `OperationCanceledException` writes no `table.preview.read` row (platform pipeline behaviour). (g) A missing project
  answers before the membership query, a non-member after it: a timing difference shared with every project route, same status, body and reason.
  (h) Every refused attempt (429, 404, 400) appends a hash-chained Denied row inline; a caller at the refusal rate costs one audit append per
  request (shared with every audited route).
- **TF-R10. `XlsxInspector` (email intake, observed, not this chunk).** It constructs `ZipArchive` and reads `Entries` before its 1,000-entry check,
  so a 15 MiB attachment with a central-directory flood is fully materialised during intake (roughly 100 MiB transient). Recommend a follow-up that
  reuses TF-C04's pre-scan in `XlsxInspector`.
- **TF-R11. Own zip reader: CRC, local header and overlap (accepted at acceptance review, 2026-11-27).** T1 does not use `ZipArchive`: entries are
  opened from the central entry (method, compressed length, local header offset) and the local header's own name and extra lengths. CRC-32 is never
  verified, the local header's name and sizes are never compared with the central entry, and two central entries may point at the same or overlapping
  local data. Probed: a 65,535-byte local extra length, an offset into the central directory, an offset near the end, a compressed length at or past
  the end of the file, a stored method over deflate data and all offsets set to 0 are each a fixed FILE_INVALID or FILE_UNSAFE; overlap reads another
  part's bytes as the sheet (a coded refusal or a wrong table, never a crash); bad CRCs read normally; 8,000 random-mutation reads (xlsx and CSV)
  produced no unmapped exception. Overlap amplification is bounded by the 64 MiB actual-byte running total and the per-part caps. CRC is not an
  authentication code (the sender chooses every byte), so this is integrity only and extends TF-R5 (a file Excel would call damaged may still be read).
- **TF-R12. Unknown-run signal shared with pool exhaustion.** `RunArtifactScope` treats every `InvalidOperationException` as "unknown run" (moved
  unchanged from `ReadDocumentRuntime`). SqlClient reports connection-pool exhaustion as `InvalidOperationException`, so under pool exhaustion the step
  answers FILE_NOT_FOUND (Validation, not retried) instead of FILE_UNAVAILABLE (Transient). Fails closed (nothing is read); availability and
  classification only. Follow-up: a dedicated run-not-found exception from `IRunAttributionReader`, used by both callers.
- **TF-R13. Builder deviations accepted at acceptance review.** The declared-ratio pre-scan check applies only above 1 MiB declared (actual bytes are
  still counted at 100x past 1 MiB, with the part caps and the 64 MiB total); the 30 s deadline also covers `ReadPlaintextAsync` (a slow store is
  FILE_UNAVAILABLE, a tighter bound than specified); artifact integrity and key-missing failures are FILE_UNAVAILABLE as ToolFailure (the code is
  logged, the audit record carries FILE_UNAVAILABLE, not the integrity reason); the T3 dev-command tests use a recording audit fake, and the real
  audit path is proven by the [DB] `ReadTableScopingTests.AuditRowsWritten`.

## 10. Sign-off conditions

Acceptance review checks every TF control against its named test (names may differ only with a note in the chunk report), the D10 amendments, the full
AgentRunner suite green, `ReadDocumentRuntimeTests` green after the scoping refactor, and that TF-C23 exists in full if and only if the preview route
was built.
