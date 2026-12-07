using System.Management;

namespace PhoneControl;

/// <summary>
/// Uygulama açılışlarını anında yakalar (WMI Win32_ProcessStartTrace) ve:
///  - engelli / süresi dolmuş / saat dışı uygulamaları hemen kapatır,
///  - şifreli gruplardaki uygulamaları dondurur, ajana şifre penceresi açtırır;
///    doğru şifrede devam ettirir, yanlışta / iptalde / zaman aşımında kapatır.
/// Bir grubun şifresi oturum boyunca bir kez sorulur. Ajan yoksa şifreli uygulama açılmaz (fail-closed).
/// </summary>
public sealed class ProcessGate : IDisposable
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PromptTimeout = TimeSpan.FromMinutes(2);

    private sealed class Pending
    {
        public required string Id;
        public required string GroupId;
        public required string GroupName;
        public readonly HashSet<int> Pids = new();
        public DateTimeOffset Created = DateTimeOffset.UtcNow;
    }

    private sealed class Failures
    {
        public int Count;
        public DateTimeOffset LockedUntil;
    }

    private readonly RulesStore _store;
    private readonly AgentHost _agent;
    private readonly ActivityLog _activity;
    private readonly ILogger<ProcessGate> _log;
    private readonly object _sync = new();
    private readonly HashSet<string> _unlocked = new();
    private readonly Dictionary<string, Pending> _pending = new();
    private readonly Dictionary<string, Failures> _failures = new();
    private readonly Dictionary<string, DateTimeOffset> _lastNotice = new();
    private uint? _session;
    private bool? _lastLocked;
    private ManagementEventWatcher? _watcher;

    public ProcessGate(RulesStore store, AgentHost agent, ActivityLog activity, ILogger<ProcessGate> log)
    {
        _store = store;
        _agent = agent;
        _activity = activity;
        _log = log;
    }

    public bool InstantDetection => _watcher is not null;

    public void Start()
    {
        try
        {
            _watcher = new ManagementEventWatcher(new WqlEventQuery(
                "SELECT ProcessID, ProcessName, SessionID FROM Win32_ProcessStartTrace"));
            _watcher.EventArrived += (_, e) =>
            {
                try
                {
                    int pid = Convert.ToInt32(e.NewEvent["ProcessID"]);
                    uint sid = Convert.ToUInt32(e.NewEvent["SessionID"]);
                    string name = e.NewEvent["ProcessName"]?.ToString() ?? "";
                    if (SessionProcesses.ConsoleSessionId() != sid) return;
                    Evaluate([ProcInfoProvider.Describe(pid, name)], enforceBlocks: true);
                }
                catch (Exception ex)
                {
                    _log.LogDebug(ex, "Process start event failed");
                }
            };
            _watcher.Start();
            _log.LogInformation("Instant app detection on (WMI)");
        }
        catch (Exception ex)
        {
            // Yönetici olmadan (geliştirme) çalışmaz; 5 sn'lik tarama devam eder.
            _log.LogWarning("Instant detection unavailable, falling back to polling: {Message}", ex.Message);
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    public IReadOnlyCollection<string> UnlockedGroups()
    {
        lock (_sync) return _unlocked.ToList();
    }

    /// <summary>Periyodik tarama: oturum / kilit değişimleri, zaman aşımları ve kaçırılan açılışlar.</summary>
    public void Sweep(Snapshot snap)
    {
        uint? sid = SessionProcesses.ConsoleSessionId();
        bool relockOnLock;
        lock (_store.Sync) relockOnLock = _store.Settings.RelockOnScreenLock;

        lock (_sync)
        {
            if (sid != _session)
            {
                _unlocked.Clear();  // farklı / yeni oturum
                _session = sid;
            }
            if (relockOnLock && snap.Locked == true && _lastLocked == false) _unlocked.Clear();
            _lastLocked = snap.Locked;

            foreach (var p in _pending.Values.Where(p => DateTimeOffset.UtcNow - p.Created > PromptTimeout).ToList())
            {
                _agent.Send(new AgentMessage { Type = "prompt-close", Id = p.Id });
                KillPending(p, L.T("şifre zaman aşımı", "password timed out"));
            }
        }
        // Engel / süre kapatmalarını periyodik taramada Engine yapar; burada yalnızca şifre kapısı.
        Evaluate(snap.Procs, enforceBlocks: false);
    }

    private void Evaluate(IEnumerable<ProcInfo> procs, bool enforceBlocks)
    {
        var now = Clock.UtcNow;
        var toKill = new List<(int Pid, string Name, string Reason)>();
        var toGate = new List<(ProcInfo Proc, AppGroup Group)>();

        lock (_store.Sync)
        {
            string? user = _store.ActiveUser;
            if (_store.Rules.IsExempt(user)) return;
            foreach (var p in procs)
            {
                foreach (var g in _store.Rules.Groups.Where(g => g.Enabled && g.AppliesTo(user)))
                {
                    if (g.Match(p) is not AppRef m) continue;
                    if (Engine.BlockReason(g, m, _store.Usage, now) is string reason)
                    {
                        if (enforceBlocks) toKill.Add((p.Pid, m.DisplayName, reason));
                        break;
                    }
                    if (g.Password is not null) toGate.Add((p, g));
                }
            }
        }

        foreach (var (pid, name, reason) in toKill)
        {
            SessionProcesses.KillPids([pid]);
            if (Throttle($"kill|{name}", 60))
            {
                _agent.Notify(L.T("Uygulama kapatıldı", "App closed"), $"{name}: {reason}.");
                _activity.Add("app-blocked", L.T($"{name} kapatıldı: {reason}", $"{name} closed: {reason}"));
            }
        }

        foreach (var (p, g) in toGate) Gate(p, g);
    }

    private void Gate(ProcInfo p, AppGroup g)
    {
        lock (_sync)
        {
            if (_unlocked.Contains(g.Id)) return;
            if (_pending.Values.Any(x => x.Pids.Contains(p.Pid))) return;

            if (_failures.TryGetValue(g.Id, out var f) && f.LockedUntil > DateTimeOffset.UtcNow)
            {
                SessionProcesses.KillPids([p.Pid]);
                int min = (int)Math.Ceiling((f.LockedUntil - DateTimeOffset.UtcNow).TotalMinutes);
                if (Throttle($"lockout|{g.Id}", 30))
                    _agent.Notify(L.T("Çok fazla hatalı deneme", "Too many wrong attempts"), $"{g.Name} {min} dakika sonra tekrar denenebilir.");
                return;
            }

            if (!SessionProcesses.Suspend(p.Pid)) return;  // süreç zaten kapanmış

            var pending = _pending.Values.FirstOrDefault(x => x.GroupId == g.Id);
            if (pending is not null)
            {
                pending.Pids.Add(p.Pid);
                return;
            }

            pending = new Pending { Id = RuleIds.New(), GroupId = g.Id, GroupName = g.Name };
            pending.Pids.Add(p.Pid);
            _pending[pending.Id] = pending;

            bool sent = _agent.Send(new AgentMessage
            {
                Type = "prompt",
                Id = pending.Id,
                Title = g.Single ? g.Name : $"{g.Name} grubu",
                App = g.Apps.FirstOrDefault(a => a.Matches(p))?.DisplayName ?? p.Exe,
            });
            if (!sent)
            {
                KillPending(pending, L.T("şifre penceresi açılamadı", "password window couldn't open"));
                SessionProcesses.Notify(L.T("Şifreli uygulama", "Password-protected app"),
                    L.T($"{g.Name} şifre ile korunuyor, ancak şifre penceresi açılamadı. Birkaç saniye sonra tekrar deneyin.", $"{g.Name} is password protected, but the password window couldn't open. Try again in a few seconds."));
                _agent.EnsureRunning();
            }
        }
    }

    public AgentMessage HandlePassword(string promptId, string password)
    {
        Pending? p;
        AppGroup? g;
        PasswordHash? parent;
        lock (_sync) _pending.TryGetValue(promptId, out p);
        if (p is null) return Result(promptId, false, L.T("Bu istek artık geçerli değil.", "This request is no longer valid."), close: true);

        lock (_store.Sync)
        {
            g = _store.Rules.FindGroup(p.GroupId);
            parent = _store.Settings.ParentPin;
        }

        bool ok = g?.Password?.Verify(password) == true || parent?.Verify(password) == true;
        lock (_sync)
        {
            if (!_pending.ContainsKey(promptId)) return Result(promptId, false, L.T("Bu istek artık geçerli değil.", "This request is no longer valid."), close: true);

            if (ok)
            {
                _unlocked.Add(p.GroupId);
                _failures.Remove(p.GroupId);
                _pending.Remove(promptId);
                foreach (int pid in p.Pids) SessionProcesses.Resume(pid);
                _activity.Add("password-ok", L.T($"{p.GroupName} şifreyle açıldı", $"{p.GroupName} opened with the password"));
                return Result(promptId, true, null, close: true);
            }

            var f = _failures.TryGetValue(p.GroupId, out var existing) ? existing : _failures[p.GroupId] = new Failures();
            f.Count++;
            _activity.Add("password-fail", L.T($"{p.GroupName}: yanlış şifre ({f.Count}/{MaxAttempts})", $"{p.GroupName}: wrong password ({f.Count}/{MaxAttempts})"));
            if (f.Count >= MaxAttempts)
            {
                f.Count = 0;
                f.LockedUntil = DateTimeOffset.UtcNow + LockoutDuration;
                KillPending(p, L.T("çok fazla hatalı deneme", "too many wrong attempts"));
                _activity.Add("password-lockout", $"{p.GroupName}: {LockoutDuration.TotalMinutes:0} dakika kilitlendi");
                return Result(promptId, false, L.T($"Çok fazla hatalı deneme. {LockoutDuration.TotalMinutes:0} dakika bekleyin.", $"Too many wrong attempts. Wait {LockoutDuration.TotalMinutes:0} minutes."), close: true);
            }
            return Result(promptId, false, L.T("Şifre yanlış.", "Wrong password."), close: false, attemptsLeft: MaxAttempts - f.Count);
        }
    }

    public void HandleCancel(string promptId)
    {
        lock (_sync)
        {
            if (_pending.TryGetValue(promptId, out var p)) KillPending(p, L.T("iptal edildi", "cancelled"));
        }
    }

    /// <summary>Ajan koptu: bekleyen şifreli uygulamalar açık kalmaz.</summary>
    public void OnAgentDisconnected()
    {
        lock (_sync)
        {
            foreach (var p in _pending.Values.ToList()) KillPending(p, L.T("şifre penceresi kapandı", "password window closed"));
        }
    }

    /// <summary>Açılmış kilitleri sıfırlar (grup verilmezse hepsi). Açık uygulamalar bir sonraki taramada yeniden sorulur.</summary>
    public void Relock(string? groupId)
    {
        lock (_sync)
        {
            if (groupId is null) _unlocked.Clear();
            else _unlocked.Remove(groupId);
        }
    }

    private void KillPending(Pending p, string reason)
    {
        _pending.Remove(p.Id);
        SessionProcesses.KillPids(p.Pids);
        _log.LogInformation("{Group} closed: {Reason}", p.GroupName, reason);
    }

    private static AgentMessage Result(string id, bool ok, string? message, bool close, int? attemptsLeft = null) =>
        new() { Type = "prompt-result", Id = id, Ok = ok, Message = message, Close = close, AttemptsLeft = attemptsLeft };

    private bool Throttle(string key, double seconds)
    {
        lock (_lastNotice)
        {
            var now = DateTimeOffset.UtcNow;
            if (_lastNotice.TryGetValue(key, out var last) && (now - last).TotalSeconds < seconds) return false;
            _lastNotice[key] = now;
            return true;
        }
    }

    public void Dispose()
    {
        _watcher?.Stop();
        _watcher?.Dispose();
    }
}
