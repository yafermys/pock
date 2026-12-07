using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneControl;
using Xunit;

namespace PhoneControl.Tests;

/// <summary>Kapı yöneticisi: onay, QR, şifre, kurtarma kodu, süreli istisna. Ajan bağlı değil, Windows'a dokunulmaz.</summary>
[Collection("data-dir")]
public class GateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pc-gate-test-" + Guid.NewGuid().ToString("N"));
    private readonly RulesStore _store;
    private readonly GateManager _gate;

    public GateTests()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("PHONECONTROL_DATA", _dir);
        var devices = new DeviceStore();
        var config = new ServiceConfig { AgentAutoStart = false };
        _store = new RulesStore(devices);
        var activity = new ActivityLog(devices);
        var agent = new AgentHost(new ServiceCollection().BuildServiceProvider(), activity, _store, config,
                                  NullLogger<AgentHost>.Instance);
        _gate = new GateManager(devices, _store, agent, activity, config, NullLogger<GateManager>.Instance);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PHONECONTROL_DATA", null);
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Challenge()
    {
        using var doc = JsonDocument.Parse(_gate.ToAgentMessage().Qr!);
        return doc.RootElement.GetProperty("c").GetString()!;
    }

    [Fact]
    public void Telefon_onayi_ve_QR_meydan_okumasi()
    {
        _gate.Engage("manual", "test");
        Assert.True(_gate.Active);

        var (ok, _) = _gate.Approve("yanlis-kod", null, "test");
        Assert.False(ok);
        Assert.True(_gate.Active);

        (ok, _) = _gate.Approve(Challenge(), null, "test");
        Assert.True(ok);
        Assert.False(_gate.Active);
    }

    [Fact]
    public void Yeni_kapi_yeni_QR_uretir()
    {
        _gate.Engage("manual", "1");
        string c1 = Challenge();
        _gate.Approve(null, null, "test");
        _gate.Engage("manual", "2");
        Assert.NotEqual(c1, Challenge());
        Assert.False(_gate.Approve(c1, null, "test").Ok);  // eski QR geçersiz
    }

    [Fact]
    public void Durum_yeniden_baslatmada_korunur()
    {
        _gate.Engage("manual", "kalıcı");
        var devices = new DeviceStore();
        var config = new ServiceConfig { AgentAutoStart = false };
        var activity = new ActivityLog(devices);
        var agent = new AgentHost(new ServiceCollection().BuildServiceProvider(), activity, _store, config, NullLogger<AgentHost>.Instance);
        var again = new GateManager(devices, _store, agent, activity, config, NullLogger<GateManager>.Instance);
        Assert.True(again.Active);
    }

    [Fact]
    public void Sifre_tanimli_degilse_acilmaz()
    {
        _gate.Engage("manual", "test");
        var r = _gate.TryPassword("1234");
        Assert.False(r.Ok);
        Assert.True(_gate.Active);
    }

    [Fact]
    public void Acma_sifresi_ve_ebeveyn_pini_acar_yanlis_sayilir()
    {
        _store.Settings.GatePassword = PasswordHash.Create("acma1");
        _store.Settings.ParentPin = PasswordHash.Create("ebeveyn");
        _gate.Engage("manual", "test");

        var wrong = _gate.TryPassword("yok");
        Assert.False(wrong.Ok);
        Assert.Equal(4, wrong.AttemptsLeft);

        Assert.True(_gate.TryPassword("ebeveyn").Ok);
        Assert.False(_gate.Active);

        _gate.Engage("manual", "test");
        Assert.True(_gate.TryPassword("acma1").Ok);
    }

    [Fact]
    public void Bes_yanlis_denemede_bekletir()
    {
        _store.Settings.GatePassword = PasswordHash.Create("dogru");
        _gate.Engage("manual", "test");
        for (int i = 0; i < 5; i++) _gate.TryPassword("yanlis");
        var r = _gate.TryPassword("dogru");  // kilitliyken doğrusu da kabul edilmez
        Assert.False(r.Ok);
        Assert.Contains("bekleyin", r.Message);
        Assert.True(_gate.Active);
    }

    [Fact]
    public void Kurtarma_kodu_tek_kullanimlik()
    {
        string code = RecoveryCodes.Generate();
        Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", code);
        Assert.DoesNotContain('O', code);
        Assert.DoesNotContain('1', code);
        _store.Settings.RecoveryCode = PasswordHash.Create(RecoveryCodes.Normalize(code));

        _gate.Engage("manual", "test");
        // Küçük harf ve boşlukla da kabul edilir.
        Assert.True(_gate.TryPassword(code.ToLowerInvariant().Replace("-", " ")).Ok);
        Assert.Null(_store.Settings.RecoveryCode);

        _gate.Engage("manual", "test");
        Assert.False(_gate.TryPassword(code).Ok);  // ikinci kullanım
    }

    [Fact]
    public void Sureye_bagli_kapi_kosul_bitince_kalkar()
    {
        _gate.RequestTimeGate("hours", "saat dışı");
        _gate.EndTick();
        Assert.True(_gate.Active);  // bu ölçümde istendi

        _gate.EndTick();            // bir sonraki ölçümde istenmedi
        Assert.False(_gate.Active);
    }

    [Fact]
    public void Onay_sureye_bagli_kapida_istisna_verir()
    {
        _gate.RequestTimeGate("hours", "saat dışı");
        _gate.Approve(null, 30, "test");
        Assert.False(_gate.Active);
        Assert.NotNull(_gate.Status().ExceptionUntil);

        _gate.RequestTimeGate("hours", "saat dışı");  // istisna sürerken yeniden kapanmaz
        Assert.False(_gate.Active);
    }

    [Fact]
    public void Manuel_kapi_sureye_bagli_nedenle_ezilmez_ve_kendiliginden_kalkmaz()
    {
        _gate.Engage("manual", "telefondan");
        _gate.RequestTimeGate("hours", "saat dışı");
        Assert.Equal("manual", _gate.Status().Reason);
        _gate.EndTick();
        _gate.EndTick();
        Assert.True(_gate.Active);
    }
}

