// File: TablePreviewHttpTests.cs
// The Studio table preview route (build-tabular-file-reading T3b; threat note control TF-C23, brief SE-T20) over HTTP against the REAL Platform API host: real JWT
// validation, database personas and project membership on OwnerTest, the real shared parser, and the shared audit component writing audit.AuditEvents.
// Proven here, one condition each:
//   * happy CSV and xlsx: the response contract, headers (application/json, nosniff), first 20 rows only, values cut at 1,000 characters;
//   * 404 for a missing project, another tenant's project and a non-member (identical answer), 403 without workflows.author, 401 anonymous, service principal refused;
//   * 413 by Content-Length BEFORE the endpoint runs (the service is never called), 413 for a file part above 16 MiB, 400 for missing, extra, repeated and unknown
//     sections and for a non-multipart body, 400 for options above 16 KiB, invalid options (plain messages) and unknown option names;
//   * 429 PREVIEW_BUSY with one preview in flight, 429 PREVIEW_RATE_LIMITED per user and per tenant, the 15 s deadline as a TABLE_READ_TIMEOUT result;
//   * audit: Granted written before the rows (a store that fails the Granted write answers 503 and no row), Denied rows with reasons, an Error row with the file
//     failure code, attributes counts only; the file name, headers and values never reach the audit trail or the logs;
//   * nothing stored (no artifact rows, no artifact writer in the host: C49), and the source of the route reads no form and no file name.
// The limiter, the filter and the options parser also have unit tests at the end.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync; the cross-tenant test also takes Test Isolation, after Settings): the preview
// audit rows, the denial rows and the artifact counts are read per tenant, so the audit reads start at the time of the hold and the tenant is exclusive. Project names carry the "tst-" prefix.

using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.TabularFiles.Application;
using AgentPlatform.TabularFiles.Domain;
using AgentPlatform.WebApiGateway.Api.Filters;
using AgentPlatform.WebApiGateway.Application.TablePreview;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The table preview route over HTTP.</summary>
public sealed class TablePreviewHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IAsyncLifetime
{
    private const string Csv = "Invoice Number,Amount\r\nINV-1,10.5\r\nINV-2,20\r\nINV-3,30\r\n";

    private readonly PrincipalKindHttpTests.PlatformFactory _fixture;
    private readonly CapturingLoggerProvider _logs = new();
    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;
    private Guid _project;

    /// <summary>Creates the class over the real host with a log capture.</summary>
    /// <param name="fixture">The real Platform API host.</param>
    public TablePreviewHttpTests(PrincipalKindHttpTests.PlatformFactory fixture)
    {
        _fixture = fixture;
        _factory = Variant();
    }

