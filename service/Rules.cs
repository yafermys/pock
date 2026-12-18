using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhoneControl;

/// <summary>
/// Bir uygulamanın tanımı. Eşleşme: exe adı, tam yol veya exe'nin sürüm bilgisindeki özgün ad
/// (OriginalFilename). Özgün ad, exe yeniden adlandırılsa bile değişmez.
/// </summary>
public sealed class AppRef
{
    /// <summary>Küçük harfli exe adı, ör. "chrome.exe". Kullanım bu anahtarla sayılır.</summary>
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Path { get; set; }
    public string? OriginalName { get; set; }

    public bool Matches(ProcInfo p) =>
        p.Exe == Exe ||
        (Path is not null && p.Path is not null && string.Equals(p.Path, Path, StringComparison.OrdinalIgnoreCase)) ||
        (OriginalName is not null && p.OriginalName is not null && p.OriginalName == OriginalName);

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Exe : Name;
}

/// <summary>Haftanın belirli günlerinde bir saat aralığı. Gece yarısını aşabilir (22:00–07:00).</summary>
public sealed class TimeWindow
{
    /// <summary>1 = Pazartesi … 7 = Pazar. Gece yarısını aşan aralıkta başlangıç günü.</summary>
    public List<int> Days { get; set; } = [1, 2, 3, 4, 5, 6, 7];
    public string From { get; set; } = "22:00";
    public string To { get; set; } = "07:00";

    public static int IsoDay(DateTime d) => d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek;

    public static bool TryParseTime(string s, out int minutes)
    {
        minutes = 0;
        if (!TimeSpan.TryParseExact(s, @"hh\:mm", CultureInfo.InvariantCulture, out var t)) return false;
        minutes = (int)t.TotalMinutes;
        return minutes is >= 0 and < 24 * 60;
    }

    public bool Contains(DateTime local)
    {
        if (!TryParseTime(From, out int from) || !TryParseTime(To, out int to) || from == to) return false;
        int now = local.Hour * 60 + local.Minute;
        int day = IsoDay(local);
        if (from < to) return Days.Contains(day) && now >= from && now < to;
        int prev = day == 1 ? 7 : day - 1;
        return (Days.Contains(day) && now >= from) || (Days.Contains(prev) && now < to);
    }

    /// <summary>Şu an aralık içindeyse, en fazla <paramref name="horizonMin"/> dk içinde bitiyorsa kalan dakika.</summary>
    public int? MinutesUntilEnd(DateTime local, int horizonMin)
    {
        if (!Contains(local)) return null;
        var t = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0);
        for (int m = 1; m <= horizonMin; m++)
            if (!Contains(t.AddMinutes(m))) return m;
        return null;
    }

    /// <summary>Şu an aralık dışındaysa, en fazla <paramref name="horizonMin"/> dk içinde başlıyorsa kalan dakika.</summary>
    public int? MinutesUntilStart(DateTime local, int horizonMin)
    {
        if (Contains(local)) return null;
        var t = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0);
        for (int m = 1; m <= horizonMin; m++)
            if (Contains(t.AddMinutes(m))) return m;
        return null;
    }
}

/// <summary>
/// Uygulama grubu. Tek uygulamalık kurallar da tek üyeli gruptur (<see cref="Single"/>).
/// Gruptaki tüm uygulamalar ortak şifre, ortak engel ve ortak saat aralıklarını paylaşır.
/// </summary>
public sealed class AppGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Single { get; set; }
    public List<AppRef> Apps { get; set; } = new();
    public bool Enabled { get; set; } = true;
    public bool Blocked { get; set; }
    /// <summary>"none" = yalnızca ölç, "shared" = gruptaki uygulamalar ortak havuz, "each" = her uygulamaya ayrı süre.</summary>
    public string LimitMode { get; set; } = "none";
    public int? DailyLimitMin { get; set; }
    /// <summary>Bu aralıklarda grup kullanılamaz (ör. ders saati, yatma saati).</summary>
    public List<TimeWindow> Schedule { get; set; } = new();
    /// <summary>Varsa, uygulama açılırken bu şifre istenir (oturum boyunca bir kez).</summary>
    public PasswordHash? Password { get; set; }
    /// <summary>Windows accounts (SIDs) this group applies to. Empty = everyone who isn't exempt.</summary>
    public List<string> Users { get; set; } = new();

    public bool AppliesTo(string? sid) => Users.Count == 0 || (sid is not null && Users.Contains(sid));

    public bool HasLimit => LimitMode is "shared" or "each" && DailyLimitMin is not null;
    public AppRef? Match(ProcInfo p) => Apps.FirstOrDefault(a => a.Matches(p));
}

