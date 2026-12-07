using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace PhoneControl;

/// <summary>
/// Servis tarafı: kullanıcı oturumundaki ajanla named pipe üzerinden konuşur, ajanı çalışır tutar.
/// Şifre doğrulaması her zaman serviste yapılır; ajan yalnızca girilen metni iletir. Bu yüzden
/// sahte bir ajan şifre kontrolünü atlatamaz. Bağlanan sürecin exe yolu da kontrol edilir.
/// </summary>
public sealed class AgentHost : BackgroundService
{
    private static readonly TimeSpan RelaunchInterval = TimeSpan.FromSeconds(15);

    private readonly IServiceProvider _services;
    private readonly ActivityLog _activity;
    private readonly RulesStore _store;
    private readonly ServiceConfig _config;
    private readonly ILogger<AgentHost> _log;
    private PipeOutbox? _outbox;
    private DateTimeOffset _lastLaunch = DateTimeOffset.MinValue;

    public AgentHost(IServiceProvider services, ActivityLog activity, RulesStore store, ServiceConfig config,
                     ILogger<AgentHost> log)
    {
        _services = services;
        _activity = activity;
        _store = store;
        _config = config;
        _log = log;
        _activity.RequestResolved += r => Notify(
            r.Status == "approved" ? L.T("Ek süre onaylandı", "Extra time approved") : L.T("Ek süre isteği reddedildi", "Extra time request declined"),
            r.Status == "approved" ? L.T($"{r.TargetName}: +{r.Minutes} dakika.", $"{r.TargetName}: +{r.Minutes} minutes.")
                                   : L.T($"{r.TargetName} için istek reddedildi.", $"The request for {r.TargetName} was declined."));
    }

    // Watchdog: the agent answers "ping" from its UI thread. No answer for a while means the
    // window thread is stuck; the agent is killed and started again.
    private static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PongTimeout = TimeSpan.FromSeconds(45);
    private long _lastPongTicks;

    public bool IsConnected => Volatile.Read(ref _outbox) is not null;

    /// <summary>Ajan bağlandığında (kapı durumu gibi güncel durumu göndermek için).</summary>
    public event Action? Connected;

    private ProcessGate Gate => _services.GetRequiredService<ProcessGate>();
    private GateManager Doors => _services.GetRequiredService<GateManager>();

    /// <summary>Widget ve kalan süre penceresi için güncel durumu gönderir.</summary>
    public void PushStatus() =>
        Send(new AgentMessage { Type = "status", Data = JsonSerializer.SerializeToElement(BuildStatus(), Protocol.Json) });

    /// <summary>Tema ayarını ajana bildirir.</summary>
    public void PushTheme()
    {
        string theme;
        lock (_store.Sync) theme = _store.Settings.Theme;
        Send(new AgentMessage { Type = "theme", Theme = theme });
    }

    /// <summary>Dil ayarını ajana bildirir.</summary>
    public void PushLanguage()
    {
        string language;
        lock (_store.Sync) language = _store.Settings.Language;
        Send(new AgentMessage { Type = "language", Language = language });
    }

    /// <summary>Widget ayarını ajana bildirir.</summary>
    public void PushWidget()
    {
        bool show;
        lock (_store.Sync) show = _store.Settings.ShowWidget;
        Send(new AgentMessage { Type = "widget", Ok = show });
        if (show) PushStatus();
    }

    /// <summary>
    /// Mesajı gönderim kuyruğuna ekler; hiçbir zaman beklemez. Ajan aynı anda yazarken
    /// senkron yazma iki tarafı da kilitliyordu.
    /// </summary>
    public bool Send(AgentMessage msg) => Volatile.Read(ref _outbox)?.Post(msg.ToLine()) ?? false;

    /// <summary>Ajan bağlıysa şık bildirim, değilse Windows mesaj kutusu.</summary>
    public void Notify(string title, string message)
    {
        if (!Send(new AgentMessage { Type = "notify", Title = title, Message = message }))
            SessionProcesses.Notify(title, message);
    }

