// File: SendTestText.cs
// The plain sentences of the "Send a test email to me" action (build-send-email-step). The Platform API returns a stable code for every refusal and every finished job; this one table turns a code
// into a sentence a person can act on, for the 409 answer (extension "message") and for the polled job (field "message"). A sentence never holds an address, a server answer, a secret or a name.

namespace AgentPlatform.EmailIntake.Application;

/// <summary>The refusal codes the Platform API gives for a send-test request (the Runner's result codes are the MailboxErrorCodes, MailSendErrorCodes and OutgoingMailCodes values).</summary>
public static class SendTestCodes
{
    /// <summary>The connection has no Active (second-person approved) revision.</summary>
    public const string ConnectionNotApproved = "CONNECTION_NOT_APPROVED";

    /// <summary>The Active revision is not set up to send email.</summary>
    public const string SendNotEnabled = "SEND_NOT_ENABLED";

    /// <summary>The signed-in user has no usable email address on record.</summary>
    public const string UserEmailMissing = "USER_EMAIL_MISSING";

    /// <summary>A test email is already Pending or Running for the connection (HTTP 429).</summary>
    public const string TestRateLimited = "TEST_RATE_LIMITED";

    /// <summary>The kind of job requested.</summary>
    public const string RequestKind = "sendTest";
}

/// <summary>Turns a send-test code into a plain sentence.</summary>
public static class SendTestText
{
    /// <summary>Gets the sentence of a code.</summary>
    /// <param name="code">A SendTestCodes value, "OK", or a Runner result code.</param>
    /// <returns>A plain sentence; null for a code that has none (an unknown code never leaks).</returns>
    /// <remarks>Steps: the API's own refusal codes and the lease codes are explained here; every other code is a send failure explained by MailSendErrorText.</remarks>
    public static string? For(string? code) => code switch
    {
        null or "" => null,
        "OK" => "A test email was sent to your own address. Check your inbox.",
        SendTestCodes.ConnectionNotApproved => "This connection has not been approved yet, so it cannot send email. A second person must approve it first.",
        SendTestCodes.SendNotEnabled => "This connection is not set up to send email. Turn on \"This connection can send email\" and have the change approved first.",
        SendTestCodes.UserEmailMissing => "Your user account has no email address on record, so there is nowhere to send the test. Ask an administrator to add it.",
        SendTestCodes.TestRateLimited => "A test email is already being sent. Wait for it to finish.",
        "DETAILS_MISSING" => "The connection's send details could not be found.",
        "HOST_NOT_LISTED" or "HOST_MISMATCH" => "The mail server is not the one approved for this connection, so no login was used.",
        "LEASE_UNAVAILABLE" or "LOGIN_REFUSED" => "The connection's login could not be obtained, so nothing was sent.",
        "LOGIN_NOT_IN_VAULT" => "The connection's login is not in the vault yet.",
        "AUDIT_FAILED" => "The audit record could not be written, so nothing was sent.",
        _ => MailSendErrorText.For(code),
    };
}