/// <summary>Bilgisayarın toplam günlük kullanım sınırı ve yatma saati.</summary>
public sealed class ScreenTimeRule
{
    public int? DailyLimitMin { get; set; }
    /// <summary>"lock" = süre bitince kilitle (açılırsa yeniden kilitler), "shutdown" = kapat.</summary>
    public string Action { get; set; } = "lock";
    public bool Enabled { get; set; }
    /// <summary>Bu aralıklarda bilgisayar kilitli tutulur.</summary>
    public List<TimeWindow> Bedtime { get; set; } = new();
    /// <summary>
    /// Kullanım saatleri: boş değilse bilgisayar yalnızca bu aralıklarda kullanılabilir
    /// ("15:00'te açılır, 21:00'de kapanır"). Dışında kapı ekranı çıkar.
    /// </summary>
    public List<TimeWindow> AllowedHours { get; set; } = new();
}

/// <summary>Tek seferlik geri sayım: "45 dakika sonra kilitle / kapat / uygulamayı kapat".</summary>
public sealed class CountdownTimer
{
    public string Id { get; set; } = "";
    /// <summary>"lock", "shutdown" veya "close-app".</summary>
    public string Action { get; set; } = "lock";
    /// <summary>close-app için hedef grup.</summary>
    public string? GroupId { get; set; }
    public string? Exe { get; set; }
    public DateTimeOffset DueUtc { get; set; }
}

