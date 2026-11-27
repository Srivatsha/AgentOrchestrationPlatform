// File: DevLoginsFile.cs
// The shared reader and writer of the Development credentials file (default scripts/.logs/dev-logins.json, named by Secrets:Development:CredentialsFile). ONE format for both sides:
//   { "logins": [ { "tenantId": "<guid>", "kind": "browser|relational|mailbox|httpapi|...", "scope": "<scope>", "username": "...", "password": "..." },
//                 { "tenantId": "<guid>", "kind": "httpapi", "scope": "invoke", "apiKey": "..." } ] }
// (the format scripts/dev-logins.ps1 and dev-logins.js already create). Since build-project-connections revision 3 only Development tooling and tests WRITE it (DevelopmentCredentialFileStore, scripts/dev-add-vault-login.ps1); the Platform API no longer does; the
// Credential Broker READS it through DevelopmentSecretStore (credentials/<tenant>/<kind>/<scope>). Development only: a plain text file is never a production store, and both
// users refuse to be constructed outside Development.
//
// Concurrency: a write takes a cross-process lock (an exclusive lock file next to the data file, retried for a few seconds), reads and rewrites the JSON, writes a temporary file in
// the same folder and swaps it in (File.Replace, or a move when the data file does not exist yet), so a reader sees the old file or the new one, never a half-written one. Readers
// open with FileShare.ReadWrite | Delete so a swap is never blocked by the Broker. Rows of kinds this code does not write (apiKey rows, hand-made rows) are preserved untouched.
// No value is ever logged or placed in an exception message.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Adapters.Development;

/// <summary>Reads and writes the Development credentials file.</summary>
internal static class DevLoginsFile
{
    private const int LockAttempts = 200;
    private static readonly TimeSpan LockDelay = TimeSpan.FromMilliseconds(50);

    /// <summary>Reads every valid row as logical secret name to credential JSON (the shape the Broker's StoreBackedSecretBackend turns into fields).</summary>
    /// <param name="path">The credentials file.</param>
    /// <returns>The secrets by lower-case logical name; empty when the file is missing or is not valid JSON.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the bytes with a share mode that never blocks a writer's swap; a missing file is an empty store; a file that is not JSON is an empty store (no content shown).
    /// 2. For each row require a tenant GUID, a kind and a scope that form a valid secret name, and either username and password or an apiKey; skip anything else.
    /// 3. Build the credential JSON with the serializer (so quotes and control characters in a password are escaped, never concatenated).
    /// </remarks>
    public static Dictionary<string, string> ReadSecrets(string path)
    {
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(ReadBytes(path));
        }
        catch (Exception ex) when (ex is JsonException or FileNotFoundException or DirectoryNotFoundException)
        {
            return secrets;
        }

        if (root is not JsonObject obj || obj["logins"] is not JsonArray rows)
        {
            return secrets;
        }

        foreach (var node in rows)
        {
            if (node is not JsonObject row
                || !Guid.TryParse(Text(row, "tenantId"), out var tenant)
                || Text(row, "kind") is not { Length: > 0 } kind
                || Text(row, "scope") is not { Length: > 0 } scope)
            {
                continue;
            }

            string name;
            try
            {
                name = CredentialSecretNaming.StaticName(tenant, kind, scope).Value;
            }
            catch (ArgumentException)
            {
                continue; // a row whose kind or scope could never be asked for by the Broker (for example a scope with a dot)
            }

            var user = Text(row, "username");
            var password = Text(row, "password");
            var apiKey = Text(row, "apiKey");
            if (!string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(password))
            {
                secrets[name] = new JsonObject { ["username"] = user, ["password"] = password }.ToJsonString();
            }
            else if (!string.IsNullOrEmpty(apiKey))
            {
                secrets[name] = new JsonObject { ["apiKey"] = apiKey }.ToJsonString();
            }
        }

