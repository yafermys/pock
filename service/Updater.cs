using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace PhoneControl;

/// <summary>
/// Güncelleme manifesti (manifest.json). İmzası manifest.json.sig dosyasındadır: dosyanın ham baytları
/// üzerinde Ed25519 imzası (base64). Adresler manifest adresine göre göreli olabilir.
/// </summary>
public sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string? Date { get; set; }
    public string? Notes { get; set; }
    public UpdateFile? Pc { get; set; }
    public UpdateFile? Android { get; set; }
}

public sealed class UpdateFile
{
    public string Version { get; set; } = "";
    public int? VersionCode { get; set; }
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long? Size { get; set; }
}

public sealed record UpdateStatus(string CurrentVersion, string? FeedUrl, DateTimeOffset? LastCheck, string? LatestVersion,
    bool Available, string? Notes, string? Error, string State);

/// <summary>
/// Kendi kendini güncelleme. Her 12 saatte (veya telefondan istendiğinde) manifesti indirir, gömülü açık
/// anahtarla imzayı doğrular; yeni sürüm varsa exe'yi indirir, SHA-256'yı doğrular ve ayrı bir süreçte
/// servisi durdurup dosyayı değiştirir. Yeni sürüm başlamazsa eskisine döner.
/// </summary>
public sealed class Updater : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private readonly RulesStore _store;
    private readonly ActivityLog _activity;
    private readonly ILogger<Updater> _log;
    private readonly string _dir;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private UpdateManifest? _latest;
    private Uri? _manifestUri;
    private DateTimeOffset? _lastCheck;
    private string? _error;
    private string _state = "idle";

    public Updater(DeviceStore devices, RulesStore store, ActivityLog activity, ILogger<Updater> log)
    {
        _store = store;
        _activity = activity;
        _log = log;
        _dir = Path.Combine(devices.DataDir, "updates");
    }

    /// <summary>Default update feed: the latest GitHub release of the project.</summary>
    public const string DefaultFeed = "https://github.com/yafermys/pock/releases/latest/download/manifest.json";

    public static string CurrentVersion =>
        (Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
        .Split('+')[0];

    public UpdateStatus Status()
    {
        string? feed;
        lock (_store.Sync) feed = _store.Settings.UpdateFeedUrl ?? DefaultFeed;
        bool available = _latest?.Pc is not null && IsNewer(_latest.Pc.Version, CurrentVersion);
        return new UpdateStatus(CurrentVersion, feed, _lastCheck, _latest?.Pc?.Version, available, _latest?.Notes, _error, _state);
    }

    public static bool IsNewer(string candidate, string current) =>
        System.Version.TryParse(candidate, out var a) && System.Version.TryParse(current, out var b) && a > b;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), ct);
            while (!ct.IsCancellationRequested)
            {
                string? feed;
                bool auto;
                lock (_store.Sync)
                {
                    feed = _store.Settings.UpdateFeedUrl ?? DefaultFeed;
                    auto = _store.Settings.AutoInstallUpdates;
                }
                if (feed is not null)
                {
                    await CheckAsync(ct);
                    if (auto && Status().Available) await InstallAsync(ct);
                }
                await Task.Delay(CheckInterval, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task<UpdateStatus> CheckAsync(CancellationToken ct = default)
    {
        string? feed;
        lock (_store.Sync) feed = _store.Settings.UpdateFeedUrl ?? DefaultFeed;
        if (feed is null) return Status() with { Error = L.T("Güncelleme kaynağı ayarlanmadı.", "No update source is set.") };

        await _busy.WaitAsync(ct);
        try
        {
            _state = "checking";
            _manifestUri = new Uri(feed);
            byte[] manifest = await Http.GetByteArrayAsync(_manifestUri, ct);
            string sig = (await Http.GetStringAsync(new Uri(_manifestUri + ".sig"), ct)).Trim();
            if (!UpdateSignature.Verify(manifest, Convert.FromBase64String(sig)))
                throw new InvalidOperationException(L.T("Manifest imzası geçersiz. Güncelleme reddedildi.", "The manifest signature is invalid. Update rejected."));
            _latest = JsonSerializer.Deserialize<UpdateManifest>(manifest, Protocol.Json)
                      ?? throw new InvalidOperationException(L.T("Manifest okunamadı.", "Couldn't read the manifest."));
            _error = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _error = ex.Message;
            _log.LogWarning("Update check failed: {Message}", ex.Message);
        }
        finally
        {
            _lastCheck = DateTimeOffset.UtcNow;
            _state = "idle";
            _busy.Release();
        }
        return Status();
    }

    /// <summary>İndirir, doğrular ve uygulama sürecini başlatır. Servis birkaç saniye içinde yeniden başlar.</summary>
    public async Task<(bool Ok, string Message)> InstallAsync(CancellationToken ct = default)
    {
        var file = _latest?.Pc;
        if (file is null || _manifestUri is null || !IsNewer(file.Version, CurrentVersion))
            return (false, L.T("Kurulacak yeni sürüm yok. Önce güncellemeleri denetleyin.", "There's no new version to install. Check for updates first."));
        if (!await _busy.WaitAsync(0, ct)) return (false, L.T("Başka bir güncelleme işlemi sürüyor.", "Another update is already running."));
        try
        {
            _state = "downloading";
            Directory.CreateDirectory(_dir);
            var url = new Uri(_manifestUri, file.Url);
            if (url.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException(L.T("Güncelleme dosyası https olmalı.", "The update file has to be served over https."));
            string target = Path.Combine(_dir, $"Pock-{file.Version}.exe");
            await using (var src = await Http.GetStreamAsync(url, ct))
            await using (var dst = File.Create(target))
                await src.CopyToAsync(dst, ct);

            _state = "verifying";
            string hash;
            await using (var fs = File.OpenRead(target)) hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(target);
                throw new InvalidOperationException(L.T("İndirilen dosyanın özeti manifestle eşleşmiyor. Güncelleme reddedildi.", "The downloaded file doesn't match the manifest. Update rejected."));
            }

            // Uygulayıcı, indirilen yeni exe'nin kendisidir: servisi durdurur, dosyayı değiştirir, başlatır.
            _state = "installing";
            _activity.Add("update", L.T($"Güncelleme kuruluyor: {CurrentVersion} → {file.Version}", $"Installing update: {CurrentVersion} → {file.Version}"));
            Process.Start(new ProcessStartInfo(target, $"apply-update \"{target}\" \"{Environment.ProcessPath}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = _dir,
            })?.Dispose();
            return (true, L.T($"Sürüm {file.Version} kuruluyor. Bilgisayar servisi birkaç saniye içinde yeniden başlayacak.", $"Installing version {file.Version}. The service restarts in a few seconds."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _error = ex.Message;
            _state = "idle";
            _log.LogWarning("Update install failed: {Message}", ex.Message);
            return (false, ex.Message);
        }
        finally
        {
            _busy.Release();
        }
    }

    /// <summary>
    /// "apply-update" komutu (SYSTEM, ayrı süreç): servisi durdurur, Program Files'taki exe'yi yedekleyip
    /// yenisiyle değiştirir, servisi başlatır. Başlamazsa yedeği geri yükler. updates\update.log'a yazar.
    /// </summary>
    /// <param name="target">Kurulu exe (servisin kendi yolu). Program Files dışındaysa reddedilir.</param>
    public static int Apply(string source, string target)
    {
        if (!target.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase) ||
            !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return 2;
        string backup = target + ".bak";
        string logFile = Path.Combine(Path.GetDirectoryName(source)!, "update.log");
        void Log(string m) { try { File.AppendAllText(logFile, $"{DateTimeOffset.Now:u} {m}{Environment.NewLine}"); } catch (IOException) { } }

        try
        {
            Thread.Sleep(3000);  // servisin yanıtını göndermesi için
            using var svc = new ServiceController(ServiceHost.ServiceName);
            if (svc.Status != ServiceControllerStatus.Stopped)
            {
                svc.Stop();
                svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            }
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(target)))
            {
                using (p)
                {
                    try
                    {
                        if (p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, target, StringComparison.OrdinalIgnoreCase))
                            p.Kill();
                    }
                    catch (Exception) { }
                }
            }

            File.Copy(target, backup, overwrite: true);
            File.Copy(source, target, overwrite: true);
            Log($"File replaced: {source}");

            svc.Start();
            svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
            Thread.Sleep(10_000);
            svc.Refresh();
            if (svc.Status != ServiceControllerStatus.Running) throw new InvalidOperationException("The new version isn't running.");
            Log("Update complete.");
            return 0;
        }
        catch (Exception ex)
        {
            Log($"ERROR: {ex.Message}. Rolling back.");
            try
            {
                using var svc = new ServiceController(ServiceHost.ServiceName);
                if (svc.Status != ServiceControllerStatus.Stopped)
                {
                    svc.Stop();
                    svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
                }
                if (File.Exists(backup)) File.Copy(backup, target, overwrite: true);
                svc.Start();
                Log("Previous version restored.");
            }
            catch (Exception ex2)
            {
                Log($"Rollback failed: {ex2.Message}");
            }
            return 1;
        }
    }
}

