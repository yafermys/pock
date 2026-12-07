using PhoneControl;
using Xunit;

namespace PhoneControl.Tests;

public class EngineTests
{
    // Salı 10:00 (+03:00)
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(3));
    private static int _pid = 100;

    private static ProcInfo P(string exe, string? path = null, string? orig = null) => new(_pid++, exe, path, orig);

    private static Snapshot Snap(DateTimeOffset now, bool? locked, params ProcInfo[] procs) => new(now, locked, procs);

    private static AppGroup Single(string exe, string name, int? limit = null, string mode = "each") => new()
    {
        Id = exe, Name = name, Single = true,
        Apps = { new AppRef { Exe = exe, Name = name } },
        LimitMode = limit is null ? "none" : mode, DailyLimitMin = limit,
    };

    private static Rules R(params AppGroup[] groups)
    {
        var r = new Rules();
        r.Groups.AddRange(groups);
        return r;
    }

    private static List<EngineAction> Run(Engine e, Rules r, Usage u, ref DateTimeOffset now, TimeSpan span,
                                          bool? locked, params ProcInfo[] procs)
    {
        var all = new List<EngineAction>();
        for (double t = 0; t < span.TotalSeconds; t += 5)
        {
            now = now.AddSeconds(5);
            all.AddRange(e.Tick(r, u, Snap(now, locked, procs), 5, out _));
        }
        return all;
    }

    [Fact]
    public void Kullanim_yalnizca_ekran_acikken_sayilir()
    {
        var e = new Engine();
        var r = R(Single("chrome.exe", "Chrome", 60));
        var u = new Usage();
        var now = T0;
        var chrome = P("chrome.exe");

        Run(e, r, u, ref now, TimeSpan.FromMinutes(2), false, chrome);
        Run(e, r, u, ref now, TimeSpan.FromMinutes(3), true, chrome);

        Assert.Equal(120, u.App("chrome.exe"), 0);
        Assert.Equal(120, u.Group("chrome.exe"), 0);
        Assert.Equal(120, u.ScreenSec, 0);
    }

    [Fact]
    public void Kalan_10_5_1_dakikada_uyarir_sonra_kapatir()
    {
        var e = new Engine();
        var r = R(Single("chrome.exe", "Chrome", 15));
        var u = new Usage();
        var now = T0;

        var actions = Run(e, r, u, ref now, TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(5), false, P("chrome.exe"));

        var warnings = actions.OfType<NotifyAction>().Where(n => n.Title == "Süre uyarısı").Select(n => n.Message).ToList();
        Assert.Equal(
            ["Chrome için kalan süre: 10 dakika.", "Chrome için kalan süre: 5 dakika.", "Chrome için kalan süre: 1 dakika."],
            warnings);
        Assert.Contains(actions, a => a is KillAction);
        Assert.Contains(actions, a => a is LogAction { Type: "app-blocked" });
    }

    [Fact]
    public void Yeniden_adlandirilmis_exe_ozgun_adla_yakalanir()
    {
        var e = new Engine();
        var g = Single("oyun.exe", "Oyun");
        g.Blocked = true;
        g.Apps[0].OriginalName = "oyun.exe";
        var r = R(g);

        var actions = e.Tick(r, new Usage(), Snap(T0, false, P("notdefteri.exe", @"C:\x\notdefteri.exe", "oyun.exe")), 5, out _);

        Assert.Contains(actions, a => a is KillAction);
    }

    [Fact]
    public void Ortak_havuz_grubu_birlikte_tuketir()
    {
        var e = new Engine();
        var g = new AppGroup
        {
            Id = "oyunlar", Name = "Oyunlar", LimitMode = "shared", DailyLimitMin = 2,
            Apps = { new AppRef { Exe = "a.exe", Name = "A" }, new AppRef { Exe = "b.exe", Name = "B" } },
        };
        var r = R(g);
        var u = new Usage();
        var now = T0;

        Run(e, r, u, ref now, TimeSpan.FromMinutes(1), false, P("a.exe"));
        var actions = Run(e, r, u, ref now, TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(5), false, P("b.exe"));

        // A 1 dk + B 1 dk = havuz (2 dk) bitti; B kapatılır.
        Assert.Equal(125, u.Group("oyunlar"), 0);
        Assert.Contains(actions, a => a is KillAction { Label: "B" });
    }

    [Fact]
    public void Ortak_havuzda_iki_uygulama_ayni_anda_acikken_cift_sayilmaz()
    {
        var e = new Engine();
        var g = new AppGroup
        {
            Id = "g", Name = "G", LimitMode = "shared", DailyLimitMin = 60,
            Apps = { new AppRef { Exe = "a.exe" }, new AppRef { Exe = "b.exe" } },
        };
        var u = new Usage();
        var now = T0;
        Run(e, R(g), u, ref now, TimeSpan.FromMinutes(1), false, P("a.exe"), P("b.exe"));
        Assert.Equal(60, u.Group("g"), 0);
    }

    [Fact]
    public void Uygulama_basina_sure_grupta_her_uygulamaya_ayri()
    {
        var e = new Engine();
        var g = new AppGroup
        {
            Id = "g", Name = "G", LimitMode = "each", DailyLimitMin = 1,
            Apps = { new AppRef { Exe = "a.exe", Name = "A" }, new AppRef { Exe = "b.exe", Name = "B" } },
        };
        var r = R(g);
        var u = new Usage();
        var now = T0;

        var actions = Run(e, r, u, ref now, TimeSpan.FromSeconds(65), false, P("a.exe"));
        Assert.Contains(actions, a => a is KillAction { Label: "A" });

        // B'nin kendi süresi duruyor.
        actions = Run(e, r, u, ref now, TimeSpan.FromSeconds(30), false, P("b.exe"));
        Assert.DoesNotContain(actions, a => a is KillAction);
    }

    [Fact]
    public void Ek_sure_grup_siniri_uzatir()
    {
        var e = new Engine();
        var r = R(Single("chrome.exe", "Chrome", 1));
        var u = new Usage { Date = Engine.DateKey(T0) };
        u.AddApp("chrome.exe", 60);
        u.AddBonus("chrome.exe", 15);  // grup id = exe (test kurulumu)
        var now = T0;

        var actions = Run(e, r, u, ref now, TimeSpan.FromMinutes(1), false, P("chrome.exe"));
        Assert.DoesNotContain(actions, a => a is KillAction);
    }

    [Fact]
    public void Saat_araligi_disinda_uygulama_kapatilir()
    {
        var g = Single("oyun.exe", "Oyun");
        g.Schedule.Add(new TimeWindow { Days = [2], From = "09:00", To = "12:00" });  // Salı
        var actions = new Engine().Tick(R(g), new Usage(), Snap(T0, false, P("oyun.exe")), 5, out _);
        Assert.Contains(actions, a => a is KillAction);
    }

    [Fact]
    public void Gece_yarisini_asan_aralik()
    {
        var w = new TimeWindow { Days = [1], From = "22:00", To = "07:00" };  // Pazartesi gecesi
        Assert.True(w.Contains(new DateTime(2026, 11, 30, 23, 0, 0)));   // Pzt 23:00
        Assert.True(w.Contains(new DateTime(2026, 12, 1, 6, 30, 0)));    // Salı 06:30
        Assert.False(w.Contains(new DateTime(2026, 12, 1, 7, 0, 0)));    // Salı 07:00
        Assert.False(w.Contains(new DateTime(2026, 12, 1, 23, 0, 0)));   // Salı 23:00 (Salı listede yok)
    }

    [Fact]
    public void Yaklasan_saat_siniri_icin_uyarir()
    {
        var g = Single("oyun.exe", "Oyun");
        g.Schedule.Add(new TimeWindow { Days = [2], From = "10:05", To = "12:00" });
        var actions = new Engine().Tick(R(g), new Usage(), Snap(T0, false, P("oyun.exe")), 5, out _);
        Assert.Contains(actions, a => a is NotifyAction { Title: "Saat sınırı" } n && n.Message.Contains("5 dakika"));
    }

    [Fact]
    public void Yatma_saatinde_kapi_ekrani()
    {
        var r = new Rules();
        r.ScreenTime.Bedtime.Add(new TimeWindow { Days = [2], From = "09:00", To = "11:00" });
        var actions = new Engine().Tick(r, new Usage(), Snap(T0, false), 5, out _);
        Assert.Contains(actions, a => a is GateAction { Reason: "bedtime" });
    }

    [Fact]
    public void Kullanim_saatleri_disinda_kapi_ekrani_ve_sonraki_acilis()
    {
        var r = new Rules();
        r.ScreenTime.AllowedHours.Add(new TimeWindow { Days = [1, 2, 3, 4, 5, 6, 7], From = "15:00", To = "21:00" });
        var actions = new Engine().Tick(r, new Usage(), Snap(T0, false), 5, out _);  // 10:00
        var g = Assert.Single(actions.OfType<GateAction>());
        Assert.Equal("hours", g.Reason);
        Assert.Contains("bugün 15:00", g.Message);
    }

    [Fact]
    public void Kullanim_saati_icinde_kapi_yok_bitmeden_uyarir()
    {
        var r = new Rules();
        r.ScreenTime.AllowedHours.Add(new TimeWindow { Days = [2], From = "09:00", To = "10:05" });
        var actions = new Engine().Tick(r, new Usage(), Snap(T0, false), 5, out _);  // 10:00, 5 dk kaldı
        Assert.DoesNotContain(actions, a => a is GateAction);
        Assert.Contains(actions, a => a is NotifyAction { Title: "Kullanım saati" } n && n.Message.Contains("5 dakika"));
    }

    [Fact]
    public void Kilitliyken_de_saat_disi_kapi_istenir()
    {
        var r = new Rules();
        r.ScreenTime.AllowedHours.Add(new TimeWindow { Days = [2], From = "15:00", To = "21:00" });
        var actions = new Engine().Tick(r, new Usage(), Snap(T0, true), 5, out _);
        Assert.Contains(actions, a => a is GateAction);
    }

    [Fact]
    public void Sonraki_acilis_ertesi_gun()
    {
        var w = new List<TimeWindow> { new() { Days = [3], From = "15:00", To = "21:00" } };  // Çarşamba
        var next = Engine.NextAllowedStart(w, new DateTime(2026, 12, 1, 22, 0, 0));          // Salı 22:00
        Assert.Equal(new DateTime(2026, 12, 2, 15, 0, 0), next);
    }

    [Fact]
    public void Engelli_grup_hemen_kapatilir_devre_disi_uygulanmaz()
    {
        var g = Single("game.exe", "Oyun");
        g.Blocked = true;
        Assert.Contains(new Engine().Tick(R(g), new Usage(), Snap(T0, false, P("game.exe")), 5, out _), a => a is KillAction);
        g.Enabled = false;
        Assert.Empty(new Engine().Tick(R(g), new Usage(), Snap(T0, false, P("game.exe")), 5, out _));
    }

    [Fact]
    public void Ekran_suresi_dolunca_her_olcumde_kapi_istenir()
    {
        var e = new Engine();
        var r = new Rules { ScreenTime = { DailyLimitMin = 1, Enabled = true, Action = "lock" } };
        var u = new Usage();
        var now = T0;
        var actions = Run(e, r, u, ref now, TimeSpan.FromSeconds(90), false);
        // 60. sn'den itibaren her ölçümde (GateManager tekrarları yok sayar).
        Assert.Equal(7, actions.OfType<GateAction>().Count(g => g.Reason == "screen-time"));
        Assert.Single(actions.OfType<LogAction>(), l => l.Type == "screen-time");
    }

    [Fact]
    public void Zamanlayici_uyarir_calisir_ve_silinir()
    {
        var e = new Engine();
        var r = new Rules { Timers = { new CountdownTimer { Id = "t1", Action = "lock", DueUtc = T0.AddMinutes(6) } } };
        var u = new Usage();
        var now = T0;
        var all = new List<EngineAction>();
        bool changed = false;
        for (int i = 0; i < 6 * 12 + 1; i++)
        {
            now = now.AddSeconds(5);
            all.AddRange(e.Tick(r, u, Snap(now, false), 5, out bool c));
            changed |= c;
        }
        Assert.Equal(2, all.OfType<NotifyAction>().Count(n => n.Title == "Zamanlayıcı"));
        Assert.Single(all.OfType<GateAction>(), g => g.Reason == "manual");
        Assert.Empty(r.Timers);
        Assert.True(changed);
    }

    [Fact]
    public void Zamanlayici_grubu_kapatir()
    {
        var g = Single("oyun.exe", "Oyun");
        var r = R(g);
        r.Timers.Add(new CountdownTimer { Id = "t", Action = "close-app", GroupId = g.Id, DueUtc = T0 });
        var actions = new Engine().Tick(r, new Usage(), Snap(T0.AddSeconds(1), false, P("oyun.exe")), 5, out _);
        Assert.Contains(actions, a => a is KillAction);
    }

    [Fact]
    public void Gun_degisince_sifirlanir()
    {
        var e = new Engine();
        var u = new Usage { Date = "2026-11-30", ScreenSec = 999 };
        u.AddApp("chrome.exe", 999);
        u.AddGroup("g", 999);
        u.AddBonus("screen", 30);
        e.Tick(new Rules(), u, Snap(T0, false), 5, out _);
        Assert.Equal(Engine.DateKey(T0), u.Date);
        Assert.Equal(5, u.ScreenSec, 0);
        Assert.Equal(0, u.App("chrome.exe"));
        Assert.Equal(0, u.Group("g"));
        Assert.Equal(0, u.Bonus("screen"));
    }

    [Fact]
    public void V1_kurallari_gruplara_tasinir()
    {
        var r = new Rules { LegacyApps = [new LegacyAppRule { Exe = "a.exe", Name = "A", DailyLimitMin = 30 }, new LegacyAppRule { Exe = "b.exe", Blocked = true }] };
        Assert.True(r.MigrateFromV1());
        Assert.Null(r.LegacyApps);
        Assert.Equal(2, r.Groups.Count);
        Assert.Equal("each", r.Groups[0].LimitMode);
        Assert.True(r.Groups[1].Blocked);
        Assert.All(r.Groups, g => Assert.True(g.Single));
    }

    [Theory]
    [InlineData("Chrome.EXE", "chrome.exe")]
    [InlineData("  steam ", "steam.exe")]
    public void Exe_adi_normallesir(string raw, string expected) =>
        Assert.Equal(expected, RuleCommands.NormalizeExe(raw));

    [Theory]
    [InlineData("explorer.exe")]
    [InlineData(@"C:\x\a.exe")]
    [InlineData("a/b.exe")]
    public void Sistem_ve_yol_iceren_adlar_reddedilir(string raw) =>
        Assert.Throws<ArgumentException>(() => RuleCommands.NormalizeExe(raw));
}

public class CryptoTests
{
    [Fact]
    public void Sifreleme_gidis_donus_ve_nonce_baglama()
    {
        byte[] key = Crypto.DeriveEncKey(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
        var (iv, payload) = Crypto.Encrypt(key, "{\"cmd\":\"ping\"}"u8.ToArray(), "nonce-1");
        Assert.Equal("{\"cmd\":\"ping\"}", System.Text.Encoding.UTF8.GetString(Crypto.Decrypt(key, iv, payload, "nonce-1")!));
        Assert.Null(Crypto.Decrypt(key, iv, payload, "nonce-2"));  // başka isteğe taşınamaz
    }

    [Fact]
    public void Hkdf_test_vektoru()
    {
        // Dart tarafı (cryptography paketi) aynı değeri üretmeli: mobile/test/crypto_test.dart
        byte[] key = Crypto.DeriveEncKey(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());
        Assert.Equal("8A943D6BAD55B823AF4003D8014F62A1EAE417DF21C2EC84D61D56F35645C9C9", Convert.ToHexString(key));
    }

    [Fact]
    public void Sifre_ozeti_dogrular()
    {
        var h = PasswordHash.Create("1234");
        Assert.True(h.Verify("1234"));
        Assert.False(h.Verify("1235"));
    }
}
