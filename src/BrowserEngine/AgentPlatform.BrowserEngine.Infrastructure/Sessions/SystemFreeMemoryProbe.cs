// File: SystemFreeMemoryProbe.cs
// The free-memory floor before a launch (build-browser-engine part 2; BE-C44): a Runner short of physical memory answers BROWSER_LOW_MEMORY (a platform fault: nothing launched, the agent step fails) instead of
// starting a browser that would push the machine into paging. The probe is a seam so tests can lower the floor or pretend memory is short; the real probe reads the operating
// system (Windows: GlobalMemoryStatusEx; Linux: MemAvailable in /proc/meminfo). When the amount cannot be read the probe says "plenty" (the per-renderer heap cap and the
// session limits still apply); it never throws.

using System.Runtime.InteropServices;

namespace AgentPlatform.BrowserEngine.Infrastructure.Sessions;

/// <summary>Reports the free physical memory.</summary>
public interface IFreeMemoryProbe
{
    /// <summary>Gets the free physical memory in megabytes.</summary>
    /// <returns>The amount, or <see cref="long.MaxValue"/> when it cannot be read.</returns>
    long FreeMegabytes();
}

/// <summary>The operating system's answer.</summary>
public sealed class SystemFreeMemoryProbe : IFreeMemoryProbe
{
    /// <inheritdoc/>
    public long FreeMegabytes()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                return GlobalMemoryStatusEx(ref status) ? (long)(status.AvailPhys / (1024 * 1024)) : long.MaxValue;
            }

            if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
            {
                var line = File.ReadLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemAvailable:", StringComparison.Ordinal));
                var digits = line is null ? null : new string(line.Where(char.IsDigit).ToArray());
                return long.TryParse(digits, out var kilobytes) ? kilobytes / 1024 : long.MaxValue;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            return long.MaxValue;
        }

        return long.MaxValue;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
