using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CodexAccountSwitcher.Core;

/// Read Windows' file-owner inventory. A leftover .lock file alone is not evidence of a live chat.
internal static class DesktopSessionActivity
{
    internal static IReadOnlySet<Guid> LoadedThreads(string codexHome, DesktopInstallation installation, CancellationToken ct)
    {
        var directory = Path.Combine(codexHome, "thread-writer-locks");
        if (!Directory.Exists(directory)) throw new NotSupportedException();
        var parents = DesktopProcessTree.ReadParentProcessIds().ToDictionary(pair => pair.Id, pair => pair.Parent);
        var desktopOwners = new Dictionary<int, bool>();
        var result = new HashSet<Guid>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.lock"))
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(path), out var id)) continue;
            foreach (var pid in FileOwners(path))
            {
                if (!desktopOwners.TryGetValue(pid, out var owned))
                {
                    owned = BelongsToDesktop(pid, parents, installation);
                    desktopOwners[pid] = owned;
                }
                if (owned) { result.Add(id); break; }
            }
        }
        return result;
    }

    private static bool BelongsToDesktop(int pid, Dictionary<int, int> parents, DesktopInstallation installation)
    {
        // The desktop's writer is its native app-server (direct child of Electron's
        // host utility). A CLI launched by an agent shell can also have a desktop
        // ancestor, so arbitrary ancestry would accidentally include CLI sessions.
        for (var depth = 0; pid > 0 && depth < 2; depth++)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (string.Equals(process.ProcessName, Path.GetFileNameWithoutExtension(installation.Executable), StringComparison.OrdinalIgnoreCase)
                    && DesktopController.MatchesInstallation(process, installation)) return true;
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            if (!parents.TryGetValue(pid, out pid)) break;
        }
        return false;
    }

    private static IEnumerable<int> FileOwners(string path)
    {
        var key = new StringBuilder(33);
        var error = RmStartSession(out var session, 0, key);
        if (error != 0) throw new IOException("无法检查客户端会话的运行状态。");
        try
        {
            error = RmRegisterResources(session, 1, [path], 0, IntPtr.Zero, 0, IntPtr.Zero);
            if (error != 0) throw new IOException("无法检查客户端会话的运行状态。");
            uint count = 0, reason = 0;
            error = RmGetList(session, out var needed, ref count, null, ref reason);
            for (var attempt = 0; error == 234 && attempt < 3; attempt++)
            {
                var processes = new ProcessInfo[needed];
                count = needed;
                error = RmGetList(session, out needed, ref count, processes, ref reason);
                if (error == 0) return processes.Take((int)count).Select(info => info.Process.Pid).ToArray();
            }
            if (error != 0) throw new IOException("无法检查客户端会话的运行状态。");
            return [];
        }
        finally { RmEndSession(session); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess { internal int Pid; internal System.Runtime.InteropServices.ComTypes.FILETIME Started; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        internal UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string ApplicationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string ServiceName;
        internal uint ApplicationType, AppStatus, SessionId;
        [MarshalAs(UnmanagedType.Bool)] internal bool Restartable;
    }
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, uint flags, StringBuilder key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint count, string[] files, uint appCount, IntPtr apps, uint serviceCount, IntPtr services);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[]? processes, ref uint reason);
    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);
}
