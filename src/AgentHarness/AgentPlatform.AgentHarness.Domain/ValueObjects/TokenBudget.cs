// File: the immutable, equality-by-value token ceiling a single RunTurnAsync call must respect.
// Isolated as its own value object (rather than a bare int) so "how many tokens are left" and
// "does this many tokens still fit" are computed in exactly one place, used identically by the
// harness's pre-call budget check and by IContextCompactor's own fit-check on its own output.

namespace AgentPlatform.AgentHarness.Domain.ValueObjects;

/// <summary>
/// An immutable token ceiling for one agent turn sequence, reserving headroom for the model's
/// own completion so the full round trip (prompt + response) never exceeds the model's context
/// window.
/// </summary>
/// <param name="MaxContextTokens">
/// The model's total context window, in tokens, available to this turn sequence.
/// </param>
/// <param name="ReservedForCompletion">
/// Tokens deliberately held back for the model's own response; never available to the prompt.
/// </param>
public sealed record TokenBudget(int MaxContextTokens, int ReservedForCompletion)
{
    /// <summary>
    /// The maximum number of tokens the assembled prompt itself may occupy.
    /// </summary>
    public int MaxPromptTokens => MaxContextTokens - ReservedForCompletion;

    /// <summary>
    /// Reports whether a prompt of the given estimated size still fits this budget.
    /// </summary>
    /// <param name="estimatedPromptTokens">The estimated token count of the candidate prompt.</param>
    /// <returns><c>true</c> if the prompt fits within <see cref="MaxPromptTokens"/>; otherwise <c>false</c>.</returns>
    public bool Fits(int estimatedPromptTokens) => estimatedPromptTokens <= MaxPromptTokens;

    /// <summary>
    /// Creates a <see cref="TokenBudget"/>, validating that both figures are sane.
    /// </summary>
    /// <param name="maxContextTokens">The model's total context window, in tokens.</param>
    /// <param name="reservedForCompletion">Tokens reserved for the model's own response.</param>
    /// <returns>A validated <see cref="TokenBudget"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when either value is non-positive or the reservation consumes the entire window.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject a non-positive context window or reservation outright — both are meaningless.
    /// 2. Reject a reservation that leaves zero or negative room for the prompt itself, since a
    ///    budget that can never admit a prompt would make every RunTurnAsync call fail before it
    ///    starts, silently, which is worse than failing loudly at construction time.
    /// </remarks>
    public static TokenBudget Create(int maxContextTokens, int reservedForCompletion)
    {
        if (maxContextTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxContextTokens), maxContextTokens, "Context window must be positive.");
        }

        if (reservedForCompletion <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reservedForCompletion), reservedForCompletion, "Completion reservation must be positive.");
        }

        if (reservedForCompletion >= maxContextTokens)
        {
            throw new ArgumentOutOfRangeException(nameof(reservedForCompletion), reservedForCompletion, "Completion reservation leaves no room for a prompt.");
        }

        return new TokenBudget(maxContextTokens, reservedForCompletion);
    }
}
