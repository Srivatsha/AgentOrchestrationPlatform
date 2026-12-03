// File: NodeBindings.cs
// Which node properties accept bindings, how a node's property bag is resolved, and the
// data-transform ("transform.set") node's evaluation. Application-layer and pure for the same
// reason as BindingResolver: the orchestrator calls it inside RunTask.
//
// WHY AN ALLOWLIST OF (nodeType, property) AND NOT "ANY PROPERTY CONTAINING {{": the Studio marks
// each property role input|config. Only input-role properties are per-run data; config values
// (a harness system prompt, an HTTP method, a credential scope) are authored once and must keep
// meaning exactly what was typed - an existing prompt that happens to contain mustache text must not
// start failing or, worse, start pulling in data. The table below is the runner-side twin of the
// Studio's `bindable` flag on JsonSchemaProperty; BindableProperties tests pin them together.
//   * toolkit.http : Url, Body
//   * notify.webhook : Message, Title      (WebhookUrl is NOT bindable: a notification target stays fixed)
//   * harness.turn : TaskInput             (SystemInstructions is config and NOT bindable)
//   * agent.invoke: TaskInput, InputBindings  (AgentId and AgentVersionId are pinned config and NOT bindable; InputBindings is a JSON mapping, see MappingEvaluator)
//   * data.transform : Mapping            (a JSON mapping evaluated by MappingEvaluator; the node receives the resolved copy under MappingResolved)
//   * tool.run: Arguments                 (ToolId, ToolVersionId and MaxRecords are pinned config and NOT bindable; special: the lines are
//                                          evaluated to ONE JSON object by TryBuildToolArguments, so the executor gets typed arguments)
//   * file.read_table: ArtifactId          (the file to read; every other property is pinned configuration and NOT bindable)
//   * email.send: To, Cc, Bcc, ReplyTo, Subject, Body, Attachment  (ConnectionId and Format are configuration; bindings in an HTML Body are HTML-encoded)
//   * queue.add_item : Content, Reference, BatchId, Rows, ReportingFields   (build-queue-dispatch; Content is a JSON mapping like agent.invoke InputBindings; QueueId is pinned and NOT bindable;
//                                          Rows and, in bulk mode, Content/Reference/ReportingFields are evaluated per row by QueueBulkBinding; ReportingFields is a JSON list whose "value" members are bindings)
//   * queue.read_items : BatchId, CreatedFrom, CreatedTo   (QueueId is pinned and NOT bindable)
//   * terminal : Result, ErrorMessage, ReportingFields   (build-queue-dispatch; Result is a JSON mapping, the End step's declared work queue item result; ErrorMessage is text; ReportingFields as above)
//   * decision : Field, CompareWithBinding (special: see ResolveForNode; CompareWithBinding is "Another value from the run", exactly one binding, resolved into CompareWithResolved)
//   * transform.set : Fields               (evaluated by TransformNode, not by property substitution)
//   * transform.calculate : Values         (build-calculate-step; the expression engine finds the references and CalculateBindings resolves them into "ValuesResolved", typed values keyed by reference;
//                                          a resolved value is data and is never substituted into, or parsed as, an expression)
// A credential asset is rejected by BindingResolver wherever it appears, so the secret-bearing
// credential-scope setting (toolkit ScopeName) is never reachable through any bindable property.

using System.Text;
using System.Text.Json;

namespace AgentPlatform.AgentRunner.Application.Bindings;

/// <summary>Per-node-type binding rules and node-level resolution.</summary>
public static class NodeBindings
{
    /// <summary>The synthetic top-level field a decision's bound value is exposed under.</summary>
    public const string BoundDecisionField = "boundValue";

    /// <summary>The decision property holding "Another value from the run": exactly one binding to compare the field with, instead of the fixed ExpectedValue (build-calculate-step).</summary>
    public const string DecisionCompareWithKey = "CompareWithBinding";

    /// <summary>The property the orchestrator adds to a decision when <see cref="DecisionCompareWithKey"/> is resolved: the value's raw JSON.</summary>
    public const string DecisionCompareWithResolvedKey = "CompareWithResolved";

