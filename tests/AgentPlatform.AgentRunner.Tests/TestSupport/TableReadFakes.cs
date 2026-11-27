// File: TableReadFakes.cs
// Test doubles and small builders for the file.read_table node (build-tabular-file-reading T2): an in-memory artifact store that counts reads and can fail, a run attribution reader,
// an intake grant policy, a recording table-read audit that can fail, a fake table reader that blocks or throws, a CSV helper and a tiny hand-written .xlsx builder (inline strings only)
// so the Runner's tests need no binary fixture and no reference to the TabularFiles test project.

using System.IO.Compression;
using System.Text;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.TabularFiles.Application;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

/// <summary>An in-memory artifact reader that counts reads and can be told to fail.</summary>
public sealed class FakeArtifactStore : IArtifactContentReader
{
    private int _finds;
    private int _plaintextReads;

    /// <summary>The artifacts by id: the row and its plaintext.</summary>
    public Dictionary<Guid, (ArtifactMetadata Meta, byte[] Bytes)> Items { get; } = new();

    /// <summary>Thrown by FindReadableAsync when set.</summary>
    public Exception? FindThrows { get; set; }

    /// <summary>Thrown by ReadPlaintextAsync when set.</summary>
    public Exception? ReadThrows { get; set; }

    /// <summary>How many times FindReadableAsync was called.</summary>
    public int Finds => Volatile.Read(ref _finds);

    /// <summary>How many times ReadPlaintextAsync was called.</summary>
    public int PlaintextReads => Volatile.Read(ref _plaintextReads);

    /// <summary>Adds an artifact row and its bytes.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="runId">The owning run (Guid.Empty for an intake artifact).</param>
    /// <param name="bytes">The plaintext.</param>
    /// <param name="contentType">The stored content type.</param>
    /// <param name="intakeMessageId">The owning intake message, or null for a run artifact.</param>
    /// <param name="sizeBytes">The size the row reports (the bytes' length by default).</param>
    /// <returns>The new artifact id.</returns>
    public Guid Add(Guid tenantId, Guid? projectId, Guid runId, byte[] bytes, string contentType = ArtifactContentTypes.OctetStream, Guid? intakeMessageId = null, long? sizeBytes = null)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        Items[id] = (new ArtifactMetadata(id, tenantId, projectId, runId, Guid.NewGuid(), null, "Committed", sizeBytes ?? bytes.Length, 1, now, now.AddDays(1), now.AddDays(1), null, contentType, intakeMessageId), bytes);
        return id;
    }

    /// <inheritdoc/>
    public Task<ArtifactMetadata?> FindReadableAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _finds);
        if (FindThrows is not null)
        {
            throw FindThrows;
        }

        return Task.FromResult(Items.TryGetValue(artifactId, out var item) && item.Meta.TenantId == tenantId ? item.Meta : null);
    }

    /// <inheritdoc/>
    public Task<byte[]> ReadPlaintextAsync(ArtifactMetadata metadata, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _plaintextReads);
        if (ReadThrows is not null)
        {
            throw ReadThrows;
        }

        return Task.FromResult(Items[metadata.ArtifactId].Bytes);
    }
}

/// <summary>A run attribution reader: one project for every run, or an unknown run, or a failure.</summary>
public sealed class FakeAttribution : IRunAttributionReader
{
    /// <summary>The run's project.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>When true, the run is unknown (InvalidOperationException).</summary>
    public bool Unknown { get; set; }

    /// <summary>Thrown when set.</summary>
    public Exception? Throws { get; set; }

    /// <inheritdoc/>
    public Task<RunAttribution> GetAsync(Guid tenantId, Guid runId, CancellationToken ct)
    {
        if (Throws is not null)
        {
            throw Throws;
        }

        return Unknown ? throw new InvalidOperationException("unknown run") : Task.FromResult(new RunAttribution(ProjectId, null));
    }
}

/// <summary>An intake grant policy with a fixed answer or a failure.</summary>
public sealed class FakeIntakePolicy : IIntakeArtifactReadPolicy
{
    /// <summary>The answer.</summary>
    public bool Allow { get; set; }

    /// <summary>Thrown when set.</summary>
    public Exception? Throws { get; set; }

    /// <inheritdoc/>
    public Task<bool> MayReadAsync(Guid tenantId, Guid runId, Guid messageId, CancellationToken cancellationToken) =>
        Throws is not null ? throw Throws : Task.FromResult(Allow);
}

