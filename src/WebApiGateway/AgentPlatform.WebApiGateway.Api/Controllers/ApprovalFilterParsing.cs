// File: ApprovalFilterParsing.cs
// Small parsers shared by the approvals list route and the approvals summary route for the optional narrowing parameters (sla, since). Kept in one place so a
// card on the summary and the list it opens read the same words the same way. Bad input is a 400 at the route, never a silent default.

using AgentPlatform.WebApiGateway.Application.Interfaces;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Parses the approvals list and summary narrowing parameters.</summary>
internal static class ApprovalFilterParsing
{
    /// <summary>The oldest "since" instant accepted (a week start is at most about 8 days back; a month is generous).</summary>
    private static readonly TimeSpan MaxLookBack = TimeSpan.FromDays(35);

    /// <summary>Parses the sla parameter.</summary>
    /// <param name="value">Null or empty (none), "overdue" or "due24h" (case-insensitive).</param>
    /// <param name="sla">The window.</param>
    /// <returns>True when the value is understood.</returns>
    public static bool TrySla(string? value, out ApprovalSlaWindow sla)
    {
        switch (value?.ToLowerInvariant())
        {
            case null:
            case "":
                sla = ApprovalSlaWindow.None;
                return true;
            case "overdue":
                sla = ApprovalSlaWindow.Overdue;
                return true;
            case "due24h":
                sla = ApprovalSlaWindow.DueSoon;
                return true;
            default:
                sla = ApprovalSlaWindow.None;
                return false;
        }
    }

    /// <summary>Parses the since parameter: an ISO 8601 instant (the client's local Monday 00:00 sent as UTC).</summary>
    /// <param name="value">The text; null or empty means not given.</param>
    /// <param name="since">The UTC instant, or null when not given.</param>
    /// <returns>True when absent or valid: parseable, not more than a day in the future and not older than 35 days.</returns>
    /// <remarks>Steps: parse as a date-time offset (no offset means UTC); convert to UTC; reject a future or very old instant so the parameter cannot be used to scan all history.</remarks>
    public static bool TrySince(string? value, out DateTime? since)
    {
        since = null;
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        if (!DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return false;
        }

        var utc = parsed.UtcDateTime;
        var now = DateTime.UtcNow;
        if (utc > now.AddDays(1) || utc < now - MaxLookBack)
        {
            return false;
        }

        since = utc;
        return true;
    }
}
