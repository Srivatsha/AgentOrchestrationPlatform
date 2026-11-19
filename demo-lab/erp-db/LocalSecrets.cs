// File: LocalSecrets.cs. Generates and loads the demo lab's local secrets (reader password, ERP API key, portal
// password, payments writer password) into the git-ignored folder demo-lab/.local/. Nothing here is ever committed. Development only.
using System.Security.Cryptography;

namespace AgentPlatform.DemoLab.ErpDb;

/// <summary>Local, git-ignored secrets file handling for the demo lab scripts.</summary>
public static class LocalSecrets
{
    /// <summary>Secret names the lab uses, in the order they are written.</summary>
    public static readonly string[] Names = { "DEMOLAB_READER_PASSWORD", "DEMOLAB_ERP_API_KEY", "DEMOLAB_PORTAL_PASSWORD", "DEMOLAB_PAYMENTS_WRITER_PASSWORD" };

    /// <summary>
    /// Finds the demo-lab folder.
    /// Steps: honour env DEMOLAB_ROOT; otherwise walk up from the current directory and the executable looking for
    /// AgentPlatform.DemoLab.sln.
    /// </summary>
    public static string FindRoot()
    {
        var env = Environment.GetEnvironmentVariable("DEMOLAB_ROOT");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "AgentPlatform.DemoLab.sln"))) return dir.FullName;
        throw new InvalidOperationException("demo-lab folder not found; set DEMOLAB_ROOT.");
    }

    /// <summary>
    /// Ensures demo-lab/.local/demolab.env holds a value for every secret, generating missing ones, and returns its path.
    /// Steps: read existing KEY=VALUE lines; environment values win over the file; generate random alphanumeric values
    /// for anything still missing; rewrite the file only when something was added, keeping any other keys already in it
    /// (the scripts append the mail password and the SQL container password).
    /// </summary>
    public static string EnsureFile(string root)
    {
        var dir = Path.Combine(root, ".local");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "demolab.env");
        var values = Read(path);
        var changed = false;
        foreach (var name in Names)
        {
            if (values.ContainsKey(name)) continue;
            var fromEnv = Environment.GetEnvironmentVariable(name);
            values[name] = string.IsNullOrEmpty(fromEnv) ? Random(32) : fromEnv;
            changed = true;
        }
        if (changed || !File.Exists(path))
            File.WriteAllLines(path, Names.Select(n => $"{n}={values[n]}").Concat(values.Where(kv => !Names.Contains(kv.Key)).Select(kv => $"{kv.Key}={kv.Value}")));
        return path;
    }

    /// <summary>Reads KEY=VALUE lines (ignoring blanks and # comments) into a dictionary; empty when the file is absent.</summary>
    public static Dictionary<string, string> Read(string path)
    {
        var result = new Dictionary<string, string>();
        if (!File.Exists(path)) return result;
        foreach (var line in File.ReadAllLines(path))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            var eq = t.IndexOf('=');
            if (eq > 0) result[t[..eq]] = t[(eq + 1)..];
        }
        return result;
    }

    /// <summary>Returns a cryptographically random alphanumeric string of the given length.</summary>
    public static string Random(int length)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        return new string(Enumerable.Range(0, length).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
    }
}
