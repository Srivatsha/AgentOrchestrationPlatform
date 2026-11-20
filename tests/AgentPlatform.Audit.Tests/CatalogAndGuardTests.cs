// File: CatalogAndGuardTests.cs
// Pure tests (no database) of the allow-list catalog, the secret-shaped guard and the canonical hash: an unknown event type, an unknown attribute, an
// over-long or mistyped value, a category mismatch and every secret-shaped shape are REFUSED at write time (with a message that never echoes the value);
// legitimate values (guids, digests, ordinary text, logical secret names) pass; registration is open to other components but a conflicting re-registration
// is refused; the canonical JSON is sorted and the hash is deterministic and sensitive to every field.

using AgentPlatform.Audit.Domain;
using Xunit;

namespace AgentPlatform.Audit.Tests;

/// <summary>Allow-list, guard and canonicalization rules.</summary>
public sealed class CatalogAndGuardTests
{
    private static AuditEventTypeCatalog Catalog()
    {
        var catalog = new AuditEventTypeCatalog();
        catalog.Register(new TestEventTypes());
        return catalog;
    }

    private static AuditEvent Event(string type = TestEventTypes.Main, string category = TestEventTypes.Category, params (string Key, object? Value)[] attributes) => new()
    {
        Category = category,
        EventType = type,
        Attributes = attributes.ToDictionary(a => a.Key, a => a.Value),
    };

    private static AuditWriteException Refusal(AuditEvent e)
    {
        var ex = Assert.Throws<AuditWriteException>(() => Catalog().Validate(e));
        Assert.Equal(AuditWriteFailure.Refused, ex.Reason);
        return ex;
    }

    /// <summary>An event type nobody registered is refused.</summary>
    [Fact]
    public void UnknownEventType_IsRefused() => Refusal(Event("not.registered"));

    /// <summary>The category must match the registered one.</summary>
    [Fact]
    public void WrongCategory_IsRefused() => Refusal(Event(category: "credentials"));

    /// <summary>An attribute that is not declared for the event type is refused.</summary>
    [Fact]
    public void UnknownAttribute_IsRefused() => Refusal(Event(attributes: ("undeclared", "x")));

    /// <summary>A string longer than its declared maximum is refused.</summary>
    [Fact]
    public void OverLongValue_IsRefused() => Refusal(Event(attributes: ("hidden", new string('a', 101))));

    /// <summary>A value of the wrong kind is refused (text for an integer, an integer for text, a bad guid, a short digest).</summary>
    [Theory]
    [InlineData("count", "five")]
    [InlineData("note", 5)]
    [InlineData("ok", "yes")]
    [InlineData("someId", "not-a-guid")]
    [InlineData("digest", "abcd")]
    public void WrongKind_IsRefused(string name, object value) => Refusal(Event(attributes: (name, value)));

