using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace PhoneControl;

public sealed record InstalledApp(string Exe, string Name, string Path, string Source, string? Icon);

/// <summary>
/// Yüklü uygulamalar: Başlat menüsü kısayolları, kayıt defterindeki kaldırma bilgileri ve
/// Microsoft Store uygulamaları. Uygulama o an çalışmıyor olsa bile kural eklemek için kullanılır.
/// </summary>
public sealed partial class AppCatalog
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    private readonly ILogger<AppCatalog> _log;
    private readonly object _sync = new();
    private List<InstalledApp>? _cache;
    private DateTimeOffset _cachedAt;

    public AppCatalog(ILogger<AppCatalog> log) => _log = log;

    public List<InstalledApp> Get(bool refresh)
    {
        lock (_sync)
        {
            if (!refresh && _cache is not null && DateTimeOffset.UtcNow - _cachedAt < CacheFor) return _cache;
            _cache = Build();
            _cachedAt = DateTimeOffset.UtcNow;
            return _cache;
        }
    }

    private List<InstalledApp> Build()
    {
        var byPath = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        void Add(string path, string name, string source, bool icon)
        {
            if (byPath.ContainsKey(path) || !File.Exists(path)) return;
            if (path.StartsWith(windir, StringComparison.OrdinalIgnoreCase)) return;
            string exe = System.IO.Path.GetFileName(path).ToLowerInvariant();
            if (!exe.EndsWith(".exe") || SessionProcesses.IsProtected(exe) || LooksLikeUninstaller(exe, name)) return;
            byPath[path] = new InstalledApp(exe, name.Trim(), path, source, icon ? IconPng(path) : null);
        }

        try { foreach (var (path, name) in StartMenuShortcuts()) Add(path, name, "start-menu", true); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not read the Start menu"); }

        try { foreach (var (path, name) in UninstallEntries()) Add(path, name, "registry", true); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not read the registry"); }

        try { foreach (var (path, name) in StoreApps()) Add(path, name, "store", false); }
        catch (Exception ex) { _log.LogDebug(ex, "Could not read Store apps"); }

        // Aynı exe adı birden fazla yoldan gelirse ilkini tut.
        return byPath.Values.GroupBy(a => a.Exe).Select(g => g.First())
                     .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static bool LooksLikeUninstaller(string exe, string name) =>
        exe.StartsWith("unins") || exe.StartsWith("remove") || exe.Contains("uninstall") || exe.Contains("setup") ||
        name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("kaldır", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(string Path, string Name)> StartMenuShortcuts()
    {
        var dirs = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms) };
        if (Session.ConsoleUserProfile() is string profile)
            dirs.Add(System.IO.Path.Combine(profile, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs"));

        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) yield break;
        dynamic shell = Activator.CreateInstance(shellType)!;

        foreach (string dir in dirs.Where(Directory.Exists))
        {
            foreach (string lnk in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
            {
                string? target = null;
                try { target = (string)shell.CreateShortcut(lnk).TargetPath; }
                catch (Exception) { }
                if (!string.IsNullOrEmpty(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    yield return (target, System.IO.Path.GetFileNameWithoutExtension(lnk));
            }
        }
    }

    private static IEnumerable<(string Path, string Name)> UninstallEntries()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var root = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (root is null) continue;
            foreach (string sub in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(sub);
                if (k?.GetValue("DisplayName") is not string name || (k.GetValue("SystemComponent") as int?) == 1) continue;
                if (k.GetValue("DisplayIcon") is not string icon) continue;
                string path = icon.Split(',')[0].Trim().Trim('"');
                if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) yield return (path, name);
            }
        }
    }

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex CamelSplit();

    private static IEnumerable<(string Path, string Name)> StoreApps()
    {
        string root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
        if (!Directory.Exists(root)) yield break;

        var latest = new Dictionary<string, string>();  // paket adı -> en son sürüm klasörü
        foreach (string dir in Directory.EnumerateDirectories(root))
        {
            string identity = System.IO.Path.GetFileName(dir).Split('_')[0];
            if (!latest.TryGetValue(identity, out var cur) || string.CompareOrdinal(dir, cur) > 0) latest[identity] = dir;
        }

        foreach (var (identity, dir) in latest)
        {
            if (identity.StartsWith("Microsoft.Windows.") || identity.StartsWith("MicrosoftWindows.") ||
                identity.StartsWith("Microsoft.UI.") || identity.StartsWith("Microsoft.VCLibs") ||
                identity.StartsWith("Microsoft.NET.")) continue;
            string manifest = System.IO.Path.Combine(dir, "AppxManifest.xml");
            if (!File.Exists(manifest)) continue;

            XDocument doc;
            try { doc = XDocument.Load(manifest); }
            catch (Exception) { continue; }

            var props = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
            if (props?.Elements().Any(e => e.Name.LocalName is "Framework" or "ResourcePackage" && e.Value == "true") == true) continue;
            string? displayName = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;
            if (displayName is null || displayName.StartsWith("ms-resource:"))
                displayName = CamelSplit().Replace(identity.Split('.').Last(), " ");

            foreach (var app in doc.Descendants().Where(e => e.Name.LocalName == "Application"))
            {
                string? exe = app.Attribute("Executable")?.Value;
                if (exe is null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                yield return (System.IO.Path.Combine(dir, exe), displayName);
            }
        }
    }

    private static string? IconPng(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            using var bmp = new System.Drawing.Bitmap(icon.ToBitmap(), new System.Drawing.Size(32, 32));
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return Convert.ToBase64String(ms.ToArray());
        }
        catch (Exception)
        {
            return null;
        }
    }
}