/// <summary>A table-read audit that records every call and can fail for required or optional writes.</summary>
public sealed class RecordingTableAudit : ITableReadAudit
{
    private readonly List<(TableReadAuditRecord Record, bool Required)> _records = new();

    /// <summary>Thrown for a required write when set.</summary>
    public Exception? ThrowOnRequired { get; set; }

    /// <summary>Thrown for an optional write when set.</summary>
    public Exception? ThrowOnOptional { get; set; }

    /// <summary>Every call so far.</summary>
    public IReadOnlyList<(TableReadAuditRecord Record, bool Required)> Records
    {
        get
        {
            lock (_records)
            {
                return _records.ToList();
            }
        }
    }

    /// <inheritdoc/>
    public Task RecordAsync(TableReadAuditRecord record, bool required, CancellationToken cancellationToken)
    {
        lock (_records)
        {
            _records.Add((record, required));
        }

        if (required && ThrowOnRequired is not null)
        {
            throw ThrowOnRequired;
        }

        if (!required && ThrowOnOptional is not null)
        {
            throw ThrowOnOptional;
        }

        return Task.CompletedTask;
    }
}

/// <summary>A table reader that counts calls, can wait for a signal or for its deadline token, and can throw or return a fixed outcome.</summary>
public sealed class FakeTableReader : ITabularFileReader
{
    private int _calls;

    /// <summary>When set, Read blocks until this signal is set (or the token is cancelled).</summary>
    public ManualResetEventSlim? Block { get; set; }

    /// <summary>When true, Read waits for the token to be cancelled and then throws OperationCanceledException.</summary>
    public bool WaitForDeadlineAndThrow { get; set; }

    /// <summary>Thrown by Read when set.</summary>
    public Exception? Throws { get; set; }

    /// <summary>Returned by Read when set (after any blocking).</summary>
    public TabularReadOutcome? Outcome { get; set; }

    /// <summary>How many times Read was called.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <inheritdoc/>
    public TabularReadOutcome Read(ReadOnlyMemory<byte> content, string? storedContentType, TableReadOptions options, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        if (WaitForDeadlineAndThrow)
        {
            ct.WaitHandle.WaitOne();
            ct.ThrowIfCancellationRequested();
        }

        Block?.Wait(ct);
        if (Throws is not null)
        {
            throw Throws;
        }

        return Outcome ?? TabularReadOutcome.Ok("{\"rows\":[],\"rowCount\":0}", 24, new TabularReadFacts("csv", content.Length, 0, 0, 0, false));
    }
}

/// <summary>Builds small CSV and xlsx files for the table-read tests.</summary>
public static class TableTestFiles
{
    /// <summary>A CSV with a header and the given number of invoice rows (Invoice Number, Amount).</summary>
    /// <param name="rows">How many data rows.</param>
    /// <returns>The UTF-8 bytes.</returns>
    public static byte[] InvoiceCsv(int rows)
    {
        var sb = new StringBuilder("Invoice Number,Amount\r\n");
        for (var i = 1; i <= rows; i++)
        {
            sb.Append("INV-").Append(i.ToString("000", System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append(i).Append(".5\r\n");
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>A minimal .xlsx with one sheet of inline-string cells (the first row is the header).</summary>
    /// <param name="sheetName">The sheet name.</param>
    /// <param name="rows">The rows of cell texts.</param>
    /// <returns>The zip bytes.</returns>
    public static byte[] Xlsx(string sheetName, params string[][] rows)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Put(zip, "[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
            Put(zip, "_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Put(zip, "xl/workbook.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"" + System.Security.SecurityElement.Escape(sheetName) + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Put(zip, "xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            var sheet = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            for (var r = 0; r < rows.Length; r++)
            {
                sheet.Append("<row r=\"").Append(r + 1).Append("\">");
                for (var c = 0; c < rows[r].Length; c++)
                {
                    sheet.Append("<c r=\"").Append((char)('A' + c)).Append(r + 1).Append("\" t=\"inlineStr\"><is><t>").Append(System.Security.SecurityElement.Escape(rows[r][c])).Append("</t></is></c>");
                }

                sheet.Append("</row>");
            }

            sheet.Append("</sheetData></worksheet>");
            Put(zip, "xl/worksheets/sheet1.xml", sheet.ToString());
        }

        return stream.ToArray();
    }

    private static void Put(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
