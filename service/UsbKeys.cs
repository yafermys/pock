using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace PhoneControl;

/// <summary>A USB flash drive registered as a key: plugging it in approves the gate screen.</summary>
public sealed class UsbKeyEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>SHA-256 of the 32-byte secret written to the drive (base64). The secret itself is never stored here.</summary>
    public string SecretHash { get; set; } = "";
    /// <summary>Volume serial of the drive, so a copy of the key file on another drive doesn't work.</summary>
    public uint VolumeSerial { get; set; }
    public DateTimeOffset Added { get; set; }
}

/// <summary>
/// USB key drives. Registering one (from the phone, which asks for the phone's own lock first)
/// writes a random secret to <c>.pock\pock-key.json</c> on the drive. Afterwards, when that drive is
/// plugged in while the gate screen is up, the gate is approved without the phone.
///
/// Only a new insertion counts: drives that were already in when Pock started, or that stay in when
/// the gate comes up later, do nothing. Otherwise a drive left in the PC would switch the gate off.
/// </summary>
public sealed class UsbKeyWatcher : BackgroundService
{
    public const string KeyDir = ".pock";
    public const string KeyFile = "pock-key.json";
    public const int MaxKeys = 10;

    private readonly RulesStore _store;
    private readonly GateManager _doors;
    private readonly ActivityLog _activity;
    private readonly ILogger<UsbKeyWatcher> _log;
    private HashSet<string>? _present;

    public UsbKeyWatcher(RulesStore store, GateManager doors, ActivityLog activity, ILogger<UsbKeyWatcher> log)
    {
        _store = store;
        _doors = doors;
        _activity = activity;
        _log = log;
    }

    public sealed record DriveView(string Root, string Label, bool IsKey);

    public sealed record KeyView(string Id, string Name, DateTimeOffset Added);

    // ---- Drives --------------------------------------------------------------------

