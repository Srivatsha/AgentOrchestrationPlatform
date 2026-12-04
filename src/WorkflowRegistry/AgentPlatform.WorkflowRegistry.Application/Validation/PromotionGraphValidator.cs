// File: PromotionGraphValidator.cs
// The server-side gate on promotion. Studio's validator only advises: autosave stores incomplete
// graphs on purpose, and anything can call the promote endpoint directly. So the rules that decide
// whether a version may run are enforced here, whatever the client did.
//
// Deliberately mirrors the frontend's GraphValidator.ts, cycleExitRule.ts and each node type's
// required fields, because the Registry has no node-type catalog of its own to read them from. If
// a node type changes in one place it must change in the other. The cost of drifting is bounded in
// one direction: an unknown node type here is refused, never waved through.
//
// Structure (start node, dangling edges, reachability) is not rechecked: WorkflowGraphDocument cannot
// be constructed without it. Bindings are not checked either: a binding's target can only be judged
// with the Runner's rules, and an unresolved one fails its node with a clear message at run time.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;

namespace AgentPlatform.WorkflowRegistry.Application.Validation;

/// <summary>Decides whether a graph is fit to be promoted.</summary>
public static class PromotionGraphValidator
{
    /// <summary>The node property declaring an explicit cap on a loop. Matches MAX_ITERATIONS_PROPERTY_KEY in the frontend.</summary>
    private const string MaxIterationsKey = "MaxIterations";

    /// <summary>The node type that ends a run.</summary>
    private const string TerminalNodeType = "terminal";

    /// <summary>The node type whose own item limit bounds the loop it forms with its body.</summary>
    private const string ForEachNodeType = "loop.foreach";

    /// <summary>The Add to queue node type.</summary>
    private const string QueueAddNodeType = "queue.add_item";

    /// <summary>The Read queue items node type.</summary>
    private const string QueueReadNodeType = "queue.read_items";

