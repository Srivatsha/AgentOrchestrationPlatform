// File: ReferenceLimitTests.cs
// Security review N1 and H3: a Calculate step may use at most 64 DIFFERENT {{references}} (counted case-sensitively as written; repeats are free); the 65th new one fails with
// TooManyReferences at its own line and column; the check is part of Parse, so the live check and promotion see it too. The calculator's catch-all logs the exception type and
// stack trace but never the exception's message (which can carry bound values).

using AgentPlatform.Expressions.Application;
using AgentPlatform.Expressions.Domain;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.Expressions.Tests;

/// <summary>The per-step reference limit and the catch-all logging.</summary>
public sealed class ReferenceLimitTests
{
    /// <summary>Builds n lines that each use two new references (a{i} and b{i}).</summary>
    /// <param name="count">The number of lines.</param>
    /// <returns>The lines.</returns>
    private static List<string> Lines(int count) => Enumerable.Range(1, count).Select(i => $"v{i} = {{{{a{i}}}}} + {{{{b{i}}}}}").ToList();

    /// <summary>Exactly 64 distinct references parse; the 65th fails at its line and column; repeats and case variants follow the rule.</summary>
    [Fact]
    public void SixtyFourDistinct_Pass_AndTheSixtyFifthFails_AtItsLineAndColumn()
    {
        var ok = Lines(32);
        ok.Add("z = {{a1}} + {{b32}}");
        Assert.NotNull(ExpressionEngine.Parse(ok).Program);

        var over = Lines(32);
        over.Add("z = {{a1}} + {{x}}");
        var failure = ExpressionEngine.Parse(over).FirstError!;
        Assert.Equal(ReasonCodes.TooManyReferences, failure.Code);
        Assert.Equal(33, failure.Line);
        Assert.Equal(14, failure.Column);
        Assert.Equal("Line 33: this step uses more than 64 different values from the run.", failure.Message);

        var caseVariant = Lines(32);
        caseVariant.Add("z = {{A1}}");
        Assert.Equal(ReasonCodes.TooManyReferences, ExpressionEngine.Parse(caseVariant).FirstError!.Code);

        var midLine = Lines(31);
        midLine.Add("z = {{x}} + {{y}} + {{w}}");
        var mid = ExpressionEngine.Parse(midLine).FirstError!;
        Assert.Equal((32, 21), (mid.Line, mid.Column));
    }

    /// <summary>The same reference used on every line counts once; references inside text literals never count.</summary>
    [Fact]
    public void Repeats_AndTextLiterals_AreFree()
    {
        var lines = Enumerable.Range(1, 50).Select(i => $"v{i} = {{{{a}}}} + 0").ToList();
        Assert.NotNull(ExpressionEngine.Parse(lines).Program);
        var literals = Enumerable.Range(1, 50).Select(i => $"v{i} = \"{{{{lit{i}}}}} {{{{lit{i}}}}}\"").ToList();
        Assert.NotNull(ExpressionEngine.Parse(literals).Program);
    }

    /// <summary>Parsing a step at the limit is fast (a generous bound, not a benchmark).</summary>
    [Fact]
    public void LimitCheck_IsFast()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 50; i++)
        {
            var lines = Lines(50);
            Assert.Equal(ReasonCodes.TooManyReferences, ExpressionEngine.Parse(lines).FirstError!.Code);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    /// <summary>H3: the catch-all logs the exception type and stack trace, never the exception's message.</summary>
    [Fact]
    public void CatchAll_LogsStackTrace_ButNeverTheMessage()
    {
        var logger = new Capturing();
        var outcome = new ExpressionCalculator(logger).Calculate("a = {{x}}", new Throwing());
        Assert.Equal(ReasonCodes.InternalError, outcome.Failure!.Code);
        var logged = string.Join("\n", logger.Messages);
        Assert.Contains("InvalidOperationException", logged, StringComparison.Ordinal);
        Assert.Contains("Throwing", logged, StringComparison.Ordinal);
        Assert.Contains(" at ", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("BOUND-VALUE-123", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("BOUND-VALUE-123", outcome.Failure.Message, StringComparison.Ordinal);
    }

    /// <summary>A bindings dictionary whose read throws with a message that carries a "value".</summary>
    private sealed class Throwing : IReadOnlyDictionary<string, string>
    {
        /// <summary>Throws.</summary>
        /// <param name="key">Ignored.</param>
        public string this[string key] => throw new InvalidOperationException("BOUND-VALUE-123");

        /// <summary>Throws.</summary>
        public IEnumerable<string> Keys => throw new InvalidOperationException("BOUND-VALUE-123");

        /// <summary>Throws.</summary>
        public IEnumerable<string> Values => throw new InvalidOperationException("BOUND-VALUE-123");

        /// <summary>One entry.</summary>
        public int Count => 1;

        /// <summary>True.</summary>
        /// <param name="key">Ignored.</param>
        /// <returns>True.</returns>
        public bool ContainsKey(string key) => true;

        /// <summary>Throws.</summary>
        /// <returns>Never.</returns>
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => throw new InvalidOperationException("BOUND-VALUE-123");

        /// <summary>Throws.</summary>
        /// <param name="key">Ignored.</param>
        /// <param name="value">Never set.</param>
        /// <returns>Never.</returns>
        public bool TryGetValue(string key, out string value) => throw new InvalidOperationException("BOUND-VALUE-123");

        /// <inheritdoc/>
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A logger that keeps the rendered text and renders any exception object it is given, so a leak of the message would show.</summary>
    private sealed class Capturing : ILogger<ExpressionCalculator>
    {
        /// <summary>Everything logged.</summary>
        public List<string> Messages { get; } = new();

        /// <inheritdoc/>
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <inheritdoc/>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc/>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception) + (exception is null ? string.Empty : "\n" + exception));
    }
}