        return secrets;
    }

    /// <summary>Inserts or replaces one login row, atomically and under the cross-process lock.</summary>
    /// <param name="path">The credentials file (created, with its folder, when missing).</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="kind">The lower-case target type segment.</param>
    /// <param name="scope">The lower-case scope segment.</param>
    /// <param name="username">The username (never logged).</param>
    /// <param name="password">The password (never logged).</param>
    /// <exception cref="SecretProviderUnavailableException">The lock could not be taken, or the file could not be written (the message never holds a value).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Create the folder; take the exclusive lock file (retry about 10 seconds, then fail closed).
    /// 2. Read the current rows (a missing or unreadable file starts a fresh list; an unreadable existing file is NOT overwritten: the write fails instead of destroying hand-made rows).
    /// 3. Remove the row with the same tenant, kind and scope, append the new row.
    /// 4. Write a temporary file in the same folder and swap it in with File.Replace (or move it when there was no file); delete the temporary file on any failure.
    /// </remarks>
    public static void Upsert(string path, Guid tenantId, string kind, string scope, string username, string password)
    {
        var folder = Path.GetDirectoryName(path) ?? throw new SecretProviderUnavailableException("The Development credentials file could not be written.");
        Directory.CreateDirectory(folder);
        using var gate = TakeLock(path + ".lock");

        JsonArray rows;
        if (File.Exists(path))
        {
            try
            {
                rows = (JsonNode.Parse(ReadBytes(path)) as JsonObject)?["logins"] as JsonArray
                    ?? throw new SecretProviderUnavailableException("The Development credentials file could not be written.");
                rows = (JsonArray)rows.DeepClone();
            }
            catch (JsonException)
            {
                throw new SecretProviderUnavailableException("The Development credentials file could not be written.");
            }
        }
        else
        {
            rows = new JsonArray();
        }

        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (rows[i] is JsonObject existing
                && Guid.TryParse(Text(existing, "tenantId"), out var rowTenant) && rowTenant == tenantId
                && string.Equals(Text(existing, "kind"), kind, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Text(existing, "scope"), scope, StringComparison.OrdinalIgnoreCase))
            {
                rows.RemoveAt(i);
            }
        }

        rows.Add(new JsonObject
        {
            ["tenantId"] = tenantId.ToString("D"),
            ["kind"] = kind,
            ["scope"] = scope,
            ["username"] = username,
            ["password"] = password,
        });

        var document = new JsonObject { ["logins"] = rows };
        var temp = Path.Combine(folder, Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new System.Text.UTF8Encoding(false));
            Swap(temp, path);
        }
        catch (IOException)
        {
            throw new SecretProviderUnavailableException("The Development credentials file could not be written.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new SecretProviderUnavailableException("The Development credentials file could not be written.");
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>Gets the stamp (last write ticks and length) that tells a reader the file changed; (0, 0) when the file does not exist.</summary>
    /// <param name="path">The credentials file.</param>
    /// <returns>The write time and length.</returns>
    public static (long Ticks, long Length) Stamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : (0, 0);
    }

    /// <summary>Swaps the temporary file in, retrying briefly when a reader holds the data file.</summary>
    /// <param name="temp">The finished temporary file.</param>
    /// <param name="path">The data file.</param>
    private static void Swap(string temp, string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Replace(temp, path, null);
                }
                else
                {
                    File.Move(temp, path);
                }

                return;
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Takes the exclusive lock file, retrying so two processes serialise their writes.</summary>
    /// <param name="lockPath">The lock file.</param>
    /// <returns>The held lock (dispose to release).</returns>
    /// <exception cref="SecretProviderUnavailableException">The lock stayed busy.</exception>
    private static FileStream TakeLock(string lockPath)
    {
        for (var attempt = 0; attempt < LockAttempts; attempt++)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Windows reports a lock file another writer is deleting (DeleteOnClose) as access denied, not as a sharing violation (SE-L06): both mean "busy, try again".
                Thread.Sleep(LockDelay);
            }
        }

        throw new SecretProviderUnavailableException("The Development credentials file is busy.");
    }

    /// <summary>Reads a file's bytes without blocking a writer's swap.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The bytes.</returns>
    private static byte[] ReadBytes(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                var bytes = buffer.ToArray();
                // The PowerShell helper writes UTF-8 with a byte order mark, which the JSON reader does not skip.
                return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? bytes[3..] : bytes;
            }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException && attempt < 10)
            {
                Thread.Sleep(30);
            }
        }
    }

    /// <summary>Reads a string member of a row, or null when it is absent or not a string.</summary>
    /// <param name="row">The row.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The text, or null.</returns>
    private static string? Text(JsonObject row, string name) =>
        row[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
