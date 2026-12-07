using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PhoneControl;

/// <summary>Kullanıcının konsol oturumundaki süreçler ve oturuma mesaj gösterme.</summary>
public static class SessionProcesses
{
    private const uint NoSession = 0xFFFFFFFF;
    private const uint PROCESS_SUSPEND_RESUME = 0x0800;
    private const uint MB_ICONINFORMATION = 0x40;
    private const uint MB_SETFOREGROUND = 0x10000;
    private const uint MB_TOPMOST = 0x40000;

    /// <summary>Kural konulamayacak / kapatılamayacak sistem süreçleri.</summary>
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "csrss.exe", "winlogon.exe", "dwm.exe", "lsass.exe", "services.exe",
        "smss.exe", "wininit.exe", "svchost.exe", "logonui.exe", "fontdrvhost.exe", "sihost.exe",
        "ctfmon.exe", "conhost.exe", "runtimebroker.exe", "taskhostw.exe", "startmenuexperiencehost.exe",
        "shellexperiencehost.exe", "searchhost.exe", "textinputhost.exe", "phonecontrolservice.exe", "pckontrol.exe", "pock.exe",
        "userinit.exe", "dllhost.exe", "applicationframehost.exe", "systemsettings.exe",
    };

    public static bool IsProtected(string exe) => Protected.Contains(exe);

    public static uint? ConsoleSessionId()
    {
        uint id = WTSGetActiveConsoleSessionId();
        return id == NoSession ? null : id;
    }

    /// <summary>Kilitlerken kapatılmayan / dondurulmayan altyapı uygulamaları (telefon bağlantısı için gerekli).</summary>
    private static readonly HashSet<string> KeepRunning = new(StringComparer.OrdinalIgnoreCase)
    {
        "tailscale-ipn.exe", "tailscaled.exe",
    };

    /// <summary>
    /// Kilitleme modları için: konsol oturumundaki kullanıcı uygulamaları (Windows klasörü dışı,
    /// korumalı ve altyapı süreçleri hariç).
    /// </summary>
    public static List<int> UserAppPids()
    {
        var pids = new List<int>();
        if (ConsoleSessionId() is not uint sid) return pids;
        string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        int self = Environment.ProcessId;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.SessionId != sid || p.Id == self) continue;
                    string? path = ProcInfoProvider.QueryPath(p.Id);
                    if (path is null || path.StartsWith(windir, StringComparison.OrdinalIgnoreCase)) continue;
                    string exe = System.IO.Path.GetFileName(path);
                    if (IsProtected(exe) || KeepRunning.Contains(exe)) continue;
                    pids.Add(p.Id);
                }
                catch (Exception) { }
            }
        }
        return pids;
    }

    public sealed record RunningApp(string Exe, string Name, string? Path, int Count, double MemoryMb);

    /// <summary>
    /// "Açık uygulamalar" sayfası: konsol oturumunda çalışan, Windows klasörü dışındaki ve korumalı
    /// olmayan süreçler, exe başına gruplanmış.
    /// </summary>
    public static List<RunningApp> ListRunning()
    {
        var byExe = new Dictionary<string, (string Name, string? Path, int Count, long Memory)>();
        if (ConsoleSessionId() is not uint sid) return new();
        string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.SessionId != sid) continue;
                    string? path = ProcInfoProvider.QueryPath(p.Id);
                    if (path is null || path.StartsWith(windir, StringComparison.OrdinalIgnoreCase)) continue;
                    string exe = System.IO.Path.GetFileName(path).ToLowerInvariant();
                    if (IsProtected(exe)) continue;

                    long mem = 0;
                    try { mem = p.WorkingSet64; } catch (Exception) { }
                    if (byExe.TryGetValue(exe, out var e))
                    {
                        byExe[exe] = (e.Name, e.Path, e.Count + 1, e.Memory + mem);
                    }
                    else
                    {
                        string name = ProcInfoProvider.Version(path).Description ?? exe;
                        byExe[exe] = (name, path, 1, mem);
                    }
                }
                catch (Exception) { /* erişim yok veya süreç kapandı */ }
            }
        }
        return byExe.Select(kv => new RunningApp(kv.Key, kv.Value.Name, kv.Value.Path, kv.Value.Count,
                                                 Math.Round(kv.Value.Memory / 1048576.0, 1)))
                    .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Konsol oturumundaki tüm <paramref name="exe"/> örneklerini kapatır. Kapatılan sayıyı döner.</summary>
    public static int Kill(string exe)
    {
        if (IsProtected(exe) || ConsoleSessionId() is not uint sid) return 0;
        string name = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
        var pids = new List<int>();
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                try { if (p.SessionId == sid) pids.Add(p.Id); }
                catch (Exception) { }
            }
        }
        return KillPids(pids);
    }

    public static int KillPids(IEnumerable<int> pids)
    {
        int killed = 0;
        foreach (int pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (IsProtected(p.ProcessName + ".exe")) continue;
                p.Kill();
                killed++;
            }
            catch (Exception) { /* zaten kapanmış veya erişim yok */ }
        }
        return killed;
    }

    /// <summary>Süreci dondurur (şifre beklerken). Süreç yoksa false.</summary>
    public static bool Suspend(int pid) => WithHandle(pid, h => NtSuspendProcess(h) == 0);

    public static bool Resume(int pid) => WithHandle(pid, h => NtResumeProcess(h) == 0);

    private static bool WithHandle(int pid, Func<IntPtr, bool> action)
    {
        IntPtr h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
        if (h == IntPtr.Zero) return false;
        try { return action(h); }
        finally { CloseHandle(h); }
    }

    /// <summary>Kullanıcı oturumunda (servisten bile) beklemeden bir bilgi kutusu gösterir.</summary>
    public static bool Notify(string title, string message, uint timeoutSec = 60)
    {
        if (ConsoleSessionId() is not uint sid) return false;
        return WTSSendMessageW(IntPtr.Zero, sid, title, title.Length * 2, message, message.Length * 2,
                               MB_ICONINFORMATION | MB_TOPMOST | MB_SETFOREGROUND, timeoutSec, out _, false);
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr process);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr process);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSSendMessageW(IntPtr server, uint sessionId, string title, int titleLength,
        string message, int messageLength, uint style, uint timeout, out uint response, bool wait);
}
