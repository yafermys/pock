using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace PhoneControl;

/// <summary>Konsol oturumu ile ilgili Win32 işlemleri.</summary>
public static class Session
{
    private const uint NoSession = 0xFFFFFFFF;
    private const int WTSSessionInfoEx = 25;
    private const int WTS_SESSIONSTATE_LOCK = 0;
    private const int WTS_SESSIONSTATE_UNLOCK = 1;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    /// <summary>true = kilitli, false = açık, null = bilinmiyor (oturum yok vb.).</summary>
    public static bool? IsConsoleLocked()
    {
        uint sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == NoSession) return null;

        if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, WTSSessionInfoEx, out IntPtr buffer, out uint bytes))
            return null;
        try
        {
            // WTSINFOEXW: DWORD Level; (8 bayt hizalı union) { ULONG SessionId; INT SessionState; LONG SessionFlags; ... }
            if (bytes < 20 || Marshal.ReadInt32(buffer, 0) != 1) return null;
            int flags = Marshal.ReadInt32(buffer, 16);
            return flags switch
            {
                WTS_SESSIONSTATE_LOCK => true,
                WTS_SESSIONSTATE_UNLOCK => false,
                _ => null,
            };
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    /// <summary>
    /// Konsol oturumunun açılış zamanı (FILETIME). Oturum açılmamışsa null.
    /// Yeni oturumu (yeniden başlatma / çıkış-giriş) servis yeniden başlamasından ayırt etmek için.
    /// </summary>
    public static long? ConsoleLogonTime()
    {
        uint sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == NoSession) return null;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, WTSSessionInfoEx, out IntPtr buffer, out uint bytes))
            return null;
        try
        {
            // WTSINFOEX_LEVEL1_W içinde LogonTime ofseti 160; birlik 8. bayttan başlar.
            if (bytes < 176 || Marshal.ReadInt32(buffer, 0) != 1) return null;
            long t = Marshal.ReadInt64(buffer, 168);
            return t == 0 ? null : t;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    /// <summary>Konsol oturumundaki kullanıcının SID'i (yalnızca SYSTEM olarak).</summary>
    public static string? ConsoleUserSid()
    {
        if (!IsSystem())
        {
            using var me = WindowsIdentity.GetCurrent();
            return me.User?.Value;
        }
        uint sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == NoSession || !WTSQueryUserToken(sessionId, out IntPtr token)) return null;
        try
        {
            using var id = new WindowsIdentity(token);
            return id.User?.Value;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    /// <summary>
    /// Aktif konsol oturumunu kilitler. Servis (SYSTEM) Session 0'da çalıştığı için
    /// LockWorkStation doğrudan işe yaramaz; kullanıcı oturumunda "lock-now" yardımcısı başlatılır.
    /// </summary>
    public static void LockConsole()
    {
        if (!IsSystem())
        {
            if (!LockWorkStation()) throw new Win32Exception();
            return;
        }
        if (!LaunchInConsoleSession("lock-now")) throw new InvalidOperationException("No active console session.");
    }

    public static bool LockWorkStationDirect() => LockWorkStation();

    public sealed record Account(string Sid, string Name);

    /// <summary>Windows accounts that have signed in on this computer at least once (profiles).</summary>
    public static List<Account> LocalAccounts()
    {
        var list = new List<Account>();
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (key is null) return list;
        foreach (string sid in key.GetSubKeyNames())
        {
            if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !sid.StartsWith("S-1-12-1-", StringComparison.Ordinal)) continue;
            list.Add(new Account(sid, AccountName(sid)));
        }
        return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static string AccountName(string sid)
    {
        try
        {
            string full = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
            int slash = full.IndexOf('\\');
            return slash >= 0 ? full[(slash + 1)..] : full;
        }
        catch (Exception)
        {
            // Microsoft / Azure AD accounts may not translate; fall back to the profile folder name.
            try
            {
                using var p = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
                if (p?.GetValue("ProfileImagePath") is string path) return Path.GetFileName(path);
            }
            catch (Exception) { }
            return sid;
        }
    }

    public static bool IsSystem()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.IsSystem;
    }

    /// <summary>
    /// Bu exe'yi verilen argümanlarla konsol oturumundaki kullanıcı olarak başlatır.
    /// SYSTEM değilsek (geliştirme) doğrudan başlatır.
    /// </summary>
    public static bool LaunchInConsoleSession(string arguments)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path not found.");
        if (!IsSystem())
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })?.Dispose();
            return true;
        }

        uint sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == NoSession) return false;
        if (!WTSQueryUserToken(sessionId, out IntPtr token)) return false;  // oturum açılmamış

        IntPtr env = IntPtr.Zero;
        try
        {
            CreateEnvironmentBlock(out env, token, false);
            var cmdLine = new StringBuilder($"\"{exe}\" {arguments}");
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            if (!CreateProcessAsUserW(token, exe, cmdLine, IntPtr.Zero, IntPtr.Zero, false,
                                      CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT, env,
                                      Path.GetDirectoryName(exe), ref si, out PROCESS_INFORMATION pi))
                throw new Win32Exception();
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return true;
        }
        finally
        {
            if (env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            CloseHandle(token);
        }
    }

    /// <summary>Konsol oturumundaki kullanıcının profil klasörü (Başlat menüsünü okumak için).</summary>
    public static string? ConsoleUserProfile()
    {
        if (!IsSystem()) return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        uint sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == NoSession || !WTSQueryUserToken(sessionId, out IntPtr token)) return null;
        try
        {
            using var id = new WindowsIdentity(token);
            string? sid = id.User?.Value;
            if (sid is null) return null;
            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
            return key?.GetValue("ProfileImagePath") as string;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    // ---- P/Invoke ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, uint sessionId, int infoClass,
                                                           out IntPtr buffer, out uint bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUserW(IntPtr token, string? applicationName, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags,
        IntPtr environment, string? currentDirectory, ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();
}
