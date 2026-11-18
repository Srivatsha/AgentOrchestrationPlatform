// File: NodeKey.cs
// The single place a workflow graph node id (a string such as "call-api") is turned into the Guid
// the LLM Gateway carries as LlmRequest.NodeId and writes to observability.CostLedger.NodeKey.
// Two components must agree on this derivation: the Agent Runner (which sends the Guid with every
// LLM call it makes for a node) and the Web API Gateway (which looks the ledger rows up again when
// it serves a run step's details). It lives in this Domain project, which references nothing, so
// both can use it without breaking the Domain/Application/Infrastructure reference rules, and so
// nobody copies the algorithm. NodeKeyTests pins a known node id to its expected Guid: changing
// the algorithm would silently orphan every ledger row already written, and that test fails first.

using System.Security.Cryptography;
using System.Text;

namespace AgentPlatform.LlmGateway.Domain;

/// <summary>Derives the stable Guid that identifies a workflow graph node in LLM telemetry and the cost ledger.</summary>
public static class NodeKey
{
    /// <summary>Derives a stable, name-based <see cref="Guid"/> from a graph node id.</summary>
    /// <param name="nodeId">The workflow graph node id.</param>
    /// <returns>The MD5 hash of the id's UTF-8 bytes, read as a Guid. The same id always gives the same Guid.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Encode the id as UTF-8 bytes.
    /// 2. Hash them with MD5 (an identifier, not a security control: nothing here is secret or collision-sensitive beyond a single run's few node ids).
    /// 3. Construct the Guid from the 16 hash bytes unchanged.
    /// </remarks>
    public static Guid FromNodeId(string nodeId)
    {
        ArgumentNullException.ThrowIfNull(nodeId);
        return new Guid(MD5.HashData(Encoding.UTF8.GetBytes(nodeId)));
    }
}