    /// <summary>Kullanıcı oturumu varsa ve ajan bağlı değilse ajanı başlatır.</summary>
    /// <param name="fast">Kapı ekranı açıkken: ajan kapatıldıysa 2 sn içinde yeniden başlat.</param>
    public void EnsureRunning(bool fast = false)
    {
        if (!_config.AgentAutoStart || IsConnected) return;
        if (DateTimeOffset.UtcNow - _lastLaunch < (fast ? TimeSpan.FromSeconds(2) : RelaunchInterval)) return;
        if (Session.IsConsoleLocked() is null) return;  // oturum açılmamış
        _lastLaunch = DateTimeOffset.UtcNow;
        try
        {
            if (Session.LaunchInConsoleSession("agent")) _log.LogInformation("Agent started");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not start the agent");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(ct);
                if (!IsTrustedClient(pipe))
                {
                    _log.LogWarning("An unknown process tried to connect to the agent pipe");
                    pipe.Disconnect();
                    continue;
                }
                await ServeAsync(pipe, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Agent connection lost");
                await Task.Delay(1000, ct).ContinueWith(_ => { });
            }
            finally
            {
                Interlocked.Exchange(ref _outbox, null)?.Complete();
                Gate.OnAgentDisconnected();
                pipe?.Dispose();
            }
        }
    }

    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        // Servis dışarıdan (dev "serve") çalışıyorsa kendi kullanıcısı da sahip olmalı.
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!,
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(AgentMessage.PipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, security);
    }

    private bool IsTrustedClient(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint pid)) return false;
        string? path = ProcInfoProvider.QueryPath((int)pid);
        return path is not null && string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        Volatile.Write(ref _outbox, new PipeOutbox(pipe, ct));
        _log.LogInformation("Agent connected");
        try
        {
            PushLanguage();
            PushTheme();
            Connected?.Invoke();
            PushWidget();
        }
        catch (Exception ex) { _log.LogDebug(ex, "Could not send initial state to the agent"); }

        GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint clientPid);
        Interlocked.Exchange(ref _lastPongTicks, Environment.TickCount64);
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = Task.Run(() => WatchdogAsync((int)clientPid, watch.Token), watch.Token);
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                string? line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                var msg = AgentMessage.FromLine(line);
                if (msg is null) continue;
                if (msg.Type == "pong")
                {
                    Interlocked.Exchange(ref _lastPongTicks, Environment.TickCount64);
                    continue;
                }
                _ = Task.Run(() => HandleAsync(msg), ct);
            }
        }
        finally
        {
            watch.Cancel();
        }
    }

    private async Task WatchdogAsync(int pid, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(PingEvery, ct);
                Send(new AgentMessage { Type = "ping" });
                long silentMs = Environment.TickCount64 - Interlocked.Read(ref _lastPongTicks);
                if (silentMs < PongTimeout.TotalMilliseconds) continue;

                _log.LogWarning("Agent (pid {Pid}) stopped responding for {Sec:0} s; restarting it", pid, silentMs / 1000.0);
                _activity.Add("agent-restarted", L.T("Pock penceresi yanıt vermediği için yeniden başlatıldı.",
                                                     "The Pock window stopped responding and was restarted."));
                try
                {
                    using var p = System.Diagnostics.Process.GetProcessById(pid);
                    p.Kill();
                }
                catch (Exception ex) { _log.LogWarning(ex, "Could not stop the agent"); }
                _lastLaunch = DateTimeOffset.MinValue;
                return;
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task HandleAsync(AgentMessage msg)
    {
        try
        {
            switch (msg.Type)
            {
                case "password" when msg.Id is not null:
                    Send(Gate.HandlePassword(msg.Id, msg.Password ?? ""));
                    break;
                case "cancel" when msg.Id is not null:
                    Gate.HandleCancel(msg.Id);
                    break;
                case "status-request":
                    PushStatus();
                    break;
                case "gate-password":
                    Send(Doors.TryPassword(msg.Password ?? ""));
                    break;
                case "gate-request":
                    if (Doors.Active)
                    {
                        _activity.AddRequest(TimeRequest.GateTarget, L.T("Bilgisayarın açılması", "Unlocking the computer"), 0,
                            msg.Note?.Trim() is { Length: > 0 } gn ? gn[..Math.Min(gn.Length, 200)] : null, kind: "unlock");
                        Notify(L.T("İstek gönderildi", "Request sent"), L.T("Açma isteğiniz telefona iletildi. Telefonda Pock uygulamasını açın.", "Your unlock request was sent to the phone. Open the Pock app on the phone."));
                    }
                    break;
                case "time-request" when msg.Minutes is int minutes and > 0 and <= 240:
                    string target = msg.Target ?? Usage.ScreenKey;
                    string name;
                    lock (_store.Sync) name = target == Usage.ScreenKey ? L.T("Ekran süresi", "Screen time") : _store.Rules.FindGroup(target)?.Name ?? "?";
                    _activity.AddRequest(target, name, minutes, msg.Note?.Trim() is { Length: > 0 } n ? n[..Math.Min(n.Length, 200)] : null);
                    Notify(L.T("İstek gönderildi", "Request sent"), L.T("Ek süre isteğiniz telefona iletildi.", "Your request for more time was sent to the phone."));
                    break;
                case "main-status" or "pair-create" or "recovery-create" or "apk-share" or "revoke-device"
                     or "update-check" or "update-install":
                    Send(await HandleMainWindowAsync(msg));
                    break;
                case "log" when msg.Message is not null:
                    _log.LogWarning("Agent: {Text}", msg.Message.Length > 4000 ? msg.Message[..4000] : msg.Message);
                    break;
                case "language-set" or "diagnostics":
                    Send(await HandleMainWindowAsync(msg));
                    break;
                case "ble-request" when msg.Id is not null && msg.Body is not null:
                    var processor = _services.GetRequiredService<CommandProcessor>();
                    string response = await processor.ProcessFramedAsync(msg.Body, Transport.Bluetooth, "bluetooth");
                    Send(new AgentMessage { Type = "ble-response", Id = msg.Id, Body = response });
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Agent message failed: {Type}", msg.Type);
        }
    }

    // ---- Bilgisayardaki "Pock" ana penceresi -----------------------------------------

    public sealed record DeviceView(string Id, string Name, DateTimeOffset Created, bool AllowUnlock, bool AllowPower, bool AllowManage);
    public sealed record MainStatus(string Version, string Machine, string? Lan, string? Tailscale, int Port,
        List<DeviceView> Devices, GateStatus Gate, UpdateStatus Update, bool HasProtection, bool HasRecoveryCode,
        string Theme, string LockMode, bool ShowWidget, bool ApkAvailable, string Language = "system");

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _apkTokens = new();
    private int _mainFailures;
    private DateTimeOffset _mainLockedUntil;

    public static string ApkPath => Path.Combine(AppContext.BaseDirectory, "Pock.apk");

    public bool IsValidApkToken(string token) =>
        _apkTokens.TryGetValue(token, out var until) && until > DateTimeOffset.UtcNow;

    /// <summary>
    /// Ana penceredeki hassas işlemler (yeni telefon eşleştirme, kurtarma kodu, cihaz kaldırma):
    /// eşleşmiş telefon varsa ebeveyn PIN'i veya açma şifresi gerekir. Böylece bilgisayarı kullanan
    /// biri (ör. çocuk) kendi telefonunu ekleyemez.
    /// </summary>
    private string? CheckProtection(string? password)
    {
        var devices = _services.GetRequiredService<DeviceStore>();
        if (devices.List().Count == 0) return null;  // ilk kurulum
        if (_mainLockedUntil > DateTimeOffset.UtcNow) return L.T("Çok fazla hatalı deneme. Birkaç dakika sonra tekrar deneyin.", "Too many wrong attempts. Try again in a few minutes.");
        PasswordHash? parent, gate;
        lock (_store.Sync)
        {
            parent = _store.Settings.ParentPin;
            gate = _store.Settings.GatePassword;
        }
        if (parent is null && gate is null)
            return L.T("Bu işlem için önce telefondan ebeveyn PIN'i veya bilgisayar açma şifresi belirleyin.", "Set a parent PIN or unlock password from the phone first.");
        if (!string.IsNullOrEmpty(password) && (parent?.Verify(password) == true || gate?.Verify(password) == true))
        {
            _mainFailures = 0;
            return null;
        }
        if (++_mainFailures >= 5)
        {
            _mainFailures = 0;
            _mainLockedUntil = DateTimeOffset.UtcNow.AddMinutes(5);
        }
        _activity.Add("main-password-fail", L.T("Bilgisayardaki pencerede yanlış PIN", "Wrong PIN in the Pock window on the computer"));
        return string.IsNullOrEmpty(password) ? L.T("Ebeveyn PIN'i veya açma şifresi gerekli.", "Parent PIN or unlock password required.") : L.T("PIN yanlış.", "Wrong PIN.");
    }

    private async Task<AgentMessage> HandleMainWindowAsync(AgentMessage msg)
    {
        var devices = _services.GetRequiredService<DeviceStore>();
        var updater = _services.GetRequiredService<Updater>();
        AgentMessage Reply(bool ok, string? message = null, string? body = null, object? data = null) => new()
        {
            Type = msg.Type + "-result",
            Id = msg.Id,
            Ok = ok,
            Message = message,
            Body = body,
            Data = data is null ? null : JsonSerializer.SerializeToElement(data, Protocol.Json),
        };

        switch (msg.Type)
        {
            case "main-status":
            {
                bool hasProtection, hasRecovery, widget;
                string theme, mode, language;
                lock (_store.Sync)
                {
                    var s = _store.Settings;
                    hasProtection = s.ParentPin is not null || s.GatePassword is not null;
                    hasRecovery = s.RecoveryCode is not null;
                    theme = s.Theme;
                    mode = s.LockMode;
                    widget = s.ShowWidget;
                    language = s.Language;
                }
                var list = devices.List().Select(d => new DeviceView(d.Id, d.Name, d.Created, d.AllowUnlock, d.AllowPower, d.AllowManage)).ToList();
                return Reply(true, data: new MainStatus(Updater.CurrentVersion, Environment.MachineName, Net.LanAddress(),
                    Net.TailscaleAddress(), _config.Port, list, Doors.Status(), updater.Status(), hasProtection, hasRecovery,
                    theme, mode, widget, File.Exists(ApkPath), language));
            }
            case "pair-create":
            {
                if (CheckProtection(msg.Password) is string err) return Reply(false, err);
                string name = string.IsNullOrWhiteSpace(msg.Title) ? "Telefon" : msg.Title.Trim()[..Math.Min(msg.Title.Trim().Length, 40)];
                var (device, payload) = Pairing.Create(devices, _config, name);
                _activity.Add("pair", L.T($"Yeni telefon eşleştirildi: {device.Name}", $"New phone paired: {device.Name}"), L.T("bilgisayardan", "from the computer"));
                return Reply(true, body: payload);
            }
            case "recovery-create":
            {
                if (CheckProtection(msg.Password) is string err) return Reply(false, err);
                string code = RecoveryCodes.Generate();
                lock (_store.Sync)
                {
                    _store.Settings.RecoveryCode = PasswordHash.Create(RecoveryCodes.Normalize(code));
                    _store.SaveSettings();
                }
                _activity.Add("recovery-code", L.T("Bilgisayardan yeni kurtarma kodu oluşturuldu", "New recovery code created on the computer"));
                return Reply(true, body: code);
            }
            case "revoke-device" when msg.Target is not null:
            {
                if (CheckProtection(msg.Password) is string err) return Reply(false, err);
                bool removed = devices.Remove(msg.Target);
                if (removed) _activity.Add("pair", L.T("Telefon eşleşmesi kaldırıldı", "Phone removed"), L.T("bilgisayardan", "from the computer"));
                return Reply(removed, removed ? L.T("Telefonun erişimi kaldırıldı.", "The phone no longer has access.") : L.T("Cihaz bulunamadı.", "Device not found."));
            }
            case "apk-share":
            {
                if (!File.Exists(ApkPath)) return Reply(false, L.T("Telefon uygulaması bu kurulumda yok.", "This installation doesn't include the phone app."));
                string? lan = Net.LanAddress();
                if (lan is null) return Reply(false, L.T("Bilgisayar bir ağa bağlı değil.", "The computer isn't connected to a network."));
                string token = RuleIds.New() + RuleIds.New();
                foreach (var t in _apkTokens.Where(t => t.Value < DateTimeOffset.UtcNow).ToList()) _apkTokens.TryRemove(t.Key, out _);
                _apkTokens[token] = DateTimeOffset.UtcNow.AddMinutes(15);
                return Reply(true, body: $"http://{lan}:{_config.Port}/download/{token}/Pock.apk");
            }
            case "update-check":
                return Reply(true, data: await updater.CheckAsync());
            case "update-install":
            {
                var (ok, message) = await updater.InstallAsync();
                return Reply(ok, message, data: updater.Status());
            }
            case "language-set" when L.IsLanguage(msg.Language):
            {
                lock (_store.Sync)
                {
                    _store.Settings.Language = msg.Language!;
                    _store.SaveSettings();
                }
                L.Setting = msg.Language!;
                PushLanguage();
                Send(Doors.ToAgentMessage());
                return Reply(true);
            }
            case "diagnostics":
            {
                var devicesCount = devices.List().Count;
                byte[] zip = Diagnostics.BuildZip(_services.GetRequiredService<DeviceStore>().DataDir, _store,
                    $"Paired phones: {devicesCount}{Environment.NewLine}Agent connected: {IsConnected}{Environment.NewLine}" +
                    $"Gate: {JsonSerializer.Serialize(Doors.Status(), Protocol.Json)}{Environment.NewLine}" +
                    $"Instant app detection: {Gate.InstantDetection}");
                return Reply(true, body: Convert.ToBase64String(zip));
            }
        }
        return Reply(false, L.T("Bilinmeyen istek.", "Unknown request."));
    }

    public AgentStatus BuildStatus()
    {
        var now = Clock.UtcNow;
        var local = Clock.ToLocal(now);
        lock (_store.Sync)
        {
            var rules = _store.Rules;
            var usage = _store.Usage;
            bool today = usage.Date == Engine.DateKey(now);
            string? user = _store.ActiveUser;
            bool exempt = rules.IsExempt(user);
            var st = exempt ? new ScreenTimeRule() : rules.ScreenTimeFor(user);
            double used = today ? usage.ScreenSec : 0;
            double? screen = st.Enabled && st.DailyLimitMin is int sl
                ? Math.Max(0, (sl + (today ? usage.Bonus(Usage.ScreenKey) : 0)) * 60.0 - used)
                : null;

            // Kullanım saati bitişi: şu anki izin aralığının sonu (en fazla 24 saat ileri bakılır).
            string? hoursEnd = null;
            double? hoursRemaining = null;
            if (st.AllowedHours.Count > 0 && st.AllowedHours.Any(w => w.Contains(local)))
            {
                var t = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0);
                for (int m = 1; m <= 24 * 60; m++)
                {
                    if (st.AllowedHours.Any(w => w.Contains(t.AddMinutes(m)))) continue;
                    var end = t.AddMinutes(m);
                    hoursEnd = end.ToString("HH:mm");
                    hoursRemaining = (end - local).TotalSeconds;
                    break;
                }
            }

            var targets = new List<AgentTarget>();
            foreach (var g in rules.Groups.Where(g => g.Enabled && !exempt && g.AppliesTo(user)))
            {
                double? limit = g.HasLimit ? (g.DailyLimitMin!.Value + (today ? usage.Bonus(g.Id) : 0)) * 60.0 : null;
                if (g.Single || g.LimitMode != "each")
                {
                    var first = g.Apps.FirstOrDefault();
                    double gUsed = today ? usage.Group(g.Id) : 0;
                    double? rem = limit is double l ? Math.Max(0, l - gUsed) : null;
                    targets.Add(new AgentTarget(g.Id, g.Name, g.Single ? "app" : "group", gUsed, limit, rem,
                        first is null ? null : Engine.BlockReason(g, first, usage, now)));
                }
                else
                {
                    foreach (var a in g.Apps)
                    {
                        double aUsed = today ? usage.App(a.Exe) : 0;
                        double? rem = limit is double l ? Math.Max(0, l - aUsed) : null;
                        targets.Add(new AgentTarget(g.Id, $"{a.DisplayName} ({g.Name})", "app", aUsed, limit, rem,
                            Engine.BlockReason(g, a, usage, now)));
                    }
                }
            }
            return new AgentStatus(used, screen, hoursEnd, hoursRemaining, targets);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientProcessId);
}
