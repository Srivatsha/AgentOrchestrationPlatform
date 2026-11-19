// File: ResultEnvelopeTests.cs
// Tests of the shared output envelope (ADR 0002): the envelope schema, composing the submit_result tool schema with the agent's output schema inside
// "result" (including an output schema that uses local references), validating a submitted envelope (valid, wrong status, missing result, a result that
// breaks the output schema, bad artifact references), the schema-less { text } result, and the typed model's parse and write.

using System.Text.Json;
using AgentPlatform.AgentContracts;
using Xunit;

namespace AgentPlatform.AgentContracts.Tests;

/// <summary>Behaviour of <see cref="ResultEnvelopeSchema"/> and <see cref="AgentResultEnvelope"/>.</summary>
public sealed class ResultEnvelopeTests
{
    private static readonly JsonSchemaValidator Validator = new();

    /// <summary>The envelope schema itself is an acceptable schema.</summary>
    [Fact]
    public void EnvelopeSchema_IsAcceptable() => Assert.Empty(Validator.ValidateSchemaDocument(ResultEnvelopeSchema.EnvelopeSchemaJson));

    /// <summary>The composed submit_result schema is an acceptable schema, with and without an output schema, and with an output schema that uses references.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("{\"type\":\"object\",\"properties\":{\"total\":{\"type\":\"number\"}},\"required\":[\"total\"]}")]
    public void ComposedSchema_IsAcceptable(string? outputSchema) =>
        Assert.Empty(Validator.ValidateSchemaDocument(ResultEnvelopeSchema.BuildSubmitInputSchema(outputSchema)));

