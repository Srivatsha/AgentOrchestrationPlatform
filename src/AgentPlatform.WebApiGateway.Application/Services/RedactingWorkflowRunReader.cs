// File: RedactingWorkflowRunReader.cs
// The IWorkflowRunReader every Gateway consumer receives: it wraps the reconciling reader and
// redacts run data in what it returns (component-technical-specification.md section 22,
// "Redaction"). Because the run list, run detail and timeline all read runs through this port, no
// controller can skip redaction. The inner reader persists the RAW status/output before this
// wrapper sees it, so stored data is unchanged; rerun reads the stored input from the repository
// directly and never through this reader.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Decorates an <see cref="IWorkflowRunReader"/> so the runs it returns carry redacted input and output.</summary>
public sealed class RedactingWorkflowRunReader : IWorkflowRunReader
{
    private readonly IWorkflowRunReader _inner;
    private readonly IRunPayloadRedactor _redactor;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The reader that produces raw runs.</param>
    /// <param name="redactor">Redacts run data, failing closed.</param>
    public RedactingWorkflowRunReader(IWorkflowRunReader inner, IRunPayloadRedactor redactor)
    {
        _inner = inner;
        _redactor = redactor;
    }

    /// <inheritdoc />
    public async Task<RunSummary> GetAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default) =>
        Redact(await _inner.GetAsync(runId, tenantId, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public async Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default) =>
        (await _inner.ListAsync(tenantId, filter, pageSize, offset, cancellationToken).ConfigureAwait(false)).Select(Redact).ToList();

    /// <summary>Returns a copy of the run with its output and input redacted.</summary>
    /// <param name="run">The raw run.</param>
    private RunSummary Redact(RunSummary run) => run with
    {
        OutputPayloadJson = _redactor.Redact(run.OutputPayloadJson),
        Details = run.Details is null ? null : run.Details with { InputPayloadJson = _redactor.Redact(run.Details.InputPayloadJson) },
    };
}
