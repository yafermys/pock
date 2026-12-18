using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace PhoneControl;

/// <summary>Kapı ekranı durumu (gate.json). Yeniden başlatmada korunur: kapı açıkken bilgisayarı kapatıp açmak onu kaldırmaz.</summary>
public sealed class GateState
{
    public bool Active { get; set; }
    /// <summary>manual, logon, hours, bedtime, screen-time.</summary>
    public string Reason { get; set; } = "manual";
    public string Message { get; set; } = "";
    public DateTimeOffset Since { get; set; }
    /// <summary>Telefondan kapatıldı / yeniden başlatıldı: sonraki oturum açılışında onay istenir.</summary>
    public bool PendingNextLogon { get; set; }
    /// <summary>Son görülen oturum açılış zamanı; servis yeniden başlaması yeni oturum sayılmaz.</summary>
    public long? LastLogonTime { get; set; }
    /// <summary>Bu kapıda uygulanan kilitleme modu (input / suspend / close).</summary>
    public string Mode { get; set; } = "input";
    /// <summary>"suspend" modunda dondurulan süreçler; kapı kalkınca devam ettirilir.</summary>
    public List<int> SuspendedPids { get; set; } = new();
}

public sealed record GateStatus(bool Active, string Reason, string Message, DateTimeOffset Since,
    DateTimeOffset? ExceptionUntil, bool HasPassword, bool HasRecoveryCode, bool AgentConnected);