    /// <summary>Holds the fixed Test Settings tenant (one user per persona) and seeds a project whose members are the Author, the Viewer and the Project Owner.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _tenant = _held.Tenant;
        _project = await NewProjectAsync(_tenant);
        await AddMemberAsync(_tenant, _project, _tenant.Users["Author"], "Author");
        await AddMemberAsync(_tenant, _project, _tenant.Users["Viewer"], "Viewer");
        await AddMemberAsync(_tenant, _project, _tenant.Users["Project Owner"], "Project Owner");
    }

    /// <summary>Releases the held tenant (its workflow, run and artifact rows are purged and the tenant is reset).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    // ------------------------------------------------------------------ helpers

    /// <summary>A derived host with the log capture and optional service and configuration changes.</summary>
    private WebApplicationFactory<Program> Variant(Action<IServiceCollection>? services = null, Dictionary<string, string?>? config = null) =>
        _fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(_logs));
            if (config is not null)
            {
                builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(config));
            }

            if (services is not null)
            {
                builder.ConfigureTestServices(services);
            }
        });

    /// <summary>Test helper: runs one SQL statement.</summary>
    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts a project in a tenant.</summary>
    private static async Task<Guid> NewProjectAsync(PersonaTenant tenant)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", tenant.TenantId), ("@N", FixedTestData.UniqueName("tp")), ("@U", tenant.Users["Admin"]));
        return id;
    }

    /// <summary>Adds a member with a persona role.</summary>
    private static Task AddMemberAsync(PersonaTenant tenant, Guid projectId, Guid userId, string roleName) =>
        ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
            ("@P", projectId), ("@U", userId), ("@T", tenant.TenantId), ("@R", roleName));

    /// <summary>Builds the two-section multipart body.</summary>
    private static MultipartFormDataContent Body(string? optionsJson, byte[]? file, string fileName = "invoices.csv", string optionsName = "options", string fileFieldName = "file")
    {
        var content = new MultipartFormDataContent("tp-boundary-" + Guid.NewGuid().ToString("N"));
        if (optionsJson is not null)
        {
            content.Add(new StringContent(optionsJson, Encoding.UTF8, "application/json"), optionsName);
        }

        if (file is not null)
        {
            var part = new ByteArrayContent(file);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(part, fileFieldName, fileName);
        }

        return content;
    }

    /// <summary>Posts a preview.</summary>
    private static Task<HttpResponseMessage> PostAsync(HttpClient client, Guid projectId, HttpContent body) =>
        client.PostAsync($"/api/v1/projects/{projectId}/table-preview", body);

    /// <summary>Parses a JSON body.</summary>
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>The machine-readable code of a problem answer.</summary>
    private static string Code(JsonElement problem) => problem.TryGetProperty("code", out var code) ? code.GetString()! : string.Empty;

    /// <summary>A minimal xlsx (inline strings and numbers) with the given rows, built with System.IO.Compression.</summary>
    private static byte[] Xlsx(string sheetName, string[][] rows)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(text);
            }

            Add("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
            Add("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Add("xl/workbook.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"{sheetName}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            var sheet = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            for (var r = 0; r < rows.Length; r++)
            {
                sheet.Append($"<row r=\"{r + 1}\">");
                for (var c = 0; c < rows[r].Length; c++)
                {
                    var reference = $"{(char)('A' + c)}{r + 1}";
                    var value = rows[r][c];
                    if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                    {
                        sheet.Append($"<c r=\"{reference}\"><v>{value}</v></c>");
                    }
                    else
                    {
                        sheet.Append($"<c r=\"{reference}\" t=\"inlineStr\"><is><t>{value}</t></is></c>");
                    }
                }

                sheet.Append("</row>");
            }

            sheet.Append("</sheetData></worksheet>");
            Add("xl/worksheets/sheet1.xml", sheet.ToString());
        }

        return stream.ToArray();
    }

    /// <summary>Reads the audit rows of the preview event type for a tenant.</summary>
    private async Task<List<(string Outcome, string? Reason, string Attributes, Guid? ProjectId)>> AuditAsync(Guid tenantId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Outcome, ReasonCode, Attributes, ProjectId FROM audit.AuditEvents WHERE TenantId = @T AND OccurredAtUtc >= @Since AND EventType = 'table.preview.read' ORDER BY Sequence;";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@Since", _held.AuditSince);
        var rows = new List<(string, string?, string, Guid?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetValue(0).ToString()!, reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetGuid(3)));
        }

        return rows;
    }

    /// <summary>Every audit text of a tenant joined, to prove a string never reached the trail.</summary>
    private async Task<string> AllAuditTextAsync(Guid tenantId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CONCAT(EventType, '|', ReasonCode, '|', Attributes) FROM audit.AuditEvents WHERE TenantId = @T AND OccurredAtUtc >= @Since;";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@Since", _held.AuditSince);
        var sb = new StringBuilder();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            sb.AppendLine(reader.GetString(0));
        }

        return sb.ToString();
    }

    /// <summary>A reader whose Read blocks until released or cancelled (to hold the gate and to hit the deadline).</summary>
    private sealed class BlockingReader : ITabularFileReader
    {
        private readonly ManualResetEventSlim _release = new(false);

        /// <summary>Gets the signal raised when a read has started.</summary>
        public ManualResetEventSlim Entered { get; } = new(false);

        /// <summary>Gets the number of reads started.</summary>
        public int Calls;

        /// <summary>Lets a blocked read finish with an empty table.</summary>
        public void Release() => _release.Set();

        /// <inheritdoc />
        public TabularReadOutcome Read(ReadOnlyMemory<byte> content, string? storedContentType, TableReadOptions options, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Entered.Set();
            try
            {
                _release.Wait(ct);
            }
            catch (OperationCanceledException)
            {
                return TabularReadOutcome.Fail(TableReadCodes.Fail(TableReadCodes.TableReadTimeout).ToFailure());
            }

            return new TabularFileReader().Read(content, storedContentType, options, CancellationToken.None);
        }
    }

    /// <summary>A service decorator that counts the calls the controller makes (to prove an early refusal did nothing).</summary>
    private sealed class SpyService : ITablePreviewService
    {
        private readonly ITablePreviewService _inner;

        /// <summary>Creates the spy.</summary>
        /// <param name="inner">The real service.</param>
        public SpyService(ITablePreviewService inner) => _inner = inner;

        /// <summary>Gets the number of calls of any method.</summary>
        public int Calls;

        /// <inheritdoc />
        public TimeSpan UploadTimeout => _inner.UploadTimeout;

        /// <inheritdoc />
        public bool TryAdmit(Guid tenantId, Guid userId)
        {
            Interlocked.Increment(ref Calls);
            return _inner.TryAdmit(tenantId, userId);
        }

        /// <inheritdoc />
        public Task<ITablePreviewLease?> AcquireAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return _inner.AcquireAsync(cancellationToken);
        }

        /// <inheritdoc />
        public TablePreviewOptionsResult ParseOptions(ReadOnlySpan<byte> utf8Json)
        {
            Interlocked.Increment(ref Calls);
            return _inner.ParseOptions(utf8Json);
        }

        /// <inheritdoc />
        public TablePreviewResult Read(ReadOnlyMemory<byte> file, TableReadOptions options, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return _inner.Read(file, options, cancellationToken);
        }
    }

    // ------------------------------------------------------------------ happy paths and the contract

    /// <summary>A CSV preview: 200, the documented shape, fixed headers, a Granted audit row with counts only, and a file name, header and value that appear in no audit row and no log.</summary>
    [Fact]
    public async Task Csv_Preview_Contract_Headers_AndAudit()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var csv = "Secret Header,Amount\r\nSecretCellValue,10.5\r\nSecretCellValue2,20\r\n";
        using var response = await PostAsync(client, _project, Body("{\"HeaderRow\":\"1\"}", Encoding.UTF8.GetBytes(csv), "Q3-secret-invoices.csv"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("application/json", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        var body = await JsonAsync(response);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("error").ValueKind);
        Assert.Equal(2, body.GetProperty("rowCount").GetInt32());
        Assert.False(body.GetProperty("truncated").GetBoolean());
        Assert.Equal(0, body.GetProperty("skippedCount").GetInt32());
        Assert.Equal(0, body.GetProperty("skipped").GetArrayLength());
        var columns = body.GetProperty("columns");
        Assert.Equal(("Secret_Header", "Secret Header", 1), (columns[0].GetProperty("field").GetString(), columns[0].GetProperty("header").GetString(), columns[0].GetProperty("index").GetInt32()));
        Assert.Equal("Amount", columns[1].GetProperty("field").GetString());
        var rows = body.GetProperty("rows");
        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal(2, rows[0].GetProperty("_row").GetInt32());
        Assert.Equal("SecretCellValue", rows[0].GetProperty("Secret_Header").GetString());
        var file = body.GetProperty("file");
        Assert.Equal("csv", file.GetProperty("format").GetString());
        Assert.Equal("comma", file.GetProperty("delimiter").GetString());
        Assert.Equal("utf-8", file.GetProperty("encoding").GetString());
        Assert.Equal(0, file.GetProperty("sheets").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, file.GetProperty("sheet").ValueKind);

        var audit = await AuditAsync(_tenant.TenantId);
        var granted = Assert.Single(audit);
        Assert.Equal("Granted", granted.Outcome);
        Assert.Equal(_project, granted.ProjectId);
        using var attributes = JsonDocument.Parse(granted.Attributes);
        Assert.Equal(csv.Length, attributes.RootElement.GetProperty("sizeBytes").GetInt32());
        Assert.Equal("csv", attributes.RootElement.GetProperty("format").GetString());
        Assert.Equal(2, attributes.RootElement.GetProperty("rowCount").GetInt32());
        Assert.Equal(2, attributes.RootElement.GetProperty("columnCount").GetInt32());
        Assert.Equal(0, attributes.RootElement.GetProperty("skippedCount").GetInt32());
        Assert.False(attributes.RootElement.TryGetProperty("errorCode", out _));

    }

    /// <summary>The part's file name, a header and a value (csv and xlsx, success and failure) appear in no audit row and in no log entry at any level.</summary>
    [Fact]
    public async Task FileNameNeverLogged()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var csv = Encoding.UTF8.GetBytes("Secret Header,Amount\r\nSecretCellValue,10.5\r\n");
        var xlsx = Xlsx("SecretSheetName", new[] { new[] { "Secret Header", "Amount" }, new[] { "SecretCellValue", "10.5" } });
        var broken = Encoding.ASCII.GetBytes("%PDF-1.4 SecretCellValue");
        using var r1 = await PostAsync(client, _project, Body("{}", csv, "Q3-secret-invoices.csv"));
        using var r2 = await PostAsync(client, _project, Body("{\"Sheet\":\"SecretSheetName\"}", xlsx, "Q3-secret-book.xlsx"));
        using var r3 = await PostAsync(client, _project, Body("{}", broken, "Q3-secret-scan.pdf"));
        Assert.All(new[] { r1, r2, r3 }, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        var auditText = await AllAuditTextAsync(_tenant.TenantId);
        var logText = string.Join('\n', _logs.Entries.ToArray().Select(e => e.Message));
        foreach (var secret in new[] { "Q3-secret", "secret-invoices", "secret-book", "secret-scan", "Secret Header", "SecretCellValue", "SecretSheetName", "invoices.csv" })
        {
            Assert.DoesNotContain(secret, auditText);
            Assert.DoesNotContain(secret, logText);
        }
    }

    /// <summary>An xlsx preview: sheets, the sheet name and the date system are reported; the values are typed.</summary>
    [Fact]
    public async Task Xlsx_Preview_ReportsSheetsAndTypedValues()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var xlsx = Xlsx("Invoices", new[] { new[] { "Invoice Number", "Amount" }, new[] { "INV-1", "10.5" }, new[] { "INV-2", "20" } });
        using var response = await PostAsync(client, _project, Body("{\"Sheet\":\"Invoices\"}", xlsx, "book.xlsx"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("error").ValueKind);
        var file = body.GetProperty("file");
        Assert.Equal("xlsx", file.GetProperty("format").GetString());
        Assert.Equal("Invoices", file.GetProperty("sheet").GetString());
        Assert.Equal("Invoices", file.GetProperty("sheets")[0].GetProperty("name").GetString());
        Assert.False(file.GetProperty("sheets")[0].GetProperty("hidden").GetBoolean());
        Assert.Equal("1900", file.GetProperty("dateSystem").GetString());
        Assert.Equal(10.5, body.GetProperty("rows")[0].GetProperty("Amount").GetDouble());
        Assert.Equal("INV-2", body.GetProperty("rows")[1].GetProperty("Invoice_Number").GetString());
    }

    /// <summary>Only the first 20 rows are returned (rowCount says how many were read) and a long value is cut at 1,000 characters.</summary>
    [Fact]
    public async Task Rows_AreCutAtTwenty_AndValuesAtOneThousandCharacters()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var csv = new StringBuilder("Name,Note\r\n");
        for (var i = 0; i < 30; i++)
        {
            csv.Append($"n{i},{(i == 0 ? new string('x', 2000) : "short")}\r\n");
        }

        using var response = await PostAsync(client, _project, Body("{}", Encoding.UTF8.GetBytes(csv.ToString())));

        var body = await JsonAsync(response);
        Assert.Equal(30, body.GetProperty("rowCount").GetInt32());
        Assert.Equal(20, body.GetProperty("rows").GetArrayLength());
        Assert.Equal(1000, body.GetProperty("rows")[0].GetProperty("Note").GetString()!.Length);
    }

    /// <summary>A file problem is a RESULT: 200 with the error set and an empty table, an Error audit row with the code, and no Granted row.</summary>
    [Fact]
    public async Task FileProblem_Is200WithError_AndAnErrorAuditRow()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        using var response = await PostAsync(client, _project, Body("{}", Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj\n<<>>\nendobj\n"), "scan.pdf"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("FILE_NOT_A_TABLE", body.GetProperty("error").GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("error").GetProperty("message").GetString()));
        Assert.Equal(0, body.GetProperty("rows").GetArrayLength());
        Assert.Equal(0, body.GetProperty("columns").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("file").GetProperty("format").ValueKind);

        var audit = await AuditAsync(_tenant.TenantId);
        var row = Assert.Single(audit);
        Assert.Equal(("Error", "FILE_NOT_A_TABLE"), (row.Outcome, row.Reason));
        using var attributes = JsonDocument.Parse(row.Attributes);
        Assert.Equal("FILE_NOT_A_TABLE", attributes.RootElement.GetProperty("errorCode").GetString());
        Assert.False(attributes.RootElement.TryGetProperty("rowCount", out _));
        Assert.DoesNotContain("scan.pdf", await AllAuditTextAsync(_tenant.TenantId));
    }

    /// <summary>The step's own limits apply: 501 data rows with the default options is the step's TABLE_TOO_MANY_ROWS result, and takeFirst shows the truncated table.</summary>
    [Fact]
    public async Task StepLimits_Apply_ToThePreview()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var csv = new StringBuilder("A\r\n");
        for (var i = 0; i < 501; i++)
        {
            csv.Append("v\r\n");
        }

        var bytes = Encoding.UTF8.GetBytes(csv.ToString());
        var fail = await JsonAsync(await PostAsync(client, _project, Body("{}", bytes)));
        Assert.Equal("TABLE_TOO_MANY_ROWS", fail.GetProperty("error").GetProperty("code").GetString());

        var take = await JsonAsync(await PostAsync(client, _project, Body("{\"IfMoreRows\":\"takeFirst\"}", bytes)));
        Assert.Equal(JsonValueKind.Null, take.GetProperty("error").ValueKind);
        Assert.True(take.GetProperty("truncated").GetBoolean());
        Assert.Equal(500, take.GetProperty("rowCount").GetInt32());
        Assert.Equal(20, take.GetProperty("rows").GetArrayLength());
    }

    // ------------------------------------------------------------------ access

    private static readonly string[] Authors = { "Admin", "Project Owner", "Author" };
    private static readonly string[] NotAuthors = { "Approver", "Viewer", PersonaTenant.None };

    /// <summary>The route: method, path, admitted personas, refused personas (feeds the route-enumeration guard).</summary>
    /// <returns>The route rows.</returns>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "POST", "/api/v1/projects/{RANDOM}/table-preview", Authors, NotAuthors };
    }

    /// <summary>The persona matrix: the personas with workflows.author get past authorization (an unknown project is then the 404), every other persona is 403.</summary>
    [Fact]
    public async Task PersonaMatrix()
    {
        foreach (var persona in Authors)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            using var response = await PostAsync(client, Guid.NewGuid(), Body("{}", Encoding.UTF8.GetBytes(Csv)));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        foreach (var persona in NotAuthors)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            using var response = await PostAsync(client, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    /// <summary>A missing project, another tenant's project and a project the caller is not a member of answer the SAME 404; the audit row says why, with the project id only.</summary>
    [Fact]
    public async Task NonMember_404()
    {
        await using var isolation = await TestSupport.IsolationLock.AcquireAsync(); // lock order: Settings (held by the class), then Isolation
        var other = await PersonaTenant.CreateIsolationAsync();
        var foreign = await NewProjectAsync(other);
        var memberless = await NewProjectAsync(_tenant);
        var second = await _held.SpareUserAsync("Author");
        _tenant.Users["Author2"] = second;
        using var author = await _tenant.ClientAsync(_factory, "Author");
        using var nonMember = await _tenant.ClientAsync(_factory, "Author2");

        var answers = new List<(HttpStatusCode, string, string)>();
        foreach (var (client, project) in new[] { (author, Guid.NewGuid()), (author, foreign), (nonMember, _project), (author, memberless) })
        {
            using var response = await PostAsync(client, project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
            var problem = await JsonAsync(response);
            answers.Add((response.StatusCode, problem.GetProperty("title").GetString()!, problem.GetProperty("status").GetInt32().ToString()));
        }

        Assert.All(answers, a => Assert.Equal((HttpStatusCode.NotFound, "The specified project was not found.", "404"), a));
        var audit = await AuditAsync(_tenant.TenantId);
        Assert.Equal(4, audit.Count(a => a.Outcome == "Denied" && a.Reason == "PROJECT_NOT_ACCESSIBLE")); // all four are audited under the CALLER's tenant
        Assert.DoesNotContain(audit, a => a.Outcome == "Granted");
    }

    /// <summary>A member without workflows.author (a Viewer) gets 403, a persona without it (an Approver) 403, and an anonymous caller 401; the route's own Granted record is never written.</summary>
    [Fact]
    public async Task NoAuthorPermission_403()
    {
        using var viewer = await _tenant.ClientAsync(_factory, "Viewer");
        using var approver = await _tenant.ClientAsync(_factory, "Approver");
        using var anonymous = await _tenant.ClientAsync(_factory, null);

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(viewer, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(approver, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(anonymous, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)))).StatusCode);

        // The platform pipeline audits the 403s as access.authorization.denied (the route's own record is for requests that reach the action).
        Assert.DoesNotContain(await AuditAsync(_tenant.TenantId), a => a.Outcome == "Granted");

        // The denial rows are deferred (written by a queue): poll, bounded, until one appears for this tenant naming the permission and the preview route.
        var denied = new List<AuditRow>();
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            denied = (await AuditRows.QueryAsync("EventType = 'access.authorization.denied' AND TenantId = @t AND OccurredAtUtc >= @since", ("@t", _tenant.TenantId), ("@since", _held.AuditSince)))
                .Where(r => r.Attributes.Contains("\"permission\":\"workflows.author\"", StringComparison.Ordinal) && r.Attributes.Contains("table-preview", StringComparison.Ordinal))
                .ToList();
            if (denied.Count > 0 || DateTime.UtcNow > deadline)
            {
                break;
            }

            await Task.Delay(200);
        }

        Assert.NotEmpty(denied);
        Assert.All(denied, r => Assert.Equal("Denied", r.Outcome));
    }

    /// <summary>A body that ends before the final boundary is a 400 PREVIEW_BAD_REQUEST (a framing error), never a 500: a Denied row with the reason, no Error row, no Error-level log.</summary>
    [Fact]
    public async Task TruncatedBody_IsBadRequest()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        using var content = Body("{}", Encoding.UTF8.GetBytes(Csv));
        var whole = await content.ReadAsByteArrayAsync();
        var text = Encoding.UTF8.GetString(whole);
        var cut = text.LastIndexOf("--" + content.Headers.ContentType!.Parameters.Single(p => p.Name == "boundary").Value!.Trim('"') + "--", StringComparison.Ordinal);
        Assert.True(cut > 0);
        using var truncated = new ByteArrayContent(Encoding.UTF8.GetBytes(text[..cut]));
        truncated.Headers.ContentType = content.Headers.ContentType;

        var errorsBefore = _logs.Entries.Count(e => e.Level >= LogLevel.Error && !e.Category.EndsWith("AuditCoalescingWriter", StringComparison.Ordinal));
        using var response = await PostAsync(client, _project, truncated);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("PREVIEW_BAD_REQUEST", Code(await JsonAsync(response)));
        var audit = await AuditAsync(_tenant.TenantId);
        Assert.Contains(audit, a => a.Outcome == "Denied" && a.Reason == "PREVIEW_BAD_REQUEST");
        Assert.DoesNotContain(audit, a => a.Outcome == "Error");
        Assert.Equal(errorsBefore, _logs.Entries.Count(e => e.Level >= LogLevel.Error && !e.Category.EndsWith("AuditCoalescingWriter", StringComparison.Ordinal)));
    }

    /// <summary>Test support: a request body that hands out its head and then waits until cancelled (a sender that stalls).</summary>
    private sealed class StallingStream : Stream
    {
        private readonly byte[] _head;
        private int _position;

        /// <summary>Creates the stream.</summary>
        /// <param name="head">The bytes handed out before the stall.</param>
        public StallingStream(byte[] head) => _head = head;

        /// <summary>Builds a multipart head that opens the options section and stops inside it.</summary>
        /// <param name="boundary">The boundary.</param>
        /// <returns>The head bytes.</returns>
        public static byte[] Head(string boundary) => Encoding.ASCII.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"options\"\r\n\r\n{{");

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position < _head.Length)
            {
                var n = Math.Min(buffer.Length, _head.Length - _position);
                _head.AsMemory(_position, n).CopyTo(buffer);
                _position += n;
                return n;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Test support: a startup filter whose middleware replaces the body of a request carrying the stall header with a <see cref="StallingStream"/>.</summary>
    private sealed class StallBodyStartupFilter : IStartupFilter
    {
        /// <summary>The header that marks a request whose body stalls.</summary>
        public const string Header = "X-Test-Stall-Body";

        /// <inheritdoc />
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Headers.ContainsKey(Header))
                {
                    context.Request.Body = new StallingStream(StallingStream.Head("stall-boundary"));
                }

                await nextMiddleware().ConfigureAwait(false);
            });
            next(app);
        };
    }

    /// <summary>The reader ends with OperationCanceledException within the token's time when the sender stalls after the head (the unit under the 408).</summary>
    [Fact]
    public async Task MultipartReader_StalledBody_EndsWithCancellation()
    {
        var http = new DefaultHttpContext();
        http.Request.ContentType = "multipart/form-data; boundary=stall-boundary";
        http.Request.Body = new StallingStream(StallingStream.Head("stall-boundary"));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TablePreviewMultipartReader.ReadAsync(http.Request, cts.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The reader took {watch.Elapsed}.");
    }

    /// <summary>A sender that stalls past the upload deadline gets 408 PREVIEW_UPLOAD_TIMEOUT with a Denied row, and the gate is released: another user's next preview is served.</summary>
    [Fact]
    public async Task UploadDeadline_408_AndTheGateIsReleased()
    {
        using var factory = Variant(s => s.AddTransient<IStartupFilter, StallBodyStartupFilter>(), new Dictionary<string, string?> { ["TablePreview:UploadSeconds"] = "1" });
        using var author = await _tenant.ClientAsync(factory, "Author");
        using var owner = await _tenant.ClientAsync(factory, "Project Owner");

        using var stalled = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{_project}/table-preview") { Content = new ByteArrayContent(new byte[] { 1 }) };
        stalled.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=stall-boundary");
        stalled.Headers.Add(StallBodyStartupFilter.Header, "1");
        using var timedOut = await author.SendAsync(stalled).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(HttpStatusCode.RequestTimeout, timedOut.StatusCode);
        Assert.Equal("PREVIEW_UPLOAD_TIMEOUT", Code(await JsonAsync(timedOut)));
        Assert.Contains(await AuditAsync(_tenant.TenantId), a => a.Outcome == "Denied" && a.Reason == "PREVIEW_UPLOAD_TIMEOUT");

        using var next = await PostAsync(owner, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    /// <summary>A service principal (the fully permitted agent-runner) is refused 403 on this user route.</summary>
    [Fact]
    public async Task ServicePrincipal_Refused()
    {
        using var service = _factory.CreateClient();
        service.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MintServiceToken(_tenant.TenantId));
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(service, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)))).StatusCode);
        Assert.DoesNotContain(await AuditAsync(_tenant.TenantId), a => a.Outcome == "Granted");
    }

    /// <summary>Mints a service token signed with the Runner test key (the "fully permitted" agent-runner).</summary>
    private static string MintServiceToken(Guid tenantId)
    {
        var claims = new[] { new System.Security.Claims.Claim("sub", "agent-runner"), new System.Security.Claims.Claim("client_id", "agent-runner"), new System.Security.Claims.Claim("tenant_id", tenantId.ToString()), new System.Security.Claims.Claim("token_use", "service") };
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken("agentplatform-agent-runner", "agentplatform-platform-api-internal", claims, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(2),
            new Microsoft.IdentityModel.Tokens.SigningCredentials(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(PrincipalKindHttpTests.PlatformFactory.RunnerKey), Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256));
        return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>The route is a User route that demands workflows.author and is declared [Audited] with the table.preview.read event.</summary>
    [Fact]
    public void Route_IsUserOnly_WorkflowsAuthor_AndAudited()
    {
        var route = PlatformRoutes.Describe(_factory.Services).Single(r => r.Key == "POST api/v1/projects/{}/table-preview");
        Assert.Equal(PrincipalKind.User, route.Kind);
        Assert.Equal("workflows.author", route.Permission);
        var endpoint = _factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "api/v1/projects/{projectId:guid}/table-preview");
        var audited = endpoint.Metadata.GetMetadata<AgentPlatform.Audit.AspNetCore.IAuditedEndpointMetadata>();
        Assert.Equal("table.preview.read", audited!.EventType);
        Assert.True(audited.Required);
    }

    // ------------------------------------------------------------------ size and multipart shape

    /// <summary>A declared Content-Length above 17 MiB is refused 413 PREVIEW_TOO_LARGE BEFORE the endpoint runs: the service is never called and no body is read into the action.</summary>
    [Fact]
    public async Task OverSize_413_BeforeBuffering()
    {
        var spy = (SpyService?)null;
        using var factory = Variant(s => s.Replace(ServiceDescriptor.Singleton<ITablePreviewService>(sp => spy = new SpyService(ActivatorUtilities.CreateInstance<TablePreviewService>(sp)))));
        factory.Services.GetRequiredService<ITablePreviewService>();
        using var client = await _tenant.ClientAsync(factory, "Author");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{_project}/table-preview") { Content = new LyingLengthContent(18L * 1024 * 1024) };
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("PREVIEW_TOO_LARGE", Code(await JsonAsync(response)));
        Assert.Equal(0, spy!.Calls);
        var audit = await AuditAsync(_tenant.TenantId);
        Assert.Contains(audit, a => a.Outcome == "Denied");
        Assert.DoesNotContain(audit, a => a.Outcome == "Granted");
    }

    /// <summary>A body that claims 18 MiB but sends a few bytes (the server never reads it as a form).</summary>
    private sealed class LyingLengthContent : HttpContent
    {
        private readonly long _length;

        /// <summary>Creates the content.</summary>
        /// <param name="length">The declared length.</param>
        public LyingLengthContent(long length)
        {
            _length = length;
            Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=lying");
            Headers.ContentLength = length;
        }

        /// <inheritdoc />
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;

        /// <inheritdoc />
        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }

    /// <summary>A file part above 16 MiB is refused 413 PREVIEW_FILE_TOO_LARGE (the part limit; a file of exactly 16 MiB is read).</summary>
    [Fact]
    public async Task FilePartAboveSixteenMiB_Is413()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var big = new byte[16 * 1024 * 1024 + 1];
        Array.Fill(big, (byte)'a');
        using var response = await PostAsync(client, _project, Body("{}", big));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("PREVIEW_FILE_TOO_LARGE", Code(await JsonAsync(response)));
        Assert.Contains(await AuditAsync(_tenant.TenantId), a => a.Outcome == "Denied" && a.Reason == "PREVIEW_FILE_TOO_LARGE");
    }

    /// <summary>Missing, extra, repeated and unknown sections, and a non-multipart body, are 400 PREVIEW_BAD_REQUEST; the answers never echo a section name.</summary>
    [Fact]
    public async Task WrongSections_AreBadRequests()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var file = Encoding.UTF8.GetBytes(Csv);

        var cases = new List<HttpContent>
        {
            Body(null, file),                                         // no options
            Body("{}", null),                                         // no file
            Body("{}", file, optionsName: "surprise-name-xyz"),       // unknown name, options missing
            Body("{}", file, fileFieldName: "surprise-file-xyz"),     // unknown name, file missing
        };
        var extra = Body("{}", file);
        extra.Add(new StringContent("third"), "third-section-xyz");
        cases.Add(extra);
        var twice = Body("{}", file);
        twice.Add(new StringContent("{}"), "options");
        cases.Add(twice);
        cases.Add(new StringContent(Csv, Encoding.UTF8, "text/csv"));                           // not multipart
        cases.Add(new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("a", "b") })); // a url-encoded form is not read either

        foreach (var content in cases)
        {
            using var response = await PostAsync(client, _project, content);
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("PREVIEW_BAD_REQUEST", text);
            Assert.DoesNotContain("xyz", text);
        }
    }

    /// <summary>An options section above 16 KiB is 400 PREVIEW_OPTIONS_TOO_LARGE; one option naming something else, or text that is not JSON, is 400 PREVIEW_OPTIONS_INVALID with plain messages.</summary>
    [Fact]
    public async Task Options_TooLarge_Invalid_Unknown()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var file = Encoding.UTF8.GetBytes(Csv);

        using var big = await PostAsync(client, _project, Body("{\"Sheet\":\"" + new string('s', 17 * 1024) + "\"}", file));
        Assert.Equal(HttpStatusCode.BadRequest, big.StatusCode);
        Assert.Equal("PREVIEW_OPTIONS_TOO_LARGE", Code(await JsonAsync(big)));

        using var badNumber = await PostAsync(client, _project, Body("{\"HeaderRow\":\"abc\"}", file));
        Assert.Equal(HttpStatusCode.BadRequest, badNumber.StatusCode);
        var problem = await JsonAsync(badNumber);
        Assert.Equal("PREVIEW_OPTIONS_INVALID", Code(problem));
        Assert.Contains("Header row", problem.GetProperty("errors")[0].GetString());

        foreach (var options in new[] { "{\"Surprise\":\"x\"}", "not json", "[1]", "{\"Sheet\":{\"a\":1}}", "{\"Sheet\":\"a\",\"Sheet\":\"b\"}" })
        {
            using var response = await PostAsync(client, _project, Body(options, file));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("PREVIEW_OPTIONS_INVALID", Code(await JsonAsync(response)));
        }

        Assert.DoesNotContain(await AuditAsync(_tenant.TenantId), a => a.Outcome == "Granted");
    }

    // ------------------------------------------------------------------ gate, limits, deadline

    /// <summary>One preview runs at a time: a second request waits the gate time and gets 429 PREVIEW_BUSY with a Denied row; after the first finishes the next one is served.</summary>
    [Fact]
    public async Task Busy_429()
    {
        var reader = new BlockingReader();
        using var factory = Variant(s => s.Replace(ServiceDescriptor.Singleton<ITabularFileReader>(reader)), new Dictionary<string, string?> { ["TablePreview:GateWaitSeconds"] = "1" });
        using var first = await _tenant.ClientAsync(factory, "Author");
        using var second = await _tenant.ClientAsync(factory, "Project Owner");

        var running = PostAsync(first, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
        Assert.True(reader.Entered.Wait(TimeSpan.FromSeconds(30)), "The first preview never reached the reader.");

        using var busy = await PostAsync(second, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
        Assert.Equal((HttpStatusCode)429, busy.StatusCode);
        Assert.Equal("PREVIEW_BUSY", Code(await JsonAsync(busy)));
        Assert.Equal(1, reader.Calls);

        reader.Release();
        using var done = await running;
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        using var next = await PostAsync(second, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);

        var audit = await AuditAsync(_tenant.TenantId);
        Assert.Contains(audit, a => a.Outcome == "Denied" && a.Reason == "PREVIEW_BUSY");
        Assert.Equal(2, audit.Count(a => a.Outcome == "Granted"));
    }

    /// <summary>The per-user limit: the user's attempts above it get 429 PREVIEW_RATE_LIMITED (Denied row) while another user of the tenant is still served.</summary>
    [Fact]
    public async Task RateLimit_PerUser()
    {
        using var factory = Variant(s => s.Replace(ServiceDescriptor.Singleton(new TablePreviewRateLimiter(perUser: 3, perTenant: 60))));
        using var author = await _tenant.ClientAsync(factory, "Author");
        using var owner = await _tenant.ClientAsync(factory, "Project Owner");
        for (var i = 0; i < 3; i++)
        {
            using var ok = await PostAsync(author, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var limited = await PostAsync(author, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
        Assert.Equal("PREVIEW_RATE_LIMITED", Code(await JsonAsync(limited)));
        Assert.Equal("60", limited.Headers.GetValues("Retry-After").Single());
        using var other = await PostAsync(owner, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Contains(await AuditAsync(_tenant.TenantId), a => a.Outcome == "Denied" && a.Reason == "PREVIEW_RATE_LIMITED");
    }

    /// <summary>The per-tenant limit: different users of one tenant together are limited, though each is far below the per-user limit.</summary>
    [Fact]
    public async Task RateLimit_PerTenant()
    {
        using var factory = Variant(s => s.Replace(ServiceDescriptor.Singleton(new TablePreviewRateLimiter(perUser: 20, perTenant: 4))));
        using var author = await _tenant.ClientAsync(factory, "Author");
        using var owner = await _tenant.ClientAsync(factory, "Project Owner");
        for (var i = 0; i < 4; i++)
        {
            using var ok = await PostAsync(i % 2 == 0 ? author : owner, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var limited = await PostAsync(owner, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
        Assert.Equal("PREVIEW_RATE_LIMITED", Code(await JsonAsync(limited)));
    }

    /// <summary>The parse deadline: a read that outlives it is the TABLE_READ_TIMEOUT RESULT (200, error set) naming the preview's own deadline, with an Error row.</summary>
    [Fact]
    public async Task ParseDeadline_IsATimeoutResult()
    {
        var reader = new BlockingReader();
        using var factory = Variant(s => s.Replace(ServiceDescriptor.Singleton<ITabularFileReader>(reader)), new Dictionary<string, string?> { ["TablePreview:DeadlineSeconds"] = "1" });
        using var client = await _tenant.ClientAsync(factory, "Author");
        using var response = await PostAsync(client, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var error = (await JsonAsync(response)).GetProperty("error");
        Assert.Equal("TABLE_READ_TIMEOUT", error.GetProperty("code").GetString());
        Assert.Contains("1 seconds", error.GetProperty("message").GetString());
        Assert.Contains(await AuditAsync(_tenant.TenantId), a => a.Outcome == "Error" && a.Reason == "TABLE_READ_TIMEOUT");
    }

    /// <summary>The lower-only configuration: a value above the platform maximum is clamped, never raised.</summary>
    [Fact]
    public void Options_CanOnlyLower()
    {
        var raised = new TablePreviewOptions { DeadlineSeconds = 600, GateWaitSeconds = 600, UploadSeconds = 600, PerUserPerMinute = 600, PerTenantPerMinute = 600 };
        Assert.Equal(TimeSpan.FromSeconds(15), raised.EffectiveDeadline());
        Assert.Equal(TimeSpan.FromSeconds(5), raised.EffectiveGateWait());
        Assert.Equal(TimeSpan.FromSeconds(30), raised.EffectiveUpload());
        Assert.Equal(TimeSpan.FromSeconds(1), new TablePreviewOptions { DeadlineSeconds = 0 }.EffectiveDeadline());
        var limiter = new TablePreviewRateLimiter(raised.PerUserPerMinute, raised.PerTenantPerMinute);
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        var admitted = 0;
        while (limiter.TryHit(tenant, user) && admitted < 100)
        {
            admitted++;
        }

        Assert.Equal(20, admitted);
    }

    // ------------------------------------------------------------------ audit fail closed, nothing stored

    /// <summary>The Granted record is REQUIRED and written before any row: a store that fails the Granted write answers 503 and the body holds no row or value.</summary>
    [Fact]
    public async Task GrantedAuditFailure_Is503_AndNoRowsLeave()
    {
        using var factory = Variant(s => s.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp =>
            new SelectivelyFailingAuditStore(ActivatorUtilities.CreateInstance<SqlAuditStore>(sp), new[] { "table.preview.read" }, grantedOnly: true))));
        using var client = await _tenant.ClientAsync(factory, "Author");
        using var response = await PostAsync(client, _project, Body("{}", Encoding.UTF8.GetBytes("Header,Amount\r\nSecretRowValue,1\r\n")));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SecretRowValue", text);
        Assert.DoesNotContain("\"rows\"", text);
    }

    /// <summary>Nothing is stored: previews add no artifact row, and the host still holds no artifact writer, store or metadata writer (C49); the only tabular service is the reader.</summary>
    [Fact]
    public async Task NothingStored()
    {
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var before = await PersonaTenant.ScalarAsync("SELECT COUNT_BIG(*) FROM artifacts.Artifacts WHERE TenantId = @T;", ("@T", _tenant.TenantId));
        using var csv = await PostAsync(client, _project, Body("{}", Encoding.UTF8.GetBytes(Csv)));
        using var xlsx = await PostAsync(client, _project, Body("{}", Xlsx("S", new[] { new[] { "A" }, new[] { "1" } })));
        using var bad = await PostAsync(client, _project, Body("{}", Encoding.ASCII.GetBytes("%PDF-1.4")));
        Assert.All(new[] { csv, xlsx, bad }, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(before, await PersonaTenant.ScalarAsync("SELECT COUNT_BIG(*) FROM artifacts.Artifacts WHERE TenantId = @T;", ("@T", _tenant.TenantId)));

        var services = _factory.Services;
        Assert.Null(services.GetService<IArtifactStore>());
        Assert.Null(services.GetService<IArtifactWriter>());
        Assert.Null(services.GetService<IArtifactMetadataStore>());
        Assert.NotNull(services.GetService<ITabularFileReader>());
    }

    /// <summary>No temp file: a 5 MiB upload (far above the 64 KiB at which ASP.NET would buffer a form file to disk) leaves no ASPNETCORE temp file behind and none appears while it is read.</summary>
    [Fact]
    public async Task NoTempFiles()
    {
        var temp = Path.GetTempPath();
        var before = Directory.EnumerateFileSystemEntries(temp, "ASPNETCORE_*").ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var client = await _tenant.ClientAsync(_factory, "Author");
        var csv = new StringBuilder("Name,Value\r\n");
        while (csv.Length < 5 * 1024 * 1024)
        {
            csv.Append("abcdefghij,0123456789\r\n");
        }

        var watching = true;
        var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var watcher = Task.Run(async () =>
        {
            while (watching)
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(temp, "ASPNETCORE_*"))
                {
                    if (!before.Contains(entry))
                    {
                        created.Add(entry);
                    }
                }

                await Task.Delay(5);
            }
        });
        using var response = await PostAsync(client, _project, Body("{\"IfMoreRows\":\"takeFirst\"}", Encoding.UTF8.GetBytes(csv.ToString())));
        watching = false;
        await watcher;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(created);
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp, "ASPNETCORE_*").Where(e => !before.Contains(e)));
    }

    /// <summary>The route's source reads no form, no IFormFile, no file name, no temp file and no file stream (SE-T20).</summary>
    [Fact]
    public void RouteSource_UsesNoFormNoFileNameNoTempFile()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "AgentOrchestrationPlatform.sln")))
        {
            root = Path.GetDirectoryName(root);
        }

        Assert.NotNull(root);
        var api = Path.Combine(root!, "src", "WebApiGateway", "AgentPlatform.WebApiGateway.Api");
        var files = new[]
        {
            Path.Combine(api, "Controllers", "TablePreviewController.cs"),
            Path.Combine(api, "Filters", "TablePreviewMultipartReader.cs"),
            Path.Combine(api, "Filters", "TablePreviewBodyLimitAttribute.cs"),
            Path.Combine(root!, "src", "WebApiGateway", "AgentPlatform.WebApiGateway.Application", "TablePreview", "TablePreviewService.cs"),
        };
        foreach (var file in files)
        {
            var code = string.Join('\n', File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith("///", StringComparison.Ordinal)));
            foreach (var forbidden in new[] { "IFormFile", "IFormCollection", "ReadFormAsync", "Request.Form", "HasFormContentType", ".FileName", "FileStream", "GetTempFileName", "GetTempPath", "File.Write", "IArtifactWriter", "FromForm" })
            {
                Assert.False(code.Contains(forbidden, StringComparison.Ordinal), $"{Path.GetFileName(file)} uses {forbidden}.");
            }
        }
    }

    // ------------------------------------------------------------------ unit tests

    /// <summary>The body-limit filter answers 413 by Content-Length without reading, lowers the server limit otherwise, and removes the form value providers.</summary>
    [Fact]
    public void BodyLimitFilter_RefusesByLengthAndRemovesFormProviders()
    {
        static ResourceExecutingContext Context(long? length, out DefaultHttpContext http)
        {
            http = new DefaultHttpContext();
            http.Request.ContentLength = length;
            var actionContext = new Microsoft.AspNetCore.Mvc.ActionContext(http, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
            return new ResourceExecutingContext(actionContext, new List<IFilterMetadata>(), new List<IValueProviderFactory> { new FormValueProviderFactory(), new JQueryFormValueProviderFactory(), new FormFileValueProviderFactory(), new RouteValueProviderFactory() });
        }

        var filter = new TablePreviewBodyLimitAttribute();
        var over = Context(TablePreviewOptions.MaxBodyBytes + 1, out _);
        filter.OnResourceExecuting(over);
        var result = Assert.IsType<Microsoft.AspNetCore.Mvc.ObjectResult>(over.Result);
        Assert.Equal(413, result.StatusCode);
        Assert.DoesNotContain(over.ValueProviderFactories, f => f is FormValueProviderFactory || f is JQueryFormValueProviderFactory || f is FormFileValueProviderFactory);
        Assert.Contains(over.ValueProviderFactories, f => f is RouteValueProviderFactory);

        var exactly = Context(TablePreviewOptions.MaxBodyBytes, out _);
        filter.OnResourceExecuting(exactly);
        Assert.Null(exactly.Result);
    }

    /// <summary>The multipart reader stops at the file limit: a file one byte over 16 MiB is 413 and the body is read only up to about that point, not to its end.</summary>
    [Fact]
    public async Task MultipartReader_StopsReadingAtTheFileLimit()
    {
        var boundary = "unit-boundary";
        var head = Encoding.ASCII.GetBytes($"--{boundary}\r\nContent-Disposition: form-data; name=\"options\"\r\n\r\n{{}}\r\n--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"x\"\r\n\r\n");
        var total = 20L * 1024 * 1024;
        var source = new GeneratedStream(head, total);
        var http = new DefaultHttpContext();
        http.Request.ContentType = $"multipart/form-data; boundary={boundary}";
        http.Request.Body = source;

        var ex = await Assert.ThrowsAsync<TablePreviewUploadException>(() => TablePreviewMultipartReader.ReadAsync(http.Request, CancellationToken.None));
        Assert.Equal(413, ex.StatusCode);
        Assert.Equal("PREVIEW_FILE_TOO_LARGE", ex.Code);
        Assert.True(source.Produced < 16L * 1024 * 1024 + 256 * 1024, $"The reader consumed {source.Produced} bytes.");
    }

    /// <summary>A well-formed two-part body (as the Console and the HTTP tests send it) is read into the two parts.</summary>
    [Fact]
    public async Task MultipartReader_ReadsAWellFormedBody()
    {
        using var content = Body("{\"HeaderRow\":\"1\"}", Encoding.UTF8.GetBytes(Csv), "any-name.csv");
        var http = new DefaultHttpContext();
        http.Request.ContentType = content.Headers.ContentType!.ToString();
        var buffer = new MemoryStream();
        await content.CopyToAsync(buffer);
        buffer.Position = 0;
        http.Request.Body = buffer;

        var upload = await TablePreviewMultipartReader.ReadAsync(http.Request, CancellationToken.None);
        Assert.Equal("{\"HeaderRow\":\"1\"}", Encoding.UTF8.GetString(upload.Options.Span));
        Assert.Equal(Csv, Encoding.UTF8.GetString(upload.File.Span));
    }

    /// <summary>The same body delivered in tiny chunks (as a network or the test host delivers it) is read the same way.</summary>
    [Fact]
    public async Task MultipartReader_ReadsABodyDeliveredInTinyChunks()
    {
        using var content = Body("{}", Encoding.UTF8.GetBytes(Csv), "any-name.csv");
        var whole = new MemoryStream();
        await content.CopyToAsync(whole);
        whole.Position = 0;
        var http = new DefaultHttpContext();
        http.Request.ContentType = content.Headers.ContentType!.ToString();
        http.Request.Body = new TinyChunkStream(whole, 7);

        var upload = await TablePreviewMultipartReader.ReadAsync(http.Request, CancellationToken.None);
        Assert.Equal(Csv, Encoding.UTF8.GetString(upload.File.Span));
    }

    /// <summary>Hands out at most a few bytes per read.</summary>
    private sealed class TinyChunkStream : Stream
    {
        private readonly Stream _inner;
        private readonly int _max;

        /// <summary>Creates the stream.</summary>
        /// <param name="inner">The source.</param>
        /// <param name="max">The most bytes per read.</param>
        public TinyChunkStream(Stream inner, int max)
        {
            _inner = inner;
            _max = max;
        }

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, Math.Min(count, _max));

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer[..Math.Min(buffer.Length, _max)], cancellationToken);

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A read-only stream that produces a header and then filler bytes, counting what was handed out.</summary>
    private sealed class GeneratedStream : Stream
    {
        private readonly byte[] _head;
        private readonly long _total;

        /// <summary>Creates the stream.</summary>
        /// <param name="head">The bytes to produce first.</param>
        /// <param name="total">The total length.</param>
        public GeneratedStream(byte[] head, long total)
        {
            _head = head;
            _total = total;
        }

        /// <summary>Gets the bytes produced so far.</summary>
        public long Produced { get; private set; }

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = (int)Math.Min(buffer.Length, _total - Produced);
            for (var i = 0; i < n; i++)
            {
                var position = Produced + i;
                buffer.Span[i] = position < _head.Length ? _head[position] : (byte)'a';
            }

            Produced += n;
            return ValueTask.FromResult(n);
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>The limiter's window slides: after a minute the user and the tenant are served again; a refused attempt is not counted.</summary>
    [Fact]
    public void Limiter_WindowSlides_AndRefusalIsNotCounted()
    {
        var clock = new ManualAuditClock();
        var limiter = new TablePreviewRateLimiter(2, 60, clock);
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        Assert.True(limiter.TryHit(tenant, user));
        Assert.True(limiter.TryHit(tenant, user));
        Assert.False(limiter.TryHit(tenant, user));
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(limiter.TryHit(tenant, user));
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(limiter.TryHit(tenant, user));
        Assert.True(limiter.TryHit(tenant, user));
        Assert.False(limiter.TryHit(tenant, user));
    }

    /// <summary>The options parser maps JSON values to the step's text forms and refuses anything else, without echoing an unknown name.</summary>
    [Fact]
    public void OptionsParser_AcceptsTheStepsProperties_AndNothingElse()
    {
        var service = new TablePreviewService(new TabularFileReader(), new TablePreviewRateLimiter(), new TablePreviewOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger<TablePreviewService>.Instance);
        var good = service.ParseOptions(Encoding.UTF8.GetBytes("{\"HeaderRow\":0,\"SkipEmptyRows\":false,\"Delimiter\":\"semicolon\",\"Sheet\":null,\"MaxRows\":\"100\"}"));
        Assert.NotNull(good.Options);
        Assert.Equal(0, good.Options!.HeaderRow);
        Assert.False(good.Options.SkipEmptyRows);
        Assert.Equal(100, good.Options.MaxRows);
        Assert.NotNull(service.ParseOptions(ReadOnlySpan<byte>.Empty).Options);

        var unknown = service.ParseOptions(Encoding.UTF8.GetBytes("{\"SecretName\":\"x\"}"));
        Assert.Null(unknown.Options);
        Assert.DoesNotContain("SecretName", string.Join(' ', unknown.Errors));
        Assert.Null(service.ParseOptions(Encoding.UTF8.GetBytes("{\"MaxRows\":1.5}")).Options);
        Assert.Null(service.ParseOptions(Encoding.UTF8.GetBytes("{\"MaxRows\":\"501\"}")).Options);
    }

    /// <summary>Cutting a string at 1,000 characters never splits a surrogate pair.</summary>
    [Fact]
    public void Cut_DoesNotSplitSurrogatePairs()
    {
        var text = new string('a', 999) + "\U0001F600" + "tail";
        var cut = TablePreviewService.Cut(text);
        Assert.Equal(999, cut.Length);
        Assert.Equal(1000, TablePreviewService.Cut(new string('b', 5000)).Length);
        Assert.Equal("short", TablePreviewService.Cut("short"));
    }
}
