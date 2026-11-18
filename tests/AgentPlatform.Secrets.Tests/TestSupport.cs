// File: TestSupport.cs
// Shared test helpers of the secrets suite: a manual clock, a log capture provider, a fake host environment, a fake in-memory ISecretStore with
// versions, key ring builders and the skip-unless-environment fact. Nothing here talks to a real service.

using System.Collections.Concurrent;
using System.Security.Cryptography;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Secrets.Tests;

/// <summary>A clock the test advances by hand.</summary>
public sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 11, 18, 10, 0, 0, TimeSpan.Zero);

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Moves the clock forward.</summary>
    /// <param name="by">How far.</param>
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>A host environment with a chosen name.</summary>
public sealed class FakeEnvironment : IHostEnvironment
{
    /// <summary>Creates the environment.</summary>
    /// <param name="name">Development, Production...</param>
    public FakeEnvironment(string name) => EnvironmentName = name;

    /// <inheritdoc/>
    public string EnvironmentName { get; set; }

    /// <inheritdoc/>
    public string ApplicationName { get; set; } = "Tests";

    /// <inheritdoc/>
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    /// <inheritdoc/>
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>Collects every log line (message and exception text) for "no secret in logs" assertions.</summary>
public sealed class CaptureLoggerProvider : ILoggerProvider, ILoggerFactory
{
    private readonly ConcurrentQueue<string> _lines = new();

    /// <summary>Gets everything logged so far as one text.</summary>
    public string AllText => string.Join("\n", _lines);

    /// <summary>Gets the number of lines.</summary>
    public int Count => _lines.Count;

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new CaptureLogger(_lines, categoryName);

    /// <summary>Creates a typed logger writing to this capture.</summary>
    /// <typeparam name="T">The category type.</typeparam>
    /// <returns>The logger.</returns>
    public ILogger<T> For<T>() => new TypedLogger<T>(CreateLogger(typeof(T).Name));

    private sealed class TypedLogger<T> : ILogger<T>
    {
        private readonly ILogger _inner;

        public TypedLogger(ILogger inner) => _inner = inner;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => _inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _inner.Log(logLevel, eventId, state, exception, formatter);
    }

    /// <inheritdoc/>
    public void AddProvider(ILoggerProvider provider)
    {
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class CaptureLogger : ILogger
    {
        private readonly ConcurrentQueue<string> _lines;
        private readonly string _category;

        public CaptureLogger(ConcurrentQueue<string> lines, string category)
        {
            _lines = lines;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = $"{logLevel} {_category} {formatter(state, exception)}";
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                text += " " + string.Join(" ", pairs.Select(p => $"{p.Key}={p.Value}"));
            }

            _lines.Enqueue(text + (exception is null ? string.Empty : " " + exception));
        }
    }
}

/// <summary>An in-memory versioned secret store whose failures the test controls.</summary>
public sealed class FakeSecretStore : ISecretStore
{
    private readonly Dictionary<string, List<string>> _versions = new();
    private readonly ManualTime _time;

    /// <summary>Creates the store.</summary>
    /// <param name="time">The clock stamped on values.</param>
    public FakeSecretStore(ManualTime time) => _time = time;

    /// <summary>Gets the number of reads served (current and versioned).</summary>
    public int Reads { get; private set; }

    /// <summary>Gets or sets the failure thrown by every call, when set.</summary>
    public SecretException? Failure { get; set; }

    /// <summary>Appends a new version of a secret.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="value">The value.</param>
    public void Put(string name, string value)
    {
        if (!_versions.TryGetValue(name, out var list))
        {
            _versions[name] = list = new List<string>();
        }

        list.Add(value);
    }

    /// <summary>Removes the newest version of a secret (an operator deleting a bad write), so the previous version is current again.</summary>
    /// <param name="name">The logical name.</param>
    public void DropLatest(string name) => _versions[name].RemoveAt(_versions[name].Count - 1);

    /// <inheritdoc/>
    public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct)
    {
        Reads++;
        if (Failure is not null)
        {
            throw Failure;
        }

        return _versions.TryGetValue(name.Value, out var list) && list.Count > 0
            ? Task.FromResult(new SecretValue(list[^1], list.Count.ToString(), _time.GetUtcNow()))
            : throw new SecretNotFoundException();
    }

    /// <inheritdoc/>
    public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct)
    {
        Reads++;
        return _versions.TryGetValue(name.Value, out var list) && int.TryParse(version, out var n) && n >= 1 && n <= list.Count
            ? Task.FromResult(new SecretValue(list[n - 1], version, _time.GetUtcNow()))
            : throw new SecretNotFoundException();
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<SecretVersionInfo>> ListVersionsAsync(SecretName name, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SecretVersionInfo>>(_versions.TryGetValue(name.Value, out var list)
            ? list.Select((_, i) => new SecretVersionInfo((i + 1).ToString(), null, false)).Reverse().ToList()
            : new List<SecretVersionInfo>());
}

/// <summary>Builders for key rings and configuration.</summary>
public static class TestData
{
    /// <summary>Creates a random 32 byte key as base64.</summary>
    /// <returns>The base64 text.</returns>
    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>Builds the stored JSON of a key ring.</summary>
    /// <param name="active">The active id.</param>
    /// <param name="ids">Every id (the active one included); each gets a fresh random key unless <paramref name="keys"/> supplies it.</param>
    /// <returns>The JSON text.</returns>
    public static string RingJson(string active, params string[] ids) =>
        SecretKeyRing.ToJson(ids.ToDictionary(i => i, _ => (string?)NewKey()), active);

    /// <summary>Builds the stored JSON of a ring with chosen keys and rotation metadata.</summary>
    /// <param name="active">The active id.</param>
    /// <param name="generation">The generation (null leaves it out).</param>
    /// <param name="keys">Key id to base64 text.</param>
    /// <param name="retired">Announced retired ids.</param>
    /// <param name="createdAt">Creation times by id.</param>
    /// <returns>The JSON text.</returns>
    public static string RingOf(string active, int? generation, IReadOnlyDictionary<string, string?> keys, string[]? retired = null, IReadOnlyDictionary<string, DateTimeOffset>? createdAt = null) =>
        SecretKeyRing.ToJson(keys, active, generation, retired, createdAt);

    /// <summary>Creates a fresh RSA key pair as PEM texts.</summary>
    /// <returns>The private and the public PEM.</returns>
    public static (string Private, string Public) NewRsaPair()
    {
        using var rsa = RSA.Create(2048);
        return (rsa.ExportPkcs8PrivateKeyPem(), rsa.ExportSubjectPublicKeyInfoPem());
    }

    /// <summary>Builds configuration from key/value pairs.</summary>
    /// <param name="pairs">The settings.</param>
    /// <returns>The configuration root.</returns>
    public static IConfigurationRoot Config(params (string Key, string? Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value))).Build();
}

/// <summary>A fact that is reported Skipped, with the reason stated, when an environment variable is not set.</summary>
public sealed class FactWhenEnvironmentVariableAttribute : FactAttribute
{
    /// <summary>Creates the attribute.</summary>
    /// <param name="variable">The variable that must be set.</param>
    public FactWhenEnvironmentVariableAttribute(string variable)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)))
        {
            Skip = $"Skipped: {variable} is not set (no real vault to test against; the adapter contract still ran against the recorded-HTTP fake).";
        }
    }
}
