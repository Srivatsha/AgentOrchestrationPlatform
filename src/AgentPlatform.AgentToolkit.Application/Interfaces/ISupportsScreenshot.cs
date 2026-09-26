// File: ISupportsScreenshot.cs
// Optional capability marker interface, verbatim from component-technical-specification.md
// §10. No connector built in this pass implements it (the HTTP/API connector has no visual
// surface to capture) - it is still defined here per the chunk's Deliverables, since a future
// web/thick-client connector needs it to exist as a stable contract from day one.

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>
/// Optional capability — implemented only by connectors that can produce visual evidence (e.g.
/// a browser-automation or thick-client connector). A connector's
/// <see cref="Domain.Entities.ConnectorDefinition.SupportsScreenshot"/> catalog flag should
/// agree with whether its runtime type actually implements this interface — kept in sync by
/// convention at registration time (see <c>ConnectorRegistrationService</c>).
/// </summary>
public interface ISupportsScreenshot
{
    /// <summary>Captures a still image of the connector's current target state.</summary>
    /// <returns>The captured image bytes (format is connector-specific, e.g. PNG).</returns>
    Task<byte[]> CaptureScreenshotAsync();
}
