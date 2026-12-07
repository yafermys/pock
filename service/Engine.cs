namespace PhoneControl;

/// <summary>Bir ölçüm anındaki durum.</summary>
/// <param name="Locked">true = kilitli, false = açık, null = bilinmiyor / oturum yok.</param>
/// <param name="Procs">Kullanıcı oturumundaki süreçler.</param>
public sealed record Snapshot(DateTimeOffset Now, bool? Locked, IReadOnlyList<ProcInfo> Procs, string? User = null);

public abstract record EngineAction;
public sealed record NotifyAction(string Title, string Message) : EngineAction;
public sealed record KillAction(IReadOnlyList<int> Pids, string Label) : EngineAction;
public sealed record LockAction : EngineAction;
public sealed record ShutdownAction(int DelaySec, string Reason) : EngineAction;
public sealed record LogAction(string Type, string Text) : EngineAction;

/// <summary>
/// Kapı ekranını göster. Süreye bağlı nedenler ("hours", "bedtime", "screen-time") koşul bitince
/// kendiliğinden kalkar; "manual" (telefondan / zamanlayıcıyla kilit) yalnızca onayla kalkar.
/// </summary>
public sealed record GateAction(string Reason, string Message) : EngineAction;

/// <summary>
/// Kural motoru. Yan etkisi yoktur: kullanımı günceller ve yapılacak işlemleri döndürür;
/// işlemleri <see cref="UsageMonitor"/> uygular. Şifreli grupları <see cref="ProcessGate"/> yönetir.
/// </summary>
public sealed class Engine
{
    public static readonly int[] WarnMinutes = [10, 5, 1];
    public static readonly int[] TimerWarnMinutes = [5, 1];
    private const double NoticeThrottleSec = 60;

    private readonly HashSet<string> _flags = new();
    private readonly Dictionary<string, DateTimeOffset> _lastFired = new();

    public static string DateKey(DateTimeOffset now) => Clock.ToLocal(now).ToString("yyyy-MM-dd");

    /// <summary>Bir grup üyesi şu an neden kullanılamaz? null = kullanılabilir.</summary>
    public static string? BlockReason(AppGroup g, AppRef member, Usage usage, DateTimeOffset now)
    {
        if (!g.Enabled) return null;
        if (g.Blocked) return L.T("engellendi", "blocked");
        var local = Clock.ToLocal(now);
        if (g.Schedule.Any(w => w.Contains(local))) return L.T("şu an izin verilen saatlerin dışında", "outside the allowed hours");
        if (Remaining(g, member, usage) is double r && r <= 0) return L.T("bugünkü süre doldu", "today's time is up");
        return null;
    }

    /// <summary>Kalan süre (sn). Sınır yoksa null. "shared" grupta havuz, "each" grupta üyenin kendi süresi.</summary>
    public static double? Remaining(AppGroup g, AppRef? member, Usage usage)
    {
        if (!g.HasLimit) return null;
        double total = (g.DailyLimitMin!.Value + usage.Bonus(g.Id)) * 60.0;
        if (g.LimitMode == "shared") return total - usage.Group(g.Id);
        return member is null ? null : total - usage.App(member.Exe);
    }

