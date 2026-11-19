// File: DownloadSizeTracker.cs
// Per-file size tracking of a session's downloads (build-browser-engine, BE-C36, review N4). Chromium writes every download to its own file in the session's downloads folder, but Playwright does not say
// which file belongs to which download until the download has finished. This tracker attributes files to downloads by ORDER (the downloads, in the order their events arrived, take the new files in the
// order those were created) and then answers, per download, whether ITS file is over the cap, so only the download that exceeded the cap is cancelled (a small download that runs next to a big one is
// never cancelled because of the big one's file). Pure state and decisions: no browser, no file system access (the caller passes the files it saw), so it is unit-tested directly.

namespace AgentPlatform.BrowserEngine.Playwright;

/// <summary>One download known to the tracker.</summary>
internal sealed class DownloadTicket
{
    /// <summary>The file this download writes to, once attributed (null until then). Guarded by the tracker's lock.</summary>
    internal string? File;

    private volatile bool _oversize;

    /// <summary>Gets a value indicating whether this download was found over the cap. Written by whichever watcher scans first, read by the download's own handler.</summary>
    public bool Oversize => _oversize;

    /// <summary>Marks this download as over the cap.</summary>
    internal void MarkOversize() => _oversize = true;
}

/// <summary>Attributes download files to downloads and finds the downloads whose file is over the cap.</summary>
internal sealed class DownloadSizeTracker
{
    private readonly object _lock = new();
    private readonly List<DownloadTicket> _tickets = new();
    private readonly HashSet<string> _attributed = new(StringComparer.Ordinal);

    /// <summary>Registers a download, in the order its event arrived.</summary>
    /// <returns>The download's ticket.</returns>
    public DownloadTicket Register()
    {
        var ticket = new DownloadTicket();
        lock (_lock)
        {
            _tickets.Add(ticket);
        }

        return ticket;
    }

    /// <summary>Forgets a finished download (its file stays attributed so it is never given to another download).</summary>
    /// <param name="ticket">The ticket.</param>
    public void Complete(DownloadTicket ticket)
    {
        lock (_lock)
        {
            _tickets.Remove(ticket);
        }
    }

    /// <summary>Looks at the files the caller saw and marks the downloads whose file is over the cap.</summary>
    /// <param name="files">The files of the downloads folder with their length and creation time (UTC ticks).</param>
    /// <param name="capBytes">The cap: a file longer than this is over.</param>
    /// <returns>The tickets newly marked over the cap by this call.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the lock (several download handlers scan the same folder).
    /// 2. Each file not yet attributed, oldest first, goes to the oldest registered download that has no file yet; with no such download the file waits for the next scan.
    /// 3. A registered download whose attributed file is longer than the cap and that is not yet marked is marked over the cap (volatile flag) and returned; no other download is touched.
    /// </remarks>
    public IReadOnlyList<DownloadTicket> Scan(IReadOnlyList<(string Path, long Length, long CreatedTicks)> files, long capBytes)
    {
        var marked = new List<DownloadTicket>();
        lock (_lock)
        {
            foreach (var file in files.OrderBy(f => f.CreatedTicks).ThenBy(f => f.Path, StringComparer.Ordinal))
            {
                if (_attributed.Contains(file.Path))
                {
                    continue;
                }

                var owner = _tickets.FirstOrDefault(t => t.File is null);
                if (owner is null)
                {
                    break;
                }

                owner.File = file.Path;
                _attributed.Add(file.Path);
            }

            foreach (var ticket in _tickets)
            {
                if (ticket.File is { } path && !ticket.Oversize && files.Any(f => f.Path == path && f.Length > capBytes))
                {
                    ticket.MarkOversize();
                    marked.Add(ticket);
                }
            }
        }

        return marked;
    }
}
