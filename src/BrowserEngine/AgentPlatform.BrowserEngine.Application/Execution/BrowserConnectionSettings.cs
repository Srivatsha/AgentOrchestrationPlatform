// File: BrowserConnectionSettings.cs
// What a Browser connection revision says about a session (threat model 7.7): the start URL (the revision's base URL), the outbound host list, the session mode and
// whether downloads are on. In this part the host list and mode are read from the revision's parameters object ("outboundHosts": [...], "sessionMode": "perRun" or
// "perNode"); part 2 adds the schema, evidence settings and the credential scope's allowed hosts. The start host is ALWAYS part of the outbound list. The settings are
// parsed FAIL CLOSED: an unparsable base URL or parameters object is a refusal, never a default that opens the network. Deny by default: a revision that lists no host
// has only its start host. SE-D03 (build-destination-simplification): the outbound host list is DEPRECATED and IGNORED by the egress policy (pages may reach any address except the
// fixed protections; network egress is the enterprise network's job). It is still parsed (fail closed on a malformed value) so existing revisions stay valid.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;

namespace AgentPlatform.BrowserEngine.Application.Execution;

/// <summary>The settings of one Browser connection revision.</summary>
/// <param name="StartUrl">The revision's base URL (the connection's own start page).</param>
/// <param name="StartHost">The normalised host of the start URL.</param>
/// <param name="OutboundHosts">Deprecated and ignored (SE-D03): the start host plus the listed hosts, still parsed so existing revisions stay valid; no egress decision reads it.</param>
/// <param name="Mode">Per run (default) or per node.</param>
/// <param name="AcceptDownloads">Whether downloads are on (default false).</param>
/// <param name="Evidence">The evidence settings (BE-C32): screenshot on failure (on), per step (off), trace (off).</param>
public sealed record BrowserConnectionSettings(string StartUrl, string StartHost, IReadOnlyList<string> OutboundHosts, BrowserSessionMode Mode, bool AcceptDownloads, BrowserEvidenceSettings Evidence)
{
    private const int MaxHosts = 50;

    /// <summary>Parses the settings of a revision.</summary>
    /// <param name="baseUrl">The revision's base URL.</param>
    /// <param name="parametersJson">The revision's parameters object text.</param>
    /// <param name="settings">The settings on success.</param>
    /// <returns>True when both parse; false means the caller refuses DEFINITION_INVALID.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The base URL must be an absolute http(s) URL with a valid name host (BrowserUrlNormaliser); an address literal is refused.
    /// 2. The parameters must be a JSON object (or empty); outboundHosts must be an array of at most 50 host strings, each an exact name or a leading-dot suffix.
    /// 3. The start host is added to the list; sessionMode must be perRun or perNode when present.
    /// </remarks>
    public static bool TryParse(string? baseUrl, string? parametersJson, out BrowserConnectionSettings settings)
    {
        settings = null!;
        if (!BrowserUrlNormaliser.TryNormaliseUrl(baseUrl, out var start) || start.Host.Kind != HostKind.Name)
        {
            return false;
        }

        var hosts = new List<string> { start.Host.Text };
        var mode = BrowserSessionMode.PerRun;
        var downloads = false;
        var onFailure = true;
        var perStep = false;
        var trace = false;
        if (!string.IsNullOrWhiteSpace(parametersJson))
        {
            JsonObject? parameters;
            try
            {
                parameters = JsonNode.Parse(parametersJson, null, new JsonDocumentOptions { MaxDepth = 8 }) as JsonObject;
            }
            catch (JsonException)
            {
                return false;
            }

            if (parameters is null)
            {
                return false;
            }

            if (parameters["outboundHosts"] is { } listed)
            {
                if (listed is not JsonArray array || array.Count > MaxHosts)
                {
                    return false;
                }

                foreach (var item in array)
                {
                    if (item is not JsonValue value || !value.TryGetValue<string>(out var entry) || string.IsNullOrWhiteSpace(entry) || entry.Length > 253 || entry.Contains('*'))
                    {
                        return false;
                    }

                    hosts.Add(entry.Trim());
                }
            }

            if (parameters["sessionMode"] is { } modeNode)
            {
                var text = modeNode is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                if (text is "perNode" or "node")
                {
                    mode = BrowserSessionMode.PerNode;
                }
                else if (text is not ("perRun" or "run"))
                {
                    return false;
                }
            }

            if (parameters["acceptDownloads"] is JsonValue downloadsNode && downloadsNode.TryGetValue<bool>(out var accept))
            {
                downloads = accept;
            }

            if (!ReadFlag(parameters, "screenshotOnFailure", ref onFailure) || !ReadFlag(parameters, "screenshotPerStep", ref perStep) || !ReadFlag(parameters, "trace", ref trace))
            {
                return false; // a flag that is not a boolean fails closed
            }
        }

        settings = new BrowserConnectionSettings(baseUrl!.Trim(), start.Host.Text, hosts, mode, downloads, new BrowserEvidenceSettings(onFailure, perStep, trace));
        return true;
    }

    /// <summary>Reads an optional boolean property; false means the property exists but is not a boolean.</summary>
    private static bool ReadFlag(JsonObject parameters, string name, ref bool value)
    {
        if (!parameters.TryGetPropertyValue(name, out var node) || node is null)
        {
            return true;
        }

        if (node is JsonValue v && v.TryGetValue<bool>(out var flag))
        {
            value = flag;
            return true;
        }

        return false;
    }
}
