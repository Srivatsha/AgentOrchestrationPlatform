// File: ApprovalEvidenceTests.cs
// Pure proofs of the approval evidence rules of build-project-connections-b slice B3b (no database): the owner's read-only login rule (which warning codes mean "can change data", how a Connection Test and
// a query test result are read, which result is the newest, when a fact blocks), and the hash that matches a query test to the declarations it was run with (SE-B17).

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>The pure evidence rules.</summary>
public sealed class ApprovalEvidenceTests
{
    private static readonly DateTime Noon = new(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>The can-write set is exactly write, alter, execute and sysadmin; the other-databases note and unknown codes are not write rights.</summary>
    [Theory]
    [InlineData("LOGIN_CAN_WRITE", true)]
    [InlineData("LOGIN_CAN_ALTER", true)]
    [InlineData("LOGIN_CAN_EXECUTE", true)]
    [InlineData("LOGIN_IS_SYSADMIN", true)]
    [InlineData("LOGIN_CAN_REACH_OTHER_DATABASES", false)]
    [InlineData("login_can_write", false)]
    public void CanWrite_IsTheFixedSet(string code, bool expected) => Assert.Equal(expected, WriteRightsRule.CanWrite(new[] { code }));

    /// <summary>A Connection Test job: no warnings is a checked read-only login; a can-write code is a checked write-capable one; the unknown marker is not checked at all (fail closed).</summary>
    [Fact]
    public void FromTestJob_ReadsTheWarningList()
    {
        Assert.Equal(new WriteRightsFact(true, false, Noon, "Test"), WriteRightsRule.FromTestJob(Noon, null));
        Assert.Equal(new WriteRightsFact(true, false, Noon, "Test"), WriteRightsRule.FromTestJob(Noon, "LOGIN_CAN_REACH_OTHER_DATABASES"));
        Assert.Equal(new WriteRightsFact(true, true, Noon, "Test"), WriteRightsRule.FromTestJob(Noon, "LOGIN_CAN_REACH_OTHER_DATABASES,LOGIN_CAN_EXECUTE"));
        Assert.Equal(new WriteRightsFact(false, false, Noon, "Test"), WriteRightsRule.FromTestJob(Noon, "LOGIN_RIGHTS_UNKNOWN"));
        Assert.True(WriteRightsRule.Blocks(WriteRightsRule.FromTestJob(Noon, "LOGIN_RIGHTS_UNKNOWN")));
    }

    /// <summary>A query test result: the checked flag and the warnings are read; a "false" can-write flag never overrides a can-write warning; a document without writeRights or unreadable text is no result.</summary>
    [Fact]
    public void FromQueryTestResult_ReadsTheWriteRightsObject()
    {
        Assert.Equal(new WriteRightsFact(true, false, Noon, "QueryTest"), WriteRightsRule.FromQueryTestResult(Noon, """{"writeRights":{"checked":true,"warnings":[],"loginCanWrite":false}}"""));
        Assert.True(WriteRightsRule.FromQueryTestResult(Noon, """{"writeRights":{"checked":true,"warnings":["LOGIN_CAN_WRITE"],"loginCanWrite":false}}""")!.LoginCanWrite);
        Assert.True(WriteRightsRule.FromQueryTestResult(Noon, """{"writeRights":{"checked":true,"warnings":[],"loginCanWrite":true}}""")!.LoginCanWrite);
        var unchecked1 = WriteRightsRule.FromQueryTestResult(Noon, """{"writeRights":{"checked":false,"warnings":["LOGIN_CAN_WRITE"],"loginCanWrite":true}}""")!;
        Assert.Equal((false, false), (unchecked1.Checked, unchecked1.LoginCanWrite));
        Assert.Null(WriteRightsRule.FromQueryTestResult(Noon, """{"outcomeCode":"OK"}"""));
        Assert.Null(WriteRightsRule.FromQueryTestResult(Noon, "not json"));
    }

    /// <summary>The newest result decides; nothing at all blocks; a checked read-only fact does not.</summary>
    [Fact]
    public void Newest_AndBlocks()
    {
        var older = new WriteRightsFact(true, true, Noon, "Test");
        var newer = new WriteRightsFact(true, false, Noon.AddMinutes(1), "QueryTest");

        Assert.Same(newer, WriteRightsRule.Newest(new WriteRightsFact?[] { older, null, newer }));
        Assert.Null(WriteRightsRule.Newest(new WriteRightsFact?[] { null }));
        Assert.True(WriteRightsRule.Blocks(null));
        Assert.True(WriteRightsRule.Blocks(older));
        Assert.False(WriteRightsRule.Blocks(newer));
    }

    /// <summary>The declarations hash of a parsed query equals the hash of the retained payload for equal declarations, and differs when an input's type, required flag or sensitivity, or a sensitive column, differs.</summary>
    [Fact]
    public void DeclarationHashes_MatchSpecAndPayload()
    {
        const string manifest = """
            {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1","display":{"name":"x","description":"d"},"auth":{"type":"databaseLogin"},"operations":[
             {"key":"q","displayName":"Q","description":"d","kind":"approvedQuery","sql":"SELECT Name FROM dbo.Vendors WHERE VendorId = @id","parameters":[{"name":"id","type":"integer","required":true}],
              "columns":[{"name":"Name","type":"nvarchar","sensitive":true}]}]}
            """;
        var spec = OperationKeyGuard.ParseOperations(manifest)!.Single();

        var same = QueryDeclarations.HashPayload("""{"parameters":[{"name":"id","type":"integer","required":true}],"columns":[{"name":"Name","sensitive":true}]}""");
        var otherType = QueryDeclarations.HashPayload("""{"parameters":[{"name":"id","type":"string","required":true}],"columns":[{"name":"Name","sensitive":true}]}""");
        var notRequired = QueryDeclarations.HashPayload("""{"parameters":[{"name":"id","type":"integer"}],"columns":[{"name":"Name","sensitive":true}]}""");
        var noSensitiveColumn = QueryDeclarations.HashPayload("""{"parameters":[{"name":"id","type":"integer","required":true}],"columns":[]}""");

        Assert.Equal(QueryDeclarations.Hash(spec), same);
        Assert.NotEqual(same, otherType);
        Assert.NotEqual(same, notRequired);
        Assert.NotEqual(same, noSensitiveColumn);
        Assert.Null(QueryDeclarations.HashPayload("not json"));
        Assert.Equal(64, QueryDeclarations.Sha256Hex("SELECT 1").Length);
    }
}