    public List<EngineAction> Tick(Rules rules, Usage usage, Snapshot snap, double dtSec, out bool rulesChanged)
    {
        var actions = new List<EngineAction>();
        rulesChanged = false;

        string today = DateKey(snap.Now);
        if (usage.Date != today)
        {
            usage.Reset(today);
            _flags.Clear();
            _lastFired.Clear();
        }

        bool unlocked = snap.Locked == false;
        var local = Clock.ToLocal(snap.Now);
        bool exempt = rules.IsExempt(snap.User);

        // Hangi grubun hangi üyesi açık, hangi süreçlerle?
        var running = new Dictionary<AppGroup, Dictionary<AppRef, List<int>>>();
        foreach (var g in rules.Groups.Where(g => g.Enabled && !exempt && g.AppliesTo(snap.User)))
        {
            foreach (var p in snap.Procs)
            {
                if (g.Match(p) is not AppRef m) continue;
                if (!running.TryGetValue(g, out var members)) running[g] = members = new();
                if (!members.TryGetValue(m, out var pids)) members[m] = pids = new();
                pids.Add(p.Pid);
            }
        }

        // 1) Kullanımı say: yalnızca ekran açıkken.
        if (unlocked && dtSec > 0)
        {
            usage.ScreenSec += dtSec;
            var countedExes = new HashSet<string>();
            foreach (var (g, members) in running)
            {
                usage.AddGroup(g.Id, dtSec);
                foreach (var m in members.Keys)
                    if (countedExes.Add(m.Exe)) usage.AddApp(m.Exe, dtSec);
            }
        }

        // 2) Grup kuralları.
        foreach (var (g, members) in running)
        {
            foreach (var (m, pids) in members)
            {
                string? reason = BlockReason(g, m, usage, snap.Now);
                if (reason is not null)
                {
                    actions.Add(new KillAction(pids, m.DisplayName));
                    if (Notice(actions, $"block|{g.Id}|{m.Exe}", snap.Now, L.T("Uygulama kapatıldı", "App closed"), $"{m.DisplayName}: {reason}."))
                        actions.Add(new LogAction("app-blocked", L.T($"{m.DisplayName} kapatıldı: {reason}", $"{m.DisplayName} closed: {reason}")));
                    continue;
                }
                if (!unlocked) continue;

                // Süre uyarısı ("each": üye başına; "shared": grup başına bir kez).
                if (Remaining(g, m, usage) is double rem)
                {
                    string key = g.LimitMode == "shared" ? $"limit|{g.Id}" : $"limit|{g.Id}|{m.Exe}";
                    string who = g.LimitMode == "shared" && !g.Single ? L.T($"{g.Name} grubu", $"the {g.Name} group") : m.DisplayName;
                    Warn(actions, key, rem, WarnMinutes, L.T("Süre uyarısı", "Time warning"),
                         n => L.T($"{who} için kalan süre: {n} dakika.", $"{n} minutes left for {who}."));
                }
            }

            // Yaklaşan saat sınırı uyarısı.
            if (unlocked && g.Schedule.Select(w => w.MinutesUntilStart(local, 10)).Where(x => x is not null).Min() is int until)
            {
                string who = g.Single ? g.Apps.FirstOrDefault()?.DisplayName ?? g.Name : L.T($"{g.Name} grubu", $"The {g.Name} group");
                Warn(actions, $"schedule|{g.Id}|{local:yyyyMMdd}", until * 60.0, WarnMinutes, L.T("Saat sınırı", "Time limit"),
                     n => L.T($"{who} {n} dakika sonra kapanacak.", $"{who} closes in {n} minutes."));
            }
        }

        // 3) Kullanım saatleri, yatma saati ve günlük toplam süre: kapı ekranı.
        //    Koşul sürdükçe her ölçümde GateAction üretilir; GateManager tekrarları yok sayar,
        //    koşul bitince (GateAction gelmeyince) süreye bağlı kapıyı kendiliğinden kaldırır.
        var st = rules.ScreenTimeFor(snap.User);
        if (exempt) st = new ScreenTimeRule();
        bool outsideHours = st.AllowedHours.Count > 0 && !st.AllowedHours.Any(w => w.Contains(local));
        bool bedtime = st.Bedtime.Any(w => w.Contains(local));
        double? screenRemaining = st.Enabled && st.DailyLimitMin is int sl
            ? (sl + usage.Bonus(Usage.ScreenKey)) * 60.0 - usage.ScreenSec
            : null;

        if (outsideHours)
        {
            string next = NextAllowedStart(st.AllowedHours, local) is DateTime n
                ? L.T($" Bir sonraki açılış: {Describe(n, local)}.", $" Opens again {Describe(n, local)}.") : "";
            actions.Add(new GateAction("hours", L.T($"Şu an kullanım saatleri dışında.{next}", $"It's outside the allowed hours.{next}")));
        }
        else if (bedtime)
        {
            actions.Add(new GateAction("bedtime", L.T("Yatma saati. Bilgisayar şu an kullanılamaz.", "It's bedtime. The computer can't be used right now.")));
        }
        else if (screenRemaining is double sr && sr <= 0)
        {
            if (st.Action == "shutdown")
            {
                if (unlocked && _flags.Add("screen-shutdown"))
                {
                    actions.Add(new NotifyAction(L.T("Ekran süresi doldu", "Screen time is up"), L.T("Bilgisayar 1 dakika içinde kapanacak.", "The computer will shut down in 1 minute.")));
                    actions.Add(new ShutdownAction(60, L.T("Pock: günlük ekran süresi doldu", "Pock: daily screen time is up")));
                    actions.Add(new LogAction("screen-time", L.T("Ekran süresi doldu, bilgisayar kapatıldı", "Screen time ran out, computer shut down")));
                }
            }
            else
            {
                if (_flags.Add("screen-done")) actions.Add(new LogAction("screen-time", L.T("Günlük ekran süresi doldu", "Daily screen time ran out")));
                actions.Add(new GateAction("screen-time", L.T("Bugünkü kullanım süreniz doldu.", "Your time for today is up.")));
            }
        }
        else if (unlocked)
        {
            if (screenRemaining is double r)
                Warn(actions, "screen", r, WarnMinutes, L.T("Ekran süresi", "Screen time"),
                     n => L.T($"Bugünkü kullanım sürenizden {n} dakika kaldı.", $"{n} minutes of screen time left today."));
            if (st.AllowedHours.Select(w => w.MinutesUntilEnd(local, 10)).Where(x => x is not null).Min() is int closing &&
                !st.AllowedHours.Any(w => w.Contains(local.AddMinutes(closing))))
                Warn(actions, $"hours|{local:yyyyMMddHH}", closing * 60.0, WarnMinutes, L.T("Kullanım saati", "Usage hours"),
                     n => L.T($"Bilgisayar {n} dakika sonra kapanacak (kullanım saati bitiyor).", $"The computer closes in {n} minutes (usage hours are ending)."));
            if (st.Bedtime.Select(w => w.MinutesUntilStart(local, 10)).Where(x => x is not null).Min() is int bu)
                Warn(actions, $"bedtime|{local:yyyyMMdd}", bu * 60.0, WarnMinutes, L.T("Yatma saati", "Bedtime"),
                     n => L.T($"Bilgisayar {n} dakika sonra kilitlenecek.", $"The computer locks in {n} minutes."));
        }

        // 4) Geri sayım zamanlayıcıları.
        for (int i = rules.Timers.Count - 1; i >= 0; i--)
        {
            var t = rules.Timers[i];
            double remaining = (t.DueUtc - snap.Now).TotalSeconds;
            if (remaining > 0)
            {
                Warn(actions, $"timer|{t.Id}", remaining, TimerWarnMinutes, L.T("Zamanlayıcı", "Timer"),
                     n => L.T($"{Describe(t, rules)} {n} dakika sonra.", $"{Describe(t, rules)} in {n} minutes."));
                continue;
            }

            switch (t.Action)
            {
                case "lock":
                    // Zamanlayıcıyla kilitlenen bilgisayar yalnızca telefon onayıyla açılır.
                    actions.Add(new GateAction("manual", L.T("Zamanlayıcı süresi doldu.", "The timer ran out.")));
                    break;
                case "shutdown":
                    actions.Add(new NotifyAction(L.T("Zamanlayıcı", "Timer"), L.T("Bilgisayar 30 saniye içinde kapanacak.", "The computer will shut down in 30 seconds.")));
                    actions.Add(new ShutdownAction(30, L.T("Pock: zamanlayıcı", "Pock: timer")));
                    break;
                case "close-app":
                    var g = t.GroupId is null ? null : rules.FindGroup(t.GroupId);
                    var pids = snap.Procs.Where(p => g is not null ? g.Match(p) is not null : p.Exe == t.Exe)
                                         .Select(p => p.Pid).ToList();
                    if (pids.Count > 0) actions.Add(new KillAction(pids, g?.Name ?? t.Exe ?? "app"));
                    actions.Add(new NotifyAction(L.T("Zamanlayıcı", "Timer"), L.T($"{g?.Name ?? t.Exe} kapatıldı.", $"{g?.Name ?? t.Exe} was closed.")));
                    break;
            }
            actions.Add(new LogAction("timer", L.T($"Zamanlayıcı çalıştı: {Describe(t, rules)}", $"Timer fired: {Describe(t, rules)}")));
            rules.Timers.RemoveAt(i);
            rulesChanged = true;
        }

        return actions;
    }

