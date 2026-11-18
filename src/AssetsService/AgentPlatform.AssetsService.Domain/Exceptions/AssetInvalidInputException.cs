// File: AssetInvalidInputException.cs
// Added 2026-11-07 (build-console-module-fixes, G14). Thrown by the asset write path when a request is
// well-formed HTTP but not a valid asset (blank name, blank credential target or scope). The Gateway
// maps it to HTTP 400, so bad input never becomes a silent default or an unhandled exception.

namespace AgentPlatform.AssetsService.Domain.Exceptions;

/// <summary>Thrown when an asset write's own input is invalid.</summary>
public sealed class AssetInvalidInputException : Exception
{
    /// <summary>Creates the exception with a caller-safe message.</summary>
    /// <param name="message">What was wrong with the input.</param>
    public AssetInvalidInputException(string message)
        : base(message)
    {
    }
}
