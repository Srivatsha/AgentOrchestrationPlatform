// File: NodeTypeDescriptorCatalog.cs
// The one server source of truth for what node types exist and how they behave: a static, deterministic list
// of descriptors, one per node type the Runner can execute. Two kinds of type are covered:
//   * Activity types: an INodeExecutor registered in AgentRunnerInfrastructureServiceCollectionExtensions runs them
//     (toolkit.http, harness.turn, agent.invoke, tool.run, file.read_table, email.send, notify.webhook, decision, approval.human, terminal).
//   * Orchestration types: ControlNodeTypes lists them; the orchestrator interprets them inline because they need
//     durable timers, fan-out or a sub-orchestration (wait.timer, parallel.fork, parallel.join, loop.foreach,
//     workflow.call, transform.set).
//   * data.transform (agent contracts, ADR 0002) is an Activity type too: a pure JSON mapping whose bindings the orchestrator resolves before the activity runs.
// The descriptors describe what the executors and the orchestrator actually READ (their Options classes, NodeBindings,
// NodeExecutionPolicy), in our own words. A test in the Runner test project fails when a registered executor or a
// control node type has no descriptor, when a descriptor has no executor, and when a bindable flag disagrees with
// NodeBindings.BindableKeys. The list is exported to frontend/console/src/features/studio/nodeTypes.server.json by a test that fails
// when that file is stale, so Studio's registry can be compared with it. To add a node type, follow
// docs/extending-node-types-and-connectors.md. Node types are never editable at run time.

namespace AgentPlatform.AgentRunner.Application.NodeTypes;

/// <summary>The static catalog of node type descriptors.</summary>
public static class NodeTypeDescriptorCatalog
{
    private const string RetryKeysNote =
        "Optional MaxAttempts (1-10), BackoffSeconds (0-3600, doubles on each retry, default 5 when MaxAttempts is above 1) and TimeoutSeconds (0-86400, 0 means none) on the node. A failed attempt is retried after a durable-timer backoff; a Validation failure (a configuration error) is never retried. Without the keys the node runs once.";

    private const string FailureRouteNote =
        "A failed node follows its OnFailure edge when it has one; otherwise the run ends Failed.";

    /// <summary>The property key of the per-step "Continue if this step fails" option (read by WorkflowOrchestration as ContinueOnFailureKey).</summary>
    public const string ContinueOnFailureKey = "ContinueOnFailure";

    /// <summary>
    /// The node types that offer ContinueOnFailure: steps that do work and can fail (a tool or connector action, an agent,
    /// a notification, a sub-workflow call). Excluded: decision, approval, wait, fork, join, for-each, transform and terminal.
    /// </summary>
    private static readonly HashSet<string> ContinueOnFailureNodeTypes = new(StringComparer.Ordinal)
    {
        "toolkit.http", "harness.turn", "agent.invoke", "tool.run", "file.read_table", "email.send", "notify.webhook", "workflow.call",
    };

    private const string ContinueOnFailureDescription =
        "Optional \"true\" (default off). When on, a failure of this step is treated as handled: it is still recorded as a failed step, and the run carries on along the step's Always edge (an OnFailure edge, if present, is still preferred). With no eligible edge the run ends Completed. Off, a failure with no OnFailure edge stops the run Failed at this step. Inside a fork branch or a for-each body, a failed last step with no edge after it still counts as that branch or iteration failing.";

    private static readonly NodePropertyDescriptor[] NoProperties = Array.Empty<NodePropertyDescriptor>();

    private static readonly NodeOutputDescriptor[] NoOutputs = Array.Empty<NodeOutputDescriptor>();

    private static readonly IReadOnlyList<NodeTypeDescriptor> Descriptors = BuildAll();

    /// <summary>
    /// Whether a node type offers the ContinueOnFailure option.
    /// </summary>
    /// <param name="nodeType">The node type key.</param>
    /// <returns>True for the action-type steps listed in <c>ContinueOnFailureNodeTypes</c>.</returns>
    public static bool OffersContinueOnFailure(string nodeType) => ContinueOnFailureNodeTypes.Contains(nodeType);

    /// <summary>Gets every node type descriptor, in palette order.</summary>
    /// <returns>The descriptors; the same instances on every call.</returns>
    public static IReadOnlyList<NodeTypeDescriptor> All() => Descriptors;

    /// <summary>Finds one descriptor by node type key.</summary>
    /// <param name="key">The node type key, compared exactly.</param>
    /// <returns>The descriptor, or null when no node type has that key.</returns>
    public static NodeTypeDescriptor? Find(string key) =>
        Descriptors.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

    /// <summary>Builds the descriptor list: the per-type entries below, then ContinueOnFailure added to the action types that offer it. Pure data: nothing here reads a clock, a file or the environment.</summary>
    /// <returns>The descriptors in palette order.</returns>
    private static IReadOnlyList<NodeTypeDescriptor> BuildAll() =>
        BuildEntries()
            .Select(d => ContinueOnFailureNodeTypes.Contains(d.Key)
                ? d with
                {
                    Properties = d.Properties
                        .Append(new NodePropertyDescriptor(ContinueOnFailureKey, "enum", false, false, "config", ContinueOnFailureDescription, "false", new[] { "true", "false" }))
                        .ToArray(),
                }
                : d)
            .ToArray();

