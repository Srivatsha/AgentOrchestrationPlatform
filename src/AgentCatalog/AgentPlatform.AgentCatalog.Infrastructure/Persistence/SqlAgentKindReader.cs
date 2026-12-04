// File: SqlAgentKindReader.cs
// build-agents-as-tools (queue step 17.1b-1). Reads the agent kinds from ref.AgentKinds (migration 0086): code, label, short label (migration 0087), description, available flag, order. The list is data; the code only
// holds which kinds have a runtime (AgentKinds.HasRuntime). Reference data only: no tenant, no secret. A failed read throws, so callers refuse rather than accept an unchecked kind.

using AgentPlatform.AgentCatalog.Application.Delegation;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Reads ref.AgentKinds.</summary>
public sealed class SqlAgentKindReader : IAgentKindReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The catalog database connection string.</param>
    public SqlAgentKindReader(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Select every row of ref.AgentKinds ordered by SortOrder then code.
    /// 2. Map each row to an AgentKindInfo.
    /// </remarks>
    public async Task<IReadOnlyList<AgentKindInfo>> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null, "SELECT KindCode, Label, Description, IsAvailable, SortOrder, ShortLabel FROM ref.AgentKinds ORDER BY SortOrder, KindCode;");
        var result = new List<AgentKindInfo>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new AgentKindInfo(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), reader.GetInt32(4), reader.GetString(5)));
        }

        return result;
    }
}