/// <summary>v1 kuralı (yalnızca taşıma için okunur).</summary>
public sealed class LegacyAppRule
{
    public string Exe { get; set; } = "";
    public string Name { get; set; } = "";
    public int? DailyLimitMin { get; set; }
    public bool Blocked { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>A blocked website (hosts file). Blocked all the time, or only inside <see cref="Schedule"/>.</summary>
public sealed class SiteRule
{
    public string Id { get; set; } = "";
    /// <summary>Lowercase host name without "www.", e.g. "youtube.com".</summary>
    public string Domain { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>true = always blocked; false = blocked only inside <see cref="Schedule"/>.</summary>
    public bool Always { get; set; } = true;
    public List<TimeWindow> Schedule { get; set; } = new();

    public bool IsBlocked(DateTime local) => Enabled && (Always || Schedule.Any(w => w.Contains(local)));
}

/// <summary>Per Windows account settings.</summary>
public sealed class UserRule
{
    public string Name { get; set; } = "";
    /// <summary>No rules, no gate at sign-in (e.g. the parent's own account).</summary>
    public bool Exempt { get; set; }
    /// <summary>Own usage hours / daily limit; null = the computer-wide rule.</summary>
    public ScreenTimeRule? ScreenTime { get; set; }
}

public sealed class Rules
{
    public int Version { get; set; } = 2;
    public List<AppGroup> Groups { get; set; } = new();
    public ScreenTimeRule ScreenTime { get; set; } = new();
    public List<CountdownTimer> Timers { get; set; } = new();
    public List<SiteRule> Sites { get; set; } = new();
    /// <summary>Key: Windows account SID.</summary>
    public Dictionary<string, UserRule> Users { get; set; } = new();

    public bool IsExempt(string? sid) => sid is not null && Users.TryGetValue(sid, out var u) && u.Exempt;

    public ScreenTimeRule ScreenTimeFor(string? sid) =>
        sid is not null && Users.TryGetValue(sid, out var u) && u.ScreenTime is not null ? u.ScreenTime : ScreenTime;

    /// <summary>v1 dosyalarındaki "apps" listesi; yüklemede gruplara taşınır.</summary>
    [JsonPropertyName("apps")]
    public List<LegacyAppRule>? LegacyApps { get; set; }

    public AppGroup? FindGroup(string id) => Groups.FirstOrDefault(g => g.Id == id);

    public bool MigrateFromV1()
    {
        if (LegacyApps is null) return false;
        foreach (var a in LegacyApps)
        {
            Groups.Add(new AppGroup
            {
                Id = RuleIds.New(),
                Name = string.IsNullOrWhiteSpace(a.Name) ? a.Exe : a.Name,
                Single = true,
                Apps = { new AppRef { Exe = a.Exe, Name = a.Name } },
                Enabled = a.Enabled,
                Blocked = a.Blocked,
                LimitMode = a.DailyLimitMin is null ? "none" : "each",
                DailyLimitMin = a.DailyLimitMin,
            });
        }
        LegacyApps = null;
        Version = 2;
        return true;
    }
}

/// <summary>Bugünkü kullanım. Gün değişince sıfırlanır.</summary>
public sealed class Usage
{
    public const string ScreenKey = "screen";

    public string Date { get; set; } = "";
    public double ScreenSec { get; set; }
    /// <summary>Uygulama başına süre (anahtar: exe).</summary>
    public Dictionary<string, double> AppSec { get; set; } = new();
    /// <summary>Grup başına süre: gruptan en az bir uygulama açıkken geçen süre (anahtar: grup id).</summary>
    public Dictionary<string, double> GroupSec { get; set; } = new();
    /// <summary>Telefondan verilen ek süre (dakika). Anahtar: grup id veya "screen".</summary>
    public Dictionary<string, int> BonusMin { get; set; } = new();

    public void Reset(string date)
    {
        Date = date;
        ScreenSec = 0;
        AppSec.Clear();
        GroupSec.Clear();
        BonusMin.Clear();
    }

    public double App(string exe) => AppSec.TryGetValue(exe, out double s) ? s : 0;
    public double Group(string id) => GroupSec.TryGetValue(id, out double s) ? s : 0;
    public int Bonus(string key) => BonusMin.TryGetValue(key, out int m) ? m : 0;
    public void AddApp(string exe, double sec) => AppSec[exe] = App(exe) + sec;
    public void AddGroup(string id, double sec) => GroupSec[id] = Group(id) + sec;
    public void AddBonus(string key, int minutes) => BonusMin[key] = Bonus(key) + minutes;
}

/// <summary>usage.json: today's usage per Windows account (key: SID, "" = unknown).</summary>
public sealed class UsageBook
{
    public Dictionary<string, Usage> Users { get; set; } = new();

    public Usage For(string? sid)
    {
        string key = sid ?? "";
        if (!Users.TryGetValue(key, out var u))
        {
            // First known user takes over usage counted before accounts were tracked.
            if (key != "" && Users.Count == 1 && Users.Remove("", out var legacy)) u = legacy;
            else u = new Usage();
            Users[key] = u;
        }
        return u;
    }
}

public sealed class Settings
{
    /// <summary>Settings file version; used for one-time upgrades of defaults.</summary>
    public int Version { get; set; }
    /// <summary>Language on the computer: system, tr, en.</summary>
    public string Language { get; set; } = "system";
    /// <summary>Tailscale üzerinden (uzaktan) kilit açmaya izin ver. Varsayılan kapalı.</summary>
    public bool AllowRemoteUnlock { get; set; }
    /// <summary>Ekran kilitlenince açılmış uygulama kilitleri sıfırlansın (yeniden şifre istensin).</summary>
    public bool RelockOnScreenLock { get; set; }
    /// <summary>Ebeveyn PIN'i: bilgisayarda tüm şifreli uygulamaları ve kapı ekranını açar.</summary>
    public PasswordHash? ParentPin { get; set; }
    /// <summary>Bilgisayar açma şifresi: kapı ekranında girilir (Windows parolasından ayrı).</summary>
    public PasswordHash? GatePassword { get; set; }
    /// <summary>Her oturum açılışında kapı ekranı çıksın (telefon onayı / QR / şifre gerekir).</summary>
    public bool RequireApprovalAtLogon { get; set; } = true;
    /// <summary>Telefondan kapatılan / yeniden başlatılan bilgisayar açılınca onay istensin.</summary>
    public bool RequireApprovalAfterRemoteShutdown { get; set; } = true;
    /// <summary>Telefondan "Kilitle" denince kapı ekranına ek olarak Windows da kilitlensin.</summary>
    public bool LockWindowsToo { get; set; } = true;
    /// <summary>Masaüstünde kalan süre widget'ı gösterilsin.</summary>
    public bool ShowWidget { get; set; }
    /// <summary>Tek kullanımlık kurtarma kodu: telefona ulaşılamazsa kapı ekranını açar.</summary>
    public PasswordHash? RecoveryCode { get; set; }
    /// <summary>
    /// Kilitleme modu: "input" = yalnızca ekran / giriş / ses engellenir, uygulamalar çalışır;
    /// "suspend" = kullanıcı uygulamaları dondurulur, kilit açılınca devam eder;
    /// "close" = kullanıcı uygulamaları kapatılır.
    /// </summary>
    public string LockMode { get; set; } = "input";
    /// <summary>Bilgisayardaki pencerelerin teması: system, light, dark.</summary>
    public string Theme { get; set; } = "system";
    /// <summary>Güncelleme kaynağı (manifest.json adresi, https).</summary>
    public string? UpdateFeedUrl { get; set; }
    /// <summary>Doğrulanmış güncellemeleri otomatik kur.</summary>
    public bool AutoInstallUpdates { get; set; }
    /// <summary>USB bellek anahtarları: takılınca kapı ekranını onaylar.</summary>
    public List<UsbKeyEntry> UsbKeys { get; set; } = new();

    public static bool IsLockMode(string m) => m is "input" or "suspend" or "close";
    public static bool IsTheme(string t) => t is "system" or "light" or "dark";
}

/// <summary>Kurtarma kodu üretimi ve biçimi: "ABCD-EFGH-JKLM-NPQR" (karışan karakterler yok).</summary>
public static class RecoveryCodes
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Generate()
    {
        Span<char> chars = stackalloc char[16];
        for (int i = 0; i < chars.Length; i++)
            chars[i] = Alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Alphabet.Length)];
        string s = new(chars);
        return $"{s[..4]}-{s[4..8]}-{s[8..12]}-{s[12..]}";
    }