    /// <summary>Every node type that can run, with the properties it can't run without.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> RequiredPropertiesByNodeType = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["agent.invoke"] = new[] { "AgentId", "AgentVersionId" },
        // build-router-step (17.1a): the pin only; the lines and the required fallback are reported with their own codes by RouterRules (ROUTER_FALLBACK_MISSING and the rest), so a missing one is not also a generic missing property.
        [RouterRules.RouterNodeType] = new[] { "AgentId", "AgentVersionId" },
        ["approval.human"] = new[] { "AssigneeRule", "SlaWindowMinutes" },
        ["decision"] = new[] { "Field", "Operator", "ExpectedValue" },
        ["harness.turn"] = new[] { "SystemInstructions" },
        ["loop.foreach"] = Array.Empty<string>(),
        ["notify.webhook"] = new[] { "WebhookUrl", "Message" },
        ["parallel.fork"] = Array.Empty<string>(),
        ["parallel.join"] = Array.Empty<string>(),
        [TerminalNodeType] = Array.Empty<string>(),
        // Url is required only for the HttpApi request operation; see CheckToolkitNodes.
        ["toolkit.http"] = Array.Empty<string>(),
        [CredentialScopeDeriver.ToolRunNodeType] = new[] { "ToolId", "ToolVersionId" },
        // build-tabular-file-reading: Read table needs the file to read (Studio's readTableNodeType mirrors this).
        ["file.read_table"] = new[] { "ArtifactId" },
        // build-send-email-step: Send email needs the connection to send from, a To address and a subject (Studio's emailSendNodeType mirrors this).
        [CredentialScopeDeriver.EmailSendNodeType] = new[] { "ConnectionId", "To", "Subject" },
        ["transform.set"] = new[] { "Fields" },
        // build-calculate-step: Calculate needs its lines (see CalculateRules for what is checked beyond presence).
        [CalculateRules.CalculateNodeType] = new[] { "Values" },
        // Agent contracts (ADR 0002): a deterministic JSON mapping (see AgentContractRules for what is checked beyond presence).
        ["data.transform"] = new[] { "Mapping" },
        // build-queue-dispatch (queue step 13): both queue steps need their pinned queue; CheckQueueNodes also requires it to be a well-formed GUID of a queue in the workflow's own project.
        [QueueAddNodeType] = new[] { "QueueId", "Content" },
        [QueueReadNodeType] = new[] { "QueueId" },
        ["wait.timer"] = new[] { "Duration" },
        ["workflow.call"] = new[] { "TargetWorkflowId" },
    };

    /// <summary>Checks a graph against every promotion rule, returning all the problems rather than stopping at the first.</summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="allowedScopes">The credential scopes a workflow may use, from <c>registry.AllowedCredentialScopes</c>.</param>
    /// <param name="queuesOfWorkflowProject">The ids of the queues of the workflow's own project that the graph's queue steps name (build-queue-dispatch); null means none was found, so a queue step is refused.</param>
    /// <param name="capabilityPairs">The Active credential pair of each connection the pinned agents' capabilities (and their callees') name; their scopes are checked against the allowed list like a tool's.</param>
    /// <returns>The blocking problems; empty if the graph may be promoted.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Require a terminal node, since a run must have a defined way to end.
    /// 2. Refuse unknown node types, and known ones missing a required property.
    /// 3. Refuse any loop with no way out (see <see cref="CheckCycles"/>).
    /// 4. Refuse any credential scope that isn't on the allowed list.
    /// 5. Agent contracts (ADR 0002): AGENT_INPUT_MISMATCH for an agent node whose InputBindings do not fit its pinned version's input schema, and the
    ///    data.transform mapping rules (see <see cref="AgentContractRules"/>).
    /// </remarks>
    public static IReadOnlyList<PromotionIssue> Validate(
        WorkflowGraphDocument graph,
        IReadOnlyCollection<(string TargetType, string ScopeName)> allowedScopes,
        IReadOnlyDictionary<Guid, ResolvedAgentPin>? agentPins = null,
        IReadOnlyDictionary<string, ToolkitNodeAvailability>? toolkitNodes = null,
        IReadOnlyDictionary<Guid, ResolvedToolPin>? toolRunPins = null,
        Guid? workflowProjectId = null,
        IReadOnlyDictionary<Guid, (string TargetType, string ScopeName)>? mailboxPairs = null,
        IReadOnlyCollection<Guid>? queuesOfWorkflowProject = null,
        IReadOnlyDictionary<Guid, (string TargetType, string ScopeName)>? capabilityPairs = null)
    {
        var issues = new List<PromotionIssue>();

        if (!graph.Nodes.Any(n => n.NodeType == TerminalNodeType))
        {
            issues.Add(new PromotionIssue("NO_TERMINAL_NODE", "It has no end node, so a run could never reach a defined end."));
        }

        foreach (var node in graph.Nodes)
        {
            if (!RequiredPropertiesByNodeType.TryGetValue(node.NodeType, out var required))
            {
                issues.Add(new PromotionIssue("UNKNOWN_NODE_TYPE", $"{Name(node)} has an unknown type '{node.NodeType}'.", node.NodeId));
                continue;
            }

            // build-calculate-step: a decision that compares with another value from the run (CompareWithBinding) needs no fixed ExpectedValue.
            foreach (var key in required.Where(k => (!node.Properties.TryGetValue(k, out var value) || string.IsNullOrWhiteSpace(value)) && !(k == "ExpectedValue" && CalculateRules.UsesCompareWith(node))))
            {
                issues.Add(new PromotionIssue("MISSING_REQUIRED_PROPERTY", $"{Name(node)} is missing '{key}'.", node.NodeId));
            }
        }

        issues.AddRange(CheckCycles(graph));
        issues.AddRange(CheckAgentPins(graph, agentPins));
        issues.AddRange(CheckToolkitNodes(graph, toolkitNodes));
        issues.AddRange(CheckToolRunNodes(graph, toolRunPins, workflowProjectId));
        issues.AddRange(CheckQueueNodes(graph, queuesOfWorkflowProject));
        issues.AddRange(CheckQueueStepProperties(graph));
        // Agent contracts (ADR 0002): typed agent inputs against the pinned versions' input schemas (AGENT_INPUT_MISMATCH) and data.transform mappings.
        issues.AddRange(AgentContractRules.CheckAgentInputs(graph, agentPins));
        issues.AddRange(AgentContractRules.CheckTransformNodes(graph));
        // build-calculate-step: every Calculate line parsed by the shared expression engine, and the Decision's compare-with binding.
        issues.AddRange(CalculateRules.CheckCalculateNodes(graph));
        issues.AddRange(CalculateRules.CheckDecisionCompareWith(graph));
        // build-router-step (17.1a): lines, the required fallback, the connections they sit on and the pinned agent's Classifier / Router shape.
        issues.AddRange(RouterRules.CheckRouterNodes(graph, agentPins));

        foreach (var node in graph.Nodes)
        {
            foreach (var key in ArtifactBindingRule.Refused(node.NodeType, node.Properties))
            {
                issues.Add(new PromotionIssue(ArtifactBindingRule.NotSupportedCode, $"{Name(node)} uses an artifact reference in '{key}', which this node type does not accept.", node.NodeId));
            }
        }

        foreach (var node in graph.Nodes.Where(n => n.NodeType == CredentialScopeDeriver.EmailSendNodeType))
        {
            // build-send-email-step: the connection must be one GUID and the format plain or html; an invalid value would only fail at run time.
            if (node.Properties.TryGetValue("ConnectionId", out var connectionText) && !string.IsNullOrWhiteSpace(connectionText) && !Guid.TryParse(connectionText, out _))
            {
                issues.Add(new PromotionIssue("EMAIL_CONNECTION_INVALID", $"{Name(node)} has a connection that is not an id. Pick the mailbox connection again.", node.NodeId));
            }

            if (node.Properties.TryGetValue("Format", out var format) && !string.IsNullOrWhiteSpace(format) && !string.Equals(format.Trim(), "plain", StringComparison.OrdinalIgnoreCase) && !string.Equals(format.Trim(), "html", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new PromotionIssue("EMAIL_FORMAT_INVALID", $"{Name(node)} has a format that is neither plain nor html.", node.NodeId));
            }
        }

        foreach (var (targetType, scopeName) in CredentialScopeDeriver.Derive(graph, agentPins, toolRunPins, mailboxPairs, capabilityPairs))
        {
            // CC-F10: a scope name the Credential Broker would always refuse cannot be declared (one shared rule, clear error).
            if (!AgentPlatform.AgentCatalog.Domain.Rules.CredentialScopeNameRule.IsValid(scopeName))
            {
                issues.Add(new PromotionIssue("SCOPE_NAME_INVALID", $"It asks for credential scope name '{scopeName}'. " + AgentPlatform.AgentCatalog.Domain.Rules.CredentialScopeNameRule.Description));
            }
            else if (!allowedScopes.Contains((targetType, scopeName)))
            {
                issues.Add(new PromotionIssue("SCOPE_NOT_ALLOWED", $"It asks for credential scope '{targetType} / {scopeName}', which isn't on the allowed list."));
            }
        }

        return issues;
    }

    /// <summary>
    /// Checks the queue steps (build-queue-dispatch, threat note QD-C20 and amendment QD-A10): the pinned QueueId must be a well-formed GUID and a queue of the workflow's own project.
    /// </summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="queuesOfWorkflowProject">The queue ids of the workflow's project that exist (null: none).</param>
    /// <returns>One issue per queue step that fails.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For each queue.add_item and queue.read_items node, parse QueueId as a GUID (a missing one is already MISSING_REQUIRED_PROPERTY); a value that is not one GUID, or contains a binding, is QUEUE_ID_INVALID.
    /// 2. A well-formed id that is not among the project's queues is QUEUE_NOT_IN_PROJECT. This check is REQUIRED, not conditional: without the lookup result every queue step is refused.
    /// </remarks>
    private static IEnumerable<PromotionIssue> CheckQueueNodes(WorkflowGraphDocument graph, IReadOnlyCollection<Guid>? queuesOfWorkflowProject)
    {
        foreach (var node in graph.Nodes.Where(n => n.NodeType is QueueAddNodeType or QueueReadNodeType))
        {
            if (!node.Properties.TryGetValue("QueueId", out var text) || string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (!Guid.TryParseExact(text.Trim(), "D", out var queueId) || queueId == Guid.Empty)
            {
                yield return new PromotionIssue("QUEUE_ID_INVALID", $"{Name(node)} has a QueueId that is not one queue id.", node.NodeId);
            }
            else if (queuesOfWorkflowProject is null || !queuesOfWorkflowProject.Contains(queueId))
            {
                // The text matches the Studio warning (owner-approved mockup): one plain sentence, naming what to do.
                yield return new PromotionIssue("QUEUE_NOT_IN_PROJECT", "The saved work queue isn't in this project. Choose a work queue of this project before promoting.", node.NodeId);
            }
        }
    }

    /// <summary>
    /// Checks the new properties of the work queue steps and the End step (build-queue-dispatch, owner decisions of 2026-11-28). Mirrors what the Runner enforces at run time so a bad value is refused at promotion.
    /// </summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <returns>One issue per problem; a message names the property and never a value.</returns>
    /// <remarks>
    /// Steps:
    /// 1. queue.add_item: Mode is single or bulk (blank is single); Content is required in both modes (the table above); in bulk mode Rows is required, OnDuplicate is skip or fail and MaxRows is a whole number 1 to 500.
    /// 2. queue.add_item and terminal: ReportingFields, when set, is a JSON list of at most 30 objects with exactly name, type and value; names are letters, digits and underscore (1 to 64) and unique ignoring case; type is text, number, date or boolean.
    /// 3. terminal: ReasonCode, when set, is 1 to 50 capital letters, digits and underscores (and holds no binding); ErrorMessage, when set and free of bindings, is at most 500 characters.
    /// </remarks>
    private static IEnumerable<PromotionIssue> CheckQueueStepProperties(WorkflowGraphDocument graph)
    {
        foreach (var node in graph.Nodes)
        {
            var properties = node.Properties;
            if (node.NodeType == QueueAddNodeType)
            {
                var mode = Trimmed(properties, "Mode");
                if (mode is not null && mode is not ("single" or "bulk"))
                {
                    yield return new PromotionIssue("QUEUE_MODE_INVALID", $"{Name(node)} has a Mode that is not single or bulk.", node.NodeId);
                }

                if (mode == "bulk")
                {
                    if (Trimmed(properties, "Rows") is null)
                    {
                        yield return new PromotionIssue("QUEUE_ROWS_REQUIRED", $"{Name(node)} adds in bulk but has no Rows. Bind Rows to a list, for example the rows of a Read table step.", node.NodeId);
                    }

                    var onDuplicate = Trimmed(properties, "OnDuplicate");
                    if (onDuplicate is not null && onDuplicate is not ("skip" or "fail"))
                    {
                        yield return new PromotionIssue("QUEUE_ON_DUPLICATE_INVALID", $"{Name(node)} has an OnDuplicate that is not skip or fail.", node.NodeId);
                    }

                    var maxRows = Trimmed(properties, "MaxRows");
                    if (maxRows is not null && (!int.TryParse(maxRows, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var rows) || rows < 1 || rows > 500))
                    {
                        yield return new PromotionIssue("QUEUE_MAX_ROWS_INVALID", $"{Name(node)} has a MaxRows that is not a whole number from 1 to 500.", node.NodeId);
                    }
                }
            }

            if (node.NodeType is QueueAddNodeType or TerminalNodeType && Trimmed(properties, "ReportingFields") is { } fields && !ReportingFieldsAreWellFormed(fields))
            {
                yield return new PromotionIssue("QUEUE_FIELDS_INVALID", $"{Name(node)} has Reporting fields that are not valid: use a list of at most 30 entries with a name (letters, digits and underscore, no repeats), a type (text, number, date or boolean) and a value.", node.NodeId);
            }

            if (node.NodeType == TerminalNodeType)
            {
                var reason = Trimmed(properties, "ReasonCode");
                if (reason is not null && (reason.Length > 50 || !reason.All(c => (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_')))
                {
                    yield return new PromotionIssue("TERMINAL_REASON_CODE_INVALID", $"{Name(node)} has a Reason code that is not 1 to 50 capital letters, digits and underscores.", node.NodeId);
                }

                var message = Trimmed(properties, "ErrorMessage");
                if (message is not null && !message.Contains("{{", StringComparison.Ordinal) && message.Length > 500)
                {
                    yield return new PromotionIssue("TERMINAL_ERROR_MESSAGE_TOO_LONG", $"{Name(node)} has an Error message longer than 500 characters.", node.NodeId);
                }
            }
        }
    }

    /// <summary>Returns a property's trimmed text, or null when it is missing or blank.</summary>
    private static string? Trimmed(IReadOnlyDictionary<string, string> properties, string key) =>
        properties.TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    /// <summary>True when the text is a JSON list of at most 30 { name, type, value } entries with safe unique names and a known type.</summary>
    private static bool ReportingFieldsAreWellFormed(string text)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array || document.RootElement.GetArrayLength() > 30)
            {
                return false;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != System.Text.Json.JsonValueKind.Object)
                {
                    return false;
                }

                string? name = null, type = null;
                var hasValue = false;
                foreach (var member in entry.EnumerateObject())
                {
                    switch (member.Name)
                    {
                        case "name" when member.Value.ValueKind == System.Text.Json.JsonValueKind.String:
                            name = member.Value.GetString();
                            break;
                        case "type" when member.Value.ValueKind == System.Text.Json.JsonValueKind.String:
                            type = member.Value.GetString();
                            break;
                        case "value":
                            hasValue = true;
                            break;
                        default:
                            return false;
                    }
                }

                if (name is null || type is null || !hasValue || name.Length is < 1 or > 64 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') || !seen.Add(name)
                    || !(type.ToLowerInvariant() is "text" or "number" or "date" or "boolean"))
                {
                    return false;
                }
            }

            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks every toolkit.http node's connector and operation against the operations catalog, and requires Url only for HttpApi request.
    /// </summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="toolkitNodes">What the catalog says per toolkit.http node id (from the resolver); null when the caller did not resolve it, in which case only the Url rule applies, as before.</param>
    /// <returns>One issue per problem.</returns>
    /// <remarks>
    /// Steps:
    /// 1. When the catalog facts are present and refuse the node, report CONNECTOR_NOT_AVAILABLE or OPERATION_NOT_AVAILABLE (the same codes as agent tool pins).
    /// 2. Require Url when the node is the HttpApi request operation. Without catalog facts, a node with no ConnectorType (or HttpApi) and no key or key request is treated
    ///    as that operation, which is exactly the rule before this check existed. A refused node is not also reported for a missing Url.
    /// </remarks>
    private static IEnumerable<PromotionIssue> CheckToolkitNodes(WorkflowGraphDocument graph, IReadOnlyDictionary<string, ToolkitNodeAvailability>? toolkitNodes)
    {
        foreach (var node in graph.Nodes.Where(n => n.NodeType == "toolkit.http"))
        {
            ToolkitNodeAvailability? facts = null;
            toolkitNodes?.TryGetValue(node.NodeId, out facts);

            if (facts?.RefusalCode is { } code)
            {
                yield return code == "CONNECTOR_NOT_AVAILABLE"
                    ? new PromotionIssue(code, $"{Name(node)} uses connector '{facts.ConnectorType}', which has no available operation: no runtime has registered it on this platform.", node.NodeId)
                    : new PromotionIssue("OPERATION_NOT_AVAILABLE", $"{Name(node)} uses operation '{facts.EffectiveOperationKey ?? "(none chosen)"}' of connector '{facts.ConnectorType}', which is planned, unknown or an internal engine entry that cannot be chosen directly, and has no runtime for this node.", node.NodeId);
                continue;
            }

            if (facts is not null && !facts.IsHttpApiRequest)
            {
                // Available in the catalog, but only HttpApi request has a runtime (ConnectorOperationRule.HasRuntime, applied by the
                // resolver, exact and ordinal). Spelling variants such as "httpapi" or " request " land here: the case-insensitive SQL
                // lookup calls them Available, the run would refuse them, so promotion refuses them too.
                yield return new PromotionIssue("OPERATION_NOT_AVAILABLE", $"{Name(node)} uses operation '{facts.EffectiveOperationKey ?? "(none chosen)"}' of connector '{facts.ConnectorType}', which has no runtime on this platform: only the HttpApi 'request' operation can run.", node.NodeId);
                continue;
            }

            node.Properties.TryGetValue("ConnectorType", out var connectorType);
            node.Properties.TryGetValue("ConnectorOperationKey", out var operationKey);
            // Without catalog facts (callers that did not resolve them) the same exact rule applies to the raw properties.
            var isRequest = facts?.IsHttpApiRequest
                ?? ((string.IsNullOrWhiteSpace(connectorType) || connectorType == "HttpApi") && (string.IsNullOrWhiteSpace(operationKey) || operationKey == "request"));
            if (isRequest && (!node.Properties.TryGetValue("Url", out var url) || string.IsNullOrWhiteSpace(url)))
            {
                yield return new PromotionIssue("MISSING_REQUIRED_PROPERTY", $"{Name(node)} is missing 'Url'.", node.NodeId);
            }
        }
    }

    /// <summary>
    /// Checks every tool.run node's pinned tool version against what the Agent Catalog says, for the workflow's own tenant and project
    /// (build-run-tool-step). The refusal codes are the ones an agent's pinned tools already use, so a tool is judged identically whether a
    /// model or a Run tool step reaches it.
    /// </summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="toolPins">The tool versions resolved for this tenant, keyed by tool version id; a pin absent from it is missing or belongs to another tenant (null: nothing was resolved, every pin is then reported not found).</param>
    /// <param name="workflowProjectId">The workflow's project, or null for a workflow with none.</param>
    /// <returns>One issue per problem; nothing for a graph with no tool.run nodes.</returns>
    /// <remarks>
    /// Steps:
    /// 1. ToolVersionId (and ToolId, when given) must be literal GUIDs (a binding or the word latest is refused: a run never resolves latest); MaxRecords, when given, must be 1 to 1,000.
    /// 2. The version must exist for this tenant and be reachable: a project tool only from a workflow of that project (TOOL_VERSION_NOT_FOUND, the same answer as a missing one), and belong to the named ToolId.
    /// 3. It must be Published (TOOL_VERSION_NOT_PUBLISHED) and its tool not archived (TOOL_ARCHIVED).
    /// 4. Its connector operation must be able to run (CONNECTOR_NOT_AVAILABLE, or OPERATION_NOT_AVAILABLE when planned, internal or without a runtime), and for a definition tool its definition version
    ///    and connection must be usable (DEFINITION_VERSION_NOT_PUBLISHED, CONNECTION_ARCHIVED, CONNECTION_NOT_ACTIVE or CONNECTION_CHANGED).
    /// </remarks>
    private static IEnumerable<PromotionIssue> CheckToolRunNodes(WorkflowGraphDocument graph, IReadOnlyDictionary<Guid, ResolvedToolPin>? toolPins, Guid? workflowProjectId)
    {
        foreach (var node in graph.Nodes.Where(n => n.NodeType == CredentialScopeDeriver.ToolRunNodeType))
        {
            node.Properties.TryGetValue("ToolVersionId", out var versionText);
            node.Properties.TryGetValue("ToolId", out var toolText);
            if (node.Properties.TryGetValue("MaxRecords", out var maxText) && !string.IsNullOrWhiteSpace(maxText)
                && (!int.TryParse(maxText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var max) || max < 1 || max > 1000))
            {
                yield return new PromotionIssue("MAX_RECORDS_INVALID", $"{Name(node)} sets MaxRecords to something other than a whole number from 1 to 1,000.", node.NodeId);
            }

            if (string.IsNullOrWhiteSpace(versionText))
            {
                continue;
            }

            if (!Guid.TryParse(versionText, out var versionId) || (!string.IsNullOrWhiteSpace(toolText) && !Guid.TryParse(toolText, out _)))
            {
                yield return new PromotionIssue("TOOL_PIN_INVALID", $"{Name(node)} must pin an exact tool version (a GUID), not a binding or 'latest'.", node.NodeId);
                continue;
            }

            if (toolPins is null || !toolPins.TryGetValue(versionId, out var pin) || (pin.ProjectId is { } toolProject && toolProject != workflowProjectId))
            {
                yield return new PromotionIssue("TOOL_VERSION_NOT_FOUND", $"{Name(node)} pins a tool version that does not exist.", node.NodeId);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(toolText) && Guid.TryParse(toolText, out var toolId) && (pin.ToolId is not { } actualTool || toolId != actualTool))
            {
                yield return new PromotionIssue("TOOL_PIN_INVALID", $"{Name(node)} names a tool that the pinned version does not belong to.", node.NodeId);
            }

            if (!pin.IsPublished)
            {
                yield return new PromotionIssue("TOOL_VERSION_NOT_PUBLISHED", $"{Name(node)} uses tool '{pin.ToolName}', whose pinned version is not published.", node.NodeId);
            }

            if (pin.IsArchived)
            {
                yield return new PromotionIssue("TOOL_ARCHIVED", $"{Name(node)} uses tool '{pin.ToolName}', which has been archived. Pin a version of a current tool.", node.NodeId);
            }

            if (pin.OperationRefusalCode == "CONNECTOR_NOT_AVAILABLE")
            {
                yield return new PromotionIssue("CONNECTOR_NOT_AVAILABLE", $"{Name(node)} uses tool '{pin.ToolName}', whose connector has no available operation: no runtime has registered it on this platform.", node.NodeId);
            }
            else if (pin.IsOperationPlanned || pin.OperationRefusalCode is not null || !pin.HasRuntime)
            {
                yield return new PromotionIssue("OPERATION_NOT_AVAILABLE", $"{Name(node)} uses tool '{pin.ToolName}', whose connector operation '{pin.OperationKey}' is planned, internal or has no runtime on this platform.", node.NodeId);
            }

            if (pin.DefinitionRefusalCode is { } definitionCode)
            {
                yield return new PromotionIssue(definitionCode, $"{Name(node)} uses tool '{pin.ToolName}', whose connector definition or connection is not usable ({definitionCode}).", node.NodeId);
            }
        }
    }

    /// <summary>
    /// Checks every agent.invoke node's pin against what the Agent Catalog says, for the workflow's own tenant.
    /// </summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="agentPins">The pins resolved for this tenant, keyed by agent version id; a pin absent from it is missing or belongs to another tenant.</param>
    /// <returns>One issue per problem; nothing for a graph with no agent.invoke nodes.</returns>
    /// <remarks>
    /// Steps:
    /// 1. AgentVersionId must be a literal GUID (a binding or the word latest is refused: a run never resolves latest).
    /// 2. The version must exist for this tenant, be Published, belong to the named AgentId, and its agent must not be archived.
    /// 3. Every tool version it pins must resolve for this tenant (TOOL_VERSION_NOT_FOUND otherwise, compared against the pinned count), be Published (checked again because promotion is the last gate), and belong to a tool that is not archived (TOOL_ARCHIVED, amended 2026-11-12).
    /// The credential scopes the tools ask for are checked against the allowed list by the caller, using the same derivation the promote path declares.
    /// </remarks>
    private static IEnumerable<PromotionIssue> CheckAgentPins(WorkflowGraphDocument graph, IReadOnlyDictionary<Guid, ResolvedAgentPin>? agentPins)
    {
        foreach (var node in graph.Nodes.Where(n => n.NodeType == CredentialScopeDeriver.AgentInvokeNodeType))
        {
            node.Properties.TryGetValue("AgentVersionId", out var versionText);
            node.Properties.TryGetValue("AgentId", out var agentText);
            if (string.IsNullOrWhiteSpace(versionText))
            {
                continue;
            }

            if (!Guid.TryParse(versionText, out var versionId) || (!string.IsNullOrWhiteSpace(agentText) && !Guid.TryParse(agentText, out _)))
            {
                yield return new PromotionIssue("AGENT_PIN_INVALID", $"{Name(node)} must pin an exact agent version (a GUID), not a binding or 'latest'.", node.NodeId);
                continue;
            }

            if (agentPins is null || !agentPins.TryGetValue(versionId, out var pin))
            {
                yield return new PromotionIssue("AGENT_PIN_NOT_FOUND", $"{Name(node)} pins an agent version that does not exist.", node.NodeId);
                continue;
            }

            if (!pin.IsPublished)
            {
                yield return new PromotionIssue("AGENT_VERSION_NOT_PUBLISHED", $"{Name(node)} pins an agent version that is not published yet.", node.NodeId);
            }

            if (!string.IsNullOrWhiteSpace(agentText) && Guid.TryParse(agentText, out var agentId) && agentId != pin.AgentId)
            {
                yield return new PromotionIssue("AGENT_PIN_INVALID", $"{Name(node)} names an agent that the pinned version does not belong to.", node.NodeId);
            }

            if (pin.IsArchived)
            {
                yield return new PromotionIssue("AGENT_ARCHIVED", $"{Name(node)} pins a version of an agent that has been archived.", node.NodeId);
            }

            if (pin.PinnedToolCount is int pinnedCount && pinnedCount > pin.Tools.Count)
            {
                yield return new PromotionIssue("TOOL_VERSION_NOT_FOUND", $"{Name(node)} pins an agent version with a tool version that does not exist.", node.NodeId);
            }

            foreach (var tool in pin.Tools.Where(t => !t.IsPublished))
            {
                yield return new PromotionIssue("TOOL_VERSION_NOT_PUBLISHED", $"{Name(node)} uses tool '{tool.ToolName}', whose pinned version is not published.", node.NodeId);
            }

            foreach (var tool in pin.Tools.Where(t => t.IsOperationPlanned || t.OperationRefusalCode is not null))
            {
                // CONNECTOR_NOT_AVAILABLE: the connector has no Available operation at all. OPERATION_NOT_AVAILABLE: the operation is planned (the legacy flag counts as this).
                if (tool.OperationRefusalCode == "CONNECTOR_NOT_AVAILABLE")
                {
                    yield return new PromotionIssue("CONNECTOR_NOT_AVAILABLE", $"{Name(node)} uses tool '{tool.ToolName}', whose connector has no available operation: no runtime has registered it on this platform.", node.NodeId);
                }
                else
                {
                    yield return new PromotionIssue("OPERATION_NOT_AVAILABLE", $"{Name(node)} uses tool '{tool.ToolName}', whose connector operation '{tool.OperationKey}' is planned and has no runtime yet.", node.NodeId);
                }
            }

            foreach (var tool in pin.Tools.Where(t => t.DefinitionRefusalCode is not null))
            {
                // build-connector-framework (C19, C20, C26): a definition tool's definition version must be usable and its connection present,
                // not archived, active and unchanged (same credential pair). DEFINITION_VERSION_NOT_PUBLISHED, CONNECTION_ARCHIVED,
                // CONNECTION_NOT_ACTIVE or CONNECTION_CHANGED, resolved by the Catalog read the resolver already makes.
                yield return new PromotionIssue(tool.DefinitionRefusalCode!, $"{Name(node)} uses tool '{tool.ToolName}', whose connector definition or connection is not usable ({tool.DefinitionRefusalCode}).", node.NodeId);
            }

            foreach (var tool in pin.Tools.Where(t => t.IsArchived))
            {
                yield return new PromotionIssue("TOOL_ARCHIVED", $"{Name(node)} uses tool '{tool.ToolName}', which has been archived. Pin an agent version that uses a current tool.", node.NodeId);
            }
        }
    }

    /// <summary>
    /// Refuses a loop that could run forever. A loop passes if a member has a non-Always edge leaving
    /// it, holds a for-each (whose item limit bounds it), or declares a positive MaxIterations. The
    /// same reading as cycleExitRule.ts, whose header records why an escape edge counts even though
    /// it isn't literally "an edge in the cycle".
    /// </summary>
    /// <param name="graph">The graph to check.</param>
    /// <returns>One issue per loop with no way out.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Find every strongly-connected loop (<see cref="FindCycles"/>).
    /// 2. A loop is fine when an edge that is not Always leaves it (an escape).
    /// 3. Otherwise it is fine when a member is a for-each or declares a positive MaxIterations.
    /// 4. Otherwise report CYCLE_NO_EXIT at the loop's first member.
    /// </remarks>
    private static IEnumerable<PromotionIssue> CheckCycles(WorkflowGraphDocument graph)
    {
        foreach (var cycle in FindCycles(graph))
        {
            var hasEscape = graph.Edges.Any(e => cycle.Contains(e.FromNodeId) && !cycle.Contains(e.ToNodeId) && e.ConditionType != EdgeConditionType.Always);
            var members = graph.Nodes.Where(n => cycle.Contains(n.NodeId)).ToList();
            var isBounded = members.Any(n => n.NodeType == ForEachNodeType
                || (n.Properties.TryGetValue(MaxIterationsKey, out var cap) && int.TryParse(cap, out var value) && value > 0));

            if (!hasEscape && !isBounded)
            {
                var names = string.Join(", ", members.Select(Name));
                yield return new PromotionIssue("CYCLE_NO_EXIT", $"The loop through {names} has no way out: add a conditional edge leaving it, or set MaxIterations.", members[0].NodeId);
            }
        }
    }

    /// <summary>
    /// Finds every loop with Tarjan's strongly-connected-components algorithm, which reports which
    /// nodes are co-cyclic without enumerating every path through them (exponential in the worst case).
    /// Iterative, so the largest graph a save allows cannot overflow the stack.
    /// </summary>
    /// <param name="graph">The graph to search.</param>
    /// <returns>Each loop's node ids: a component of two or more nodes, or one node with an edge to itself.</returns>
    private static List<HashSet<string>> FindCycles(WorkflowGraphDocument graph)
    {
        var successors = graph.Nodes.ToDictionary(n => n.NodeId, _ => new List<string>(), StringComparer.Ordinal);
        foreach (var edge in graph.Edges)
        {
            successors[edge.FromNodeId].Add(edge.ToNodeId);
        }

        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var lowLink = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var cycles = new List<HashSet<string>>();
        var counter = 0;

        foreach (var root in graph.Nodes.Select(n => n.NodeId))
        {
            if (index.ContainsKey(root))
            {
                continue;
            }

            var work = new Stack<(string Node, int NextSuccessor)>();
            work.Push((root, 0));
            while (work.Count > 0)
            {
                var (node, next) = work.Pop();
                if (next == 0)
                {
                    index[node] = lowLink[node] = counter++;
                    stack.Push(node);
                    onStack.Add(node);
                }

                var nodeSuccessors = successors[node];
                if (next < nodeSuccessors.Count)
                {
                    work.Push((node, next + 1));
                    var successor = nodeSuccessors[next];
                    if (!index.ContainsKey(successor))
                    {
                        work.Push((successor, 0));
                    }
                    else if (onStack.Contains(successor))
                    {
                        lowLink[node] = Math.Min(lowLink[node], index[successor]);
                    }

                    continue;
                }

                if (work.Count > 0)
                {
                    var parent = work.Peek().Node;
                    lowLink[parent] = Math.Min(lowLink[parent], lowLink[node]);
                }

                if (lowLink[node] == index[node])
                {
                    var component = new HashSet<string>(StringComparer.Ordinal);
                    string member;
                    do
                    {
                        member = stack.Pop();
                        onStack.Remove(member);
                        component.Add(member);
                    }
                    while (member != node);

                    if (component.Count > 1 || nodeSuccessors.Contains(node))
                    {
                        cycles.Add(component);
                    }
                }
            }
        }

        return cycles;
    }

    /// <summary>Names a node the way its author sees it.</summary>
    /// <param name="node">The node.</param>
    /// <returns>Its display name in quotes, or its id if it has none.</returns>
    private static string Name(GraphNode node) => $"'{(string.IsNullOrWhiteSpace(node.DisplayName) ? node.NodeId : node.DisplayName)}'";
}
