// File: RedactingWorkflowRunReader.cs
// The IWorkflowRunReader every Gateway consumer receives: it wraps the reconciling reader and
// redacts run data in what it returns (component-technical-specification.md section 22,
// "Redaction"). Because the run list, run detail and timeline all read runs through this port, no
// controller can skip redaction. The inner reader persists the RAW status/output before this
// wrapper sees it, so stored data is unchanged; rerun reads the stored input from the repository
// directly and never through this reader.
//
// build-asset-secrets: a single-run read also masks secret asset values out of the run's output and
// input, using the masker built from the run's own engine history (the same masker the step details and
// timeline use), because the last node's output is copied into the run output and can echo a secret.
// Chain, in this order: mask secrets, remove web address query strings, redact. Any failure (history
// unreadable, masker failed closed, a stage returning null) withholds the field: the output becomes null
// and OutputWithheld is true; the input likewise becomes null with InputWithheld true. A list row never carries an output (the inner reader leaves it null) and
// this wrapper nulls it again, so the list needs no masker and costs no history read.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Decorates an <see cref="IWorkflowRunReader"/> so the runs it returns carry masked, redacted input and output.</summary>
public sealed class RedactingWorkflowRunReader : IWorkflowRunReader
{
    private readonly IWorkflowRunReader _inner;
    private readonly IRunPayloadRedactor _redactor;
    private readonly IRunTraceSource _traceSource;
    private readonly IRunSecretMaskerFactory _maskerFactory;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The reader that produces raw runs.</param>
    /// <param name="redactor">Redacts run data, failing closed.</param>
    /// <param name="traceSource">Reads the run's engine history, which records the assets the run bound.</param>
    /// <param name="maskerFactory">Builds the run's secret masker from that history.</param>
    public RedactingWorkflowRunReader(IWorkflowRunReader inner, IRunPayloadRedactor redactor, IRunTraceSource traceSource, IRunSecretMaskerFactory maskerFactory)
    {
        _inner = inner;
        _redactor = redactor;
        _traceSource = traceSource;
        _maskerFactory = maskerFactory;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the raw run (this is also the tenant check).
    /// 2. With no output and no input there is nothing to protect: return it.
    /// 3. Build the run's secret masker from its history; any failure there is a failed-closed masker.
    /// 4. Clean the output and the input (mask, remove URL queries, redact); a null result for a non-empty field withholds it and sets
    ///    OutputWithheld or InputWithheld, so the Console can say "withheld" instead of showing an empty field.
    /// </remarks>
    public async Task<RunSummary> GetAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var run = await _inner.GetAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(run.OutputPayloadJson) && string.IsNullOrEmpty(run.Details?.InputPayloadJson))
        {
            return run;
        }

        var masker = await BuildMaskerAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        // The failure line is shown on its own, so it is masked and redacted like the output: the reason is withheld (null) when it cannot be cleaned.
        var failure = run.Failure is null ? null : run.Failure with { Reason = Clean(run.Failure.Reason, masker), StepName = Clean(run.Failure.StepName, masker) ?? run.Failure.StepId };
        var output = Clean(run.OutputPayloadJson, masker);
        var input = Clean(run.Details?.InputPayloadJson, masker);
        return run with
        {
            OutputPayloadJson = output,
            Failure = failure,
            OutputWithheld = run.OutputWithheld || (!string.IsNullOrEmpty(run.OutputPayloadJson) && output is null),
            InputWithheld = run.InputWithheld || (!string.IsNullOrEmpty(run.Details?.InputPayloadJson) && input is null),
            Details = run.Details is null ? null : run.Details with { InputPayloadJson = input },
        };
    }

    /// <inheritdoc />
    /// <remarks>A list row has no output and no input, so only the defensive nulling and redaction apply; no history is read.</remarks>
    public async Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default) =>
        (await _inner.ListAsync(tenantId, filter, pageSize, offset, cancellationToken).ConfigureAwait(false))
        .Select(run =>
        {
            var input = _redactor.Redact(run.Details?.InputPayloadJson);
            return run with
            {
                OutputPayloadJson = null,
                InputWithheld = run.InputWithheld || (!string.IsNullOrEmpty(run.Details?.InputPayloadJson) && input is null),
                Details = run.Details is null ? null : run.Details with { InputPayloadJson = input },
            };
        })
        .ToList();

    /// <summary>Builds the run's masker; a history that cannot be read yields one that withholds everything.</summary>
    private async Task<IRunSecretMasker> BuildMaskerAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken)
    {
        try
        {
            var trace = await _traceSource.GetTraceAsync(runId, cancellationToken).ConfigureAwait(false);
            return await _maskerFactory.CreateAsync(trace.HistoryJson, tenantId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return RunSecretMasker.FailedClosed;
        }
    }

    /// <summary>The cleaning chain for one field: mask secrets, remove URL queries, redact. Null in, null out; null from any stage for non-empty input means withhold.</summary>
    /// <param name="text">The raw field, or null.</param>
    /// <param name="masker">The run's secret masker.</param>
    private string? Clean(string? text, IRunSecretMasker masker)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var masked = masker.Mask(text);
        var stripped = masked is null ? null : RunUrlQueryRemover.Strip(masked);
        var redacted = stripped is null ? null : _redactor.Redact(stripped);
        return redacted is null ? null : RunUrlQueryRemover.Strip(redacted);
    }
}
