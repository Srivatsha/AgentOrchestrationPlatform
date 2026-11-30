// File: Suggestions.cs
// "Did you mean" suggestions for unknown names, functions and methods. The rule is fixed in GRAMMAR.md (section 11) so the TypeScript port reproduces it exactly:
// candidates are taken in a fixed order, compared with ASCII-lower-cased Levenshtein distance (insert, delete, substitute, each cost 1), accepted within a
// threshold that depends on the length of the unknown word, and the nearest wins, the earliest candidate on a tie. Work is bounded: at most 100 candidates and
// words of at most 64 characters, so the cost is at most 100 x 64 x 64 steps. Suggestions only ever quote authored names, never data values.

namespace AgentPlatform.Expressions.Domain;

/// <summary>One thing the unknown word might have been: the text compared against and the text to show.</summary>
/// <param name="Match">The text compared with the unknown word (compared after ASCII lower-casing).</param>
/// <param name="Display">The text shown in the suggestion.</param>
internal readonly record struct Candidate(string Match, string Display);

/// <summary>Finds the nearest candidate to an unknown word.</summary>
internal static class Suggestions
{
    private const int MaxCandidates = 100;
    private const int MaxWordLength = 64;

    /// <summary>Finds the nearest candidate and words it as a suggestion.</summary>
    /// <param name="unknown">The word the author wrote.</param>
    /// <param name="candidates">The candidates in their fixed order.</param>
    /// <returns>"Did you mean 'x'?" or null when nothing is near enough.</returns>
    /// <remarks>
    /// Steps: return null for a word over 64 characters; take at most the first 100 candidates; for each compute the distance between the ASCII-lower-cased
    /// unknown word and candidate match text; accept a distance of at most 1 (word of 1 to 4 characters), 2 (5 to 8) or 3 (9 or more), and strictly less than
    /// the word's length; keep the smallest distance, the first candidate among equals.
    /// </remarks>
    public static string? Closest(string unknown, IReadOnlyList<Candidate> candidates)
    {
        if (unknown.Length == 0 || unknown.Length > MaxWordLength)
        {
            return null;
        }

        var allowed = unknown.Length <= 4 ? 1 : unknown.Length <= 8 ? 2 : 3;
        var word = Lower(unknown);
        string? best = null;
        var bestDistance = int.MaxValue;
        for (var i = 0; i < candidates.Count && i < MaxCandidates; i++)
        {
            var match = candidates[i].Match;
            if (match.Length > MaxWordLength)
            {
                continue;
            }

            var distance = Distance(word, Lower(match));
            if (distance <= allowed && distance < unknown.Length && distance < bestDistance)
            {
                bestDistance = distance;
                best = candidates[i].Display;
            }
        }

        return best is null ? null : $"Did you mean '{best}'?";
    }

    /// <summary>Lower-cases only the ASCII letters A to Z.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The lower-cased text.</returns>
    public static string Lower(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] >= 'A' && chars[i] <= 'Z')
            {
                chars[i] = (char)(chars[i] + 32);
            }
        }

        return new string(chars);
    }

    /// <summary>The Levenshtein distance between two short strings (insert, delete, substitute, each cost 1; no transposition).</summary>
    /// <param name="a">The first string.</param>
    /// <param name="b">The second string.</param>
    /// <returns>The distance.</returns>
    private static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