    /// <summary>With an AP output schema that uses $defs, the composed schema nests it, rewrites its references, and still validates a good envelope.</summary>
    [Fact]
    public void ComposedSchema_WithReferences_NestsAndRewrites()
    {
        var composed = ResultEnvelopeSchema.BuildSubmitInputSchema(ApContractFixtures.ExtractorOutput);
        Assert.Empty(Validator.ValidateSchemaDocument(composed));
        using var document = JsonDocument.Parse(composed);
        Assert.Equal("#/$defs/agentResult", document.RootElement.GetProperty("properties").GetProperty("result").GetProperty("$ref").GetString());
        var nested = document.RootElement.GetProperty("$defs").GetProperty("agentResult");
        Assert.Equal("#/$defs/agentResult/$defs/line", nested.GetProperty("properties").GetProperty("lines").GetProperty("items").GetProperty("$ref").GetString());

        // The composed document, used as one schema, accepts a good envelope and rejects a bad result.
        Assert.Empty(Validator.Validate(composed, ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultValid)));
        Assert.Contains(Validator.Validate(composed, ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultInvalid)), e => e.Path.StartsWith("$.result", StringComparison.Ordinal));
    }

    /// <summary>Without an output schema the composed result is { text: string }.</summary>
    [Fact]
    public void ComposedSchema_WithoutOutputSchema_IsTextResult()
    {
        var composed = ResultEnvelopeSchema.BuildSubmitInputSchema(null);
        Assert.Empty(Validator.Validate(composed, "{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{\"text\":\"hi\"}}"));
        Assert.NotEmpty(Validator.Validate(composed, "{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{\"x\":1}}"));
    }

    /// <summary>A valid AP envelope passes validation and parses into the typed model.</summary>
    [Fact]
    public void ValidEnvelope_PassesAndParses()
    {
        var json = "{\"status\":\"needs_review\",\"result\":" + ApContractFixtures.ExtractorResultValid + ",\"summary\":\"Total differs from the PO.\","
            + "\"artifacts\":[{\"name\":\"scan.pdf\",\"ref\":\"artifact://" + Guid.NewGuid() + "\",\"rows\":3,\"format\":\"pdf\"}],"
            + "\"evidence\":[{\"kind\":\"source\",\"note\":\"page 1\"}],\"issues\":[{\"code\":\"TOTAL_MISMATCH\",\"message\":\"Total differs.\",\"field\":\"total\"}],\"confidence\":0.6}";
        Assert.Empty(ResultEnvelopeSchema.Validate(Validator, ApContractFixtures.ExtractorOutput, json));

        var envelope = AgentResultEnvelope.Parse(json);
        Assert.Equal(AgentResultEnvelope.Statuses.NeedsReview, envelope.Status);
        Assert.Single(envelope.Artifacts);
        Assert.Equal(3, envelope.Artifacts[0].Rows);
        Assert.Equal("total", envelope.Issues[0].Field);
        Assert.Equal(0.6, envelope.Confidence);
        Assert.True(ResultEnvelopeSchema.TryReadArtifactId(envelope.Artifacts[0].Ref, out _));

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            envelope.WriteMembers(writer);
            writer.WriteEndObject();
        }

        using var written = JsonDocument.Parse(stream.ToArray());
        Assert.Equal("needs_review", written.RootElement.GetProperty("status").GetString());
        Assert.Equal(594, written.RootElement.GetProperty("result").GetProperty("total").GetDecimal());
        Assert.Equal(0.6, written.RootElement.GetProperty("confidence").GetDouble());
    }

    /// <summary>Each way an envelope can be wrong gives an error at the right path.</summary>
    [Theory]
    [InlineData("{\"status\":\"done\",\"summary\":\"s\",\"result\":{}}", "$.status")]
    [InlineData("{\"summary\":\"s\",\"result\":{}}", "$")]
    [InlineData("{\"status\":\"succeeded\",\"result\":{}}", "$")]
    [InlineData("{\"status\":\"succeeded\",\"summary\":\"s\"}", "$")]
    [InlineData("{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{},\"extra\":1}", "$.extra")]
    [InlineData("{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{},\"confidence\":1.5}", "$.confidence")]
    [InlineData("{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{},\"artifacts\":[{\"name\":\"a\",\"ref\":\"https://evil.example/a\"}]}", "$.artifacts[0].ref")]
    [InlineData("{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{},\"artifacts\":[{\"name\":\"a\",\"ref\":\"not-a-guid\"}]}", "$.artifacts[0].ref")]
    [InlineData("{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{},\"artifacts\":[{\"ref\":\"00000000-0000-0000-0000-000000000001\"}]}", "$.artifacts[0]")]
    [InlineData("{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{},\"evidence\":[{\"note\":\"n\"}]}", "$.evidence[0]")]
    [InlineData("{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{},\"issues\":[{\"code\":\"X\"}]}", "$.issues[0]")]
    public void InvalidEnvelope_IsRefused(string json, string expectedPath)
    {
        var errors = ResultEnvelopeSchema.Validate(Validator, "{}", json);
        Assert.Contains(errors, e => e.Path == expectedPath);
    }

    /// <summary>A result that breaks the output schema is reported under $.result with the field path.</summary>
    [Fact]
    public void ResultBreakingOutputSchema_IsReportedUnderResult()
    {
        var errors = ResultEnvelopeSchema.Validate(Validator, ApContractFixtures.ExtractorOutput, ApContractFixtures.Envelope(ApContractFixtures.ExtractorResultInvalid));
        Assert.Contains(errors, e => e.Path == "$.result.total");
        Assert.Contains(errors, e => e.Path == "$.result.currency");
        Assert.Contains(errors, e => e.Path == "$.result.lines[0]");
        Assert.Equal(Enumerable.Empty<string>(), ResultEnvelopeSchema.ToLines(errors).Where(l => l.Contains("594", StringComparison.Ordinal)));
    }

    /// <summary>A failed envelope may leave out the result; a succeeded or needs_review one may not.</summary>
    [Theory]
    [InlineData("failed", false, true)]
    [InlineData("succeeded", false, false)]
    [InlineData("needs_review", false, false)]
    [InlineData("failed", true, true)]
    public void ResultRequirement_DependsOnStatus(string status, bool withBadResult, bool expectedValid)
    {
        var json = "{\"status\":\"" + status + "\",\"summary\":\"s\"" + (withBadResult ? ",\"result\":{\"total\":\"nope\"}" : string.Empty) + "}";
        var errors = ResultEnvelopeSchema.Validate(Validator, ApContractFixtures.ExtractorOutput, json);
        Assert.Equal(expectedValid, errors.Count == 0);
    }

    /// <summary>Without an output schema the result must be { text: string }.</summary>
    [Fact]
    public void SchemaLess_ResultMustBeText()
    {
        Assert.Empty(ResultEnvelopeSchema.Validate(Validator, null, "{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{\"text\":\"hi\"}}"));
        Assert.NotEmpty(ResultEnvelopeSchema.Validate(Validator, null, "{\"status\":\"succeeded\",\"summary\":\"s\",\"result\":{\"total\":1}}"));
    }

    /// <summary>The synthesized envelope for a text answer carries it as result.text, status succeeded.</summary>
    [Fact]
    public void FromText_SynthesizesSucceededEnvelope()
    {
        var envelope = AgentResultEnvelope.FromText("hello");
        Assert.Equal("succeeded", envelope.Status);
        Assert.Equal("{\"text\":\"hello\"}", envelope.ResultJson);
    }

    /// <summary>Artifact reference parsing accepts a GUID with or without the artifact:// prefix and nothing else.</summary>
    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000001", true)]
    [InlineData("artifact://00000000-0000-0000-0000-000000000001", true)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)]
    [InlineData("artifact://", false)]
    [InlineData("file:///x", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryReadArtifactId_Cases(string? reference, bool expected) =>
        Assert.Equal(expected, ResultEnvelopeSchema.TryReadArtifactId(reference, out _));
}