public class UpdateTests
{
    [Fact]
    public void Imza_gidis_donus_ve_degisiklik_reddi()
    {
        var (priv, pub) = UpdateSignature.Generate();
        byte[] data = "{\"version\":\"9.9.9\"}"u8.ToArray();
        byte[] sig = UpdateSignature.Sign(data, priv);
        Assert.True(UpdateSignature.Verify(data, sig, Convert.ToBase64String(pub)));
        data[3] ^= 1;
        Assert.False(UpdateSignature.Verify(data, sig, Convert.ToBase64String(pub)));
    }

    [Fact]
    public void Gomulu_anahtar_baska_anahtarin_imzasini_kabul_etmez()
    {
        var (priv, _) = UpdateSignature.Generate();
        byte[] data = "x"u8.ToArray();
        Assert.False(UpdateSignature.Verify(data, UpdateSignature.Sign(data, priv)));
    }

    [Theory]
    [InlineData("3.1.0", "3.0.0", true)]
    [InlineData("3.0.0", "3.0.0", false)]
    [InlineData("2.9.9", "3.0.0", false)]
    [InlineData("bozuk", "3.0.0", false)]
    public void Surum_karsilastirma(string candidate, string current, bool newer) =>
        Assert.Equal(newer, Updater.IsNewer(candidate, current));

    [Fact]
    public void Kilitleme_modu_ve_tema_dogrulama()
    {
        Assert.True(Settings.IsLockMode("suspend"));
        Assert.False(Settings.IsLockMode("kill"));
        Assert.True(Settings.IsTheme("dark"));
        Assert.Equal("input", new Settings().LockMode);  // varsayılan: uygulamalara dokunma
    }
}

[CollectionDefinition("data-dir", DisableParallelization = true)]
public class DataDirCollection;