    /// <summary>Kullanıcının girdiğini karşılaştırma biçimine getirir (büyük harf, tire/boşluk yok).</summary>
    public static string Normalize(string input) =>
        new(input.ToUpperInvariant().Where(c => c is not ('-' or ' ')).ToArray());

    public static bool LooksLikeCode(string input) => Normalize(input).Length == 16;
}

public static class RuleIds
{
    public static string New() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
}

/// <summary>rules.json, usage.json ve settings.json. Tüm erişim <see cref="Sync"/> kilidi altında yapılmalı.</summary>
public sealed class RulesStore
{
    private readonly string _rulesPath;
    private readonly string _usagePath;
    private readonly string _settingsPath;

    public object Sync { get; } = new();
    public const int SettingsVersion = 2;

    public Rules Rules { get; }
    public UsageBook Usages { get; }
    public Settings Settings { get; }

    /// <summary>Windows account signed in at the console (set by the usage monitor).</summary>
    public string? ActiveUser { get; set; }

    /// <summary>Usage of the account signed in now.</summary>
    public Usage Usage => Usages.For(ActiveUser);

    public RulesStore(DeviceStore devices)
    {
        _rulesPath = System.IO.Path.Combine(devices.DataDir, "rules.json");
        _usagePath = System.IO.Path.Combine(devices.DataDir, "usage.json");
        _settingsPath = System.IO.Path.Combine(devices.DataDir, "settings.json");
        Rules = Load<Rules>(_rulesPath) ?? new Rules();
        Usages = LoadUsage(_usagePath);
        Settings = Load<Settings>(_settingsPath) ?? new Settings { Version = SettingsVersion };
        if (Rules.MigrateFromV1()) SaveRules();
        if (Settings.Version < 2)
        {
            // 3.1: approval at every sign-in is on by default.
            Settings.RequireApprovalAtLogon = true;
            Settings.Version = SettingsVersion;
            SaveSettings();
        }
        L.Setting = Settings.Language;
    }

    private static UsageBook LoadUsage(string path)
    {
        try
        {
            if (!File.Exists(path)) return new UsageBook();
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("users", out _))
                return doc.RootElement.Deserialize<UsageBook>(Protocol.Json) ?? new UsageBook();
            // Before 3.1 usage.json held a single Usage.
            var single = doc.RootElement.Deserialize<Usage>(Protocol.Json) ?? new Usage();
            return new UsageBook { Users = { [""] = single } };
        }
        catch (Exception)
        {
            return new UsageBook();
        }
    }

    public void SaveRules() => Save(_rulesPath, Rules);
    public void SaveUsage() => Save(_usagePath, Usages);
    public void SaveSettings() => Save(_settingsPath, Settings);

    internal static T? Load<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Protocol.Json) : null;
        }
        catch (Exception)
        {
            return null;  // bozuk dosya: varsayılanla devam et
        }
    }

    internal static void Save<T>(string path, T value)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, new JsonSerializerOptions(Protocol.Json) { WriteIndented = true }));
        File.Move(tmp, path, overwrite: true);
    }
}
