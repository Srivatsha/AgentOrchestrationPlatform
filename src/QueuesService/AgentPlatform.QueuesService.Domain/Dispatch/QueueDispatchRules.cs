// File: QueueDispatchRules.cs
// The pure shape rules of a run-added queue item (build-queue-dispatch, threat note QD-C06 and QD-C09): the node key grammar, the reference and batch id text rules, and the
// content rules. No I/O and no clock, so the Platform API and the Runner's executor can share exactly one definition (the executor repeats the cheap ones before the call).
//   Node key      ^[A-Za-z0-9_.#-]{1,300}$ with a non-empty node id before the first '#'.
//   Reference     1..400 UTF-16 units, no control characters, no bidi override or isolate, no zero-width character.
//   Batch id      the same, 1..100.
//   Content       a JSON object at the top level; nesting at most 16; no repeated property name at any level; at most 64 KiB UTF-8 AFTER re-serialisation; the stored text is the
//                 re-serialised compact JSON, never the raw request bytes (so two requests that differ only in white space or property order of escapes compare equal).
// A refusal is a fixed code (QueueDispatchCodes); the offending value is never part of it.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentPlatform.QueuesService.Domain.Dispatch;

/// <summary>Pure shape rules of a run-added queue item.</summary>
public static class QueueDispatchRules
{
    /// <summary>Longest node key.</summary>
    public const int MaxNodeKeyLength = 300;

    /// <summary>Longest reference (the column's own width).</summary>
    public const int MaxReferenceLength = 400;

    /// <summary>Longest batch id.</summary>
    public const int MaxBatchIdLength = 100;

    /// <summary>Deepest allowed content nesting (the top-level object is depth 1).</summary>
    public const int MaxContentDepth = 16;

    /// <summary>Largest content, in UTF-8 bytes, at the default.</summary>
    public const int DefaultMaxContentBytes = 64 * 1024;

    /// <summary>Characters kept free at the end of the node key for the bulk row suffix "/r&lt;row&gt;" (a row number has at most 10 digits).</summary>
    public const int RowKeySuffixReserve = 12;

    /// <summary>Builds the idempotency key of one row of a bulk add.</summary>
    /// <param name="nodeKey">The step key, <c>nodeId#visit</c>.</param>
    /// <param name="row">The row number.</param>
    /// <returns><c>nodeKey/r&lt;row&gt;</c>, at most 300 characters when the node key is at most 288.</returns>
    public static string BulkRowKey(string nodeKey, int row) => nodeKey + "/r" + row.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly Regex NodeKeyPattern = new("^[A-Za-z0-9_.#-]{1,300}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Checks the node key grammar and returns its node id part.</summary>
    /// <param name="nodeKey">The key, <c>&lt;nodeId&gt;#&lt;visit&gt;</c>.</param>
    /// <param name="nodeId">The part before the first '#' (the whole key when it has none).</param>
    /// <returns>True when the key is well formed and its node id part is not empty.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Match the whole key against the grammar (length 1..300, letters, digits, underscore, dot, hash, hyphen).
    /// 2. Take the node id part before the first '#'; refuse an empty one.
    /// </remarks>
    public static bool TryParseNodeKey(string? nodeKey, out string nodeId)
    {
        nodeId = string.Empty;
        if (nodeKey is null || !NodeKeyPattern.IsMatch(nodeKey))
        {
            return false;
        }

        var hash = nodeKey.IndexOf('#', StringComparison.Ordinal);
        nodeId = hash < 0 ? nodeKey : nodeKey[..hash];
        return nodeId.Length > 0;
    }

    /// <summary>Checks a reference or batch id: length, and no control, bidi or zero-width character.</summary>
    /// <param name="text">The text.</param>
    /// <param name="maxLength">The longest allowed length in UTF-16 units.</param>
    /// <returns>True when the text is acceptable.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse null, empty and over-long text.
    /// 2. Refuse any character that is a control character (C0, C1, DEL), a bidi override or isolate or mark, or a zero-width or invisible joiner (they hide or reorder text).
    /// </remarks>
    public static bool IsSafeLabel(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length > maxLength)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (char.IsControl(c) || IsBidiOrInvisible(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reports whether a character is a bidi control or a zero-width / invisible character.</summary>
    /// <param name="c">The character.</param>
    /// <returns>True for U+061C, U+200B-U+200F, U+202A-U+202E, U+2060-U+2064, U+2066-U+2069, U+180E, U+FEFF.</returns>
    public static bool IsBidiOrInvisible(char c) =>
        c is '؜' or '᠎' or '﻿'
        || (c >= '​' && c <= '‏')
        || (c >= '‪' && c <= '‮')
        || (c >= '⁠' && c <= '⁤')
        || (c >= '⁦' && c <= '⁩');

    /// <summary>Validates content JSON and returns its canonical re-serialised text.</summary>
    /// <param name="contentJson">The content as received (raw JSON text).</param>
    /// <param name="maxBytes">The largest canonical size in UTF-8 bytes.</param>
    /// <param name="canonical">The compact re-serialised text when valid.</param>
    /// <returns>Null when valid; otherwise <see cref="QueueDispatchCodes.ContentInvalid"/> or <see cref="QueueDispatchCodes.ContentTooLarge"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Scan the text token by token with a depth limit of 16: any syntax error, a depth over 16, a top-level value that is not an object, trailing content, or a repeated property name
    ///    inside one object is ContentInvalid.
    /// 2. Re-serialise the parsed value compactly; that text is what is stored and compared.
    /// 3. A canonical text over the byte limit is ContentTooLarge.
    /// </remarks>
    public static string? ValidateContent(string? contentJson, int maxBytes, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(contentJson))
        {
            return QueueDispatchCodes.ContentInvalid;
        }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(contentJson);
            if (!ScanForDuplicatesAndShape(bytes))
            {
                return QueueDispatchCodes.ContentInvalid;
            }

            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = MaxContentDepth });
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                document.RootElement.WriteTo(writer);
            }

            if (stream.Length > maxBytes)
            {
                return QueueDispatchCodes.ContentTooLarge;
            }

            canonical = Encoding.UTF8.GetString(stream.ToArray());
            return null;
        }
        catch (JsonException)
        {
            return QueueDispatchCodes.ContentInvalid;
        }
    }

    /// <summary>Reads every token once: object at the root, depth limit, no repeated property name per object, nothing after the value.</summary>
    private static bool ScanForDuplicatesAndShape(byte[] bytes)
    {
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = MaxContentDepth, CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
        var names = new Stack<HashSet<string>>();
        var first = true;
        while (reader.Read())
        {
            if (first)
            {
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    return false;
                }

                first = false;
            }

            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    names.Push(new HashSet<string>(StringComparer.Ordinal));
                    break;
                case JsonTokenType.EndObject:
                    names.Pop();
                    break;
                case JsonTokenType.PropertyName:
                    if (!names.Peek().Add(reader.GetString()!))
                    {
                        return false;
                    }

                    break;
            }
        }

        return !first;
    }
}
