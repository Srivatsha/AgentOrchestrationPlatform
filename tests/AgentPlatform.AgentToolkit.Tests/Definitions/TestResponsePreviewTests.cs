// File: TestResponsePreviewTests.cs
// Control W13 of the connection wizard threat model (connection-wizard.md 5.3 step 6): the preview of a credentialed test is the SHAPE of the response, never its content.
// Proven here with marker values: no value ever appears; keys are cut to 64 characters with control, bidi and zero-width characters replaced; leased credential values and
// secret-like keys are removed from keys; the whole preview is at most 512 characters and always valid JSON; a non-JSON body gives only the media type and the byte count; and the
// reader never takes more than 64 KiB from the response stream.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Definitions;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Definitions;

/// <summary>W13: the bounded, scrubbed response preview.</summary>
public sealed class TestResponsePreviewTests
{
    private static readonly IReadOnlyList<string> NoScrub = Array.Empty<string>();

    private static string Preview(string json, IReadOnlyList<string>? scrub = null, string type = "application/json") =>
        TestResponsePreview.Build(Encoding.UTF8.GetBytes(json), false, type, scrub ?? NoScrub);

    /// <summary>W13: every value of every kind is replaced by a type token; none of the marker values appears; arrays show the first element's shape and a count.</summary>
    [Fact]
    public void NoValueEverAppears()
    {
        var json = "{\"name\":\"MARKER-NAME-77\",\"age\":424242,\"admin\":true,\"nothing\":null,\"tags\":[\"MARKER-TAG-1\",\"MARKER-TAG-2\"],\"address\":{\"street\":\"MARKER-STREET\",\"zip\":9999}}";

        var preview = Preview(json);

        Assert.DoesNotContain("MARKER", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("424242", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("9999", preview, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(preview);
        var root = document.RootElement;
        Assert.Equal("<string>", root.GetProperty("name").GetString());
        Assert.Equal("<number>", root.GetProperty("age").GetString());
        Assert.Equal("<bool>", root.GetProperty("admin").GetString());
        Assert.Equal("<null>", root.GetProperty("nothing").GetString());
        Assert.Equal("<string>", root.GetProperty("tags")[0].GetString());
        Assert.Equal("<2 items>", root.GetProperty("tags")[1].GetString());
        Assert.Equal("<string>", root.GetProperty("address").GetProperty("street").GetString());
    }

    /// <summary>W13: a top-level array, an empty array and scalar documents are shapes too, never values.</summary>
    [Fact]
    public void ArraysAndScalars()
    {
        Assert.Equal("[{\"id\":\"<number>\"},\"<3 items>\"]", Preview("[{\"id\":1},{\"id\":2},{\"id\":3}]"));
        Assert.Equal("[]", Preview("[]"));
        Assert.Equal("\"<string>\"", Preview("\"MARKER\""));
        Assert.Equal("\"<number>\"", Preview("42"));
    }

    /// <summary>W13: keys are cut to 64 characters, control, bidi and zero-width characters become "?", a leased value inside a key is removed, and secret-like key names are redacted.</summary>
    [Fact]
    public void KeysCutAndScrubbed()
    {
        var longKey = new string('k', 100);
        var json = "{\"" + longKey + "\":1,\"a\\u0007b\":1,\"c\\u202Ed\":1,\"e\\u200Bf\":1,\"has-LEASED-VALUE-123-inside\":1,\"api_key\":\"x\",\"Authorization\":\"y\",\"eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2ln\":1}";

        var preview = Preview(json, new[] { "LEASED-VALUE-123" });

        using var document = JsonDocument.Parse(preview);
        var keys = document.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains(new string('k', 64), keys);
        Assert.DoesNotContain(longKey, preview, StringComparison.Ordinal);
        Assert.Contains("a?b", keys);
        Assert.Contains("c?d", keys);
        Assert.Contains("e?f", keys);
        Assert.DoesNotContain("LEASED-VALUE-123", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("api_key", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("Authorization", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGci", preview, StringComparison.Ordinal);
        Assert.True(keys.Count(k => k == "<redacted>") >= 4);
    }

    /// <summary>W13: whatever the body, the preview is at most 512 characters and valid JSON (wide, deep and many-key documents are tightened until they fit).</summary>
    [Fact]
    public void AtMost512()
    {
        var wide = "{" + string.Join(',', Enumerable.Range(0, 200).Select(i => "\"field_number_" + i + "_with_a_long_name\":\"v\"")) + "}";
        var deep = string.Concat(Enumerable.Repeat("{\"level\":", 30)) + "1" + new string('}', 30);
        var nested = "{" + string.Join(',', Enumerable.Range(0, 40).Select(i => "\"group_" + i + "\":{\"a\":{\"b\":{\"c\":1}}}")) + "}";

        foreach (var body in new[] { wide, deep, nested })
        {
            var preview = Preview(body);
            Assert.True(preview.Length <= TestResponsePreview.MaxPreviewLength, $"preview is {preview.Length} characters");
            using var document = JsonDocument.Parse(preview);
            Assert.NotEqual(JsonValueKind.Undefined, document.RootElement.ValueKind);
        }
    }

    /// <summary>W13: depth is at most 4 and at most 40 keys appear in the first attempt.</summary>
    [Fact]
    public void DepthAndKeyLimits()
    {
        var deep = "{\"a\":{\"b\":{\"c\":{\"d\":{\"e\":1}}}}}";
        var preview = Preview(deep);
        Assert.Equal("{\"a\":{\"b\":{\"c\":{\"d\":\"<object>\"}}}}", preview);
        var manyKeys = "{" + string.Join(',', Enumerable.Range(0, 100).Select(i => "\"k" + i + "\":1")) + "}";
        using var document = JsonDocument.Parse(Preview(manyKeys));
        Assert.True(document.RootElement.EnumerateObject().Count() <= 41); // up to 40 keys plus the "<more keys>" marker
    }

    /// <summary>W13: anything that is not JSON, a truncated body, an unparsable body or a missing type yields only the sanitised media type and the byte count; a hostile type is "unknown".</summary>
    [Fact]
    public void NonJson_TypeAndLengthOnly()
    {
        var html = "<html>MARKER-SECRET-PAGE</html>";
        var preview = TestResponsePreview.Build(Encoding.UTF8.GetBytes(html), false, "text/html; charset=utf-8", NoScrub);
        Assert.Equal("{\"contentType\":\"text/html\",\"bytes\":" + html.Length + "}", preview);
        Assert.DoesNotContain("MARKER", preview, StringComparison.Ordinal);

        Assert.Equal("{\"contentType\":\"unknown\",\"bytes\":3}", TestResponsePreview.Build("abc"u8, false, null, NoScrub));
        Assert.Equal("{\"contentType\":\"unknown\",\"bytes\":3}", TestResponsePreview.Build("abc"u8, false, "text/<script>\"x", NoScrub));
        Assert.Equal("{\"contentType\":\"application/json\",\"bytes\":9}", TestResponsePreview.Build("{\"a\":1,\"b"u8, false, "application/json", NoScrub)); // unparsable
        Assert.Equal("{\"contentType\":\"application/json\",\"bytes\":7,\"truncated\":true}", TestResponsePreview.Build("{\"a\":1}"u8, true, "application/json", NoScrub)); // cut at the read cap
        Assert.Equal("{\"contentType\":\"application/vnd.api+json\",\"bytes\":5}", TestResponsePreview.Build("{\"a\":"u8, false, "application/vnd.api+json", NoScrub));
        Assert.StartsWith("{\"a\"", TestResponsePreview.Build("{\"a\":1}"u8, false, "application/problem+json", NoScrub));
    }

    /// <summary>W13: the reader takes at most 64 KiB from the stream and never buffers beyond the cap, however long the body claims to be.</summary>
    [Fact]
    public async Task ReadsAtMost64KiB()
    {
        var stream = new CountingStream(long.MaxValue / 4); // an effectively endless body
        var (data, truncated) = await TestResponsePreview.ReadBoundedAsync(stream, TestResponsePreview.MaxBodyBytes, CancellationToken.None);

        Assert.Equal(64 * 1024, data.Length);
        Assert.True(truncated);
        Assert.True(stream.BytesServed <= 64 * 1024 + 1, $"{stream.BytesServed} bytes were read");

        var (small, smallTruncated) = await TestResponsePreview.ReadBoundedAsync(new MemoryStream(new byte[100]), TestResponsePreview.MaxBodyBytes, CancellationToken.None);
        Assert.Equal(100, small.Length);
        Assert.False(smallTruncated);

        var (exact, exactTruncated) = await TestResponsePreview.ReadBoundedAsync(new MemoryStream(new byte[64 * 1024]), TestResponsePreview.MaxBodyBytes, CancellationToken.None);
        Assert.Equal(64 * 1024, exact.Length);
        Assert.False(exactTruncated);
    }

    private sealed class CountingStream : Stream
    {
        private readonly long _length;

        public CountingStream(long length) => _length = length;

        public long BytesServed { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position { get => BytesServed; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => Fill(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Fill(buffer.Span));

        private int Fill(Span<byte> span)
        {
            var n = (int)Math.Min(span.Length, _length - BytesServed);
            span[..n].Fill(0x41);
            BytesServed += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
