// File: SqlServerErrorMapper.cs
// Maps a SqlException to a RelationalErrorCodes code by ERROR NUMBER (threat model R10). This is the only place in the engine that looks at a
// SqlException; nothing it carries (Message, Errors[i].Message, Server, Procedure, parameter values, object names, login or server names) is ever copied
// into a result, a log line or a span. The log helper writes Number, Class and State only. TLS failures surface from SqlClient as a SqlException whose
// inner exception is an authentication exception (or with a Windows security-package error number); only the TYPE of the inner exception is looked at.
//   DB_LOGIN_FAILED       18456, 18452, and 4060/4062/4064 at open (the login cannot open the configured database; reported as a login failure)
//   DB_UNREACHABLE        network-level errors: -1, 2, 40, 53, 64, 233, 10053, 10054, 10060, 10061, 11001
//   DB_TLS_FAILED         -2146893019 and -2146893048 (certificate chain / security package), or an authentication exception inside
//   DB_TIMEOUT            -2 (client timeout), 258 (wait timed out), 1222 (lock timeout)
//   DB_PERMISSION_DENIED  229, 230, 262, 297, 300, 916
//   DB_OBJECT_NOT_FOUND   207, 208
//   DB_CONVERSION_FAILED  245, 8114, 8115, 241, 242
//   DB_TRANSIENT          1205, 40613, 40501, 40197, 49918, 49919, 49920, 10928, 10929
//   DB_QUERY_TOO_EXPENSIVE 8649 (the query governor refused the estimated cost, S3)
//   DB_QUERY_FAILED       everything else

using System.Security.Authentication;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>Maps SQL Server errors to engine codes.</summary>
internal static class SqlServerErrorMapper
{
    /// <summary>Maps a SqlException to a stable code.</summary>
    /// <param name="exception">The exception; only Number and the TYPE of an inner exception are read.</param>
    /// <returns>A code from <see cref="RelationalErrorCodes"/>.</returns>
    public static string Map(SqlException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.InnerException is AuthenticationException)
        {
            return RelationalErrorCodes.DbTlsFailed;
        }

        return MapNumber(exception.Number);
    }

    /// <summary>Maps a SQL Server error number to a stable code (the whole of the number table).</summary>
    /// <param name="number">The error number.</param>
    /// <returns>A code from <see cref="RelationalErrorCodes"/>.</returns>
    public static string MapNumber(int number)
    {
        return number switch
        {
            18456 or 18452 or 4060 or 4062 or 4064 => RelationalErrorCodes.DbLoginFailed,
            -1 or 2 or 40 or 53 or 64 or 233 or 10053 or 10054 or 10060 or 10061 or 11001 => RelationalErrorCodes.DbUnreachable,
            -2146893019 or -2146893048 => RelationalErrorCodes.DbTlsFailed,
            -2 or 258 or 1222 => RelationalErrorCodes.DbTimeout,
            229 or 230 or 262 or 297 or 300 or 916 => RelationalErrorCodes.DbPermissionDenied,
            207 or 208 => RelationalErrorCodes.DbObjectNotFound,
            245 or 8114 or 8115 or 241 or 242 => RelationalErrorCodes.DbConversionFailed,
            8649 => RelationalErrorCodes.DbQueryTooExpensive,
            1205 or 40613 or 40501 or 40197 or 49918 or 49919 or 49920 or 10928 or 10929 => RelationalErrorCodes.DbTransient,
            _ => RelationalErrorCodes.DbQueryFailed,
        };
    }

    /// <summary>Logs a mapped failure with the error number, class and state only (R10, R39).</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The exception; its message is never logged.</param>
    /// <param name="code">The mapped code.</param>
    /// <param name="connectionId">The connection id.</param>
    public static void Log(ILogger logger, SqlException exception, string code, Guid connectionId) =>
        logger.LogWarning("Relational SQL error for connection {ConnectionId} mapped to {Code} (number {Number}, class {Class}, state {State}).", connectionId, code, exception.Number, exception.Class, exception.State);
}