/// <summary>Güncelleme imzası: Ed25519. Açık anahtar uygulamaya gömülüdür; özel anahtar yalnızca paketleyen bilgisayardadır.</summary>
public static class UpdateSignature
{
    /// <summary>update-key\public.key ile aynı (paketle.ps1 ilk çalıştırmada üretir).</summary>
    public const string PublicKeyBase64 = "Is2u48E7QR+M48EIX67m+4ZibO4ORzVtYwEYsNchybY=";

    public static bool Verify(byte[] data, byte[] signature, string? publicKeyBase64 = null)
    {
        try
        {
            var pub = new Ed25519PublicKeyParameters(Convert.FromBase64String(publicKeyBase64 ?? PublicKeyBase64), 0);
            var v = new Ed25519Signer();
            v.Init(false, pub);
            v.BlockUpdate(data, 0, data.Length);
            return v.VerifySignature(signature);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static byte[] Sign(byte[] data, byte[] privateKey)
    {
        var s = new Ed25519Signer();
        s.Init(true, new Ed25519PrivateKeyParameters(privateKey, 0));
        s.BlockUpdate(data, 0, data.Length);
        return s.GenerateSignature();
    }

    public static (byte[] Private, byte[] Public) Generate()
    {
        var gen = new Ed25519KeyPairGenerator();
        gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
        var kp = gen.GenerateKeyPair();
        return (((Ed25519PrivateKeyParameters)kp.Private).GetEncoded(), ((Ed25519PublicKeyParameters)kp.Public).GetEncoded());
    }
}
