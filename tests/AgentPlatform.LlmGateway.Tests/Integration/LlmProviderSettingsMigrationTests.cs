// File: LlmProviderSettingsMigrationTests.cs
// Real-database tests for migration 0037_Llm_RoutingKeysAndUsageAttribution.sql (and the dev seed
// 0004_DevLlmRouting.sql) on the migrated, seeded test database named by AGENTPLATFORM_TEST_DATABASE.
// It proves the llm tables and their CHECK and UNIQUE constraints, that no llm column could hold a
// plaintext provider key, that the CostLedger and RunHistory additions are nullable, that the two new
// permissions are granted to Admin and Project Owner only, and that the dev tenant's routing rows exist.
// Every data-writing test works inside a transaction that is rolled back, so the shared database is left
// exactly as it was.

using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

/// <summary>Real-database tests of the llm schema migration.</summary>
public sealed class LlmProviderSettingsMigrationTests
{
    private static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>The five llm tables exist.</summary>
    [Fact]
    public void LlmSchema_HasTheFiveTables()
    {
        var tables = Column<string>("SELECT t.name FROM sys.tables t WHERE t.schema_id = SCHEMA_ID('llm') ORDER BY t.name");
        Assert.Equal(new[] { "ProjectProviderKeys", "RouteChainEntries", "Routes", "TenantProviderKeys", "TenantSettings" }, tables);
    }

