// File: RunPayloadRedactorTests.cs
// Unit tests for the Gateway's run-data redaction (component-technical-specification.md section 22,
// "Redaction"). Most cases run the REAL RunPayloadRedactor over the REAL adapter wrapping the REAL
// shared DefaultRedactionFilter (architect rule 6a), so the pattern list under test is the platform's
// one list. Fail-closed and call-counting cases use a throwing/recording fake of the port.

using System.Text.Json;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Tests of <see cref="RunPayloadRedactor"/>, <see cref="RedactingWorkflowRunReader"/> and the approval detail ordering.</summary>
public sealed class RunPayloadRedactorTests
{
    private const string SecretValue = "sk-live-abcdef1234567890";

    /// <summary>A filter that throws, to prove the redactor fails closed.</summary>
    private sealed class ThrowingFilter : IRunTextRedactionFilter
    {
        /// <inheritdoc />
        public string Redact(string content) => throw new InvalidOperationException("boom " + content);
    }

    /// <summary>A logger that remembers what was logged.</summary>
    private sealed class RecordingLogger : ILogger<RunPayloadRedactor>
    {
        /// <summary>Rendered messages, with the exception text appended.</summary>
        public List<(LogLevel Level, string Text)> Entries { get; } = new();

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception) + " " + exception));
    }

    private static RunPayloadRedactor Real() =>
        new(new ObservabilityRunTextRedactionFilterAdapter(new DefaultRedactionFilter()), NullLogger<RunPayloadRedactor>.Instance);

    /// <summary>A sensitive property value is replaced whatever its type, at the top level.</summary>
    [Theory]
    [InlineData("{\"password\":\"hunter2\"}")]
    [InlineData("{\"password\":12345}")]
    [InlineData("{\"password\":true}")]
    [InlineData("{\"password\":null}")]
    [InlineData("{\"password\":{\"a\":1}}")]
    [InlineData("{\"password\":[1,2]}")]
    public void SensitiveKey_ValueReplaced_WhateverItsType(string json)
    {
        var result = Real().Redact(json)!;

        Assert.Equal("{\"password\":\"[REDACTED]\"}", result);
    }

    /// <summary>Every listed key matches, ignoring case, '-' and '_'.</summary>
    [Theory]
    [InlineData("password")]
    [InlineData("passwd")]
    [InlineData("secret")]
    [InlineData("clientSecret")]
    [InlineData("client_secret")]
    [InlineData("Client-Secret")]
    [InlineData("TOKEN")]
    [InlineData("accessToken")]
    [InlineData("refresh_token")]
    [InlineData("apiKey")]
    [InlineData("api-key")]
    [InlineData("Authorization")]
    [InlineData("credential")]
    [InlineData("privateKey")]
    [InlineData("connection_string")]
    public void SensitiveKey_MatchesAllListedNames(string key)
    {
        var result = Real().Redact("{\"" + key + "\":\"" + SecretValue + "\",\"keep\":\"plain\"}")!;

        using var doc = JsonDocument.Parse(result);
        Assert.Equal("[REDACTED]", doc.RootElement.GetProperty(key).GetString());
        Assert.Equal("plain", doc.RootElement.GetProperty("keep").GetString());
    }

    /// <summary>Names that merely contain a stem, or end with token, are sensitive (section 22 stem rule).</summary>
    [Theory]
    [InlineData("dbPassword")]
    [InlineData("smtp_password")]
    [InlineData("passwordConfirm")]
    [InlineData("x-api-key")]
    [InlineData("apiToken")]
    [InlineData("authToken")]
    [InlineData("sessionToken")]
    [InlineData("secretKey")]
    [InlineData("awsSecretAccessKey")]
    public void SensitiveKey_StemRule_Matches(string key)
    {
        var result = Real().Redact("{\"" + key + "\":\"" + SecretValue + "\",\"keep\":\"plain\"}")!;

        using var doc = JsonDocument.Parse(result);
        Assert.Equal("[REDACTED]", doc.RootElement.GetProperty(key).GetString());
        Assert.Equal("plain", doc.RootElement.GetProperty("keep").GetString());
    }

    /// <summary>Counters that only start with or contain "token" are not sensitive and keep their numbers.</summary>
    [Theory]
    [InlineData("tokenCount")]
    [InlineData("maxTokens")]
    [InlineData("inputTokens")]
    public void SensitiveKey_TokenCounters_AreNotMatched(string key)
    {
        Assert.False(RunPayloadRedactor.IsSensitiveKey(key));
        var result = Real().Redact("{\"" + key + "\":512}")!;

        using var doc = JsonDocument.Parse(result);
        Assert.Equal(JsonValueKind.Number, doc.RootElement.GetProperty(key).ValueKind);
        Assert.Equal(512, doc.RootElement.GetProperty(key).GetInt32());
    }

    /// <summary>A number the shared filter would change (a card number) becomes the redacted string; ordinary numbers stay numbers.</summary>
    [Fact]
    public void Numbers_PassThroughTheFilter()
    {
        var result = Real().Redact("{\"card\":4111111111111111,\"n\":42,\"f\":1.50,\"e\":-2.5e3}")!;

        using var doc = JsonDocument.Parse(result);
        Assert.Equal(JsonValueKind.String, doc.RootElement.GetProperty("card").ValueKind);
        Assert.DoesNotContain("4111111111111111", result);
        Assert.Equal(JsonValueKind.Number, doc.RootElement.GetProperty("n").ValueKind);
        Assert.Equal(42, doc.RootElement.GetProperty("n").GetInt32());
        Assert.Contains("\"f\":1.50", result);
        Assert.Equal(-2500m, doc.RootElement.GetProperty("e").GetDecimal());
    }

    /// <summary>Keys nested in objects and arrays at any depth are redacted, and the output is valid JSON with the same shape.</summary>
    [Fact]
    public void SensitiveKey_AtAnyDepth_AndInsideArrays()
    {
        const string json = "{\"a\":{\"b\":[{\"c\":{\"apiKey\":\"x\",\"n\":1.50,\"ok\":true,\"none\":null}},{\"token\":\"y\"}]},\"list\":[[{\"secret\":[1]}]]}";

        var result = Real().Redact(json)!;

        using var doc = JsonDocument.Parse(result);
        var b = doc.RootElement.GetProperty("a").GetProperty("b");
        Assert.Equal("[REDACTED]", b[0].GetProperty("c").GetProperty("apiKey").GetString());
        Assert.Equal(1.50m, b[0].GetProperty("c").GetProperty("n").GetDecimal());
        Assert.True(b[0].GetProperty("c").GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, b[0].GetProperty("c").GetProperty("none").ValueKind);
        Assert.Equal("[REDACTED]", b[1].GetProperty("token").GetString());
        Assert.Equal("[REDACTED]", doc.RootElement.GetProperty("list")[0][0].GetProperty("secret").GetString());
    }

    /// <summary>A name that merely contains a sensitive word is not a sensitive key; its string value still goes through the filter.</summary>
    [Fact]
    public void NonListedKey_IsKept_ButItsStringValueIsFiltered()
    {
        var result = Real().Redact("{\"tokenCount\":7,\"note\":\"mail jane.doe@example.com now\"}")!;

        using var doc = JsonDocument.Parse(result);
        Assert.Equal(7, doc.RootElement.GetProperty("tokenCount").GetInt32());
        Assert.Equal("mail [REDACTED_EMAIL] now", doc.RootElement.GetProperty("note").GetString());
    }

    /// <summary>Strings inside arrays, and a bare top-level JSON string, go through the filter too.</summary>
    [Fact]
    public void StringValues_InArrays_AndTopLevelString_AreFiltered()
    {
        var real = Real();

        Assert.Equal("[\"[REDACTED_EMAIL]\",\"fine\",3]", real.Redact("[\"a@b.com\",\"fine\",3]"));
        Assert.Equal("\"[REDACTED_EMAIL]\"", real.Redact("\"a@b.com\""));
        Assert.Equal("42", real.Redact("42"));
    }

    /// <summary>Text that is not JSON passes through the filter as plain text.</summary>
    [Fact]
    public void NonJson_IsFilteredAsPlainText()
    {
        var result = Real().Redact("Failed for jane@example.com using token=abcdefgh12345678");

        Assert.DoesNotContain("jane@example.com", result);
        Assert.DoesNotContain("abcdefgh12345678", result);
        Assert.Contains("[REDACTED_EMAIL]", result);
    }

    /// <summary>Invalid JSON (truncated, trailing comma) is treated as plain text, not an error.</summary>
    [Theory]
    [InlineData("{\"a\":\"jane@example.com\"")]
    [InlineData("{\"a\":1,}")]
    public void InvalidJson_IsFilteredAsPlainText(string text)
    {
        var result = Real().Redact(text);

        Assert.DoesNotContain("jane@example.com", result);
    }

    /// <summary>Null and empty come back unchanged.</summary>
    [Fact]
    public void NullAndEmpty_AreUnchanged()
    {
        var real = Real();

        Assert.Null(real.Redact(null));
        Assert.Equal(string.Empty, real.Redact(string.Empty));
    }

    /// <summary>Redacting redacted output changes nothing.</summary>
    [Theory]
    [InlineData("{\"password\":\"p\",\"n\":{\"note\":\"a@b.com token=abcdefgh12345678\"},\"l\":[\"x@y.org\"]}")]
    [InlineData("plain a@b.com password: abcdefgh12345678 end")]
    public void Redaction_IsIdempotent(string input)
    {
        var real = Real();

        var once = real.Redact(input);
        var twice = real.Redact(once);

        Assert.Equal(once, twice);
    }

    /// <summary>Non-ASCII text survives unescaped, so a redacted payload stays readable.</summary>
    [Fact]
    public void NonAsciiText_IsPreserved()
    {
        Assert.Equal("{\"name\":\"Zoe éè 中文\"}", Real().Redact("{\"name\":\"Zoe éè 中文\"}"));
    }

    /// <summary>When the filter throws the field is null, a warning is logged, and neither the raw value nor the exception text carrying it is the result.</summary>
    [Fact]
    public void FilterThrows_FailsClosed_WithALoggedWarning()
    {
        var logger = new RecordingLogger();
        var redactor = new RunPayloadRedactor(new ThrowingFilter(), logger);

        Assert.Null(redactor.Redact("{\"note\":\"" + SecretValue + "\"}"));
        Assert.Null(redactor.Redact("free text " + SecretValue));

        Assert.Equal(2, logger.Entries.Count);
        Assert.All(logger.Entries, e => Assert.Equal(LogLevel.Warning, e.Level));
    }

    /// <summary>Valid JSON nested beyond the limit is withheld rather than passed through as text.</summary>
    [Fact]
    public void ValidJsonNestedTooDeeply_FailsClosed()
    {
        var deep = new string('[', 600) + "\"" + SecretValue + "\"" + new string(']', 600);

        Assert.Null(Real().Redact(deep));
    }

    /// <summary>Nesting within the limit still works.</summary>
    [Fact]
    public void ModeratelyDeepJson_IsRedacted()
    {
        var nested = string.Concat(Enumerable.Repeat("{\"a\":", 100)) + "{\"password\":\"x\"}" + new string('}', 100);

        var result = Real().Redact(nested)!;

        Assert.DoesNotContain("\"x\"", result);
        Assert.Contains("[REDACTED]", result);
    }

    // ------------------------------------------------------------------ approval detail: redact before shorten

    /// <summary>A secret assignment that straddles the 8,000-character cut is removed whole, because redaction runs before shortening.</summary>
    [Fact]
    public async Task ApprovalDetail_SecretStraddlingTheLimit_IsRedactedBeforeShortening()
    {
        const string secret = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        // "token=" ends at index 7996, so the first four secret characters sit before the 8,000 cut.
        var input = new string('x', 7989) + " token=" + secret + " tail";
        var start = input.IndexOf(secret, StringComparison.Ordinal);
        Assert.Equal(7996, start);

        var detail = await DetailAsync(input, preceding: null, Real());

        Assert.NotNull(detail.RunInputJson);
        Assert.True(detail.Truncated);
        Assert.Equal(ApprovalInbox.MaxDisplayLength, detail.RunInputJson.Length);
        Assert.DoesNotContain("ABCD", detail.RunInputJson);
    }

    /// <summary>A short payload is untouched by shortening; a long redacted one is flagged truncated and cut at the limit.</summary>
    [Fact]
    public async Task ApprovalDetail_LongRedactedInput_IsCutAtTheLimit_AndFlagged()
    {
        var input = "{\"password\":\"p\",\"blob\":\"" + new string('y', 9000) + "\"}";

        var detail = await DetailAsync(input, preceding: "{\"token\":\"t\"}", Real());

        Assert.True(detail.Truncated);
        Assert.Equal(ApprovalInbox.MaxDisplayLength, detail.RunInputJson!.Length);
        Assert.StartsWith("{\"password\":\"[REDACTED]\"", detail.RunInputJson);
        Assert.Equal("{\"token\":\"[REDACTED]\"}", detail.PrecedingOutputJson);
    }

    /// <summary>When redaction fails the approval detail carries null fields, never the raw text.</summary>
    [Fact]
    public async Task ApprovalDetail_RedactionFailure_ReturnsNullFields()
    {
        var failing = new RunPayloadRedactor(new ThrowingFilter(), NullLogger<RunPayloadRedactor>.Instance);

        var detail = await DetailAsync("{\"note\":\"" + SecretValue + "\"}", "preceding " + SecretValue, failing);

        Assert.Null(detail.RunInputJson);
        Assert.Null(detail.PrecedingOutputJson);
    }


    /// <summary>A string value that is itself JSON is redacted recursively: key-based and pattern-based, in objects and arrays.</summary>
    [Theory]
    [InlineData("{\"statusCode\":200,\"body\":\"{\\\"apiKey\\\":\\\"sk-abcdefgh12345\\\"}\"}", "sk-abcdefgh12345")]
    [InlineData("{\"body\":\"{\\\"password\\\": \\\"hunter2hunter2\\\"}\"}", "hunter2hunter2")]
    [InlineData("{\"body\":\"[{\\\"signature\\\":\\\"abcdefghij123\\\"}]\"}", "abcdefghij123")]
    [InlineData("{\"body\":\"  {\\\"webhookUrl\\\":\\\"https://hooks.example.test/T123/B456\\\"}\"}", "T123/B456")]
    [InlineData("{\"body\":\"{\\\"inner\\\":\\\"{\\\\\\\"sig\\\\\\\":\\\\\\\"abcdefghij123\\\\\\\"}\\\"}\"}", "abcdefghij123")]
    [InlineData("{\"body\":\"{\\\"access_token\\\":\\\"eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w\\\"}\"}", "eyJhbGci")]
    public void StringValueHoldingJson_IsRedactedRecursively(string json, string secret)
    {
        var result = Real().Redact(json);

        Assert.NotNull(result);
        Assert.DoesNotContain(secret, result);
        Assert.DoesNotContain("T123", result ?? string.Empty);
        using var _ = JsonDocument.Parse(result!);
    }

    /// <summary>A non-JSON string, or one that starts with a brace but does not parse (truncated), still goes through the text filter.</summary>
    [Fact]
    public void StringValue_TruncatedJson_FallsBackToQuoteTolerantTextFilter()
    {
        var result = Real().Redact("{\"body\":\"{\\\"apiKey\\\":\\\"sk-abcdefgh12345\\\",\\\"x\\\":\\\"cut off here\"}");

        Assert.DoesNotContain("sk-abcdefgh12345", result);
    }

    /// <summary>Ordinary prose and benign JSON strings are not mangled by the new rules.</summary>
    [Fact]
    public void StringValue_BenignContent_IsUnchanged()
    {
        const string json = "{\"note\":\"a basic understanding of design and signal\",\"body\":\"{\\\"design\\\":\\\"ok\\\",\\\"signal\\\":1}\"}";

        Assert.Equal(json, Real().Redact(json));
    }

    /// <summary>JSON strings nested beyond the unwrap limit fail closed (the field is withheld).</summary>
    [Fact]
    public void StringValue_JsonNestedTooManyLayers_FailsClosed()
    {
        var value = "{\"a\":1}";
        for (var i = 0; i < 12; i++)
        {
            value = JsonSerializer.Serialize(new { v = value });
        }

        Assert.Null(Real().Redact(value));
    }

    /// <summary>The new sensitive key stems redact, and near-misses do not.</summary>
    [Theory]
    [InlineData("webhookUrl", true)]
    [InlineData("webhook_url", true)]
    [InlineData("signature", true)]
    [InlineData("X-Hub-Signature", true)]
    [InlineData("sig", true)]
    [InlineData("signal", false)]
    [InlineData("design", false)]
    public void IsSensitiveKey_NewStems(string name, bool expected) =>
        Assert.Equal(expected, RunPayloadRedactor.IsSensitiveKey(name));
    private static async Task<ApprovalTaskDetailView> DetailAsync(string? input, string? preceding, IRunPayloadRedactor redactor)
    {
        var taskId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var view = new ApprovalTaskView(taskId, runId, "gate", "Gate", "role", "Approver", "Pending", DateTime.UtcNow, DateTime.UtcNow.AddHours(1), Guid.NewGuid(), "WF", 1, null, null, null, null, null);
        var service = new FakeApprovalTaskService { PendingIds = new[] { taskId } };
        var reader = new FakeApprovalTaskListReader { Items = new[] { view }, RunInput = input };
        string? history = null;
        if (preceding is not null)
        {
            var node = JsonSerializer.Serialize(new { NodeId = "gate", PreviousOutputPayloadJson = preceding });
            history = JsonSerializer.Serialize(new[] { new { EventType = 4, Name = "NodeExecutionActivity", Input = JsonSerializer.Serialize(new[] { JsonDocument.Parse(node).RootElement }) } });
        }

        var trace = new FakeRunTraceSource { Trace = new RunTrace(history, null) };
        var inbox = new ApprovalInbox(service, reader, trace, redactor, new NoSecretsMaskerFactory());
        return await inbox.GetAsync(new TenantId(Guid.NewGuid()), taskId);
    }
}