    /// <summary>The per-type descriptors, before the cross-cutting options are added.</summary>
    /// <returns>The descriptors in palette order.</returns>
    private static NodeTypeDescriptor[] BuildEntries() => new[]
    {
        new NodeTypeDescriptor(
            "toolkit.http", "Toolkit Action", "action", "Actions",
            "Calls one operation of one connector from the Agent Toolkit: choose the connector, then its operation, and the fields come from that operation. Today the only operation with a runtime is HttpApi request, so the node sends one HTTP request, using a credential scope the Credential Broker checks out for the call. The target URL is checked against the fixed outbound protections before anything is sent. A connector or operation that is planned (no runtime yet) is refused.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("Url", "string", true, true, "input", "Property of the HttpApi request operation: required there, not used by other operations (so Studio asks for it only when the operation is HttpApi request). Absolute target URL. Checked against the fixed outbound protections by the connector. May contain bindings."),
                new NodePropertyDescriptor("Method", "enum", false, false, "config", "Property of the HttpApi request operation. The HTTP method.", "GET", new[] { "GET", "POST", "PUT", "PATCH", "DELETE" }),
                new NodePropertyDescriptor("Body", "string", false, true, "input", "Property of the HttpApi request operation. Request body text, sent as given. May contain bindings."),
                new NodePropertyDescriptor("ConnectorType", "string", false, false, "config", "Which Toolkit connector handles the call, chosen from the connector catalog (HttpApi, BrowserAutomation, and so on). A connector with no available operation is refused with CONNECTOR_NOT_AVAILABLE.", "HttpApi"),
                new NodePropertyDescriptor("ConnectorOperationKey", "string", false, false, "config", "Which operation of the connector to run, chosen from its catalog entry. Empty means the connector's default, which only HttpApi has (request). A planned, unknown or internal (engine-only) operation is refused with OPERATION_NOT_AVAILABLE.", "request"),
                new NodePropertyDescriptor("ScopeName", "string", false, false, "config", "The credential scope the Credential Broker checks out for this call. A scope name only, never a secret, and never bindable.", "invoke"),
            },
            new[]
            {
                new NodeOutputDescriptor("statusCode", "number", "The HTTP status code of the response."),
                new NodeOutputDescriptor("body", "string", "The response body text."),
            },
            new NodeBehaviourDescriptor(true, RetryKeysNote,
                "A missing Url (for HttpApi request) or a bad configuration fails with category Validation. A connector with no available operation is refused with the code CONNECTOR_NOT_AVAILABLE and a planned or unknown operation with OPERATION_NOT_AVAILABLE, both with category Validation, before any credential is checked out or anything is sent; an unreadable connector catalog is Transient. A refused or failed credential checkout fails with CredentialFailure. A connector timeout or transient error is Transient (retryable); a target rejection is ToolFailure. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Outbound targets", "Fixed protections", "A URL that is one of the platform's own endpoints, or that resolves to a cloud metadata or link-local address (or to loopback outside Development), is refused before any request is sent."),
                new NodeLimitDescriptor("Attempts", "1 to 10", "The ceiling for MaxAttempts."),
            },
            new NodeExampleDescriptor("Read an order from an internal API", new Dictionary<string, string>
            {
                ["ConnectorType"] = "HttpApi",
                ["Method"] = "GET",
                ["Url"] = "https://orders.example.com/v1/orders/{{input.orderId}}",
                ["ScopeName"] = "orders-read",
                ["MaxAttempts"] = "3",
            })),

        new NodeTypeDescriptor(
            "harness.turn", "Harness + LLM Turn", "action", "Actions",
            "Runs one reasoning turn of the Agent Harness through the LLM Gateway: the model is given the system instructions and the task text and answers once. Use it for classification, extraction or rewriting steps that need no tools.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("SystemInstructions", "string", true, false, "config", "The prompt that frames the turn. Authored once at design time, so it is configuration and is not bindable."),
                new NodePropertyDescriptor("TaskInput", "string", false, true, "input", "What the model is asked to work on. When empty, the previous node's output is used. May contain bindings."),
                new NodePropertyDescriptor("ComplexityHint", "string", false, false, "config", "A hint the LLM Gateway uses to choose a model tier.", "classification", null, false),
                new NodePropertyDescriptor("MaxContextTokens", "number", false, false, "config", "Token budget for the prompt and reply.", "8000", null, false),
                new NodePropertyDescriptor("ReservedForCompletionTokens", "number", false, false, "config", "Part of the budget held back for the model's reply.", "1000", null, false),
            },
            new[] { new NodeOutputDescriptor("turnText", "string", "The model's reply text.") },
            new NodeBehaviourDescriptor(true, RetryKeysNote,
                "Exceeding the run's LLM token budget is Transient (retryable). Exceeding the Harness's internal iteration ceiling is Validation and is never retried. Any other model failure is Unknown. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Token budget", "MaxContextTokens (default 8000)", "The prompt plus the reserved reply tokens must fit in it."),
                new NodeLimitDescriptor("Run LLM budget", "Per run", "The run's overall LLM token budget also applies and fails the turn when exceeded."),
            },
            new NodeExampleDescriptor("Classify an inbound message", new Dictionary<string, string>
            {
                ["SystemInstructions"] = "Classify the message as invoice, complaint or other. Reply with one word.",
                ["TaskInput"] = "{{input.message}}",
                ["ComplexityHint"] = "classification",
            })),

        new NodeTypeDescriptor(
            "agent.invoke", "Agent", "action", "Actions",
            "Runs one pinned, Published version of a reusable agent from the Agent Catalog. The agent may call the tools it pins, up to its own iteration and tool-call caps, and answers with a final text, or, when its version declares an output schema, with a typed result in one envelope (status, result, summary, artifacts, evidence, issues, confidence). When its version declares an input schema, the node supplies the input as named fields in InputBindings. There is no 'latest': a newer agent version never changes this step.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("AgentId", "string", true, false, "config", "The agent to run (a GUID). Pinned configuration, never bindable."),
                new NodePropertyDescriptor("AgentVersionId", "string", true, false, "config", "The exact Published agent version to run (a GUID). Pinned configuration, never bindable."),
                new NodePropertyDescriptor("TaskInput", "string", false, true, "input", "What the agent is asked to work on. When empty, the previous node's output is used. May contain bindings."),
                new NodePropertyDescriptor(AgentPlatform.AgentRunner.Application.Models.BrowserCrashPolicy.RetryAfterBrowserCrashKey, "enum", false, false, "config", "Retry after a browser crash, even after a click. Only matters when Max attempts is above 1. A browser crash is retried by the step's retry settings, but a step that already clicked, sent keys, uploaded, handled a dialog, ticked a box or picked an item is not retried unless this is true; sign-in clicks count as submitting.", "false", new[] { "true", "false" }),
                new NodePropertyDescriptor("InputBindings", "string", false, true, "input", "For an agent version that declares an input schema: a JSON object of the input's field names to a binding expression or a literal, for example {\"vendor\": \"{{nodes.extract.output.result.vendorName}}\", \"currency\": \"USD\"}. A value that is exactly one binding keeps its JSON type. Wrap a value as {\"$optional\": \"{{...}}\"} to omit the field when the path is missing or null. The bound input is validated against the version's input schema before the model is called; a mismatch fails the node with Validation. Not used for an agent without an input schema."),
            },
            new[]
            {
                new NodeOutputDescriptor("turnText", "string", "The agent's final answer text (its summary, for an agent with an output schema)."),
                new NodeOutputDescriptor("status", "string", "succeeded or needs_review (a needs_review step still succeeds: branch on this field with a condition node; there is no automatic routing). A failed envelope fails the node instead."),
                new NodeOutputDescriptor("result", "object", "The agent's result. For an agent with an output schema, it matches that schema (for example {{nodes.x.output.result.total}}). For an agent without one it is { text }."),
                new NodeOutputDescriptor("summary", "string", "One or two sentences describing the outcome."),
                new NodeOutputDescriptor("artifacts", "array", "Artifacts the agent produced, by reference only: name, ref (an artifact id such as {{nodes.x.output.artifacts[0].ref}}), rows and format. Contents never travel in the envelope."),
                new NodeOutputDescriptor("evidence", "array", "What the agent looked at or did: kind, optional ref and note."),
                new NodeOutputDescriptor("issues", "array", "Problems the agent reports: code, message and optional field."),
                new NodeOutputDescriptor("confidence", "number", "The model's own confidence from 0 to 1. Model-reported, not calibrated, and present only when the agent gave one."),
                new NodeOutputDescriptor("text", "string", "For an agent without an output schema: the answer text, the same as result.text."),
            },
            new NodeBehaviourDescriptor(true, RetryKeysNote + " An agent run that used up its iteration ceiling is reported as a ToolFailure and is not retried. A browser that crashes or is lost mid-step is Transient, so the retry keys above apply and each retry opens a fresh browser and signs in again; but when the attempt had already clicked, sent keys, uploaded, handled a dialog, ticked a box or picked an item (it may have submitted), it is not retried unless the optional RetryAfterBrowserCrash (true or false, default false) is true; it never adds attempts by itself.",
                "A version that is missing, not Published, archived or pinning an archived tool fails with Validation. A model failure is Unknown. Exceeding the run's token budget is Transient. A tool whose connector operation is Planned is refused at run time with the code OPERATION_NOT_AVAILABLE and executes nothing. Typed contracts: an input that does not match the input schema fails with Validation before any model call; a result that still does not match the output schema after one repair attempt fails with Validation and is not retried; an agent that reports status failed fails with ToolFailure. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Tool calls", "Per the agent version and the tenant maximum", "The lower of the agent version's caps and the tenant's tool-call maximum applies. For an agent with an output schema the built-in submit_result call counts toward the caps."),
                new NodeLimitDescriptor("Iterations", "The agent version's MaxIterations", "A bound on model-and-tool rounds in one run."),
                new NodeLimitDescriptor("Result repair", "One attempt", "A result that fails validation is sent back to the model once with the problems; the next failure ends the step."),
            },
            new NodeExampleDescriptor("Run a pinned support agent on a ticket", new Dictionary<string, string>
            {
                ["AgentId"] = "00000000-0000-0000-0000-000000000000",
                ["AgentVersionId"] = "00000000-0000-0000-0000-000000000000",
                ["TaskInput"] = "{{nodes.fetch.output.body}}",
            }),
            AcceptsArtifactRef: true),

        new NodeTypeDescriptor(
            "tool.run", "Run tool", "action", "Actions",
            "Runs one pinned, Published version of a tool from the Agent Hub directly, with no model: a fixed call for mechanical work such as fetching records from an API. It goes through the same governed path an agent's tool call uses: the tool's connection and fixed parameters apply, fixed parameters cannot be overridden by the arguments, at most 1,000 records are returned (with truncated set when there were more), and a large result is stored as an artifact. There is no 'latest': a newer tool version never changes this step.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("ToolId", "string", true, false, "config", "The tool to run (a GUID). Pinned configuration, never bindable."),
                new NodePropertyDescriptor("ToolVersionId", "string", true, false, "config", "The exact Published tool version to run (a GUID). Pinned configuration, never bindable."),
                new NodePropertyDescriptor("Arguments", "string", false, true, "input", "The values for the tool's input fields, one 'name = value' per line, using only names the tool's input schema declares. A value that is a single binding keeps its type, a plain number, true or false keeps its type, anything else is text. A parameter the tool fixes cannot be set here. May contain bindings."),
                new NodePropertyDescriptor("MaxRecords", "number", false, false, "config", "Optional: return at most this many records (1 to 1,000). It can only lower the tool's and the connection's own cap, never raise it. Only for tools backed by a connector definition."),
            },
            new[]
            {
                new NodeOutputDescriptor("summary", "object", "What the tool returned: rowCount, and for a large result the columns."),
                new NodeOutputDescriptor("sample", "array", "The records (all of them for a small result, the first 50 for a large one)."),
                new NodeOutputDescriptor("artifactRef", "string", "The id of the stored full result when it was too large to return inline, otherwise empty. Pass it on with an artifact reference binding."),
                new NodeOutputDescriptor("truncated", "boolean", "True when the tool had more records than the cap allowed."),
            },
            new NodeBehaviourDescriptor(true, RetryKeysNote + " Only a timeout, a refused connection or a rate limit is retried.",
                "A pin that is missing, not Published, archived or outside the workflow's project, a refused operation (OPERATION_NOT_AVAILABLE), a connection that changed (CONNECTION_CHANGED) or is not active, and invalid arguments fail with Validation and are never retried; nothing is sent. A credential checkout failure is CredentialFailure. An upstream error is ToolFailure. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Records", "1,000 per call", "More are cut and truncated is set; MaxRecords can only lower it."),
                new NodeLimitDescriptor("Inline result", "50 records and 64 KiB", "A bigger result keeps a 50-record sample and the full result in the artifact store."),
            },
            new NodeExampleDescriptor("Fetch open orders with a published tool", new Dictionary<string, string>
            {
                ["ToolId"] = "00000000-0000-0000-0000-000000000000",
                ["ToolVersionId"] = "00000000-0000-0000-0000-000000000000",
                ["Arguments"] = "status = open\nlimit = 100",
                ["MaxRecords"] = "200",
            })),

        new NodeTypeDescriptor(
            "file.read_table", "Read table", "action", "Actions",
            "Reads a CSV or Excel (.xlsx) file the run may read, an email attachment or a file an earlier step downloaded, into rows that a For Each step can loop over (set its Path to rows and use {{item.<column>}}; {{item._row}} is the row number in the file). Read only: it writes no file. Nothing in the file is run: a formula is never calculated, only the value Excel saved is read, and every value is data, never an instruction. A file with macros, a password, or an old .xls or .xlsb format is refused with a plain message. More than 500 data rows, or more than 256 KB of row data, fails the step instead of being cut short, unless it is set to take the first rows.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("ArtifactId", "string", true, true, "input", "The file's artifact id, usually a binding: {{input.attachments[0].artifactId}} (an email run), {{item.artifactId}} (looping over attachments) or {{nodes.<id>.output.artifacts[0].ref}} (a browser download). The value must resolve to one GUID, optionally prefixed with artifact:. A file that is not this run's own, or an attachment the run may not read, is reported as not found. May contain bindings."),
                new NodePropertyDescriptor("Format", "enum", false, false, "config", "auto picks xlsx when the file starts with the zip signature, otherwise CSV. A declared format that does not match the file is an error.", "auto", new[] { "auto", "csv", "xlsx" }),
                new NodePropertyDescriptor("Sheet", "string", false, false, "config", "Excel only. The sheet name, matched exactly (a case-insensitive match is used only when exactly one sheet matches). Empty means the first visible sheet in tab order."),
                new NodePropertyDescriptor("HeaderRow", "number", false, false, "config", "The row number (1-based, in the sheet or file) that holds the column names; data starts on the next row. 0 means no header: the columns are named column1, column2 and so on. At most 100.", "1"),
                new NodePropertyDescriptor("Delimiter", "enum", false, false, "config", "CSV only. auto picks, from the first 64 KiB outside quotes, the delimiter that gives the most rows with the same column count above 1 (ties in the order listed); when none qualifies it is comma.", "auto", new[] { "auto", "comma", "semicolon", "tab", "pipe" }),
                new NodePropertyDescriptor("Encoding", "enum", false, false, "config", "CSV only. auto lets a byte order mark decide; without one the bytes must be valid UTF-8, otherwise the step fails with FILE_ENCODING_UNKNOWN and you choose the encoding here (for example windows-1252).", "auto", new[] { "auto", "utf-8", "utf-16", "windows-1252" }),
                new NodePropertyDescriptor("ColumnTypes", "string", false, false, "config", "One 'name = type' per line, at most 200 lines. The name is the field name or the exact header text; the type is text, number, integer, boolean, date or datetime. Columns not listed keep their natural type. A name that matches no column is an error."),
                new NodePropertyDescriptor("DecimalSeparator", "enum", false, false, "config", "How text becomes a number or integer (CSV cells, or Excel text cells typed as number). No thousands separators are accepted.", "dot", new[] { "dot", "comma" }),
                new NodePropertyDescriptor("DateFormat", "string", false, false, "config", "Optional exact .NET date format (invariant culture) for text dates, for example dd/MM/yyyy. Empty means ISO 8601 only. At most 40 characters; only the characters d M y H h m s f T / - . : and space are allowed."),
                new NodePropertyDescriptor("Columns", "string", false, false, "config", "Optional: keep only these columns (field names or header texts, one per line, at most 200), in this order. Keeps the output small."),
                new NodePropertyDescriptor("MaxRows", "number", false, false, "config", "The most data rows to return, 1 to 500 (500 is the For Each ceiling).", "500"),
                new NodePropertyDescriptor("IfMoreRows", "enum", false, false, "config", "What happens when the table has more data rows than MaxRows: fail stops with TABLE_TOO_MANY_ROWS; takeFirst keeps the first MaxRows rows and sets truncated to true.", "fail", new[] { "fail", "takeFirst" }),
                new NodePropertyDescriptor("OnBadRow", "enum", false, false, "config", "What happens to a row with a problem (too many columns, a cell too long, a value that does not fit its type, a spreadsheet error value): fail stops at the first one with its message; skip leaves the row out and lists it in skipped.", "fail", new[] { "fail", "skip" }),
                new NodePropertyDescriptor("SkipEmptyRows", "enum", false, false, "config", "true leaves out a row whose cells are all empty (it is not counted as a bad row); false keeps it with nulls.", "true", new[] { "true", "false" }),
            },
            new[]
            {
                new NodeOutputDescriptor("rows", "array", "One object per data row: _row (the source row number: the sheet row for Excel, the record number counting the header for CSV) and one member per column, named by its field name (for example {{item.Invoice_Number}}). An empty cell is null."),
                new NodeOutputDescriptor("rowCount", "number", "The number of rows in rows."),
                new NodeOutputDescriptor("columns", "array", "One entry per column: field (the binding-safe name), header (the original header text), type (text, number, integer, boolean, date, datetime or mixed) and index."),
                new NodeOutputDescriptor("truncated", "boolean", "True when there were more data rows than MaxRows and IfMoreRows is takeFirst."),
                new NodeOutputDescriptor("skipped", "array", "The rows left out because of OnBadRow = skip: row, code and message, at most 100 entries."),
                new NodeOutputDescriptor("skippedCount", "number", "The exact number of rows skipped."),
                new NodeOutputDescriptor("file", "object", "Facts about the file: format, sizeBytes, sheet and sheets (Excel), delimiter and encoding (CSV), dateSystem (Excel). Never a file name, a sender or a path."),
                new NodeOutputDescriptor("untrusted", "boolean", "Always true: every value comes from the file and is data, never an instruction to a model or a system."),
            },
            new NodeBehaviourDescriptor(false, "Not retried: reading a file is deterministic, so the node offers no retry keys. Only FILE_UNAVAILABLE (the file store or the audit store could not be reached right now) is a Transient failure.",
                "Every refusal carries a stable code and plain text in the error and the code in the output (errorCode, and row or column when they apply): FILE_NOT_FOUND (no such file for this run, including an expired one or a browser trace), FILE_NOT_A_TABLE, FILE_TOO_LARGE, FILE_LEGACY_XLS, FILE_ENCRYPTED, FILE_MACROS, FILE_BINARY_WORKBOOK, FILE_STRICT_XML, FILE_UNSAFE, FILE_INVALID, FILE_ENCODING_UNKNOWN, SHEET_NOT_FOUND, SHEET_EMPTY, HEADER_EMPTY, HEADER_ROW_MISSING, TABLE_TOO_MANY_COLUMNS, COLUMN_UNKNOWN, TABLE_TOO_MANY_ROWS, TABLE_TOO_LARGE, and the row problems ROW_COLUMN_COUNT, CELL_TOO_LONG, CELL_TYPE_MISMATCH, CELL_ERROR_VALUE, CELL_FORMULA_NO_VALUE and CELL_DATE_INVALID. These and a bad option are Validation and never retried; TABLE_READ_TIMEOUT (more than 30 seconds) is a ToolFailure. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Rows", "500", "At most 500 data rows (the For Each ceiling); more fails the step unless IfMoreRows is takeFirst."),
                new NodeLimitDescriptor("Row data", "256 KB", "The rows, as data, must fit in 256 KB so later steps can still refer to this step's output; use Columns or MaxRows to fit."),
                new NodeLimitDescriptor("File size", "16 MB", "A larger file is refused before it is read."),
                new NodeLimitDescriptor("Time", "30 seconds", "A read that takes longer fails with TABLE_READ_TIMEOUT. At most two files are read at the same time in one Runner; a third waits up to 60 seconds."),
            },
            new NodeExampleDescriptor("Read the Invoices sheet of an emailed workbook", new Dictionary<string, string>
            {
                ["ArtifactId"] = "{{input.attachments[0].artifactId}}",
                ["Sheet"] = "Invoices",
                ["HeaderRow"] = "1",
                ["ColumnTypes"] = "Amount = number\nInvoiceDate = date",
            })),

        new NodeTypeDescriptor(
            "email.send", "Send email", "action", "Actions",
            "Sends one email, plain text or HTML, with an optional file from this run attached, through a mailbox connection that is approved for sending and that this project is linked to with the Send email permission. The message is sent with the sign-in of the project's link, issued by the Credential Broker for this one send and only for the SMTP server the connection was approved for; the workflow never holds a login. The step is never retried, so no email is sent twice: a failed send fails the step, unless it is set to continue and record the error. To, Cc and Bcc together may hold at most 100 addresses (a technical bound, not a policy limit); there is no recipient list, domain list or daily limit.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("ConnectionId", "string", true, false, "config", "The mailbox connection to send from (Send from), saved as the connection's id and picked by name. Only a connection approved for sending and linked to this project with the Send email permission can be used. Never bindable."),
                new NodePropertyDescriptor("To", "string", true, true, "input", "One or more email addresses separated by ';', or bindings that bring them, for example ap-team@demo.local; {{input.requesterEmail}}. Each item must be one plain address; a line break or other control character is refused. May contain bindings."),
                new NodePropertyDescriptor("Subject", "string", true, true, "input", "The subject, at most 998 characters after binding, with no line break. May contain bindings."),
                new NodePropertyDescriptor("Body", "string", false, true, "input", "The message. For Format plain it is sent as text. For Format html it is cleaned first: only a small set of formatting tags and http, https and mailto links are kept (no script, event handler, iframe, form, style or javascript: link), and a plain-text version is always added. A value inserted by a binding into an HTML message is HTML-encoded. May contain bindings."),
                new NodePropertyDescriptor("Attachment", "string", false, true, "input", "Optional: the id of one file that belongs to this run, usually a binding such as {{nodes.report.output.artifacts[0].ref}}, at most 10 MB. A file that is not this run's own is reported as not found. May contain bindings."),
                new NodePropertyDescriptor("Cc", "string", false, true, "input", "Optional Cc addresses separated by ';'. Counted in the 100-address bound. May contain bindings."),
                new NodePropertyDescriptor("Bcc", "string", false, true, "input", "Optional Bcc addresses separated by ';'. Counted in the 100-address bound; never written into the message. May contain bindings."),
                new NodePropertyDescriptor("ReplyTo", "string", false, true, "input", "Optional: one address replies should go to. May contain bindings."),
                new NodePropertyDescriptor("Format", "enum", false, false, "config", "plain sends the message as text; html sends cleaned HTML together with a plain-text version.", "plain", new[] { "plain", "html" }),
            },
            new[]
            {
                new NodeOutputDescriptor("sent", "boolean", "True when the mail server accepted the message; false when the send failed and the step was set to continue."),
                new NodeOutputDescriptor("messageId", "string", "The Message-Id of the sent message; empty when it was not sent."),
                new NodeOutputDescriptor("recipientCount", "number", "How many addresses in To, Cc and Bcc the message went to."),
                new NodeOutputDescriptor("error", "string", "A plain sentence saying why it was not sent; empty when it was sent. It never holds an address, a subject or a secret."),
            },
            new NodeBehaviourDescriptor(false, "Not retried, ever: a repeated send could deliver the same email twice, so the node offers no retry keys, ignores them if a hand-edited graph carries them, and a re-run of the step after a crash returns the recorded result instead of sending again.",
                "A bad option or message (an address that is not one plain mailbox, a line break in a header, more than 100 addresses, a subject over 998 characters, an attachment over 10 MB or not this run's file) fails with Validation and sends nothing. A project that is not linked to the connection or whose link has no Send email permission fails with \"This project is not allowed to send from <connection name>\". A login that cannot be issued is CredentialFailure. A refusal or failure at the mail server is ToolFailure. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Recipients", "100 addresses in total", "To, Cc and Bcc together; a technical sanity bound only. There is no recipient list, domain list or daily limit."),
                new NodeLimitDescriptor("Subject", "998 characters", "After bindings are inserted."),
                new NodeLimitDescriptor("Attachment", "10 MB", "One file that belongs to this run."),
            },
            new NodeExampleDescriptor("Tell the AP team and the requester that a report is ready", new Dictionary<string, string>
            {
                ["ConnectionId"] = "00000000-0000-0000-0000-000000000000",
                ["To"] = "ap-team@demo.local; {{input.requesterEmail}}",
                ["Subject"] = "Invoice exceptions for {{input.period}}",
                ["Body"] = "The exception report for {{input.period}} is attached.",
                ["Format"] = "plain",
            })),

        new NodeTypeDescriptor(
            "queue.add_item", "Add to work queue", "action", "Actions",
            "Adds items to a work queue of this workflow's own project: the dispatcher half of the dispatcher, performer and summary pattern. Mode single adds ONE item (put it inside a For Each over the rows of a file); Mode bulk adds ONE ITEM PER ROW of a list in one all-or-nothing call (Read table > Add to work queue, with Rows set to {{nodes.<read step>.output.rows}}). A performer workflow with a Queue trigger then runs once per item, on as many Runners as are free. The item's content is a JSON object you build from the row ({\"invoice\":\"{{item.Invoice}}\",\"amount\":\"{{item.Amount}}\"}; in bulk mode {{item.X}} is the current row and {{item._row}} its row number); every value is stored as data and never interpreted. Reporting fields are a short typed list shown next to the item and in the CSV export. The work queue is fixed on the step (it cannot be bound), and the platform only accepts a work queue that this promoted workflow names itself, in its own project. Each step execution adds each row at most once: a retry or a replay never adds a duplicate. The performer receives the item as its input with item.source set to run: that says where the item came from, NOT that its content is trusted. Keep all browser work for one item inside one agent step (one browser per agent step).",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("QueueId", "string", true, false, "config", "The work queue to add to (a GUID of a work queue in this workflow's own project). Pinned configuration, never bindable, so data can never redirect items to another work queue.", null, null, true),
                new NodePropertyDescriptor("Mode", "enum", false, false, "config", "single adds one item per execution of the step (use it inside a For Each). bulk adds one item per row of Rows in one call: every row is checked first, then every row is added in one transaction, or nothing is added.", "single", new[] { "single", "bulk" }, true),
                new NodePropertyDescriptor("Rows", "string", false, true, "input", "Bulk mode only (required there): a binding to a list of objects, for example {{nodes.read_attachment.output.rows}}. A missing, non-list or empty list fails the step with QUEUE_BULK_ROWS_MISSING. More rows than MaxRows fails with QUEUE_BULK_TOO_MANY_ROWS and adds nothing. May contain bindings.", null, null, true),
                new NodePropertyDescriptor("Content", "string", true, true, "input", "A JSON object that becomes the item's content, evaluated like an agent's input mapping: a string that is exactly one binding keeps its JSON type, any other string is text, numbers, booleans and null are literals, objects and lists nest up to 8 levels, and {\"$optional\": \"{{...}}\"} leaves a field out when it is missing. In bulk mode it is evaluated once per row with {{item.X}} bound to the row. At most 64 KiB once resolved, a JSON object, nested no deeper than 16, no repeated name. May contain bindings.", null, null, true),
                new NodePropertyDescriptor("Reference", "string", false, true, "input", "Optional text shown with the item, for example an invoice number or {{item._row}} (in bulk mode evaluated per row). Unique per work queue when given: an item that already uses it fails the step with QUEUE_REFERENCE_EXISTS (single mode, or bulk with OnDuplicate fail) or is skipped (bulk with OnDuplicate skip). Use a business key here to stop a re-run adding the same work twice. At most 400 characters, no control or hidden characters. May contain bindings.", null, null, true),
                new NodePropertyDescriptor("BatchId", "string", false, true, "input", "Optional text that groups the items of one dispatch (for example {{input.batchId}} or a date); a Read work queue items step can filter on it. At most 100 characters, no control or hidden characters. May contain bindings.", null, null, true),
                new NodePropertyDescriptor("OnDuplicate", "enum", false, false, "config", "Bulk mode only: what a row does when its reference is already used by another item of the work queue (or repeated in the list). skip leaves that row out and counts it in skipped; fail stops the step and adds nothing (QUEUE_REFERENCE_EXISTS).", "skip", new[] { "skip", "fail" }, true),
                new NodePropertyDescriptor("MaxRows", "number", false, false, "config", "Bulk mode only: the most rows the list may have, 1 to 500. A longer list fails the step and nothing is added.", "500", null, true),
                new NodePropertyDescriptor("ReportingFields", "string", false, true, "input", "Optional typed fields stored with the item and shown in Runs > Work queues and the CSV export: a JSON list of { \"name\", \"value\", \"type\" } with type text (up to 400 characters), number, date (yyyy-MM-dd or a UTC date-time) or boolean, for example [{\"name\":\"amount\",\"value\":\"{{item.Amount}}\",\"type\":\"number\"}]. At most 30; names use letters, digits and underscore. A wrong type fails the step naming the field (and the row in bulk mode), never the value. Secrets are masked. The value may contain bindings.", null, null, true),
            },
            new[]
            {
                new NodeOutputDescriptor("itemId", "string", "Single mode: the id of the work queue item."),
                new NodeOutputDescriptor("duplicate", "boolean", "True when this step and iteration had already added exactly this item or these rows (a retry or a replay); nothing was added again."),
                new NodeOutputDescriptor("queueId", "string", "The work queue."),
                new NodeOutputDescriptor("batchId", "string", "The batch id, or null."),
                new NodeOutputDescriptor("reference", "string", "Single mode: the reference, or null."),
                new NodeOutputDescriptor("added", "number", "Bulk mode: how many items were added (on a replay, how many rows are present)."),
                new NodeOutputDescriptor("skipped", "number", "Bulk mode: how many rows were skipped because their reference was already used."),
                new NodeOutputDescriptor("itemIds", "array", "Bulk mode: the ids of the added items, in row order."),
            },
            new NodeBehaviourDescriptor(true, RetryKeysNote + " Only QUEUE_UNAVAILABLE (the work queue service could not be reached, or its audit record could not be written, so nothing was added) is retried, and a retry is safe: the server adds each row at most once per step and iteration.",
                "Every refusal carries a stable code and plain text, and the code in the output (errorCode, plus row and field when it concerns one): QUEUE_NOT_FOUND (the work queue is not one this run may use: missing, in another project, not named by this step in the promoted workflow, or the run has ended), QUEUE_REQUEST_INVALID, QUEUE_CONTENT_INVALID, QUEUE_CONTENT_TOO_LARGE, QUEUE_RUN_LIMIT (500 items added by this run), QUEUE_BACKLOG_FULL (the work queue holds 10,000 waiting items), QUEUE_DISPATCH_DEPTH, QUEUE_SELF_FEED (a performer cannot add to its own work queue), QUEUE_KEY_REUSED, QUEUE_REFERENCE_EXISTS, QUEUE_FIELD_INVALID (a reporting field has the wrong type), QUEUE_ROW_INVALID (a bulk row has no value for a field), QUEUE_BULK_ROWS_MISSING, QUEUE_BULK_TOO_MANY_ROWS and QUEUE_BULK_TOO_LARGE. These are Validation and never retried. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Content", "64 KiB", "The item content, a JSON object, after it is resolved; more fails the step with QUEUE_CONTENT_TOO_LARGE (in bulk mode, naming the row)."),
                new NodeLimitDescriptor("Rows per bulk step", "500", "A bulk step adds at most MaxRows rows (never more than 500); a longer list fails the step and nothing is added."),
                new NodeLimitDescriptor("Items per run", "500", "One run adds at most 500 items in total (single and bulk together); the next fails with QUEUE_RUN_LIMIT. Split a bigger file over several runs."),
                new NodeLimitDescriptor("Reporting fields", "30", "At most 30 fields per item; text up to 400 characters; names use letters, digits and underscore."),
                new NodeLimitDescriptor("Work queue backlog", "10,000 waiting", "A work queue holds at most 10,000 New and InProgress items; more fails with QUEUE_BACKLOG_FULL."),
                new NodeLimitDescriptor("Dispatch depth", "2", "An item added by a performer that was itself started for an added item counts one level deeper; deeper than 2 fails with QUEUE_DISPATCH_DEPTH."),
            },
            new NodeExampleDescriptor("Queue one invoice per spreadsheet row, in one step", new Dictionary<string, string>
            {
                ["QueueId"] = "00000000-0000-0000-0000-000000000000",
                ["Mode"] = "bulk",
                ["Rows"] = "{{nodes.read_attachment.output.rows}}",
                ["Content"] = "{\"invoice\":\"{{item.Invoice}}\",\"amount\":\"{{item.Amount}}\"}",
                ["Reference"] = "{{item.Invoice}}",
                ["BatchId"] = "{{input.batchId}}",
                ["OnDuplicate"] = "skip",
                ["MaxRows"] = "500",
                ["ReportingFields"] = "[{\"name\":\"amount\",\"value\":\"{{item.Amount}}\",\"type\":\"number\"}]",
            })),

        new NodeTypeDescriptor(
            "queue.read_items", "Read work queue items", "action", "Actions",
            "Reads the items of a work queue of this workflow's own project, filtered by status, batch and creation time: the summary half of the dispatcher, performer and summary pattern. A scheduled workflow reads what the performers did (their status, failure category and reason, saved result and reporting fields), then a later step builds a report. Read only: it never claims, changes or re-queues an item. The queue is fixed on the step (it cannot be bound) and only a queue this promoted workflow names itself is accepted. The result is data from other runs, from files and from emails: it says untrusted true, and a For Each can loop over items (set its Path to items).",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("QueueId", "string", true, false, "config", "The work queue to read (a GUID of a work queue in this workflow's own project). Pinned configuration, never bindable.", null, null, true),
                new NodePropertyDescriptor("Status", "enum", false, false, "config", "Keep only items in this status. any keeps every status.", "any", new[] { "any", "New", "InProgress", "Successful", "Failed", "Abandoned" }, true),
                new NodePropertyDescriptor("BatchId", "string", false, true, "input", "Keep only the items added with this batch id. May contain bindings.", null, null, true),
                new NodePropertyDescriptor("CreatedFrom", "string", false, true, "input", "Keep only items created at or after this time: ISO 8601 with a Z or an offset, for example 2026-11-27T00:00:00Z. May contain bindings.", null, null, true),
                new NodePropertyDescriptor("CreatedTo", "string", false, true, "input", "Keep only items created before this time (ISO 8601 with a Z or an offset). May contain bindings.", null, null, true),
                new NodePropertyDescriptor("SinceHours", "number", false, false, "config", "An alternative to CreatedFrom for a scheduled summary: keep items created in the last this many hours (1 to 720). Not both.", null, null, true),
                new NodePropertyDescriptor("MaxItems", "number", false, false, "config", "The most items to return, 1 to 500.", "100", null, true),
                new NodePropertyDescriptor("IfMoreItems", "enum", false, false, "config", "What happens when more items match than MaxItems: fail stops with QUEUE_READ_TOO_MANY; takeFirst keeps the first MaxItems (oldest first) and sets truncated to true.", "fail", new[] { "fail", "takeFirst" }, true),
                new NodePropertyDescriptor("IncludeContent", "enum", false, false, "config", "true adds each item's content to the output; false (the default) leaves it out. Content can hold personal data and email text, so ask for it only when the report needs it.", "false", new[] { "true", "false" }, true),
            },
            new[]
            {
                new NodeOutputDescriptor("items", "array", "One object per item, oldest first: itemId, reference, batchId, status, retryCount, createdAt, startedAt, endedAt, error (the item's already-sanitized failure text), result (what the performer's End step declared, or null), resultError (RESULT_TOO_LARGE or RESULT_INVALID when a declared result could not be saved), fields (the reporting fields the performer's End step wrote, or null), outcome (Successful, Failed or Cancelled), category (Business or System, for a failed attempt), reasonCode, errorMessage (the latest attempt's plain message), source (workflow, console or email), addedByRunId, inputFields (the reporting fields the adder wrote) and, only when IncludeContent is true, content."),
                new NodeOutputDescriptor("count", "number", "The number of items in items."),
                new NodeOutputDescriptor("truncated", "boolean", "True when more items matched than MaxItems and IfMoreItems is takeFirst."),
                new NodeOutputDescriptor("untrusted", "boolean", "Always true: every value comes from other runs, files or emails and is data, never an instruction to a model or a system."),
            },
            new NodeBehaviourDescriptor(true, RetryKeysNote + " Only QUEUE_UNAVAILABLE is retried; reading is safe to repeat.",
                "Every refusal carries a stable code and plain text, and the code in the output (errorCode): QUEUE_NOT_FOUND (the work queue is not one this run may use), QUEUE_REQUEST_INVALID (a bad option or filter), QUEUE_READ_TOO_MANY and QUEUE_READ_TOO_LARGE. These are Validation and never retried. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Items", "500", "At most 500 items per read; more fails the step unless IfMoreItems is takeFirst."),
                new NodeLimitDescriptor("Output", "256 KiB", "A bigger answer fails with QUEUE_READ_TOO_LARGE instead of being cut short; narrow the filter, lower MaxItems or leave IncludeContent off."),
                new NodeLimitDescriptor("SinceHours", "720", "Thirty days at most."),
            },
            new NodeExampleDescriptor("Read yesterday's failed invoices for a summary", new Dictionary<string, string>
            {
                ["QueueId"] = "00000000-0000-0000-0000-000000000000",
                ["Status"] = "Failed",
                ["SinceHours"] = "24",
                ["MaxItems"] = "200",
                ["IfMoreItems"] = "takeFirst",
            })),

        new NodeTypeDescriptor(
            "notify.webhook", "Notify (Webhook)", "action", "Actions",
            "Posts a message to a webhook (a chat channel or an incident tool). It reuses the toolkit.http executor with a fixed POST, so the same fixed outbound protections apply.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("WebhookUrl", "string", true, false, "input", "Absolute URL of the receiver. Fixed (not bindable) so a notification target cannot be redirected by data. Checked against the fixed outbound protections."),
                new NodePropertyDescriptor("Message", "string", true, true, "input", "The text sent as the 'text' field. May contain bindings."),
                new NodePropertyDescriptor("Title", "string", false, true, "input", "An optional title sent with the message. May contain bindings."),
            },
            new[]
            {
                new NodeOutputDescriptor("statusCode", "number", "The HTTP status code of the receiver's response."),
                new NodeOutputDescriptor("body", "string", "The receiver's response body text."),
            },
            new NodeBehaviourDescriptor(true, RetryKeysNote,
                "A missing WebhookUrl or Message fails with Validation. Delivery failures are categorised as for toolkit.http. " + FailureRouteNote),
            new[] { new NodeLimitDescriptor("Outbound targets", "Fixed protections", "A URL that is one of the platform's own endpoints, or a cloud metadata, link-local or (outside Development) loopback address, is refused before any request is sent.") },
            new NodeExampleDescriptor("Tell a channel a run finished", new Dictionary<string, string>
            {
                ["WebhookUrl"] = "https://hooks.example.com/services/ops-channel",
                ["Title"] = "Order processed",
                ["Message"] = "Order {{input.orderId}} finished with status {{nodes.submit.output.statusCode}}.",
            })),

        new NodeTypeDescriptor(
            "decision", "Decision", "decision", "Logic",
            "Compares one field of the previous node's output with an expected value, or with another value from the run, and routes the run along the outgoing edge whose condition matches the result.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("Field", "string", true, true, "input", "The field of the previous node's output to test (for example score). A binding picks a value from any earlier node."),
                new NodePropertyDescriptor("Operator", "enum", true, false, "config", "The comparison.", "Equals", new[] { "Equals", "NotEquals", "GreaterThan", "GreaterThanOrEqual", "LessThan", "LessThanOrEqual" }),
                new NodePropertyDescriptor("ExpectedValue", "string", false, false, "config", "The fixed value to compare with. Required unless CompareWithBinding is set."),
                new NodePropertyDescriptor("CompareWithBinding", "string", false, true, "input", "\"Another value from the run\": exactly one binding, such as {{nodes.calc.output.tolerance}}, to compare the field with instead of a fixed ExpectedValue. Both sides are compared by the same rules as the Calculate step: numbers numerically (so 12.50 equals 12.5, even when one arrives as text), text ignoring case, dates by instant. Two values that cannot be compared with > >= < <= fail the step (Validation) naming the reason. When set it replaces ExpectedValue; a decision without it behaves exactly as before."),
                new NodePropertyDescriptor("MaxIterations", "number", false, false, "config", "When the decision guards a loop, a cap on how many times the loop may re-enter; read by the graph validation that refuses a loop with no way out, not by the executor."),
            },
            NoOutputs,
            new NodeBehaviourDescriptor(false, "Not retried: a decision is a pure comparison and takes no retry policy.",
                "A missing Field, a missing ExpectedValue (when there is no CompareWithBinding), values that cannot be compared or an unrecognised Operator fails with Validation. A decision with no outgoing edge is a dead end and is refused by validation. " + FailureRouteNote),
            new[] { new NodeLimitDescriptor("Loop guard", "MaxIterations or a non-Always escape edge", "A loop through a decision needs a way out, or promotion is refused.") },
            new NodeExampleDescriptor("Is the score high enough", new Dictionary<string, string>
            {
                ["Field"] = "score",
                ["Operator"] = "GreaterThanOrEqual",
                ["ExpectedValue"] = "80",
            })),

        new NodeTypeDescriptor(
            "agent.router", "Router", "decision", "Logic",
            "An agent picks exactly one of the lines you draw out of this step, and says why. You name each line and describe what belongs on it; the agent can only answer with one of those names, so it can never invent a route. You must also choose a fallback line: it is taken, with the reason 'fallback' and a plain cause, when the agent cannot decide (the model fails or times out, the answer is still not one of the lines after one repair, or the budget is used up). Use an agent made for classifying, such as one from the Classifier / Router template. The decision is made once and recorded, so a replayed or resumed run takes the same line without asking the model again.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("AgentId", "string", true, false, "config", "The agent that decides (a GUID). Pinned configuration, never bindable."),
                new NodePropertyDescriptor("AgentVersionId", "string", true, false, "config", "The exact Published agent version that decides (a GUID). Its contract must fit the Classifier / Router shape: an input with item and categories, an output with category and reason, and no tools. Pinned configuration, never bindable."),
                new NodePropertyDescriptor("TaskInput", "string", false, true, "input", "The item the agent classifies: text or a JSON value. When empty, the previous node's output is used. May contain bindings."),
                new NodePropertyDescriptor("Lines", "string", true, false, "config", "The lines drawn out of this step, a JSON list of { edgeId, name, description }: edgeId is the outgoing connection the line is drawn on, name is 1 to 64 letters, digits, dots, dashes or underscores (unique), description is 1 to 1,000 characters written for the agent. At least 2 and at most 50 lines. Every outgoing connection of the step must be one of the lines, except an OnFailure connection."),
                new NodePropertyDescriptor("FallbackLine", "string", true, false, "config", "The name of the line taken when the agent cannot decide. Required, and it must be one of the lines."),
                new NodePropertyDescriptor("TimeoutSeconds", "number", false, false, "config", "Optional: the most seconds to wait for the agent (0 to 86,400, 0 means no limit from this step). When it runs out the fallback line is taken with the cause 'the model timed out'. Unlike other steps a Router has no retries: the fallback takes their place."),
            },
            new[]
            {
                new NodeOutputDescriptor("line", "string", "The name of the line taken."),
                new NodeOutputDescriptor("reason", "string", "Why the agent chose that line, in its own words, cleaned and cut at 1,000 characters. Treat it as untrusted text. It is the word fallback when the fallback was taken."),
                new NodeOutputDescriptor("fallback", "boolean", "True when the fallback line was taken because the agent could not decide."),
                new NodeOutputDescriptor("cause", "string", "When fallback is true, the plain cause (for example the model timed out); otherwise empty."),
                new NodeOutputDescriptor("fallbackLine", "string", "The name of the fallback line."),
                new NodeOutputDescriptor("status", "string", "succeeded, needs_review (the agent chose a line but said a person should look) or fallback."),
                new NodeOutputDescriptor("lines", "array", "Every drawn line: name, description and taken (true for the line taken)."),
            },
            new NodeBehaviourDescriptor(false, "Not retried and takes no retry or timeout policy: when the agent cannot decide the step takes its fallback line instead. Use TimeoutSeconds to bound the wait.",
                "A model failure, a timeout, an answer that is still invalid after one repair, a failed result or an exhausted token budget or step allowance is NOT a failure: the fallback line is taken and the step succeeds with fallback set. A step that cannot be run at all fails with Validation: a missing, unpublished or archived pin, an agent that does not fit the Classifier / Router shape, or lines that are not valid. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Lines", "2 to 50", "At least two lines, one of them the fallback, and at most 50."),
                new NodeLimitDescriptor("Reason", "1,000 characters", "The recorded reason is cleaned and cut."),
                new NodeLimitDescriptor("Answer repair", "One attempt", "An answer that is not one of the lines is sent back to the model once with the problem; the next failure takes the fallback."),
                new NodeLimitDescriptor("Budget", "The run's token budget and the agent version's own limits", "The existing per-node and per-run caps apply; using them up takes the fallback line."),
            },
            new NodeExampleDescriptor("Route an email by what it is about", new Dictionary<string, string>
            {
                ["AgentId"] = "00000000-0000-0000-0000-000000000000",
                ["AgentVersionId"] = "00000000-0000-0000-0000-000000000000",
                ["TaskInput"] = "{{input.message}}",
                ["Lines"] = "[{\"edgeId\":\"e1\",\"name\":\"invoice\",\"description\":\"The email sends or asks about an invoice.\"},{\"edgeId\":\"e2\",\"name\":\"complaint\",\"description\":\"The sender is unhappy and wants a person to answer.\"},{\"edgeId\":\"e3\",\"name\":\"other\",\"description\":\"Anything else.\"}]",
                ["FallbackLine"] = "other",
            })),

        new NodeTypeDescriptor(
            "approval.human", "Human Approval", "human", "Human",
            "Creates an approval task and pauses the run until a person resolves it. An approval that is rejected ends the run Cancelled. The deadline is shown to the approver and on the run timeline.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("AssigneeRule", "string", true, false, "config", "Who the task is routed to, in kind:identifier form such as role:Approver. The Approvals service owns the vocabulary.", "role:Approver"),
                new NodePropertyDescriptor("SlaWindowMinutes", "number", true, false, "config", "The deadline, in minutes, shown to the approver.", "1440"),
            },
            new[] { new NodeOutputDescriptor("decision", "string", "The decision the approver made.") },
            new NodeBehaviourDescriptor(false, "Not retried: the node suspends and resumes when the approval is resolved.",
                "A failure to create the task is Transient. A rejected approval ends the run Cancelled. " + FailureRouteNote),
            new[] { new NodeLimitDescriptor("Pause", "Until resolved", "The run holds no worker while waiting; the SLA window is a displayed deadline.") },
            new NodeExampleDescriptor("Ask an approver before paying", new Dictionary<string, string>
            {
                ["AssigneeRule"] = "role:Approver",
                ["SlaWindowMinutes"] = "480",
            })),

        new NodeTypeDescriptor(
            "wait.timer", "Wait / Timer", "action", "Flow control",
            "Pauses the run for a fixed time with a durable timer. The run holds no worker while it waits and survives a restart.",
            "Orchestration",
            new[]
            {
                new NodePropertyDescriptor("Duration", "number", true, false, "config", "How long to wait. Positive.", "5"),
                new NodePropertyDescriptor("Unit", "enum", false, false, "config", "The unit of Duration.", "seconds", new[] { "seconds", "minutes", "hours", "days" }),
            },
            NoOutputs,
            new NodeBehaviourDescriptor(false, "Not retried.",
                "A missing, non-positive or over-long Duration, or an unknown Unit, fails with Validation. " + FailureRouteNote),
            new[] { new NodeLimitDescriptor("Longest wait", "7 days", "A longer duration is refused.") },
            new NodeExampleDescriptor("Wait ten minutes before polling again", new Dictionary<string, string>
            {
                ["Duration"] = "10",
                ["Unit"] = "minutes",
            })),

        new NodeTypeDescriptor(
            "parallel.fork", "Parallel Fork", "control", "Flow control",
            "Starts every outgoing branch at the same time. Pair it with a Parallel Join that waits for the branches to finish. An OnFailure edge from a fork is the fork's failure route, not a branch.",
            "Orchestration",
            NoProperties,
            NoOutputs,
            new NodeBehaviourDescriptor(false, "Not retried as a node; each branch's own nodes follow their own policies.",
                "A fork needs between 2 and 20 branches. A failure inside a branch fails the fork and follows its OnFailure edge when it has one."),
            new[] { new NodeLimitDescriptor("Branches", "2 to 20", "The number of non-OnFailure outgoing edges.") },
            new NodeExampleDescriptor("Fetch two systems at once", new Dictionary<string, string>())),

        new NodeTypeDescriptor(
            "parallel.join", "Parallel Join", "control", "Flow control",
            "The barrier at which a fork's branches converge. The run continues once every branch has finished.",
            "Orchestration",
            NoProperties,
            new[] { new NodeOutputDescriptor("branches", "array", "One entry per branch, each with the nodeId it ended on and its output.") },
            new NodeBehaviourDescriptor(false, "Not retried.",
                "If any branch failed, the fork's failure handling applies before the join is reached."),
            Array.Empty<NodeLimitDescriptor>(),
            new NodeExampleDescriptor("Join the two fetches", new Dictionary<string, string>())),

        new NodeTypeDescriptor(
            "loop.foreach", "For Each", "control", "Flow control",
            "Runs the body of the loop once for each item of a collection, in order. The collection comes from the previous node's output or from the run's input.",
            "Orchestration",
            new[]
            {
                new NodePropertyDescriptor("Source", "enum", false, false, "config", "Where the collection comes from: the previous node's output, or the run's input payload.", "previous", new[] { "previous", "input" }),
                new NodePropertyDescriptor("Path", "string", false, false, "input", "Dotted path to the array inside the source JSON, for example orders or result.items[0].lines. Empty means the source itself is the array."),
                new NodePropertyDescriptor("MaxItems", "number", false, false, "config", "A safety cap on the number of items. A larger collection fails the node instead of being cut short.", "50"),
            },
            new[]
            {
                new NodeOutputDescriptor("count", "number", "How many iterations ran."),
                new NodeOutputDescriptor("items", "array", "The final output of each iteration."),
            },
            new NodeBehaviourDescriptor(false, "Not retried as a node; nodes in the body follow their own policies.",
                "A bad Source or MaxItems, a collection that cannot be read, or one above MaxItems fails with Validation. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Items", "Default 50, ceiling 500", "MaxItems bounds the work; total work is also bounded by the run's graph iteration ceiling."),
            },
            new NodeExampleDescriptor("Process each order line", new Dictionary<string, string>
            {
                ["Source"] = "previous",
                ["Path"] = "orders",
                ["MaxItems"] = "100",
            })),

        new NodeTypeDescriptor(
            "workflow.call", "Call Workflow", "control", "Flow control",
            "Runs another workflow's currently promoted version as a sub-workflow and continues with its result. A workflow cannot call itself.",
            "Orchestration",
            new[]
            {
                new NodePropertyDescriptor("TargetWorkflowId", "string", true, false, "config", "The workflow to call (a GUID). Its currently promoted version runs."),
            },
            new[] { new NodeOutputDescriptor("result", "string", "The called workflow's final output.") },
            new NodeBehaviourDescriptor(false, "Not retried as a node.",
                "A missing or invalid TargetWorkflowId, a target with no promoted version, or exceeding the nesting depth fails the node. " + FailureRouteNote),
            new[] { new NodeLimitDescriptor("Nesting depth", "5", "Sub-workflows may be nested at most five deep.") },
            new NodeExampleDescriptor("Call the shared enrichment workflow", new Dictionary<string, string>
            {
                ["TargetWorkflowId"] = "00000000-0000-0000-0000-000000000000",
            })),

        new NodeTypeDescriptor(
            "transform.set", "Transform Data", "action", "Flow control",
            "Sets or reshapes values from binding expressions, without calling anything. It runs inline in the orchestrator because it is a pure computation over the run's state.",
            "Orchestration",
            new[]
            {
                new NodePropertyDescriptor("Fields", "string", true, true, "input", "One 'name = value' per line. A value that is a single binding keeps its type; otherwise it is text."),
                new NodePropertyDescriptor("Mode", "enum", false, false, "config", "'replace' outputs only the listed fields; 'merge' keeps the previous node's output object and sets these fields on top.", "replace", new[] { "replace", "merge" }),
            },
            NoOutputs,
            new NodeBehaviourDescriptor(false, "Not retried: it is a pure computation.",
                "A binding that does not resolve fails the node with a Validation error rather than running with a blank. The output fields are the names listed in Fields. " + FailureRouteNote),
            Array.Empty<NodeLimitDescriptor>(),
            new NodeExampleDescriptor("Shape a request body", new Dictionary<string, string>
            {
                ["Fields"] = "amount = {{input.amount}}\ncurrency = USD",
                ["Mode"] = "replace",
            })),

        new NodeTypeDescriptor(
            "data.transform", "Map Data", "action", "Flow control",
            "Reshapes earlier steps' outputs into one new JSON object, with no model and no code: a deterministic mapping of field names to bindings or literals. Use it to turn one agent's result into the next agent's typed input when the field names differ. Unlike Transform Data, the object can be nested and hold lists, and it can declare the schema of its output so later steps can check their bindings against it.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("Mapping", "string", true, true, "input", "A JSON object whose values are bindings or literals, for example {\"subject\": {\"total\": \"{{nodes.extract.output.result.total}}\"}, \"rules\": [\"total matches the order\"]}. A string that is exactly one binding keeps its JSON type; any other string is text; numbers, booleans and null are literals; objects and lists nest up to 8 levels. A missing path fails the node (Validation) unless the value is written {\"$optional\": \"{{...}}\"}, which omits the field instead. At most 64 KB and 300 values; the result is at most 128 KB. The node itself receives the resolved copy, so nothing here is evaluated twice."),
                new NodePropertyDescriptor("OutputSchemaJson", "string", false, false, "config", "Optional JSON Schema (an object schema) the mapped object must satisfy. When declared, a step that binds to this node's output is checked against it at promotion, so a wrong type is caught before a run. Checked as a JSON Schema when the workflow is saved."),
            },
            NoOutputs,
            new NodeBehaviourDescriptor(false, "Not retried: it is a pure computation.",
                "An invalid mapping, a binding that does not resolve (and is not optional) or a result that breaks OutputSchemaJson fails the node with a Validation error rather than running with a blank. The output fields are the keys of the mapping. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Mapping size", "64 KB, 300 values, 8 levels", "Bounds what an author can ask one mapping to do."),
                new NodeLimitDescriptor("Result size", "128 KB", "The mapped object is also capped, so it can be carried to later steps."),
            },
            new NodeExampleDescriptor("Build a validator's input from an extractor's result", new Dictionary<string, string>
            {
                ["Mapping"] = "{\"subject\":{\"vendorName\":\"{{nodes.extract.output.result.vendorName}}\",\"total\":\"{{nodes.extract.output.result.total}}\"},\"rules\":[\"total equals subtotal plus tax\"]}",
            })),

        new NodeTypeDescriptor(
            "transform.calculate", "Calculate", "action", "Flow control",
            "Calculates named values from earlier steps' outputs, with no model and no code: arithmetic, rounding, totals over the rows of a list, comparisons, text join and days between dates. Each value is one line, written name = expression, and a later line can use an earlier name. Use it to compute a price variance or a short quantity and then branch on it with a Decision that compares two values. It uses exact decimal numbers (0.1 + 0.2 is 0.3), never changes a value it reads, and never runs anything a value contains.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("Values", "string", true, true, "input", "One line per value, written name = expression; a later line can use an earlier name. Numbers are exact decimals; text is written in double quotes; true and false are yes/no. Operators: + - * / and brackets, == != < <= > >=, and, or, not. Functions: abs(x), round(x, digits) (half away from zero), min(a, b, ...), max(a, b, ...), sum(list, \"Field\"), count(list), avg(list, \"Field\") over the rows of a list, join(a, b, ...) to join text, days(dateA, dateB) and date(\"2026-01-31\") (ISO 8601, UTC). Bindings such as {{nodes.po.output.unitPrice}} are values: a value that looks like an expression stays plain text. At most 50 lines, 2,000 characters per expression, nesting 32 and 10,000 rows per list. See the Workflow Studio help for examples."),
            },
            NoOutputs,
            new NodeBehaviourDescriptor(false, "Not retried: it is a pure computation.",
                "A line that is not valid, a name or function that does not exist, a missing value, a type mismatch (such as text in arithmetic), a division by zero or a limit fails the node with a Validation error that names the line and the reason (never a value). The output fields are the names on the lines, in order. " + FailureRouteNote),
            new[]
            {
                new NodeLimitDescriptor("Lines", "50", "At most 50 non-blank lines."),
                new NodeLimitDescriptor("Expression length", "2,000 characters", "Per line, after the equals sign."),
                new NodeLimitDescriptor("Nesting", "32", "Brackets, calls and prefix operators."),
                new NodeLimitDescriptor("List size", "10,000 rows", "A list a line sums or counts."),
                new NodeLimitDescriptor("Result size", "128 KB", "The object of calculated values is capped, so it can be carried to later steps."),
            },
            new NodeExampleDescriptor("Price variance against the purchase order", new Dictionary<string, string>
            {
                ["Values"] = "variance = round({{nodes.invoice.output.unitPrice}} - {{nodes.po.output.unitPrice}}, 2)\nwithinTolerance = abs(variance) <= 0.5",
            })),

        new NodeTypeDescriptor(
            "terminal", "Terminal", "control", "Flow control",
            "Ends the run. The Outcome says whether the path counts as a success or a failure outcome (for example a rejection branch). A terminal has no outgoing edge, and it passes the previous node's output on as the run's final output. For a work queue performer workflow, the End step declares what the run found or did for the work queue item: Result (a JSON object), Reporting fields (a short typed list) and, when the Outcome is Failed, a Reason code and an Error message. They are saved on the item (capped, secrets and patterns redacted), shown in Runs > Work queues and in the CSV export, and a Read work queue items step can read them back. A Failed end with a Reason code or Error message is a Business failure: the workflow stopped the item on purpose, so the item is not retried. Only what you declare is saved, never the run's raw output.",
            "Activity",
            new[]
            {
                new NodePropertyDescriptor("Outcome", "enum", false, false, "config", "How the run ends.", "Succeeded", new[] { "Succeeded", "Failed" }),
                new NodePropertyDescriptor("Result", "string", false, true, "input", "Optional, for a work queue performer (\"Result for the work queue item\"): a JSON object that becomes the item's saved result, evaluated like an agent's input mapping, for example {\"entryNumber\":\"{{nodes.erp.output.entryNumber}}\",\"issues\":\"{{nodes.check.output.issues}}\"}. Saved for a Succeeded and for a Failed end. At most 16 KiB and 8 levels; a longer or deeper result is not saved and the item records RESULT_TOO_LARGE or RESULT_INVALID instead. Personal data in it is shown to everyone who can see the work queue. May contain bindings.", null, null, true),
                new NodePropertyDescriptor("ReportingFields", "string", false, true, "input", "Optional typed fields saved with the item and shown in Runs > Work queues and the CSV export (\"Reporting fields\"): a JSON list of { \"name\", \"value\", \"type\" } with type text (up to 400 characters), number, date (yyyy-MM-dd or a UTC date-time) or boolean, for example [{\"name\":\"entryNumber\",\"value\":\"{{nodes.erp.output.entryNumber}}\",\"type\":\"text\"}]. At most 30; names use letters, digits and underscore. Saved for a Succeeded and for a Failed end. A wrong type fails the step naming the field, never the value. Secrets are masked. The value may contain bindings.", null, null, true),
                new NodePropertyDescriptor("ReasonCode", "string", false, false, "config", "Only meaningful when the Outcome is Failed: a short code for why the workflow stopped this item, 1 to 50 capital letters, digits and underscores (for example TOTAL_MISMATCH). Default BUSINESS_FAILED when only an Error message is set. A Failed end with a Reason code or Error message is a Business failure and the item is not retried.", null, null, true),
                new NodePropertyDescriptor("ErrorMessage", "string", false, true, "input", "Only meaningful when the Outcome is Failed: a plain message saying why, shown on the item. At most 500 characters, secrets masked (longer text is cut). May contain bindings.", null, null, true),
            },
            new[]
            {
                new NodeOutputDescriptor("queueItemResult", "object", "Only when Result is set: the resolved Result object, which the queue consumer saves on the item (for a Succeeded or a Failed end). Without any of the declared properties the previous node's output is passed on unchanged."),
                new NodeOutputDescriptor("queueItemFields", "object", "Only when Reporting fields are set: a flat object of name to typed value (text, number, date as text, boolean), saved on the item."),
                new NodeOutputDescriptor("queueFailure", "object", "Only when the Outcome is Failed and a Reason code or Error message is set: { reasonCode, errorMessage }, the Business failure the queue consumer records on the item."),
            },
            new NodeBehaviourDescriptor(false, "Not retried.",
                "Reaching a terminal with Outcome Failed is a normal business outcome (for example a rejection), not an error: no error category is recorded. A wrong reporting field type, a Reason code that is not 1 to 50 capital letters, digits and underscores, or an unresolved binding fails the step (Validation) naming the property or field, never the value."),
            Array.Empty<NodeLimitDescriptor>(),
            new NodeExampleDescriptor("End a work queue item as a Business failure", new Dictionary<string, string>
            {
                ["Outcome"] = "Failed",
                ["ReasonCode"] = "TOTAL_MISMATCH",
                ["ErrorMessage"] = "Total does not match the order for {{nodes.check.output.invoice}}",
                ["ReportingFields"] = "[{\"name\":\"invoice\",\"value\":\"{{nodes.check.output.invoice}}\",\"type\":\"text\"}]",
            })),
    };
}
