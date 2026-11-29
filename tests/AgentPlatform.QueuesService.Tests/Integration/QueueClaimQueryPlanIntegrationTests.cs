// File: QueueClaimQueryPlanIntegrationTests.cs
// Real-database proof of this chunk's Definition of Done: "IX_QueueItems_Claimable's real query
// plan checked against ClaimNextAsync's actual SQL (e.g. via SET STATISTICS XML / execution plan
// inspection), not assumed from the column list alone." Runs SET STATISTICS XML ON immediately
// before executing EfQueueConsumer.ClaimNextSql ITSELF (internal, exposed via InternalsVisibleTo -
// see that constant's own header) against a real, populated queues.QueueItems table, then parses
// the real showplan XML SQL Server returns and asserts IX_QueueItems_Claimable is the index the
// optimizer actually chose - never assumed from the column list alone.

namespace AgentPlatform.QueuesService.Tests.Integration;

using System.Data;
using System.Xml.Linq;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Infrastructure.Persistence;

using Xunit;

public sealed class QueueClaimQueryPlanIntegrationTests
{
    [Fact]
    public async Task ClaimNextSql_RealExecutionPlan_UsesIxQueueItemsClaimable()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"QueuesService IT QueryPlan {Guid.NewGuid():N}");
        var queueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Query Plan Queue {Guid.NewGuid():N}");

        // A realistic volume of competing rows (several other queues' items too), so the optimizer
        // has a genuine reason to prefer an index seek over a table scan - a single-row table would
        // let any plan "pass" this assertion for the wrong reason.
        for (var i = 0; i < 50; i++)
        {
            await TestSupport.SeedQueueItemAsync(connection, queueId, "{}", priority: i % 5);
        }

        var otherQueueId = await TestSupport.SeedQueueAsync(connection, tenantId, $"Query Plan Other Queue {Guid.NewGuid():N}");
        for (var i = 0; i < 50; i++)
        {
            await TestSupport.SeedQueueItemAsync(connection, otherQueueId, "{}", priority: i % 5);
        }

        await using var statsOnCommand = connection.CreateCommand();
        statsOnCommand.CommandText = "SET STATISTICS XML ON;";
        await statsOnCommand.ExecuteNonQueryAsync();

        try
        {
            await using var claimCommand = connection.CreateCommand();
            claimCommand.CommandText = EfQueueConsumer.ClaimNextSql;
            claimCommand.CommandType = CommandType.Text;
            claimCommand.Parameters.AddWithValue("@QueueId", queueId);
            claimCommand.Parameters.AddWithValue("@TenantId", tenantId);
            claimCommand.Parameters.AddWithValue("@ConsumerId", Guid.NewGuid());
            claimCommand.Parameters.AddWithValue("@Now", DateTime.UtcNow);
            claimCommand.Parameters.AddWithValue("@NewStatusId", (byte)1);
            claimCommand.Parameters.AddWithValue("@InProgressStatusId", (byte)2);

            await using var reader = await claimCommand.ExecuteReaderAsync();

            // Since migration 0076 the statement OUTPUTs INTO a table variable and then SELECTs it (the table has a trigger), so the batch yields several result sets: showplan XML
            // documents (one column) and the claimed row (twelve columns). Read them all: the claimed row must be there and a showplan of the UPDATE must use the claim index.
            var claimedAnything = false;
            var planXml = string.Empty;
            do
            {
                while (await reader.ReadAsync())
                {
                    if (reader.FieldCount == 1 && reader.GetFieldType(0) == typeof(string) && reader.GetString(0).Contains("ShowPlanXML", StringComparison.Ordinal))
                    {
                        planXml += reader.GetString(0);
                    }
                    else if (reader.FieldCount == 12)
                    {
                        claimedAnything = true;
                    }
                }
            }
            while (await reader.NextResultAsync());

            Assert.True(claimedAnything, "Expected the seeded queue to have a claimable item.");
            Assert.False(string.IsNullOrEmpty(planXml), "Expected showplan XML in the batch output.");
            var plan = XDocument.Parse("<plans>" + System.Text.RegularExpressions.Regex.Replace(planXml, @"<\?xml[^>]*\?>", string.Empty) + "</plans>");

            var indexNames = plan.Descendants()
                .Where(e => e.Name.LocalName is "Object")
                .Select(e => (string?)e.Attribute("Index"))
                .Where(name => name is not null)
                .Select(name => name!.Trim('[', ']'))
                .ToList();

            Assert.Contains("IX_QueueItems_Claimable", indexNames);
        }
        finally
        {
            await using var statsOffCommand = connection.CreateCommand();
            statsOffCommand.CommandText = "SET STATISTICS XML OFF;";
            await statsOffCommand.ExecuteNonQueryAsync();
        }
    }
}
