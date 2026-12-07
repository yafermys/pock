using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PhoneControl;

/// <summary>
/// Blocks websites through the hosts file. Pock owns one marked section of the file and never
/// touches anything outside it.
///
/// Browsers with "secure DNS" (DNS over HTTPS) skip the hosts file, so while at least one site is
/// blocked, the Chrome / Edge / Brave / Firefox policies that turn it off are set. They are removed
/// again when nothing is blocked. Only values Pock wrote are removed.
/// </summary>
public sealed partial class SiteBlocker : BackgroundService
{
    private const string Begin = "# >>> Pock blocked sites (managed by Pock, do not edit)";
    private const string End = "# <<< Pock blocked sites";
    private static readonly string HostsPath = Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");

    private static readonly (string Key, string Name, object Value, RegistryValueKind Kind)[] DohPolicies =
    [
        (@"SOFTWARE\Policies\Google\Chrome", "DnsOverHttpsMode", "off", RegistryValueKind.String),
        (@"SOFTWARE\Policies\Microsoft\Edge", "DnsOverHttpsMode", "off", RegistryValueKind.String),
        (@"SOFTWARE\Policies\BraveSoftware\Brave", "DnsOverHttpsMode", "off", RegistryValueKind.String),
        (@"SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS", "Enabled", 0, RegistryValueKind.DWord),
        (@"SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS", "Locked", 1, RegistryValueKind.DWord),
    ];

    private readonly RulesStore _store;
    private readonly ILogger<SiteBlocker> _log;
    private readonly string _statePath;
    private string _applied = "";

    public SiteBlocker(DeviceStore devices, RulesStore store, ILogger<SiteBlocker> log)
    {
        _store = store;
        _log = log;
        _statePath = Path.Combine(devices.DataDir, "sites-policies.json");
    }

    /// <summary>Lowercase host name; strips scheme, path, port and a leading "www.".</summary>
    public static string NormalizeDomain(string raw)
    {
        string s = raw.Trim().ToLowerInvariant();
        int scheme = s.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) s = s[(scheme + 3)..];
        int cut = s.IndexOfAny(['/', '?', '#', ':']);
        if (cut >= 0) s = s[..cut];
        s = s.TrimEnd('.');
        if (s.StartsWith("www.", StringComparison.Ordinal)) s = s[4..];
        if (!DomainPattern().IsMatch(s))
            throw new ArgumentException(L.T("Geçersiz alan adı. Örnek: youtube.com", "Invalid domain. Example: youtube.com"));
        return s;
    }

    [GeneratedRegex(@"^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$")]
    private static partial Regex DomainPattern();

    /// <summary>Host names written for one rule: the domain, www. and m.</summary>
    public static IEnumerable<string> HostsFor(string domain) => [domain, "www." + domain, "m." + domain];

    /// <summary>Domains to block right now.</summary>
    public List<string> BlockedNow()
    {
        var local = Clock.LocalNow;
        lock (_store.Sync)
        {
            if (_store.Rules.IsExempt(_store.ActiveUser)) return new();
            return _store.Rules.Sites.Where(s => s.IsBlocked(local)).Select(s => s.Domain).Distinct().Order().ToList();
        }
    }

    /// <summary>Re-apply soon (after a rule change).</summary>
    public void Poke() { try { _poke.Release(); } catch (SemaphoreFullException) { } }

    private readonly SemaphoreSlim _poke = new(0, 1);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { Apply(BlockedNow()); }
            catch (Exception ex) { _log.LogWarning(ex, "Could not update blocked sites"); }
            try { await _poke.WaitAsync(TimeSpan.FromSeconds(30), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void Apply(List<string> domains)
    {
        string signature = string.Join(",", domains);
        if (signature == _applied) return;

        string original = File.Exists(HostsPath) ? File.ReadAllText(HostsPath) : "";
        string without = RemoveSection(original);
        string updated = without;
        if (domains.Count > 0)
        {
            var sb = new StringBuilder(without.TrimEnd('\r', '\n'));
            sb.Append("\r\n\r\n").Append(Begin).Append("\r\n");
            foreach (string d in domains)
                foreach (string host in HostsFor(d))
                    sb.Append("0.0.0.0 ").Append(host).Append("\r\n");
            sb.Append(End).Append("\r\n");
            updated = sb.ToString();
        }
        if (updated != original)
        {
            // Keep the hosts file's attributes; write via temp + replace so it's never half-written.
            string tmp = HostsPath + ".pock.tmp";
            File.WriteAllText(tmp, updated, new UTF8Encoding(false));
            File.Copy(tmp, HostsPath, overwrite: true);
            File.Delete(tmp);
            DnsFlushResolverCache();
        }
        SetDohPolicies(domains.Count > 0);
        _applied = signature;
        _log.LogInformation("Blocked sites: {Count}", domains.Count);
    }

    internal static string RemoveSection(string text)
    {
        int b = text.IndexOf(Begin, StringComparison.Ordinal);
        if (b < 0) return text;
        int e = text.IndexOf(End, b, StringComparison.Ordinal);
        e = e < 0 ? text.Length : e + End.Length;
        while (e < text.Length && text[e] is '\r' or '\n') e++;
        string before = text[..b].TrimEnd('\r', '\n');
        string after = text[e..];
        return before.Length == 0 ? after : before + "\r\n" + (after.Length > 0 ? after : "");
    }

    /// <summary>Remove everything Pock changed (uninstall).</summary>
    public static void Cleanup()
    {
        try
        {
            if (File.Exists(HostsPath))
            {
                string original = File.ReadAllText(HostsPath);
                string without = RemoveSection(original);
                if (without != original) File.WriteAllText(HostsPath, without, new UTF8Encoding(false));
            }
        }
        catch (Exception) { }
        var state = RulesStore.Load<List<string>>(Path.Combine(DeviceStore.DefaultDataDir, "sites-policies.json")) ?? new();
        RemovePolicies(state);
    }

    private void SetDohPolicies(bool on)
    {
        var written = RulesStore.Load<List<string>>(_statePath) ?? new();
        if (on)
        {
            foreach (var (key, name, value, kind) in DohPolicies)
            {
                string id = $@"{key}\{name}";
                try
                {
                    using var k = Registry.LocalMachine.CreateSubKey(key);
                    if (k.GetValue(name) is not null && !written.Contains(id)) continue;  // set by someone else: leave it
                    k.SetValue(name, value, kind);
                    if (!written.Contains(id)) written.Add(id);
                }
                catch (Exception ex) { _log.LogDebug(ex, "Policy {Id}", id); }
            }
        }
        else
        {
            RemovePolicies(written);
            written.Clear();
        }
        try { RulesStore.Save(_statePath, written); }
        catch (IOException) { }
    }

    private static void RemovePolicies(List<string> written)
    {
        foreach (string id in written)
        {
            int slash = id.LastIndexOf('\\');
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(id[..slash], writable: true);
                k?.DeleteValue(id[(slash + 1)..], throwOnMissingValue: false);
            }
            catch (Exception) { }
        }
    }

    [DllImport("dnsapi.dll")]
    private static extern bool DnsFlushResolverCache();
}