/// <summary>
/// Bilgisayar kapısı: telefon onayı olmadan bilgisayarın kullanılmasını engelleyen tam ekran.
///
/// Kalkma yolları: telefondan onay (yerel ağ / Tailscale / Bluetooth / USB kablo), kayıtlı USB bellek anahtar, kapı ekranındaki QR kodun
/// telefonla okutulması, bilgisayar açma şifresi / ebeveyn PIN'i, tek kullanımlık kurtarma kodu.
/// Süreye bağlı kapılar (kullanım saati, yatma saati, günlük süre) koşul bitince kendiliğinden kalkar;
/// onay bunlar için süreli bir istisna verir (varsayılan 30 dk).
/// </summary>
public sealed class GateManager : BackgroundService
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AgentGrace = TimeSpan.FromSeconds(4);
    private static readonly HashSet<string> TimeReasons = ["hours", "bedtime", "screen-time"];

    private readonly RulesStore _store;
    private readonly AgentHost _agent;
    private readonly ActivityLog _activity;
    private readonly ServiceConfig _config;
    private readonly DeviceStore _devices;
    private readonly ILogger<GateManager> _log;
    private readonly string _path;
    private readonly object _sync = new();
    private readonly GateState _state;

    private string _challenge = NewChallenge();
    private DateTimeOffset? _exceptionUntil;
    private bool _exceptionWarned;
    private bool _timeGateRequested;
    private int _failures;
    private DateTimeOffset _lockedUntil;
    private string? _policySid;
    private DateTimeOffset _agentMissingSince = DateTimeOffset.MaxValue;
    private DateTimeOffset _lastFallbackLock;
    private DateTimeOffset _lastWidgetPush;

    public GateManager(DeviceStore devices, RulesStore store, AgentHost agent, ActivityLog activity,
                       ServiceConfig config, ILogger<GateManager> log)
    {
        _store = store;
        _agent = agent;
        _activity = activity;
        _config = config;
        _devices = devices;
        _log = log;
        _path = Path.Combine(devices.DataDir, "gate.json");
        _state = RulesStore.Load<GateState>(_path) ?? new GateState();
        _agent.Connected += () => _agent.Send(ToAgentMessage());
    }

    public bool Active
    {
        get { lock (_sync) return _state.Active; }
    }

    private static bool IsTimeReason(string reason) => TimeReasons.Contains(reason);

    private static string NewChallenge() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ---- Durum ---------------------------------------------------------------------

    public GateStatus Status()
    {
        bool hasPw, hasRecovery;
        lock (_store.Sync)
        {
            hasPw = _store.Settings.GatePassword is not null || _store.Settings.ParentPin is not null;
            hasRecovery = _store.Settings.RecoveryCode is not null;
        }
        lock (_sync)
            return new GateStatus(_state.Active, _state.Reason, _state.Message, _state.Since,
                _exceptionUntil > DateTimeOffset.UtcNow ? _exceptionUntil : null, hasPw, hasRecovery, _agent.IsConnected);
    }

    public AgentMessage ToAgentMessage()
    {
        bool hasPw;
        lock (_store.Sync) hasPw = _store.Settings.GatePassword is not null || _store.Settings.ParentPin is not null ||
                                   _store.Settings.RecoveryCode is not null;
        lock (_sync)
        {
            string qr = JsonSerializer.Serialize(new
            {
                t = "pc-gate",
                c = _challenge,
                n = Environment.MachineName,
                h = Net.LanAddress(),
                p = _config.Port,
            });
            return new AgentMessage
            {
                Type = "gate",
                Ok = _state.Active,
                Reason = _state.Reason,
                Message = _state.Message,
                Qr = _state.Active ? qr : null,
                HasPassword = hasPw,
                Mode = _state.Mode,
                Note = string.Join("  ·  ", new[] { Net.LanAddress() is string lan ? $"IP {lan}" : L.T("Ağ bağlantısı yok", "No network connection"),
                                                   Net.TailscaleAddress() is string ts ? $"Tailscale {ts}" : null,
                                                   Net.UsbAddress() is not null ? L.T("Telefon USB kabloyla bağlı", "Phone connected by USB cable") : null }
                                               .Where(x => x is not null)),
            };
        }
    }

    // ---- Kapıyı göster / kaldır -------------------------------------------------------

    /// <summary>Kural motorundan: süreye bağlı kapı bu ölçümde de gerekli.</summary>
    public void RequestTimeGate(string reason, string message)
    {
        lock (_sync) _timeGateRequested = true;
        Engage(reason, message);
    }

    /// <summary>Ölçüm sonu: süreye bağlı kapı artık istenmiyorsa kaldır.</summary>
    public void EndTick()
    {
        bool release;
        lock (_sync)
        {
            release = _state.Active && IsTimeReason(_state.Reason) && !_timeGateRequested;
            _timeGateRequested = false;
        }
        if (release) Release("time-ended", L.T("Kullanım izni başladı", "Usage time started"), grantException: false);
    }

    /// <param name="mode">Kilitleme modu; verilmezse ayarlardaki varsayılan.</param>
    public void Engage(string reason, string message, string? mode = null)
    {
        string effectiveMode;
        lock (_store.Sync) effectiveMode = mode is not null && Settings.IsLockMode(mode) ? mode : _store.Settings.LockMode;
        bool newlyActive;
        lock (_sync)
        {
            newlyActive = !_state.Active;
            if (IsTimeReason(reason) && _exceptionUntil > DateTimeOffset.UtcNow) return;  // onaylı istisna sürüyor
            if (_state.Active)
            {
                // Onay gerektiren kapı, süreye bağlı kapıdan önceliklidir.
                if (!IsTimeReason(_state.Reason) && IsTimeReason(reason)) return;
                if (_state.Reason == reason && _state.Message == message) return;
            }
            bool wasActive = _state.Active;
            _state.Active = true;
            _state.Reason = reason;
            _state.Message = message;
            if (!wasActive)
            {
                _state.Since = DateTimeOffset.UtcNow;
                _state.Mode = effectiveMode;
                _challenge = NewChallenge();
            }
            Save();
            if (!wasActive) _activity.Add("gate-closed", L.T($"Kapı ekranı: {message}", $"Gate screen: {message}"), $"{reason}, {effectiveMode}");
        }
        if (newlyActive) ApplyLockMode(effectiveMode);
        SetTaskManagerPolicy(disable: true);
        _agent.Send(ToAgentMessage());
        _agent.EnsureRunning(fast: true);
    }

    /// <param name="grantException">Süreye bağlı kapıda onay verildiyse istisna süresi tanı.</param>
    public void Release(string method, string detail, bool grantException = true, int? exceptionMinutes = null)
    {
        lock (_sync)
        {
            if (!_state.Active) return;
            if (grantException && IsTimeReason(_state.Reason))
            {
                _exceptionUntil = DateTimeOffset.UtcNow.AddMinutes(Math.Clamp(exceptionMinutes ?? 30, 5, 240));
                _exceptionWarned = false;
            }
            _state.Active = false;
            _failures = 0;
            Save();
            _activity.Add("gate-opened", L.T($"Kapı ekranı açıldı: {detail}", $"Gate screen opened: {detail}"), method);
        }
        ResumeSuspended();
        SetTaskManagerPolicy(disable: false);
        _agent.Send(ToAgentMessage());
    }

    /// <summary>Telefondan onay. QR ile geldiyse meydan okuma (challenge) eşleşmeli.</summary>
    public (bool Ok, string Message) Approve(string? challenge, int? minutes, string by)
    {
        lock (_sync)
        {
            if (!_state.Active) return (true, L.T("Bilgisayar zaten açık.", "The computer is already open."));
            if (challenge is not null && !CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.UTF8.GetBytes(challenge), System.Text.Encoding.UTF8.GetBytes(_challenge)))
                return (false, L.T("QR kodu geçersiz veya süresi dolmuş. Bilgisayar ekranındaki güncel QR'ı okutun.", "The QR code is invalid or expired. Scan the current code on the computer screen."));
        }
        Release(challenge is null ? "phone" : "phone-qr", L.T($"{by} onayladı", $"approved by {by}"), exceptionMinutes: minutes);
        return (true, L.T("Bilgisayar açıldı.", "The computer is open."));
    }

    /// <summary>Kapı ekranında girilen şifre: açma şifresi, ebeveyn PIN'i veya tek kullanımlık kurtarma kodu.</summary>
    public AgentMessage TryPassword(string input)
    {
        lock (_sync)
        {
            if (!_state.Active) return Result(true, null);
            if (_lockedUntil > DateTimeOffset.UtcNow)
                { double wait = Math.Ceiling((_lockedUntil - DateTimeOffset.UtcNow).TotalMinutes); return Result(false, L.T($"Çok fazla hatalı deneme. {wait} dakika bekleyin.", $"Too many wrong attempts. Wait {wait} minutes.")); }
        }

        PasswordHash? gate, parent, recovery;
        lock (_store.Sync)
        {
            gate = _store.Settings.GatePassword;
            parent = _store.Settings.ParentPin;
            recovery = _store.Settings.RecoveryCode;
        }
        if (gate is null && parent is null && recovery is null)
            return Result(false, L.T("Bu bilgisayarda açma şifresi tanımlı değil. Telefondan onay verin.", "No unlock password is set on this computer. Approve from the phone."));

        string? method = null;
        if (gate?.Verify(input) == true) method = "password";
        else if (parent?.Verify(input) == true) method = "parent-pin";
        else if (recovery is not null && RecoveryCodes.LooksLikeCode(input) && recovery.Verify(RecoveryCodes.Normalize(input)))
        {
            method = "recovery-code";
            lock (_store.Sync)
            {
                _store.Settings.RecoveryCode = null;  // tek kullanımlık
                _store.SaveSettings();
            }
        }

        if (method is not null)
        {
            Release(method, method switch
            {
                "recovery-code" => L.T("kurtarma kodu kullanıldı (yeni kod oluşturun)", "recovery code used (create a new one)"),
                "parent-pin" => L.T("ebeveyn PIN'i", "parent PIN"),
                _ => L.T("açma şifresi", "unlock password"),
            });
            return Result(true, method == "recovery-code" ? L.T("Kurtarma kodu kullanıldı. Telefondan yeni bir kod oluşturun.", "Recovery code used. Create a new one from the phone.") : null);
        }

        lock (_sync)
        {
            _failures++;
            _activity.Add("gate-password-fail", L.T($"Kapı ekranında yanlış şifre ({_failures}/{MaxAttempts})", $"Wrong password on the gate screen ({_failures}/{MaxAttempts})"));
            if (_failures >= MaxAttempts)
            {
                _failures = 0;
                _lockedUntil = DateTimeOffset.UtcNow + LockoutDuration;
                return Result(false, L.T($"Çok fazla hatalı deneme. {LockoutDuration.TotalMinutes:0} dakika bekleyin.", $"Too many wrong attempts. Wait {LockoutDuration.TotalMinutes:0} minutes."));
            }
            return Result(false, L.T("Şifre yanlış.", "Wrong password."), MaxAttempts - _failures);
        }
    }

    private static AgentMessage Result(bool ok, string? message, int? attemptsLeft = null) =>
        new() { Type = "gate-result", Ok = ok, Message = message, AttemptsLeft = attemptsLeft };

    /// <summary>Telefondan kapatma / yeniden başlatma: ayar açıksa sonraki açılışta onay istenir.</summary>
    public void MarkRemoteShutdown()
    {
        bool require;
        lock (_store.Sync) require = _store.Settings.RequireApprovalAfterRemoteShutdown;
        if (!require) return;
        lock (_sync)
        {
            _state.PendingNextLogon = true;
            Save();
        }
    }

    // ---- Döngü -----------------------------------------------------------------------

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!Active) SetTaskManagerPolicy(disable: false);  // önceki çökmeden kalan politikayı temizle
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { Tick(); }
                catch (Exception ex) { _log.LogWarning(ex, "Gate check failed"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Tick()
    {
        var now = DateTimeOffset.UtcNow;

        // Yeni oturum açılışı (açılış / yeniden başlatma / çıkış-giriş).
        long? logon = Session.ConsoleLogonTime();
        if (logon is not null && logon != _state.LastLogonTime)
        {
            // Every sign-in needs the phone's OK (once a phone is paired, so a fresh install can't lock you out).
            // Exempt accounts (e.g. the parent's) skip it.
            bool atLogon;
            string? user = Session.ConsoleUserSid();
            lock (_store.Sync) atLogon = _store.Settings.RequireApprovalAtLogon && !_store.Rules.IsExempt(user);
            atLogon &= _devices.List().Count > 0;
            bool pending;
            lock (_sync)
            {
                pending = _state.PendingNextLogon;
                _state.LastLogonTime = logon;
                _state.PendingNextLogon = false;
                Save();
            }
            if (atLogon || pending)
                Engage("logon", pending
                    ? L.T("Bilgisayar telefondan kapatılmıştı. Kullanmak için onay verin.", "The computer was shut down from the phone. Approve to use it.")
                    : L.T("Bilgisayarı kullanmak için telefondan onay verin.", "Approve on the phone to use this computer."));
        }

        if (Active)
        {
            // Ajan yoksa (kapatıldıysa) hemen yeniden başlat; uzun sürerse Windows'u kilitle.
            if (_agent.IsConnected)
            {
                _agentMissingSince = DateTimeOffset.MaxValue;
            }
            else
            {
                if (_agentMissingSince == DateTimeOffset.MaxValue) _agentMissingSince = now;
                _agent.EnsureRunning(fast: true);
                if (now - _agentMissingSince > AgentGrace && now - _lastFallbackLock > TimeSpan.FromSeconds(10) &&
                    Session.IsConsoleLocked() == false)
                {
                    _lastFallbackLock = now;
                    try { Session.LockConsole(); }
                    catch (Exception ex) { _log.LogDebug(ex, "Fallback lock failed"); }
                }
            }
            if (_policySid is null) SetTaskManagerPolicy(disable: true);
        }

        // İstisna bitmek üzere.
        if (_exceptionUntil is DateTimeOffset ex2 && !_exceptionWarned && ex2 - now < TimeSpan.FromMinutes(5) && ex2 > now)
        {
            _exceptionWarned = true;
            { double left = Math.Ceiling((ex2 - now).TotalMinutes); _agent.Notify(L.T("Ek izin bitiyor", "Extra time ending"), L.T($"Verilen izin {left} dakika sonra bitecek.", $"The extra time ends in {left} minutes.")); }
        }

        // Widget açıksa kalan süreleri her 30 sn'de gönder.
        bool widget;
        lock (_store.Sync) widget = _store.Settings.ShowWidget;
        if (widget && _agent.IsConnected && now - _lastWidgetPush > TimeSpan.FromSeconds(30))
        {
            _lastWidgetPush = now;
            _agent.PushStatus();
        }
    }

    /// <summary>"close": kullanıcı uygulamalarını kapatır; "suspend": dondurur (kapı kalkınca devam eder).</summary>
    private void ApplyLockMode(string mode)
    {
        if (mode == "input") return;  // ekran, giriş ve sesi ajan engeller
        var pids = SessionProcesses.UserAppPids();
        if (mode == "close")
        {
            int n = SessionProcesses.KillPids(pids);
            _activity.Add("gate-mode", L.T($"Kilitlenirken {n} uygulama kapatıldı", $"{n} apps closed when locking"), "close");
            return;
        }
        var suspended = pids.Where(SessionProcesses.Suspend).ToList();
        lock (_sync)
        {
            _state.SuspendedPids = suspended;
            Save();
        }
        _activity.Add("gate-mode", L.T($"Kilitlenirken {suspended.Count} uygulama donduruldu", $"{suspended.Count} apps paused when locking"), "suspend");
    }

    private void ResumeSuspended()
    {
        List<int> pids;
        lock (_sync)
        {
            pids = _state.SuspendedPids;
            _state.SuspendedPids = new();
            Save();
        }
        foreach (int pid in pids) SessionProcesses.Resume(pid);
    }

    private void Save()
    {
        try { RulesStore.Save(_path, _state); }
        catch (IOException ex) { _log.LogWarning(ex, "Could not write gate.json"); }
    }

    /// <summary>Kapı açıkken kullanıcının Görev Yöneticisi'ni kapatır (yalnızca SYSTEM olarak).</summary>
    private void SetTaskManagerPolicy(bool disable)
    {
        if (!Session.IsSystem()) return;
        try
        {
            string? sid = disable ? Session.ConsoleUserSid() : _policySid ?? Session.ConsoleUserSid();
            if (sid is null) return;
            using var key = Registry.Users.CreateSubKey($@"{sid}\Software\Microsoft\Windows\CurrentVersion\Policies\System");
            if (disable)
            {
                key.SetValue("DisableTaskMgr", 1, RegistryValueKind.DWord);
                _policySid = sid;
            }
            else
            {
                key.DeleteValue("DisableTaskMgr", throwOnMissingValue: false);
                _policySid = null;
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Could not set the Task Manager policy");
        }
    }
}