    /// <summary>Kullanım saatlerinin bir sonraki başlangıcı (en fazla 8 gün ileri, dakika çözünürlüğü yerine 15 dk adım + ince ayar).</summary>
    public static DateTime? NextAllowedStart(List<TimeWindow> windows, DateTime local)
    {
        var t = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0);
        for (int step = 15; step <= 8 * 24 * 60; step += 15)
        {
            if (!windows.Any(w => w.Contains(t.AddMinutes(step)))) continue;
            for (int m = step - 14; m <= step; m++)
                if (windows.Any(w => w.Contains(t.AddMinutes(m)))) return t.AddMinutes(m);
        }
        return null;
    }

    public static string Describe(DateTime when, DateTime now) =>
        when.Date == now.Date ? L.T($"bugün {when:HH:mm}", $"today at {when:HH:mm}")
        : when.Date == now.Date.AddDays(1) ? L.T($"yarın {when:HH:mm}", $"tomorrow at {when:HH:mm}")
        : L.T($"{when:dd.MM} {when:HH:mm}", $"on {when:dd.MM} at {when:HH:mm}");

    public static string Describe(CountdownTimer t, Rules rules) => t.Action switch
    {
        "lock" => L.T("Bilgisayar kilitlenecek:", "Computer locks:"),
        "shutdown" => L.T("Bilgisayar kapanacak:", "Computer shuts down:"),
        "close-app" => L.T($"{(t.GroupId is not null ? rules.FindGroup(t.GroupId)?.Name : null) ?? t.Exe} kapatılacak:",
                           $"{(t.GroupId is not null ? rules.FindGroup(t.GroupId)?.Name : null) ?? t.Exe} closes:"),
        _ => L.T("Zamanlayıcı:", "Timer:"),
    };

    /// <summary>
    /// Kalan süre bir eşiğin altına indiğinde bir kez uyarır. Eşik uygulama kapalıyken geçildiyse,
    /// açıldığında yalnızca en yakın eşik için (gerçek kalan dakikayla) tek uyarı verilir.
    /// </summary>
    private void Warn(List<EngineAction> actions, string key, double remainingSec, int[] thresholds,
                      string title, Func<int, string> text)
    {
        int? hit = null;
        foreach (int th in thresholds.OrderBy(x => x))
        {
            if (remainingSec <= th * 60.0)
            {
                hit = th;
                break;
            }
        }
        if (hit is null || !_flags.Add($"{key}|{hit}")) return;
        foreach (int th in thresholds)
            if (th > hit) _flags.Add($"{key}|{th}");

        int minutes = Math.Max(1, (int)Math.Ceiling(remainingSec / 60.0));
        actions.Add(new NotifyAction(title, text(minutes)));
    }

    private bool Notice(List<EngineAction> actions, string key, DateTimeOffset now, string title, string message)
    {
        if (!Throttle("notice|" + key, now, NoticeThrottleSec)) return false;
        actions.Add(new NotifyAction(title, message));
        return true;
    }

    private bool Throttle(string key, DateTimeOffset now, double seconds)
    {
        if (_lastFired.TryGetValue(key, out var last) && (now - last).TotalSeconds < seconds) return false;
        _lastFired[key] = now;
        return true;
    }
}
