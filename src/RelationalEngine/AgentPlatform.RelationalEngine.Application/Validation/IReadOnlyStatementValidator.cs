// File: IReadOnlyStatementValidator.cs
// The read-only validator seam (owner scope item 6, threat model 6.1, R1-R6). The Data Dev implements it as a hand-built, fail-closed tokenizer
// plus ALLOW-LIST (keywords, built-in functions, punctuation) behind this interface; the runtime calls it again at Runner load and immediately before
// execution (R13). A refusal carries a stable code and a token POSITION, never the token text, so a hostile template cannot echo itself into a log.
// FailClosedStatementValidator is the default registered by AddRelationalEngine until the real validator replaces it: with it, every approved query
// is refused, so nothing unvalidated can ever reach a customer database.

using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Validation;

/// <summary>The validator's answer.</summary>
/// <param name="IsAccepted">True when the template is a single read statement within the allow-lists and its parameters match the declaration.</param>
/// <param name="Code">The stable refusal code (QUERY_NOT_READ_ONLY, COMMENT_NOT_ALLOWED, PARAMETER_NOT_DECLARED, ...), or null when accepted.</param>
/// <param name="Position">The zero-based character position of the first offending token, or null.</param>
public sealed record StatementValidationResult(bool IsAccepted, string? Code, int? Position)
{
    /// <summary>An acceptance.</summary>
    public static StatementValidationResult Accepted { get; } = new(true, null, null);

    /// <summary>SE-B13: the table and view names an ACCEPTED statement reads from, as written (one or two parts), CTE names left out, deduplicated, at most 100. Always empty for a refusal. A display aid, never an authority: nothing decides access from it.</summary>
    public IReadOnlyList<string> ReadsFrom { get; init; } = Array.Empty<string>();

    /// <summary>Builds an acceptance that carries the reads-from names.</summary>
    /// <param name="readsFrom">The names.</param>
    /// <returns>The acceptance.</returns>
    public static StatementValidationResult AcceptedReading(IReadOnlyList<string> readsFrom) => new(true, null, null) { ReadsFrom = readsFrom };

    /// <summary>Builds a refusal.</summary>
    /// <param name="code">The stable code.</param>
    /// <param name="position">The position of the offending token, or null.</param>
    /// <returns>The refusal.</returns>
    public static StatementValidationResult Refused(string code, int? position = null) => new(false, code, position);
}

/// <summary>Decides whether an approved query template is a single read statement.</summary>
public interface IReadOnlyStatementValidator
{
    /// <summary>Validates a template against its declaration.</summary>
    /// <param name="template">The template text (at most 8,000 characters).</param>
    /// <param name="declaredParameters">The declared parameters; every @name in the template must match one exactly and every one must occur (R5).</param>
    /// <param name="declaredColumns">The declared result columns (a template whose select list cannot produce them is the adapter's R15 check, not this one).</param>
    /// <returns>An acceptance, or a refusal with a stable code and the offending position. Must never throw for hostile input.</returns>
    StatementValidationResult Validate(string template, IReadOnlyList<RelationalParameterDeclaration> declaredParameters, IReadOnlyList<RelationalColumnDeclaration> declaredColumns);
}

/// <summary>The default validator: refuses everything, so approved queries fail closed until the real validator is registered.</summary>
public sealed class FailClosedStatementValidator : IReadOnlyStatementValidator
{
    /// <inheritdoc/>
    /// <remarks>Always refuses with VALIDATOR_UNAVAILABLE; it never inspects the template.</remarks>
    public StatementValidationResult Validate(string template, IReadOnlyList<RelationalParameterDeclaration> declaredParameters, IReadOnlyList<RelationalColumnDeclaration> declaredColumns) =>
        StatementValidationResult.Refused(RelationalErrorCodes.ValidatorUnavailable);
}
