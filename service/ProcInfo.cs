using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PhoneControl;

/// <param name="Exe">Küçük harfli exe adı.</param>
/// <param name="Path">Tam yol (okunabildiyse).</param>
/// <param name="OriginalName">Exe sürüm bilgisindeki özgün dosya adı (küçük harf), yeniden adlandırmaya dayanıklı.</param>
public sealed record ProcInfo(int Pid, string Exe, string? Path, string? OriginalName);

/// <summary>Süreç yolu ve sürüm bilgisini okur; sürüm bilgisi yol başına önbelleğe alınır.</summary>
public static class ProcInfoProvider
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private static readonly ConcurrentDictionary<string, (string? Original, string? Description)> VersionCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static List<ProcInfo> ConsoleSession()
    {
        var list = new List<ProcInfo>();
        if (SessionProcesses.ConsoleSessionId() is not uint sid) return list;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.SessionId != sid || p.Id <= 4) continue;
                    list.Add(Describe(p.Id, p.ProcessName + ".exe"));
                }
                catch (InvalidOperationException) { /* süreç kapandı */ }
            }
        }
        return list;
    }

    public static ProcInfo Describe(int pid, string fallbackExe)
    {
        string? path = QueryPath(pid);
        string exe = (path is not null ? System.IO.Path.GetFileName(path) : fallbackExe).ToLowerInvariant();
        string? original = path is null ? null : Version(path).Original;
        return new ProcInfo(pid, exe, path, original);
    }

    public static (string? Original, string? Description) Version(string path) =>
        VersionCache.GetOrAdd(path, p =>
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(p);
                string? orig = vi.OriginalFilename?.Trim().ToLowerInvariant();
                if (orig is not null && orig.EndsWith(".mui")) orig = orig[..^4];
                if (string.IsNullOrEmpty(orig)) orig = null;
                string? desc = string.IsNullOrWhiteSpace(vi.FileDescription) ? null : vi.FileDescription.Trim();
                return (orig, desc);
            }
            catch (Exception)
            {
                return (null, null);
            }
        });

    /// <summary>
    /// Bir uygulamayı kural için tanımlar. Özgün ad yalnızca exe adıyla aynıysa saklanır: böylece
    /// "UnityPlayer.exe" gibi birçok uygulamanın paylaştığı genel adlar başka uygulamaları yakalamaz,
    /// ama uygulamanın kendi exe'si yeniden adlandırılırsa yine tanınır.
    /// </summary>
    public static AppRef MakeRef(string exe, string? path, string? name)
    {
        exe = exe.ToLowerInvariant();
        string? original = path is null ? null : Version(path).Original;
        string? description = path is null ? null : Version(path).Description;
        return new AppRef
        {
            Exe = exe,
            Path = path,
            OriginalName = original == exe ? original : null,
            Name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : description ?? exe,
        };
    }

    public static string? QueryPath(int pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);
}
