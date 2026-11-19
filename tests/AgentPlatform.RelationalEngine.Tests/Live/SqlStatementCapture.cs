// File: SqlStatementCapture.cs
// Captures the text of every command the ENGINE sends to SQL Server (connections whose Application Name is AgentPlatform.Relational), through the SqlClient
// diagnostic listener. It stands in for a recording DbCommand wrapper: the adapter creates its commands itself, so the proof that "no statement sent during write-right
// detection or introspection is a write, and introspection selects from no user table" is made by listening to what really went over the wire (threat model R41, R43).
// Only the engine's own connections are recorded, so admin helper commands of the tests never appear.

using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>Records the engine's SQL statements while alive.</summary>
internal sealed class SqlStatementCapture : IObserver<DiagnosticListener>, IDisposable
{
    private readonly List<IDisposable> _subscriptions = new();
    private readonly List<string> _statements = new();
    private readonly object _gate = new();
    private readonly IDisposable _all;

    /// <summary>Starts listening.</summary>
    public SqlStatementCapture() => _all = DiagnosticListener.AllListeners.Subscribe(this);

    /// <summary>The statements captured so far, in order.</summary>
    public IReadOnlyList<string> Statements
    {
        get
        {
            lock (_gate)
            {
                return _statements.ToList();
            }
        }
    }

    /// <inheritdoc/>
    public void OnNext(DiagnosticListener value)
    {
        if (value.Name == "SqlClientDiagnosticListener")
        {
            _subscriptions.Add(value.Subscribe(new Observer(this)));
        }
    }

    /// <inheritdoc/>
    public void OnCompleted()
    {
    }

    /// <inheritdoc/>
    public void OnError(Exception error)
    {
    }

    /// <summary>Stops listening.</summary>
    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _all.Dispose();
    }

    private void Add(string text)
    {
        lock (_gate)
        {
            _statements.Add(text);
        }
    }

    private sealed class Observer : IObserver<KeyValuePair<string, object?>>
    {
        private readonly SqlStatementCapture _owner;

        public Observer(SqlStatementCapture owner) => _owner = owner;

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key != "Microsoft.Data.SqlClient.WriteCommandBefore" || value.Value is null)
            {
                return;
            }

            var command = value.Value.GetType().GetProperty("Command")?.GetValue(value.Value) as SqlCommand;
            var connection = command?.Connection;
            if (command is null || connection is null)
            {
                return;
            }

            try
            {
                if (new SqlConnectionStringBuilder(connection.ConnectionString).ApplicationName == "AgentPlatform.Relational")
                {
                    _owner.Add(command.CommandText);
                }
            }
            catch (ArgumentException)
            {
                // A connection string that does not parse is not the engine's.
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}
