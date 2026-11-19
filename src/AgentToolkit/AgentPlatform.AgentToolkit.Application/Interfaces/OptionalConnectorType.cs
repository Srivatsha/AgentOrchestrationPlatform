// File: OptionalConnectorType.cs
// Marks a connector type whose engine a Runner may legitimately NOT run (build-browser-engine): the Browser engine is off by default and needs installed browsers, so a Runner
// without it must not log an Error at every start for the BrowserAutomation manifest it carries. The startup catalog registration skips a manifest whose type is optional and
// not reported by the registry (an Information line, never a failed state) and still treats every other missing runtime as the configuration error it is. The catalog rows of a
// skipped connector are left exactly as they were.

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>A connector type that may be absent from a Runner without that being a fault.</summary>
/// <param name="ConnectorType">The connector type, for example BrowserAutomation.</param>
public sealed record OptionalConnectorType(string ConnectorType);