    /// <summary>The data-transform node's type id (must match the Studio's transformSetNodeType).</summary>
    public const string TransformNodeType = "transform.set";

    /// <summary>The run-tool node's type id (must match the Studio's registry and the executor).</summary>
    public const string ToolRunNodeType = "tool.run";

    /// <summary>The read-table node's type id (build-tabular-file-reading; must match the Studio's registry and the executor).</summary>
    public const string ReadTableNodeType = "file.read_table";

    /// <summary>The send-email node's type id (build-send-email-step; must match the Studio's registry and the executor).</summary>
    public const string EmailSendNodeType = "email.send";

    /// <summary>The deterministic JSON-mapping node's type id (agent contracts, ADR 0002; must match the Studio's registry and the executor).</summary>
    public const string DataTransformNodeType = "data.transform";

    /// <summary>The Add to queue node type (build-queue-dispatch).</summary>
    public const string QueueAddNodeType = "queue.add_item";

    /// <summary>The Read queue items node type (build-queue-dispatch).</summary>
    public const string QueueReadNodeType = "queue.read_items";

    /// <summary>The terminal (End) node type.</summary>
    public const string TerminalNodeType = "terminal";

    /// <summary>The agent.invoke property holding the typed input as a JSON mapping of field name to binding or literal (agent contracts).</summary>
    public const string InputBindingsKey = "InputBindings";

    /// <summary>The data.transform property holding the JSON mapping.</summary>
    public const string MappingKey = "Mapping";

    /// <summary>
    /// Suffix of the property the orchestrator adds next to a JSON-mapping property once its bindings are resolved ("InputBindingsResolved",
    /// "MappingResolved"). The executor reads the resolved copy and never re-evaluates it: resolved data may itself contain "{{", and a second pass would let data
    /// smuggle in a reference. Without bindings in the mapping nothing is resolved here and the executor evaluates the literal mapping with an empty scope.
    /// </summary>
    public const string ResolvedSuffix = "Resolved";

    /// <summary>Most argument lines one tool.run node may define.</summary>
    public const int MaxToolArguments = 50;

