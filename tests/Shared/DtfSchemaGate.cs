// File: DtfSchemaGate.cs
// One-at-a-time gate, across every test process on this machine, for the Durable Task schema creates and drops that tests run on the shared test
// database. Found by build-test-stability: the DurableTask.SqlServer provider takes ONE database-wide application lock (SqlDbManager.AcquireDatabaseLock)
// for every schema create, upgrade and delete, and a create or drop of a whole task-hub schema is a long run of DDL. Dozens of test classes, each with
// its own private schema, plus other suites running alongside, queued behind that single lock, and any caller that waited longer than the 30 s SQL command
// timeout failed with "Execution Timeout Expired" in AcquireDatabaseLockAsync: a class-setup failure that passes alone. This gate makes the test side wait its
// turn in managed code (no SQL timeout), so the database lock is almost never contended by more than one test operation, and the unavoidable waiters (a
// host's own start-up ensure, a child Worker process) wait behind at most one operation.
// The gate is a lock FILE held open with FileShare.None: it works across processes and threads, is async friendly (unlike a Mutex) and is released by the
// operating system if a process dies. Test code only; production never references it.

using System.IO;

/// <summary>Serialises test-side Durable Task schema create and drop calls across processes.</summary>
internal static class DtfSchemaGate
{
    private static readonly string LockPath = Path.Combine(Path.GetTempPath(), $"agentplatform-dtf-schema-gate-{TestDatabase.Name}.lock");

    /// <summary>Runs <paramref name="operation"/> while holding the machine-wide gate for the test database.</summary>
    /// <param name="operation">The schema create or drop call.</param>
    /// <param name="maxWait">How long to wait for the gate before running anyway (default five minutes; the gate must never fail a test by itself).</param>
    /// <remarks>
    /// Steps:
    /// 1. Try to open the lock file exclusively; when another holder has it, wait 100 ms and try again until <paramref name="maxWait"/>.
    /// 2. Run the operation, then close the file (which releases the gate).
    /// 3. If the gate could not be taken in time, or the file cannot be used at all (read-only temp folder), run the operation without it:
    ///    the gate only reduces contention, it is not a correctness requirement.
    /// </remarks>
    public static async Task RunAsync(Func<Task> operation, TimeSpan? maxWait = null)
    {
        var deadline = DateTime.UtcNow + (maxWait ?? TimeSpan.FromMinutes(5));
        FileStream? held = null;
        while (held is null && DateTime.UtcNow < deadline)
        {
            try
            {
                held = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                // Another process holds it open on Windows (sharing violations can surface this way) or the folder is not writable.
                if (!File.Exists(LockPath) && !CanCreateLockFile())
                {
                    break;
                }

                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        try
        {
            await operation().ConfigureAwait(false);
        }
        finally
        {
            held?.Dispose();
        }
    }

    /// <summary>Runs <paramref name="operation"/> under the gate and returns its value.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="operation">The call.</param>
    /// <returns>The call's result.</returns>
    public static async Task<T> RunAsync<T>(Func<Task<T>> operation)
    {
        T result = default!;
        await RunAsync(async () => result = await operation().ConfigureAwait(false)).ConfigureAwait(false);
        return result;
    }

    /// <summary>True when a lock file can be created at all in the temp folder.</summary>
    private static bool CanCreateLockFile()
    {
        try
        {
            using var probe = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