    public static IReadOnlyList<DriveInfo> RemovableDrives()
    {
        try
        {
            return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady).ToList();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static string Label(DriveInfo d)
    {
        try
        {
            string label = d.VolumeLabel;
            return string.IsNullOrWhiteSpace(label) ? d.Name.TrimEnd('\\') : $"{label} ({d.Name.TrimEnd('\\')})";
        }
        catch (IOException) { return d.Name.TrimEnd('\\'); }
    }

    public IReadOnlyList<DriveView> Drives() =>
        RemovableDrives().Select(d => new DriveView(d.Name, Label(d), Match(d.Name) is not null)).ToList();

    public IReadOnlyList<KeyView> Keys()
    {
        lock (_store.Sync) return _store.Settings.UsbKeys.Select(k => new KeyView(k.Id, k.Name, k.Added)).ToList();
    }

    // ---- Register / remove --------------------------------------------------------------

    /// <summary>Writes a new key to the drive (the only removable drive when <paramref name="root"/> is null).</summary>
    public KeyView Add(string? root, string name)
    {
        var drives = RemovableDrives();
        var drive = root is null
            ? drives.Count switch
            {
                0 => throw new ArgumentException(L.T("Bilgisayara takılı USB bellek yok.", "No USB drive is plugged into the computer.")),
                1 => drives[0],
                _ => throw new ArgumentException(L.T("Birden fazla USB bellek takılı. Yalnızca anahtar yapılacak olanı bırakın.", "More than one USB drive is plugged in. Leave only the one to use as a key.")),
            }
            : drives.FirstOrDefault(d => string.Equals(d.Name, root, StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException(L.T("Bu USB bellek artık takılı değil.", "That USB drive isn't plugged in anymore."));

        uint serial = VolumeSerial(drive.Name) ?? throw new ArgumentException(L.T("USB bellek okunamadı.", "Couldn't read the USB drive."));
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        var entry = new UsbKeyEntry
        {
            Id = RuleIds.New(),
            Name = string.IsNullOrWhiteSpace(name) ? Label(drive) : name.Trim()[..Math.Min(name.Trim().Length, 40)],
            SecretHash = HashSecret(secret),
            VolumeSerial = serial,
            Added = DateTimeOffset.UtcNow,
        };

        lock (_store.Sync)
        {
            if (_store.Settings.UsbKeys.Count >= MaxKeys)
                throw new ArgumentException(L.T($"En fazla {MaxKeys} USB anahtar eklenebilir.", $"You can add up to {MaxKeys} USB keys."));
        }

        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(drive.Name, KeyDir));
            dir.Attributes |= FileAttributes.Hidden;
            File.WriteAllText(Path.Combine(dir.FullName, KeyFile), JsonSerializer.Serialize(new KeyFileData
            {
                V = 1,
                Id = entry.Id,
                Secret = Convert.ToBase64String(secret),
            }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException(L.T("USB belleğe yazılamadı (yazma korumalı olabilir).", "Couldn't write to the USB drive (it may be write-protected)."));
        }

        lock (_store.Sync)
        {
            _store.Settings.UsbKeys.Add(entry);
            _store.SaveSettings();
        }
        // It's in the PC right now; only the next insertion should count.
        _present?.Add(drive.Name.ToUpperInvariant());
        return new KeyView(entry.Id, entry.Name, entry.Added);
    }

    public bool Remove(string id)
    {
        lock (_store.Sync)
        {
            int n = _store.Settings.UsbKeys.RemoveAll(k => k.Id == id);
            if (n > 0) _store.SaveSettings();
            return n > 0;
        }
    }

    // ---- Matching -------------------------------------------------------------------

    public static string HashSecret(byte[] secret) => Convert.ToBase64String(SHA256.HashData(secret));

    /// <summary>Does the key file match one of the registered keys? Pure; used by the tests.</summary>
    public static UsbKeyEntry? Match(IEnumerable<UsbKeyEntry> keys, string keyFileJson, uint serial)
    {
        KeyFileData? data;
        try { data = JsonSerializer.Deserialize<KeyFileData>(keyFileJson); }
        catch (JsonException) { return null; }
        if (data is null || data.V != 1 || data.Secret is null) return null;
        byte[] secret;
        try { secret = Convert.FromBase64String(data.Secret); }
        catch (FormatException) { return null; }
        if (secret.Length != 32) return null;
        byte[] hash = SHA256.HashData(secret);
        foreach (var k in keys)
        {
            if (k.Id != data.Id || k.VolumeSerial != serial) continue;
            byte[] want;
            try { want = Convert.FromBase64String(k.SecretHash); }
            catch (FormatException) { continue; }
            if (CryptographicOperations.FixedTimeEquals(want, hash)) return k;
        }
        return null;
    }

    private UsbKeyEntry? Match(string root)
    {
        string path = Path.Combine(root, KeyDir, KeyFile);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 4096) return null;
            string json = File.ReadAllText(path);
            if (VolumeSerial(root) is not uint serial) return null;
            lock (_store.Sync) return Match(_store.Settings.UsbKeys.ToList(), json, serial);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { Scan(); }
            catch (Exception ex) { _log.LogWarning(ex, "USB key scan failed"); }
            try { await Task.Delay(TimeSpan.FromSeconds(2), stop); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void Scan()
    {
        var now = RemovableDrives().Select(d => d.Name.ToUpperInvariant()).ToHashSet();
        var before = _present;
        _present = now;
        if (before is null) return; // drives that were in at start-up don't count

        bool anyKeys;
        lock (_store.Sync) anyKeys = _store.Settings.UsbKeys.Count > 0;
        if (!anyKeys) return;

        foreach (string root in now.Where(r => !before.Contains(r)))
        {
            if (Match(root) is not { } key) continue;
            if (!_doors.Active)
            {
                _log.LogInformation("USB key {Name} plugged in; the gate isn't up.", key.Name);
                continue;
            }
            _log.LogInformation("USB key {Name} approved the gate.", key.Name);
            _doors.Approve(null, null, L.T($"USB anahtar ({key.Name})", $"USB key ({key.Name})"));
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string root, IntPtr name, int nameSize, out uint serial,
        out uint maxComponent, out uint flags, IntPtr fsName, int fsNameSize);

    private static uint? VolumeSerial(string root) =>
        GetVolumeInformationW(root, IntPtr.Zero, 0, out uint serial, out _, out _, IntPtr.Zero, 0) ? serial : null;

    private sealed class KeyFileData
    {
        [System.Text.Json.Serialization.JsonPropertyName("v")] public int V { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("id")] public string? Id { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("secret")] public string? Secret { get; set; }
    }
}
