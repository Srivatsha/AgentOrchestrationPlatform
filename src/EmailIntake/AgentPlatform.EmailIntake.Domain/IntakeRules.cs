// File: IntakeRules.cs
// The pure rules of an intake's settings (controls EI-C15, EI-C20, EI-C42): the folder name (at most 255 characters, no control, bidi or zero-width character, no
// IMAP wildcard * or %), the processed action (Keyword, or Move with a valid move folder different from the watched one), the poll interval floor (60 s, default
// 120 s), messages per cycle (1 to 50), and the convenience filters (from: an address or @domain, at most 254 characters; subject contains: at most 200 characters).
// The filters are NOT authentication: From is chosen by the sender (residual R-E2); they only decide which messages the intake picks up.

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>The settings of an intake as a person saves them.</summary>
/// <param name="Folder">The folder to watch.</param>
/// <param name="ProcessedAction">Keyword or Move.</param>
/// <param name="MoveFolder">The folder to move processed messages to (Move only), or null.</param>
/// <param name="FromFilter">An address or @domain, or null.</param>
/// <param name="SubjectContains">Subject text, or null.</param>
/// <param name="HasAttachment">True to pick up only messages with an attachment.</param>
/// <param name="PollIntervalSeconds">The poll interval.</param>
/// <param name="MaxMessagesPerCycle">Messages per cycle.</param>
public sealed record IntakeSettings(
    string Folder, string ProcessedAction, string? MoveFolder, string? FromFilter, string? SubjectContains, bool HasAttachment, int PollIntervalSeconds, int MaxMessagesPerCycle);

/// <summary>One problem with intake settings.</summary>
/// <param name="Code">The stable code.</param>
/// <param name="Field">The field it concerns.</param>
public sealed record IntakeRuleProblem(string Code, string Field);

/// <summary>The settings rules.</summary>
public static class IntakeRules
{
    /// <summary>Checks a folder name (EI-C15).</summary>
    /// <param name="folder">The name.</param>
    /// <returns>Null when valid, else FOLDER_INVALID.</returns>
    public static string? CheckFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || folder.Length > 255 || folder != folder.Trim())
        {
            return "FOLDER_INVALID";
        }

        foreach (var c in folder)
        {
            if (char.IsControl(c) || MailTextSanitizer.IsInvisibleOrBidi(c) || c is '*' or '%')
            {
                return "FOLDER_INVALID";
            }
        }

        return null;
    }

    /// <summary>The effective poll interval: never below the floor (EI-C42).</summary>
    /// <param name="seconds">The configured seconds.</param>
    /// <returns>At least the floor.</returns>
    public static int EffectivePollInterval(int seconds) => Math.Max(seconds, IntakeLimits.PollIntervalFloorSeconds);

    /// <summary>Lists the problems of intake settings.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>The problems; empty when valid.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Folder (EI-C15).
    /// 2. Processed action Keyword or Move; Move needs a valid move folder that differs from the watched folder; Keyword carries none.
    /// 3. Poll interval at least 60 s and at most one day (EI-C42); messages per cycle 1 to 50.
    /// 4. Filters: from is an address (one @, no spaces) or @domain, at most 254 characters; subject contains at most 200 characters; neither carries a control character.
    /// </remarks>
    public static IReadOnlyList<IntakeRuleProblem> Check(IntakeSettings settings)
    {
        var problems = new List<IntakeRuleProblem>();
        if (CheckFolder(settings.Folder) is { } folderCode)
        {
            problems.Add(new IntakeRuleProblem(folderCode, "folder"));
        }

        if (settings.ProcessedAction == IntakeProcessedActions.Move)
        {
            if (CheckFolder(settings.MoveFolder) is not null || string.Equals(settings.MoveFolder, settings.Folder, StringComparison.Ordinal))
            {
                problems.Add(new IntakeRuleProblem("MOVE_FOLDER_INVALID", "moveFolder"));
            }
        }
        else if (settings.ProcessedAction != IntakeProcessedActions.Keyword || settings.MoveFolder is not null)
        {
            problems.Add(new IntakeRuleProblem("PROCESSED_ACTION_INVALID", "processedAction"));
        }

        if (settings.PollIntervalSeconds < IntakeLimits.PollIntervalFloorSeconds || settings.PollIntervalSeconds > 86_400)
        {
            problems.Add(new IntakeRuleProblem("POLL_INTERVAL_INVALID", "pollIntervalSeconds"));
        }

        if (settings.MaxMessagesPerCycle is < 1 or > IntakeLimits.DefaultMaxMessagesPerCycle)
        {
            problems.Add(new IntakeRuleProblem("MAX_MESSAGES_INVALID", "maxMessagesPerCycle"));
        }

        if (settings.FromFilter is { } from && !IsValidFromFilter(from))
        {
            problems.Add(new IntakeRuleProblem("FROM_FILTER_INVALID", "fromFilter"));
        }

        if (settings.SubjectContains is { } subject && (subject.Length is 0 or > 200 || subject.Any(char.IsControl)))
        {
            problems.Add(new IntakeRuleProblem("SUBJECT_FILTER_INVALID", "subjectContains"));
        }

        return problems;
    }

    /// <summary>True for an address or @domain filter.</summary>
    /// <param name="from">The filter.</param>
    /// <returns>True when well formed.</returns>
    private static bool IsValidFromFilter(string from)
    {
        if (from.Length is < 3 or > 254 || from.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || MailTextSanitizer.IsInvisibleOrBidi(c)))
        {
            return false;
        }

        var at = from.IndexOf('@');
        return at >= 0 && at == from.LastIndexOf('@') && at < from.Length - 1 && from[(at + 1)..].Contains('.');
    }
}

/// <summary>The convenience filters (EI-C20). Not authentication: a sender can forge From.</summary>
public static class IntakeFilter
{
    /// <summary>Decides whether a parsed message passes the intake's filters.</summary>
    /// <param name="settings">The intake settings.</param>
    /// <param name="mail">The parsed message.</param>
    /// <returns>True when every configured filter matches (no filter configured: true).</returns>
    /// <remarks>
    /// Steps:
    /// 1. From: a filter starting with @ matches when the From address ends with it (case-insensitive); otherwise the whole address must be equal (case-insensitive).
    ///    A message without a From address never matches a From filter.
    /// 2. Subject contains: case-insensitive ordinal containment in the sanitised subject.
    /// 3. Has attachment: at least one attachment part (accepted or later refused) or refused special part.
    /// </remarks>
    public static bool Matches(IntakeSettings settings, ParsedMail mail)
    {
        if (!string.IsNullOrEmpty(settings.FromFilter))
        {
            var address = mail.FromAddress;
            if (string.IsNullOrEmpty(address))
            {
                return false;
            }

            var filter = settings.FromFilter.Trim();
            var match = filter.StartsWith('@')
                ? address.EndsWith(filter, StringComparison.OrdinalIgnoreCase)
                : string.Equals(address, filter, StringComparison.OrdinalIgnoreCase);
            if (!match)
            {
                return false;
            }
        }

        if (!string.IsNullOrEmpty(settings.SubjectContains) && !mail.Subject.Contains(settings.SubjectContains, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (settings.HasAttachment && mail.Attachments.Count == 0 && mail.RefusedParts.Count == 0)
        {
            return false;
        }

        return true;
    }
}
