// File: ExpressionCalculator.cs
// The service the Runner's Calculate step calls, and the one the Agent Harness will call later for an agent's Calculate capability. It wraps the pure
// ExpressionEngine with JSON in and JSON out, and with logging of line numbers and reason codes ONLY: it never logs an expression, a binding value or a result,
// because they can carry personal data. A bad input is a typed failure in the outcome, never an exception: any unexpected exception is caught and returned as the
// InternalError failure with no exception text (only the exception's type name and stack trace are logged, never the exception object or its message). The caller's cancellation token is passed to the evaluation, which fails with
// TimedOut when it fires; the caller decides whether that was a deadline or a real cancellation. This project takes the Microsoft.Extensions.Logging.Abstractions package (logging only).

using AgentPlatform.Expressions.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Expressions.Application;

/// <summary>The outcome of one Calculate evaluation.</summary>
/// <param name="Succeeded">True when every line was evaluated.</param>
/// <param name="OutputJson">The JSON object of the named values (null on failure).</param>
/// <param name="Values">The named values (empty on failure).</param>
/// <param name="Failure">The failure naming line and reason code (null on success).</param>
public sealed record CalculationOutcome(bool Succeeded, string? OutputJson, IReadOnlyList<NamedValue> Values, ExpressionFailure? Failure);

/// <summary>Evaluates a Calculate step's lines against resolved bindings.</summary>
public interface IExpressionCalculator
{
    /// <summary>Evaluates the text with bindings given as raw JSON by reference text.</summary>
    /// <param name="expressions">The step's "Values to calculate" text.</param>
    /// <param name="bindingJsonByReference">Raw JSON of each resolved binding, keyed by the reference text between the braces; a missing key is a missing value.</param>
    /// <param name="cancellationToken">A deadline or cancellation, checked every 1,024 work units; when it fires the outcome is a TimedOut failure.</param>
    /// <returns>The outcome.</returns>
    CalculationOutcome Calculate(string? expressions, IReadOnlyDictionary<string, string> bindingJsonByReference, CancellationToken cancellationToken = default);
}

/// <summary>The default calculator.</summary>
public sealed class ExpressionCalculator : IExpressionCalculator
{
    private readonly ILogger<ExpressionCalculator> _logger;

    /// <summary>Creates the calculator.</summary>
    /// <param name="logger">The logger (line numbers and reason codes only).</param>
    public ExpressionCalculator(ILogger<ExpressionCalculator> logger) => _logger = logger;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Parse the text; a parse failure is returned with its line and code.
    /// 2. Convert each binding's JSON to a value (a conversion failure becomes that binding's error code, reported on the line that uses it).
    /// 3. Evaluate; on success write the values as one JSON object; on failure log only the line number and reason code.
    /// 4. Any other exception (a defect) becomes the InternalError failure: line 0, a fixed message, only the exception's type name and stack trace logged (never its message).
    /// </remarks>
    public CalculationOutcome Calculate(string? expressions, IReadOnlyDictionary<string, string> bindingJsonByReference, CancellationToken cancellationToken = default)
    {
        try
        {
            return CalculateCore(expressions, bindingJsonByReference, cancellationToken);
        }
        catch (Exception ex)
        {
            // Never pass the exception object: its Message can carry bound values. The type name and the stack trace (method names only) are logged as plain strings.
            _logger.LogError("Calculate step failed unexpectedly: {ExceptionType}. Stack trace: {StackTrace}", ex.GetType().Name, ex.StackTrace);
            var failure = new ExpressionFailure(0, null, ReasonCodes.InternalError, "The calculation failed unexpectedly (an internal error); no value is shown.");
            return new CalculationOutcome(false, null, Array.Empty<NamedValue>(), failure);
        }
    }

    /// <summary>The evaluation itself (parse, convert the bindings, evaluate, write the output).</summary>
    /// <param name="expressions">The step's text.</param>
    /// <param name="bindingJsonByReference">Raw JSON of each resolved binding by reference text.</param>
    /// <param name="cancellationToken">The deadline or cancellation.</param>
    /// <returns>The outcome.</returns>
    /// <remarks>Steps: parse; convert each binding's JSON; evaluate with the token; write the values as JSON, or return the logged failure.</remarks>
    private CalculationOutcome CalculateCore(string? expressions, IReadOnlyDictionary<string, string> bindingJsonByReference, CancellationToken cancellationToken)
    {
        var parsed = ExpressionEngine.Parse(expressions);
        if (parsed.Program is null)
        {
            return Failed(parsed.FirstError!);
        }

        var bindings = new Dictionary<string, BindingValue>(StringComparer.Ordinal);
        foreach (var pair in bindingJsonByReference)
        {
            bindings[pair.Key] = JsonValues.FromJson(pair.Value);
        }

        var result = ExpressionEngine.Evaluate(parsed.Program, bindings, cancellationToken);
        if (!result.Succeeded)
        {
            return Failed(result.Failure!);
        }

        return new CalculationOutcome(true, JsonValues.ToJson(result.Values), result.Values, null);
    }

    /// <summary>Logs a failure (line number and reason code only) and wraps it as an outcome.</summary>
    /// <param name="failure">The failure.</param>
    /// <returns>The failed outcome.</returns>
    private CalculationOutcome Failed(ExpressionFailure failure)
    {
        _logger.LogInformation("Calculate step failed at line {Line}: {ReasonCode}", failure.Line, failure.Code);
        return new CalculationOutcome(false, null, Array.Empty<NamedValue>(), failure);
    }
}
