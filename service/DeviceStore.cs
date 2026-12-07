using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace PhoneControl;

public sealed class Device
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>DPAPI (LocalMachine) ile korunmus 32 baytlik HMAC anahtari, base64.</summary>
    public string KeyProtected { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    public bool AllowUnlock { get; set; } = true;
    public bool AllowPower { get; set; } = true;
    /// <summary>Süre sınırı, engel ve zamanlayıcı kurallarını değiştirebilir mi?</summary>
    public bool AllowManage { get; set; } = true;
}

public sealed class ServiceConfig
{
    public int Port { get; set; } = 47800;
    /// <summary>Dinlenecek adres. "0.0.0.0" = tum arayuzler; "127.0.0.1" = yalnizca bu bilgisayar (test).</summary>
    public string Bind { get; set; } = "0.0.0.0";
    /// <summary>Kullanıcı oturumu ajanını otomatik başlat (geliştirme testlerinde kapatılabilir).</summary>
    public bool AgentAutoStart { get; set; } = true;
}

/// <summary>
/// Eslesmis cihazlar ve ayarlar. Varsayilan konum %ProgramData%\PhoneControl;
/// klasor yalnizca SYSTEM ve Administrators erisimine aciktir.
/// Gelistirme icin PHONECONTROL_DATA ortam degiskeniyle baska klasor verilebilir (ACL uygulanmaz).
/// </summary>
public sealed class DeviceStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PhoneControl.v1");
    private readonly object _lock = new();
    private List<Device> _devices = new();
    private DateTime _loadedWriteTime = DateTime.MinValue;

    public string DataDir { get; }

    /// <summary>%ProgramData%\PhoneControl (or PHONECONTROL_DATA in development).</summary>
    public static string DefaultDataDir =>
        Environment.GetEnvironmentVariable("PHONECONTROL_DATA") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PhoneControl");
    public bool IsDevOverride { get; }
    private string DevicesPath => Path.Combine(DataDir, "devices.json");
    private string ConfigPath => Path.Combine(DataDir, "config.json");

    public DeviceStore()
    {
        string? overrideDir = Environment.GetEnvironmentVariable("PHONECONTROL_DATA");
        IsDevOverride = !string.IsNullOrWhiteSpace(overrideDir);
        DataDir = IsDevOverride
            ? overrideDir!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PhoneControl");
    }

    public void EnsureDir()
    {
        bool created = !Directory.Exists(DataDir);
        Directory.CreateDirectory(DataDir);
        if (IsDevOverride || !created && HasRestrictedAcl()) return;

        var ds = new DirectorySecurity();
        ds.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sidType in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            ds.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(sidType, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }
        new DirectoryInfo(DataDir).SetAccessControl(ds);
    }

    private bool HasRestrictedAcl()
    {
        var ds = new DirectoryInfo(DataDir).GetAccessControl();
        return ds.AreAccessRulesProtected;
    }

    public ServiceConfig LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<ServiceConfig>(File.ReadAllText(ConfigPath), Protocol.Json) ?? new();
        }
        catch (Exception) { /* bozuk dosya: varsayilan */ }
        return new ServiceConfig();
    }

    public IReadOnlyList<Device> List()
    {
        lock (_lock)
        {
            Reload();
            return _devices.ToList();
        }
    }

    public Device? Find(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (_lock)
        {
            Reload();
            return _devices.FirstOrDefault(d => d.Id == id);
        }
    }

    public (Device device, byte[] key) Add(string name, bool allowUnlock, bool allowPower, bool allowManage = true)
    {
        EnsureDir();
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var device = new Device
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(),
            Name = name,
            KeyProtected = Convert.ToBase64String(
                ProtectedData.Protect(key, Entropy, DataProtectionScope.LocalMachine)),
            Created = DateTimeOffset.Now,
            AllowUnlock = allowUnlock,
            AllowPower = allowPower,
            AllowManage = allowManage,
        };
        lock (_lock)
        {
            Reload();
            _devices.Add(device);
            Save();
        }
        return (device, key);
    }

    public bool Remove(string id)
    {
        lock (_lock)
        {
            Reload();
            int n = _devices.RemoveAll(d => d.Id == id);
            if (n > 0) Save();
            return n > 0;
        }
    }

    public byte[] GetKey(Device device) =>
        ProtectedData.Unprotect(Convert.FromBase64String(device.KeyProtected), Entropy, DataProtectionScope.LocalMachine);

    private void Reload()
    {
        if (!File.Exists(DevicesPath))
        {
            _devices = new();
            _loadedWriteTime = DateTime.MinValue;
            return;
        }
        DateTime wt = File.GetLastWriteTimeUtc(DevicesPath);
        if (wt == _loadedWriteTime) return;
        _devices = JsonSerializer.Deserialize<List<Device>>(File.ReadAllText(DevicesPath), Protocol.Json) ?? new();
        _loadedWriteTime = wt;
    }

    private void Save()
    {
        string tmp = DevicesPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_devices, new JsonSerializerOptions(Protocol.Json) { WriteIndented = true }));
        File.Move(tmp, DevicesPath, overwrite: true);
        _loadedWriteTime = File.GetLastWriteTimeUtc(DevicesPath);
    }
}