    /// <summary>Every secret-shaped shape is refused, and the refusal message names the attribute but never the value.</summary>
    [Theory]
    [InlineData("eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ4In0.c2ln")]
    [InlineData("-----BEGIN PRIVATE KEY-----")]
    [InlineData("-----BEGIN CERTIFICATE-----")]
    [InlineData("Bearer abcdef0123")]
    [InlineData("Basic dXNlcjpwYXNz")]
    [InlineData("password=hunter2")]
    [InlineData("Server=db;User Id=sa;Password=x")]
    [InlineData("pwd = abc")]
    [InlineData("api_key: 12345abcde")]
    [InlineData("token=abcdef123456")]
    [InlineData("AKIAABCDEFGHIJKLMNOP")]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVowMTIzNDU2Nzg5")]
    [InlineData("secret/data/agentplatform/db")]
    [InlineData("vault://kv/payments")]
    [InlineData("credentials/6f1c1a52-6a43-4d52-a2f7-1a9b0f7d11aa/http-api/x")]
    [InlineData("https://x.example/?sig=abc")]
    [InlineData("sk-proj-AbCdEfGhIjKlMnOpQrStUvWx")]
    [InlineData("sk-abcdefghijklmnop")]
    [InlineData("AIzaSyAbCdEfGhIjKlMnOpQrStUvWxYz012345")]
    [InlineData("gsk_AbCdEfGhIjKlMnOpQrSt")]
    [InlineData("xai-AbCdEfGhIjKlMnOpQrSt")]
    [InlineData("hf_AbCdEfGhIjKlMnOpQrSt")]
    public void SecretShapedValues_AreRefused(string value)
    {
        var ex = Refusal(Event(attributes: ("note", value)));
        Assert.DoesNotContain(value, ex.Message, StringComparison.Ordinal);
        Assert.Contains("note", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>PA-F13: every LLM provider key prefix is caught by the ProviderApiKey rule itself, not only by a long-run rule.</summary>
    /// <param name="value">A short provider-key-shaped value.</param>
    [Theory]
    [InlineData("sk-proj-AbCdEfGhIjKlMnOpQrStUvWx")]
    [InlineData("sk-ant-api03-AbCdEfGhIjKl")]
    [InlineData("route/sk-abcdefghijklmnop")]
    [InlineData("AIzaSyAbCdEfGhIjKlMnOpQrStUvWxYz012345")]
    [InlineData("gsk_AbCdEfGhIjKlMnOpQrSt")]
    [InlineData("xai-AbCdEfGhIjKlMnOpQrSt")]
    [InlineData("hf_AbCdEfGhIjKlMnOpQrSt")]
    public void ProviderKeyPrefixes_MatchTheProviderApiKeyRule(string value)
    {
        Assert.Equal("ProviderApiKey", AuditSecretGuard.Default.FindMatch(value));
    }

    /// <summary>PA-F13: identifiers that merely contain the prefixes inside a word, or are too short to be a key, still pass.</summary>
    /// <param name="value">A legitimate identifier.</param>
    [Theory]
    [InlineData("risk-assessment-workflow-v2")]
    [InlineData("task-queue-invoice-exceptions")]
    [InlineData("desk-approvals-routing")]
    [InlineData("sk-short")]
    [InlineData("hf_model")]
    [InlineData("xai-grok")]
    [InlineData("openai-primary")]
    public void ProviderKeyPrefixes_InsideWordsOrShort_Pass(string value)
    {
        Assert.Null(AuditSecretGuard.Default.FindMatch(value));
    }

    /// <summary>The typed text columns are guarded too, and a configured extra fragment (a vault path prefix) is refused.</summary>
    [Fact]
    public void TypedColumns_AreGuarded_AndConfiguredFragmentsToo()
    {
        Refusal(Event() with { ScopeName = "password=abc" });
        Refusal(Event() with { ReasonCode = "eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ4In0.c2ln" });
        var catalog = new AuditEventTypeCatalog(new AuditSecretGuard(new[] { "agentplatform/prod-prefix" }));
        catalog.Register(new TestEventTypes());
        var ex = Assert.Throws<AuditWriteException>(() => catalog.Validate(Event(attributes: ("note", "see agentplatform/prod-prefix/x"))));
        Assert.Equal(AuditWriteFailure.Refused, ex.Reason);
    }

    /// <summary>Ordinary values pass: text, logical secret names, guids, digests, numbers, flags.</summary>
    [Fact]
    public void LegitimateValues_Pass_AndTheJsonIsCanonical()
    {
        var id = Guid.NewGuid();
        var digest = new string('A', 64);
        var validated = Catalog().Validate(Event(TestEventTypes.Main, TestEventTypes.Category, ("note", "service-auth/runner-public-key refreshed"), ("count", 3), ("ok", true), ("someId", id), ("digest", digest), ("hidden", null)));
        Assert.Equal($"{{\"count\":3,\"digest\":\"{digest.ToLowerInvariant()}\",\"note\":\"service-auth/runner-public-key refreshed\",\"ok\":true,\"someId\":\"{id:D}\"}}", validated.AttributesJson);
        Assert.Equal(new[] { "count", "note", "ok" }, validated.Loggable.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal("{}", Catalog().Validate(Event()).AttributesJson);
    }

    /// <summary>Other components register their types; a conflicting re-registration is refused, an identical one is a no-op.</summary>
    [Fact]
    public void Registration_IsOpen_ButConflictsAreRefused()
    {
        var catalog = Catalog();
        catalog.Register(AuditEventTypeDefinition.Of("other.component.happened", "other", AuditAttributeSpec.Text("what", 10)));
        Assert.NotNull(catalog.Find("other.component.happened"));
        catalog.Register(AuditEventTypeDefinition.Of("other.component.happened", "other", AuditAttributeSpec.Text("what", 10)));
        Assert.Throws<ArgumentException>(() => catalog.Register(AuditEventTypeDefinition.Of("other.component.happened", "other", AuditAttributeSpec.Text("what", 11))));
        Assert.Throws<ArgumentException>(() => catalog.Register(AuditEventTypeDefinition.Of("Bad Name", "other")));
        Assert.Throws<ArgumentException>(() => catalog.Register(AuditEventTypeDefinition.Of("ok.name", "other", AuditAttributeSpec.Text("a", 5), AuditAttributeSpec.Text("a", 5))));
    }

    /// <summary>The hash is deterministic, chains on the previous hash and changes with any field.</summary>
    [Fact]
    public void Hash_IsDeterministic_AndSensitiveToEveryFieldAndToThePreviousHash()
    {
        var record = new AuditRecord
        {
            ChainId = 1, Sequence = 5, EventId = Guid.Parse("11111111-1111-1111-1111-111111111111"), OccurredAtUtc = new DateTime(2026, 11, 18, 1, 2, 3, DateTimeKind.Utc).AddTicks(1234567),
            Category = "c", EventType = "e", Outcome = "Granted", PrincipalType = "Service", AttributesJson = "{}",
        };
        var genesis = AuditHashing.Genesis;
        var h1 = AuditHashing.Compute(genesis, record);
        Assert.Equal(h1, AuditHashing.Compute(genesis, record));
        Assert.Contains("OccurredAtUtc=28:2026-11-18T01:02:03.1234567Z", AuditHashing.Canonicalize(record));
        Assert.NotEqual(h1, AuditHashing.Compute(new byte[32].Select(_ => (byte)1).ToArray(), record));
        foreach (var changed in new[]
        {
            record with { Sequence = 6 }, record with { ReasonCode = "x" }, record with { TenantId = Guid.NewGuid() }, record with { CallerIp = "1.2.3.4" },
            record with { CallerHostReported = "h" }, record with { AttributesJson = "{\"a\":1}" }, record with { DurationMs = 1 }, record with { Outcome = "Denied" },
        })
        {
            Assert.NotEqual(h1, AuditHashing.Compute(genesis, changed));
        }

        // null and empty differ, and the length prefix keeps "ab"+"c" apart from "a"+"bc".
        Assert.NotEqual(AuditHashing.Compute(genesis, record with { ReasonCode = null }), AuditHashing.Compute(genesis, record with { ReasonCode = string.Empty }));
        Assert.NotEqual(AuditHashing.Compute(genesis, record with { ReasonCode = "ab", NodeId = "c" }), AuditHashing.Compute(genesis, record with { ReasonCode = "a", NodeId = "bc" }));
    }

    /// <summary>Control characters are stripped and text is truncated to the column width without splitting a surrogate pair.</summary>
    [Fact]
    public void Clean_StripsControlCharacters_AndTruncates()
    {
        Assert.Equal("a  b", AuditFieldLimits.Clean("a\r\nb", 10));
        Assert.Null(AuditFieldLimits.Clean("  \t ", 10));
        Assert.Equal(5, AuditFieldLimits.Clean("abcdefghij", 5)!.Length);
        Assert.Equal("ab", AuditFieldLimits.Clean("ab" + char.ConvertFromUtf32(0x1F600), 3));
    }
}