    private static readonly IReadOnlyDictionary<string, string[]> Bindable = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["toolkit.http"] = new[] { "Url", "Body" },
        ["notify.webhook"] = new[] { "Message", "Title" },
        ["harness.turn"] = new[] { "TaskInput" },
        // AgentId and AgentVersionId are pinned configuration and are deliberately NOT bindable.
        // InputBindings (agent contracts): a JSON mapping of the typed input's fields, evaluated to one JSON object by MappingEvaluator.
        ["agent.invoke"] = new[] { "TaskInput", InputBindingsKey },
        // agent.router (build-router-step): only TaskInput (the item the agent classifies). The pin, the lines and the fallback are authored configuration and are NOT bindable.
        ["agent.router"] = new[] { "TaskInput" },
        // data.transform (agent contracts): Mapping is a JSON mapping evaluated by MappingEvaluator; the node executor only receives the resolved copy.
        [DataTransformNodeType] = new[] { MappingKey },
        // tool.run: only Arguments (one "name = value" per line, evaluated to a JSON object by TryBuildToolArguments).
        // ToolId, ToolVersionId and MaxRecords are pinned configuration and are deliberately NOT bindable.
        [ToolRunNodeType] = new[] { "Arguments" },
        // file.read_table (build-tabular-file-reading): only ArtifactId (the file). Every other property is authored configuration and is NOT bindable.
        [ReadTableNodeType] = new[] { "ArtifactId" },
        // email.send (build-send-email-step): the message fields are per-run data; the connection and the format are authored configuration and are NOT bindable.
        [EmailSendNodeType] = new[] { "To", "Cc", "Bcc", "ReplyTo", "Subject", "Body", "Attachment" },
        // build-queue-dispatch: QueueId is pinned configuration and deliberately NOT bindable, so a binding can never redirect items to another queue (the server also checks the run's own graph).
        [QueueAddNodeType] = new[] { "Content", "Reference", "BatchId", QueueBulkBinding.RowsKey, QueueBulkBinding.ReportingFieldsKey },
        [QueueReadNodeType] = new[] { "BatchId", "CreatedFrom", "CreatedTo" },
        // The End step's declared result for a queue performer (a JSON mapping).
        [TerminalNodeType] = new[] { "Result", "ErrorMessage", QueueBulkBinding.ReportingFieldsKey },
        ["decision"] = new[] { "Field", DecisionCompareWithKey },
        [TransformNodeType] = new[] { "Fields" },
        // transform.calculate (build-calculate-step): the lines of expressions; references are found by the expression engine and resolved by CalculateBindings.
        [CalculateBindings.NodeType] = new[] { CalculateBindings.ValuesKey }
    };

    /// <summary>True when the property holds a JSON mapping (bindings in its string leaves) rather than text with bindings in it.</summary>
    /// <param name="nodeType">The node type id.</param>
    /// <param name="key">The property key.</param>
    public static bool IsMappingProperty(string nodeType, string key) =>
        (nodeType == "agent.invoke" && key == InputBindingsKey) || (nodeType == DataTransformNodeType && key == MappingKey)
        || (nodeType == QueueAddNodeType && key == "Content") || (nodeType == TerminalNodeType && key == "Result");

    /// <summary>The property keys of <paramref name="nodeType"/> that accept bindings (empty for most types).</summary>
    /// <param name="nodeType">The node type id.</param>
    public static IReadOnlyList<string> BindableKeys(string nodeType) =>
        Bindable.TryGetValue(nodeType, out var keys) ? keys : Array.Empty<string>();

    /// <summary>
    /// Collects every node id and asset name referenced by a graph's bindable properties, so the
    /// orchestrator retains only outputs something will read and looks up only assets something uses.
    /// A graph with no bindings yields two empty sets and the run issues exactly the same DTF
    /// commands as before this feature existed.
    /// </summary>
    /// <param name="nodes">(nodeType, properties) for every node of the graph.</param>
    /// <param name="nodeIds">Referenced node ids.</param>
    /// <param name="assetNames">Referenced asset names.</param>
    public static void CollectReferences(
        IEnumerable<(string NodeType, IReadOnlyDictionary<string, string> Properties)> nodes,
        out HashSet<string> nodeIds,
        out HashSet<string> assetNames)
    {
        nodeIds = new HashSet<string>(StringComparer.Ordinal);
        assetNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (nodeType, properties) in nodes)
        {
            foreach (var key in BindableKeys(nodeType))
            {
                if (!properties.TryGetValue(key, out var value))
                {
                    continue;
                }

                // A JSON mapping holds its bindings in string leaves, so they are found by walking the JSON, not by parsing the whole text as one template.
                var references = nodeType == CalculateBindings.NodeType ? CalculateBindings.FindReferences(value)
                    : IsMappingProperty(nodeType, key) ? MappingEvaluator.FindReferences(value)
                    : key == QueueBulkBinding.ReportingFieldsKey ? QueueBulkBinding.FindFieldReferences(value)
                    : BindingResolver.FindReferences(value);
                foreach (var reference in references)
                {
                    if (reference.Root == BindingRoot.Node)
                    {
                        nodeIds.Add(reference.Id!);
                    }
                    else if (reference.Root == BindingRoot.Asset)
                    {
                        assetNames.Add(reference.Id!);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Resolves a node's bindable properties. Returns the SAME dictionary instance when nothing
    /// needed resolving, so a graph without bindings hands executors exactly what it always did.
    /// </summary>
    /// <param name="nodeType">The node type id.</param>
    /// <param name="properties">The authored properties.</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="resolved">The properties to execute with.</param>
    /// <param name="previousOutputOverrideJson">For a decision whose Field is bound: a synthetic previous output carrying the bound value; otherwise null.</param>
    /// <param name="error">A message naming the property and the failing reference.</param>
    /// <returns>False if any binding did not resolve (the node must fail, never run with a blank).</returns>
    public static bool TryResolveForNode(
        string nodeType,
        IReadOnlyDictionary<string, string> properties,
        BindingScope scope,
        out IReadOnlyDictionary<string, string> resolved,
        out string? previousOutputOverrideJson,
        out string error)
    {
        resolved = properties;
        previousOutputOverrideJson = null;
        error = string.Empty;

        Dictionary<string, string>? copy = null;

        // build-scale-baseline: ONE parse cache for the whole node resolution, so each node output is parsed once however many properties and references read it, and every
        // document is disposed when this method returns. Scoped to this call only: no state is shared between nodes, runs or replays.
        using var cache = new BindingParseCache();

        // Security review S5: the keys the orchestrator itself adds (the resolved copies) are RESERVED. An authored value under one of them is never trusted: it is removed here, so
        // only a value this method resolves can reach the executor (a Decision whose CompareWithBinding has no binding gets no CompareWithResolved at all).
        var reservedKey = nodeType == CalculateBindings.NodeType ? CalculateBindings.ValuesKey + ResolvedSuffix : nodeType == "decision" ? DecisionCompareWithResolvedKey : null;
        if (reservedKey is not null && properties.ContainsKey(reservedKey))
        {
            copy = new Dictionary<string, string>(properties, StringComparer.Ordinal);
            copy.Remove(reservedKey);
        }

        var bulk = nodeType == QueueAddNodeType && QueueBulkBinding.IsBulk(properties);
        foreach (var key in BindableKeys(nodeType))
        {
            if (bulk && (key is "Content" or "Reference" or QueueBulkBinding.RowsKey or QueueBulkBinding.ReportingFieldsKey))
            {
                // Bulk mode: these are evaluated once per row below, with that row bound as {{item.X}}.
                continue;
            }

            if (key == QueueBulkBinding.ReportingFieldsKey && (nodeType == QueueAddNodeType || nodeType == TerminalNodeType))
            {
                // The reporting fields list: a JSON list whose value members hold the bindings; the resolved list is stored beside the authored text.
                if (properties.TryGetValue(key, out var fieldList) && BindingTemplate.ContainsBinding(fieldList))
                {
                    if (!QueueBulkBinding.TryResolveFields(fieldList, scope, out var fieldsJson, out var failedField, cache))
                    {
                        error = failedField is null
                            ? "Property 'ReportingFields': the list is not valid."
                            : $"Property 'ReportingFields': the value of field \"{failedField}\" could not be resolved.";
                        return false;
                    }

                    copy ??= new Dictionary<string, string>(properties, StringComparer.Ordinal);
                    copy[key + ResolvedSuffix] = fieldsJson;
                }

                continue;
            }

            if (nodeType == CalculateBindings.NodeType)
            {
                // Calculate (build-calculate-step): every reference the expressions use is resolved into one "ValuesResolved" JSON object of typed values keyed by reference; the authored text
                // is left untouched. A reference that does not resolve is recorded as data so the step can fail with its line number and reason code.
                if (properties.TryGetValue(key, out var calculateValues) && CalculateBindings.TryResolve(calculateValues, scope, out var calculateJson, cache))
                {
                    copy ??= new Dictionary<string, string>(properties, StringComparer.Ordinal);
                    copy[key + ResolvedSuffix] = calculateJson!;
                }

                continue;
            }

            if (nodeType == ToolRunNodeType)
            {
                // Arguments is ALWAYS evaluated (a literal line has to become a JSON member too), so the executor receives one JSON object.
                if (properties.TryGetValue(key, out var argumentLines) && !string.IsNullOrWhiteSpace(argumentLines))
                {
                    if (!TryBuildToolArguments(argumentLines, scope, out var argumentsJson, out error, cache))
                    {
                        error = $"Property '{key}': {error}";
                        return false;
                    }

                    copy ??= new Dictionary<string, string>(properties, StringComparer.Ordinal);
                    copy[key] = argumentsJson;
                }

                continue;
            }

            if (IsMappingProperty(nodeType, key))
            {
                // A JSON mapping (agent.invoke InputBindings, data.transform Mapping) is evaluated to one JSON object; the resolved copy is stored beside the
                // authored one under "<key>Resolved" so the executor never has to (and never does) evaluate resolved data again.
                if (properties.TryGetValue(key, out var mapping) && BindingTemplate.ContainsBinding(mapping))
                {
                    if (!MappingEvaluator.TryEvaluate(mapping, scope, out var mappedJson, out error, cache))
                    {
                        error = $"Property '{key}': {error}";
                        return false;
                    }

                    copy ??= new Dictionary<string, string>(properties, StringComparer.Ordinal);
                    copy[key + ResolvedSuffix] = mappedJson;
                }

                continue;
            }

            if (nodeType == TransformNodeType || !properties.TryGetValue(key, out var value) || !BindingTemplate.ContainsBinding(value))
            {
                continue;
            }

            if (nodeType == "decision" && key == "Field")
            {
                // The Field normally names a property of the previous output. Bound, it IS the value to
                // test: evaluate it (keeping its JSON type) and expose it under a fixed field name, so
                // the unchanged decision evaluator compares it.
                if (!BindingTemplate.TryParse(value.Trim(), out var template, out error) || !template.IsSingleReference)
                {
                    error = string.IsNullOrEmpty(error)
                        ? $"Property '{key}': a bound decision field must be exactly one binding, like {{{{nodes.step.output.score}}}}."
                        : $"Property '{key}': {error}";
                    return false;
                }

                if (!BindingResolver.TryResolveJson(value.Trim(), scope, out var json, out error, cache))
                {
                    error = $"Property '{key}': {error}";
                    return false;
                }

                copy ??= new Dictionary<string, string>(properties, StringComparer.Ordinal);
                copy[key] = BoundDecisionField;
                previousOutputOverrideJson = "{\"" + BoundDecisionField + "\":" + json + "}";
                continue;
            }

            if (nodeType == "decision" && key == DecisionCompareWithKey)
            {
                // build-calculate-step: "Another value from the run". It must be exactly one binding; its value keeps its JSON type and is handed to the decision as the resolved copy
                // "CompareWithResolved" (the authored text is left as it is), so the decision compares two typed values.
                if (!BindingTemplate.TryParse(value.Trim(), out var compareTemplate, out error) || !compareTemplate.IsSingleReference)
                {
                    error = string.IsNullOrEmpty(error)
                        ? $"Property '{key}': the value to compare with must be exactly one binding, like {{{{nodes.step.output.score}}}}."
                        : $"Property '{key}': {error}";
                    return false;
                }

                if (!BindingResolver.TryResolveJson(value.Trim(), scope, out var compareJson, out error, cache))
                {
                    error = $"Property '{key}': {error}";
                    return false;
                }

                copy ??= new Dictionary<string, string>(properties, StringComparer.Ordinal);
                copy[DecisionCompareWithResolvedKey] = compareJson;
                continue;
            }

            // build-send-email-step: a binding inserted into an HTML body is HTML-encoded (the author's own template text is sanitised later by the executor), so a value can never form markup.
            var htmlBody = nodeType == EmailSendNodeType && key == "Body"
                && properties.TryGetValue("Format", out var format) && string.Equals(format?.Trim(), "html", StringComparison.OrdinalIgnoreCase);
            // Security review F2: a value inserted by a binding into To, Cc, Bcc or Reply-to must be ONE plain value: it may not hold a list separator (';' or ',') or a control character, so
            // data can never add a recipient. The author's own literal ';' separators are not inserted values and still work.
            var addressField = nodeType == EmailSendNodeType && key is "To" or "Cc" or "Bcc" or "ReplyTo";
            var unsafeInsertedValue = false;
            Func<string, string>? encoder = htmlBody
                ? System.Net.WebUtility.HtmlEncode
                : addressField ? inserted => { unsafeInsertedValue |= HasListSeparatorOrControl(inserted); return inserted; } : null;
            if (!BindingResolver.TryResolveText(value, scope, encoder, out var text, out error, cache))
            {
                error = $"Property '{key}': {error}";
                return false;
            }

            if (unsafeInsertedValue)
            {
                error = $"Property '{key}': a bound value contains a ';' or ',' separator or a control character (such as a line break). A bound value must be one plain email address, so the email was not sent.";
                return false;
            }

            copy ??= new Dictionary<string, string>(properties, StringComparer.Ordinal);
            copy[key] = text;
        }

        if (bulk)
        {
            // Every row is evaluated here (pure, replay-safe); a refusal is recorded as data so the step fails with a stable code instead of a free-text binding error.
            copy ??= new Dictionary<string, string>(properties, StringComparer.Ordinal);
            copy[QueueBulkBinding.BulkResolvedKey] = QueueBulkBinding.Resolve(properties, scope, cache);
        }

        if (copy is not null)
        {
            resolved = copy;
        }

        return true;
    }

    /// <summary>True when an inserted binding value holds ';', ',' or a control character (a C0 or C1 control, DEL, or a Unicode line or paragraph separator).</summary>
    /// <param name="value">The value one binding inserted into an address field.</param>
    /// <returns>True when the value must be refused.</returns>
    /// <remarks>Steps: scan the characters once; any ';' or ',' or control character returns true.</remarks>
    private static bool HasListSeparatorOrControl(string value)
    {
        foreach (var c in value)
        {
            if (c is ';' or ',' or '\u2028' or '\u2029' or '\u0085' || char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Most fields one transform node may define.</summary>
    public const int MaxTransformFields = 50;

    /// <summary>
    /// Parses a transform node's <c>Fields</c> text: one <c>name = expression</c> per line; blank lines
    /// and lines starting with '#' are ignored.
    /// </summary>
    /// <param name="fieldsText">The raw property.</param>
    /// <param name="fields">Name/expression pairs in order.</param>
    /// <param name="error">Why parsing failed.</param>
    public static bool TryParseTransformFields(string? fieldsText, out List<(string Name, string Expression)> fields, out string error)
    {
        fields = new List<(string, string)>();
        error = string.Empty;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lineNumber = 0;

        foreach (var rawLine in (fieldsText ?? string.Empty).Split('\n'))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var eq = line.IndexOf('=');
            var name = eq < 0 ? string.Empty : line[..eq].Trim();
            if (eq < 0 || !IsValidFieldName(name))
            {
                error = $"Line {lineNumber}: expected 'name = value' where name uses letters, digits and underscores.";
                return false;
            }

            if (!seen.Add(name))
            {
                error = $"Line {lineNumber}: field '{name}' is defined more than once.";
                return false;
            }

            fields.Add((name, line[(eq + 1)..].Trim()));
            if (fields.Count > MaxTransformFields)
            {
                error = $"A transform node may define at most {MaxTransformFields} fields.";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Evaluates a tool.run node's <c>Arguments</c> text into the JSON object the tool is called with. Pure: it reads only the
    /// binding scope, so the orchestrator can call it inside RunTask and replay it to the same answer.
    /// </summary>
    /// <param name="argumentLines">One <c>name = value</c> per line (same syntax as the transform node's Fields).</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="argumentsJson">The JSON object on success.</param>
    /// <param name="error">An author-readable reason on failure (never a value).</param>
    /// <param name="cache">The parse cache of the enclosing resolution, or null to use one private to this call.</param>
    /// <returns>True when every line parsed and every binding resolved.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the lines (duplicates, bad names and more than <see cref="MaxToolArguments"/> are refused).
    /// 2. A value that is exactly one binding keeps its JSON type; a literal true, false or plain number keeps its type;
    ///    anything else is text (with any bindings interpolated). A credential asset is refused by the resolver.
    /// 3. Write the members in line order as one JSON object.
    /// </remarks>
    public static bool TryBuildToolArguments(string argumentLines, BindingScope scope, out string argumentsJson, out string error, BindingParseCache? cache = null)
    {
        argumentsJson = "{}";
        using var owned = cache is null ? new BindingParseCache() : null;
        cache ??= owned!;
        if (!TryParseTransformFields(argumentLines, out var fields, out error))
        {
            return false;
        }

        if (fields.Count > MaxToolArguments)
        {
            error = $"A tool.run node may define at most {MaxToolArguments} arguments.";
            return false;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, expression) in fields)
            {
                string json;
                if (!BindingTemplate.ContainsBinding(expression) && IsPlainJsonScalar(expression))
                {
                    json = expression;
                }
                else if (!BindingResolver.TryResolveJson(expression, scope, out json, out var fieldError, cache))
                {
                    error = $"Argument '{name}': {fieldError}";
                    return false;
                }

                writer.WritePropertyName(name);
                using var value = JsonDocument.Parse(json);
                value.RootElement.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        argumentsJson = Encoding.UTF8.GetString(stream.ToArray());
        error = string.Empty;
        return true;
    }

    /// <summary>True for the literals true, false or a plain decimal number such as 5, -2 or 3.14 (no leading zeros, no exponent).</summary>
    /// <param name="text">The literal text.</param>
    private static bool IsPlainJsonScalar(string text) =>
        text is "true" or "false" || System.Text.RegularExpressions.Regex.IsMatch(text, @"^-?(0|[1-9][0-9]{0,14})(\.[0-9]{1,15})?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    /// <summary>True for a field name a transform may set. Limited to plain names so a field can later be referenced by a binding.</summary>
    private static bool IsValidFieldName(string name) =>
        name.Length > 0 && !char.IsDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>
    /// Runs a transform node: builds a JSON object from its fields. A field whose value is exactly one
    /// binding keeps the JSON type of what it points at; anything else is a string.
    /// </summary>
    /// <param name="properties">The node's properties (<c>Fields</c>, optional <c>Mode</c> = replace|merge).</param>
    /// <param name="previousOutputJson">The previous node's output, used by merge mode.</param>
    /// <param name="scope">What bindings may read.</param>
    /// <param name="outputJson">The new object.</param>
    /// <param name="fieldCount">How many fields were set (for a value-free summary).</param>
    /// <param name="error">Why it failed.</param>
    public static bool TryExecuteTransform(
        IReadOnlyDictionary<string, string> properties,
        string? previousOutputJson,
        BindingScope scope,
        out string outputJson,
        out int fieldCount,
        out string error)
    {
        outputJson = "{}";
        fieldCount = 0;

        properties.TryGetValue("Fields", out var fieldsText);
        if (string.IsNullOrWhiteSpace(fieldsText))
        {
            error = "A transform node needs at least one field in 'Fields'.";
            return false;
        }

        var mode = properties.TryGetValue("Mode", out var m) && !string.IsNullOrWhiteSpace(m) ? m.Trim().ToLowerInvariant() : "replace";
        if (mode is not ("replace" or "merge"))
        {
            error = $"A transform node's 'Mode' must be 'replace' or 'merge', but was '{m}'.";
            return false;
        }

        if (!TryParseTransformFields(fieldsText, out var fields, out error))
        {
            return false;
        }

        if (fields.Count == 0)
        {
            error = "A transform node needs at least one field in 'Fields'.";
            return false;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();

            var names = fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            if (mode == "merge" && !string.IsNullOrWhiteSpace(previousOutputJson))
            {
                JsonDocument previous;
                try
                {
                    previous = JsonDocument.Parse(previousOutputJson);
                }
                catch (JsonException)
                {
                    error = "Mode 'merge' needs the previous node's output to be a JSON object, but it is not valid JSON.";
                    return false;
                }

                using (previous)
                {
                    if (previous.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        error = "Mode 'merge' needs the previous node's output to be a JSON object.";
                        return false;
                    }

                    foreach (var property in previous.RootElement.EnumerateObject().Where(p => !names.Contains(p.Name)))
                    {
                        property.WriteTo(writer);
                    }
                }
            }

            foreach (var (name, expression) in fields)
            {
                if (!BindingResolver.TryResolveJson(expression, scope, out var json, out var fieldError))
                {
                    error = $"Field '{name}': {fieldError}";
                    return false;
                }

                writer.WritePropertyName(name);
                using var value = JsonDocument.Parse(json);
                value.RootElement.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        outputJson = Encoding.UTF8.GetString(stream.ToArray());
        fieldCount = fields.Count;
        error = string.Empty;
        return true;
    }
}
