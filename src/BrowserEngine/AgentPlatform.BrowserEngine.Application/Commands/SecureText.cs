// File: SecureText.cs
// The types that carry a SECURE TEXT step from the runtime to the engine (build-browser-engine part 2; BE-C18..BE-C24, BE-C28). The secure value is never a string field of a
// record or an argument: it lives in a SecretText, a small holder that prints as a fixed marker, cannot be serialised, and is cleared after use. The command carries
// the callbacks the engine must call at the right moments of the normative order (threat model 7.3): the ORIGIN decision (fixed protection D4, build-destination-simplification:
// the page origin must equal the browser connection Active revision's start-URL origin), the REQUIRED audit before typing, and the audit of a refusal. The step names a Credential
// ASSET (deliverable 4), never a scope or a value. Nothing here logs; nothing here has a ToString that reveals the value.

using System.Text.Json.Serialization;

namespace AgentPlatform.BrowserEngine.Application.Commands;

/// <summary>Holds a secure value for the length of one typing step. Redacted everywhere except <see cref="Reveal"/>, which only the typer calls.</summary>
public sealed class SecretText : IDisposable
{
    private char[] _value;

    /// <summary>Creates the holder over a copy of the value.</summary>
    /// <param name="value">The characters; the holder keeps its own copy, the caller clears the original.</param>
    public SecretText(ReadOnlySpan<char> value) => _value = value.ToArray();

    /// <summary>Gets whether the value was cleared.</summary>
    [JsonIgnore]
    public bool IsCleared => _value.Length == 0;

    /// <summary>Gets the value as a string for the ONE call that types it (the string cannot be avoided, threat model R2).</summary>
    /// <returns>The value.</returns>
    public string Reveal() => new(_value);

    /// <summary>Overwrites the characters and empties the holder.</summary>
    public void Clear()
    {
        Array.Clear(_value);
        _value = Array.Empty<char>();
    }

    /// <inheritdoc/>
    public void Dispose() => Clear();

    /// <inheritdoc/>
    public override string ToString() => "[secure text]";
}

/// <summary>The facts the audit record of a secure typing holds (never the value, a selector, a URL path or a lease id).</summary>
/// <param name="TargetHost">The normalised top-level host the value is typed into.</param>
/// <param name="FieldKind">username or password.</param>
/// <param name="FrameDepth">How many frames deep the element is (0 = the main document).</param>
public sealed record SecureTextFacts(string TargetHost, string FieldKind, int FrameDepth);

/// <summary>The callbacks of one secure typing step.</summary>
public sealed class SecureTextContext
{
    /// <summary>
    /// Gets the origin decision (fixed protection D4): asked once, at the moment of typing, with the top-level page's origin (scheme://host[:port], the default port omitted, as
    /// SecureTextGuard.OriginOf builds it). True only when it equals the origin of the browser connection Active revision's start URL and that revision is still the active one.
    /// </summary>
    public required Func<string, CancellationToken, Task<bool>> OriginAllowedAsync { get; init; }

    /// <summary>Gets whether plain http is accepted (Development and Test only).</summary>
    public bool AllowPlainHttp { get; init; }

    /// <summary>Gets the REQUIRED audit written before the first character is typed; a throw refuses the step and nothing is typed (BE-C21).</summary>
    public required Func<SecureTextFacts, CancellationToken, Task> BeforeTypingAsync { get; init; }

    /// <summary>Gets the best-effort audit of a refusal: reason code and host (or "none").</summary>
    public required Func<string, string, CancellationToken, Task> RefusedAsync { get; init; }
}

/// <summary>What the argument binder produced for a type_into step with a fixed secure reference (no value yet).</summary>
/// <param name="Target">The target element.</param>
/// <param name="CredentialAsset">The Credential asset name the author fixed (never from the model).</param>
/// <param name="Field">username or password.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">The page-load wait after typing.</param>
public sealed record SecureTextRequest(BrowserTarget Target, string CredentialAsset, string Field, int TimeoutMs, LoadWait Wait);

/// <summary>Types a secure value into an element, after the checks of threat model 7.3 steps 2 to 7.</summary>
/// <param name="Target">The target.</param>
/// <param name="Secret">The value holder (cleared by the engine after use).</param>
/// <param name="Field">username or password.</param>
/// <param name="Context">The callbacks.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">The page-load wait after typing.</param>
public sealed record SecureTypeCommand(BrowserTarget Target, SecretText Secret, string Field, SecureTextContext Context, int TimeoutMs, LoadWait Wait)
    : ElementCommand("type_into", Target, TimeoutMs, Wait)
{
    /// <inheritdoc/>
    public override string ToString() => "SecureTypeCommand { type_into }";
}

/// <summary>One file to attach, already resolved from the artifact store (bytes in memory, a sanitised name).</summary>
/// <param name="Name">The sanitised original file name (never a path).</param>
/// <param name="Content">The bytes (at most 16 MiB).</param>
public sealed record UploadFile(string Name, byte[] Content);

/// <summary>Attaches files to a file input (BE-C43).</summary>
/// <param name="Target">The file input, or null for the page's single file input.</param>
/// <param name="Files">The files (1 to 10).</param>
/// <param name="BeforeUploadAsync">The REQUIRED audit written before the files are set (data leaves the platform); a throw refuses the step. Receives the target host.</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">The page-load wait after the upload.</param>
public sealed record UploadFilesCommand(BrowserTarget? Target, IReadOnlyList<UploadFile> Files, Func<string, CancellationToken, Task> BeforeUploadAsync, int TimeoutMs, LoadWait Wait)
    : BrowserCommand("upload_file", TimeoutMs);