    /// <summary>No llm column can hold a plaintext key: the only secret-bearing column is the ciphertext, and nothing is named like a key, secret, token or password.</summary>
    /// <remarks>
    /// Steps:
    /// 1. List every column of every llm table.
    /// 2. Assert none is named Key, ApiKey, Secret, Token, Password or Value (Tag is the 16-byte GCM tag, not a secret).
    /// 3. Assert the only VARBINARY(MAX) column is Ciphertext, and no NVARCHAR(MAX) column exists to hold text.
    /// </remarks>
    [Fact]
    public void LlmSchema_HasNoColumnThatCouldHoldAPlaintextKey()
    {
        var columns = Column<string>(
            @"SELECT t.name + '.' + c.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
              WHERE t.schema_id = SCHEMA_ID('llm')");
        var forbidden = new[] { "key", "apikey", "secret", "token", "password", "value", "plaintext" };
        foreach (var qualified in columns)
        {
            var name = qualified[(qualified.IndexOf('.') + 1)..];
            Assert.DoesNotContain(name.ToLowerInvariant(), forbidden);
        }

        var wide = Column<string>(
            @"SELECT t.name + '.' + c.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
              JOIN sys.types ty ON ty.user_type_id = c.user_type_id
              WHERE t.schema_id = SCHEMA_ID('llm') AND c.max_length = -1");
        Assert.Equal(new[] { "ProjectProviderKeys.Ciphertext", "TenantProviderKeys.Ciphertext" }, wide.OrderBy(x => x, StringComparer.Ordinal));
    }

    /// <summary>A Vault key row without a VaultPath, or with ciphertext, is rejected at both scopes.</summary>
    [Fact]
    public void VaultRow_WithoutVaultPath_OrWithCiphertext_IsRejected()
    {
        WithScope(ctx =>
        {
            Assert.Throws<SqlException>(() => ctx.TenantKey("anthropic", "Vault", vaultPath: null));
            Assert.Throws<SqlException>(() => ctx.TenantKey("anthropic", "Vault", vaultPath: "kv/x", encrypted: true));
            Assert.Throws<SqlException>(() => ctx.ProjectKey("anthropic", "Vault", vaultPath: null));
            ctx.TenantKey("anthropic", "Vault", vaultPath: "kv/llm/anthropic");
            ctx.ProjectKey("anthropic", "Vault", vaultPath: "kv/llm/p/anthropic");
        });
    }

    /// <summary>An Encrypted key row missing ciphertext, nonce, tag or KEK id (or carrying a VaultPath) is rejected at both scopes.</summary>
    [Fact]
    public void EncryptedRow_WithoutCiphertextParts_IsRejected()
    {
        WithScope(ctx =>
        {
            Assert.Throws<SqlException>(() => ctx.TenantKey("openai", "Encrypted", encrypted: false));
            Assert.Throws<SqlException>(() => ctx.TenantKey("openai", "Encrypted", encrypted: true, kekId: null));
            Assert.Throws<SqlException>(() => ctx.TenantKey("openai", "Encrypted", encrypted: true, vaultPath: "kv/x"));
            Assert.Throws<SqlException>(() => ctx.ProjectKey("openai", "Encrypted", encrypted: false));
            Assert.Throws<SqlException>(() => ctx.TenantKey("openai", "Plain", encrypted: true));
            ctx.TenantKey("openai", "Encrypted", encrypted: true);
            ctx.ProjectKey("openai", "Encrypted", encrypted: true);
        });
    }

    /// <summary>Provider keys are unique per (tenant, provider) and per (tenant, project, provider); a second provider or project is fine.</summary>
    [Fact]
    public void ProviderKeys_AreUniquePerScope()
    {
        WithScope(ctx =>
        {
            ctx.TenantKey("anthropic", "Encrypted", encrypted: true);
            Assert.Throws<SqlException>(() => ctx.TenantKey("anthropic", "Encrypted", encrypted: true));
            ctx.TenantKey("openai", "Encrypted", encrypted: true);

            ctx.ProjectKey("anthropic", "Encrypted", encrypted: true);
            Assert.Throws<SqlException>(() => ctx.ProjectKey("anthropic", "Encrypted", encrypted: true));
            ctx.ProjectKey("openai", "Encrypted", encrypted: true);
        });
    }

    /// <summary>Routes are unique per (tenant, kind, key), the kind is constrained, chain entries are keyed by (route, ordinal), and TenantSettings defaults RequireProjectKeys to off.</summary>
    [Fact]
    public void RoutesAndSettings_EnforceTheirConstraints()
    {
        WithScope(ctx =>
        {
            var route = ctx.Route("standard", "Alias");
            Assert.Throws<SqlException>(() => ctx.Route("standard", "Alias"));
            ctx.Route("standard", "ComplexityHint");
            Assert.Throws<SqlException>(() => ctx.Route("other", "Bogus"));

            ctx.Exec("INSERT INTO llm.RouteChainEntries (RouteId, Ordinal, ProviderId, ModelId) VALUES (@Route, 1, 'anthropic', 'm1')", ("@Route", route));
            Assert.Throws<SqlException>(() => ctx.Exec("INSERT INTO llm.RouteChainEntries (RouteId, Ordinal, ProviderId, ModelId) VALUES (@Route, 1, 'anthropic', 'm2')", ("@Route", route)));
            Assert.Throws<SqlException>(() => ctx.Exec("INSERT INTO llm.RouteChainEntries (RouteId, Ordinal, ProviderId, ModelId) VALUES (@Route, 0, 'anthropic', 'm2')", ("@Route", route)));
            Assert.Equal(1, ctx.Scalar<bool>("SELECT Enabled FROM llm.RouteChainEntries WHERE RouteId = @Route AND Ordinal = 1", ("@Route", route)) ? 1 : 0);

            ctx.Exec("INSERT INTO llm.TenantSettings (TenantId) VALUES (@Tenant)", ("@Tenant", ctx.TenantId));
            Assert.False(ctx.Scalar<bool>("SELECT RequireProjectKeys FROM llm.TenantSettings WHERE TenantId = @Tenant", ("@Tenant", ctx.TenantId)));
        });
    }

    /// <summary>The CostLedger and RunHistory additions exist and are all nullable; ProviderKeyRef has no foreign key.</summary>
    [Fact]
    public void AttributionColumns_AreNullable_AndProviderKeyRefHasNoForeignKey()
    {
        var nullable = Column<string>(
            @"SELECT s.name + '.' + t.name + '.' + c.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
              WHERE c.is_nullable = 1 AND ((s.name = 'observability' AND t.name = 'CostLedger' AND c.name IN ('ProjectId', 'UserId', 'ProviderKeyRef'))
                 OR (s.name = 'execution' AND t.name = 'RunHistory' AND c.name = 'StartedByUserId'))");
        Assert.Equal(4, nullable.Count);
        Assert.Equal(0, Column<int>(
            @"SELECT COUNT(*) FROM sys.foreign_key_columns fkc JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
              WHERE fkc.parent_object_id = OBJECT_ID('observability.CostLedger') AND c.name = 'ProviderKeyRef'")[0]);
        Assert.Equal(1, Column<int>(
            @"SELECT COUNT(*) FROM sys.indexes WHERE name = 'IX_CostLedger_Tenant_Recorded_Usage' AND object_id = OBJECT_ID('observability.CostLedger')")[0]);
    }

    /// <summary>llm.settings.manage and usage.view exist and are granted to exactly Admin and Project Owner.</summary>
    [Fact]
    public void NewPermissions_AreGrantedToAdminAndProjectOwnerOnly()
    {
        foreach (var code in new[] { "llm.settings.manage", "usage.view" })
        {
            var roles = Column<string>(
                @"SELECT r.Name FROM tenancy.RolePermissions rp JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
                  JOIN tenancy.Roles r ON r.RoleId = rp.RoleId WHERE p.Code = '" + code + "' ORDER BY r.Name");
            Assert.Equal(new[] { "Admin", "Project Owner" }, roles);
        }
    }

    /// <summary>The dev tenant has routes for the standard and high-accuracy aliases and the complexity hints, each with an ordinal-1 chain entry.</summary>
    [Fact]
    public void DevTenant_HasSeededRouting()
    {
        var rows = Column<string>(
            @"SELECT r.RouteKind + ':' + r.RouteKey + ':' + e.ProviderId + '/' + e.ModelId
              FROM llm.Routes r JOIN llm.RouteChainEntries e ON e.RouteId = r.RouteId AND e.Ordinal = 1
              WHERE r.TenantId = '11111111-1111-1111-1111-111111111111' ORDER BY 1");
        Assert.Contains("Alias:standard:anthropic/claude-sonnet-5-5", rows);
        Assert.Contains("Alias:high-accuracy:anthropic/claude-sonnet-5-5", rows);
        Assert.Contains("ComplexityHint:classification:anthropic/claude-haiku-5-5", rows);
        Assert.Contains("ComplexityHint:deep-reasoning:anthropic/claude-sonnet-5-5", rows);
        Assert.Contains("ComplexityHint:default:fake-provider/fake-model-v1", rows);
    }

    /// <summary>Reads the first column of every row of a query.</summary>
    /// <param name="sql">The query.</param>
    private static List<T> Column<T>(string sql)
    {
        using var connection = new SqlConnection(ConnectionString);
        connection.Open();
        using var command = new SqlCommand(sql, connection);
        using var reader = command.ExecuteReader();
        var result = new List<T>();
        while (reader.Read())
        {
            result.Add((T)reader.GetValue(0));
        }

        return result;
    }

    /// <summary>Runs an action against a fresh tenant, user and project inside a transaction that is always rolled back.</summary>
    /// <param name="action">The test body.</param>
    private static void WithScope(Action<Scope> action)
    {
        using var connection = new SqlConnection(ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        var scope = new Scope(connection, transaction);
        try
        {
            action(scope);
        }
        finally
        {
            transaction.Rollback();
        }
    }

    /// <summary>A throwaway tenant, user and project plus helpers that insert llm rows for them inside the caller's transaction.</summary>
    private sealed class Scope
    {
        private readonly SqlConnection _connection;
        private readonly SqlTransaction _transaction;

        /// <summary>The throwaway tenant.</summary>
        public Guid TenantId { get; } = Guid.NewGuid();

        /// <summary>The throwaway user.</summary>
        public Guid UserId { get; } = Guid.NewGuid();

        /// <summary>The throwaway project.</summary>
        public Guid ProjectId { get; } = Guid.NewGuid();

        /// <summary>Creates the tenant, user and project rows.</summary>
        /// <param name="connection">The open connection.</param>
        /// <param name="transaction">The transaction every statement joins.</param>
        public Scope(SqlConnection connection, SqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
            Exec("INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, @N, 'test')", ("@T", TenantId), ("@N", "llm-mig-" + TenantId));
            Exec("INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@U, @E, @S, 'x')", ("@U", UserId), ("@E", UserId + "@t.local"), ("@S", "sub|" + UserId));
            Exec("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, 'p', (SELECT TOP 1 StatusId FROM ref.ProjectStatusCodes), @U)",
                ("@P", ProjectId), ("@T", TenantId), ("@U", UserId));
        }

        /// <summary>Inserts a tenant-level provider key row; the arguments pick the storage shape.</summary>
        /// <param name="provider">The provider id.</param>
        /// <param name="kind">The StorageKind value.</param>
        /// <param name="vaultPath">The VaultPath, or null.</param>
        /// <param name="encrypted">True to fill ciphertext, nonce and tag.</param>
        /// <param name="kekId">The KEK id used when encrypted.</param>
        public void TenantKey(string provider, string kind, string? vaultPath = null, bool encrypted = false, string? kekId = "kek-1") =>
            Exec(@"INSERT INTO llm.TenantProviderKeys (TenantId, ProviderId, Last4, StorageKind, VaultPath, Ciphertext, Nonce, Tag, KekId, UpdatedByUserId)
                   VALUES (@T, @Prov, 'abcd', @Kind, @Vp, @Ct, @No, @Tg, @Kek, @U)", Key(provider, kind, vaultPath, encrypted, kekId));

        /// <summary>Inserts a project-level provider key row; the arguments pick the storage shape.</summary>
        /// <param name="provider">The provider id.</param>
        /// <param name="kind">The StorageKind value.</param>
        /// <param name="vaultPath">The VaultPath, or null.</param>
        /// <param name="encrypted">True to fill ciphertext, nonce and tag.</param>
        /// <param name="kekId">The KEK id used when encrypted.</param>
        public void ProjectKey(string provider, string kind, string? vaultPath = null, bool encrypted = false, string? kekId = "kek-1") =>
            Exec(@"INSERT INTO llm.ProjectProviderKeys (TenantId, ProjectId, ProviderId, Last4, StorageKind, VaultPath, Ciphertext, Nonce, Tag, KekId, UpdatedByUserId)
                   VALUES (@T, @P, @Prov, 'abcd', @Kind, @Vp, @Ct, @No, @Tg, @Kek, @U)", Key(provider, kind, vaultPath, encrypted, kekId));

        /// <summary>Inserts a route for the scope's tenant and returns its id.</summary>
        /// <param name="key">The route key.</param>
        /// <param name="kind">The route kind.</param>
        public Guid Route(string key, string kind)
        {
            var id = Guid.NewGuid();
            Exec("INSERT INTO llm.Routes (RouteId, TenantId, RouteKey, RouteKind) VALUES (@R, @T, @K, @Kind)", ("@R", id), ("@T", TenantId), ("@K", key), ("@Kind", kind));
            return id;
        }

        /// <summary>Runs a statement inside the scope's transaction.</summary>
        /// <param name="sql">The statement.</param>
        /// <param name="parameters">Named parameter values.</param>
        public void Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            using var command = new SqlCommand(sql, _connection, _transaction);
            foreach (var (name, value) in parameters)
            {
                command.Parameters.Add(Param(name, value));
            }

            command.ExecuteNonQuery();
        }

        /// <summary>Runs a scalar query inside the scope's transaction.</summary>
        /// <param name="sql">The query.</param>
        /// <param name="parameters">Named parameter values.</param>
        public T Scalar<T>(string sql, params (string Name, object? Value)[] parameters)
        {
            using var command = new SqlCommand(sql, _connection, _transaction);
            foreach (var (name, value) in parameters)
            {
                command.Parameters.Add(Param(name, value));
            }

            return (T)command.ExecuteScalar()!;
        }

        /// <summary>Builds a parameter; the ciphertext, nonce and tag parameters are typed VarBinary so a NULL is not sent as text.</summary>
        /// <param name="name">The parameter name.</param>
        /// <param name="value">The value, or null.</param>
        private static SqlParameter Param(string name, object? value)
        {
            var parameter = name is "@Ct" or "@No" or "@Tg"
                ? new SqlParameter(name, System.Data.SqlDbType.VarBinary, -1)
                : new SqlParameter { ParameterName = name };
            parameter.Value = value ?? DBNull.Value;
            return parameter;
        }

        /// <summary>Builds the shared parameter list for the two key inserts.</summary>
        private (string, object?)[] Key(string provider, string kind, string? vaultPath, bool encrypted, string? kekId) => new (string, object?)[]
        {
            ("@T", TenantId), ("@P", ProjectId), ("@U", UserId), ("@Prov", provider), ("@Kind", kind), ("@Vp", vaultPath),
            ("@Ct", encrypted ? new byte[] { 1, 2, 3 } : null), ("@No", encrypted ? new byte[12] : null), ("@Tg", encrypted ? new byte[16] : null), ("@Kek", encrypted ? kekId : null)
        };
    }
}
