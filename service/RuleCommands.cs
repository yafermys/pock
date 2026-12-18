using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhoneControl;

/// <summary>
/// Kural, grup, şifre, zamanlayıcı, ayar ve uygulama listesi komutları.
///
///   rules-get                         Kurallar + bugünkü kullanım
///   group-set       {id?, name, single?, apps?:[{exe,path?,name?}], enabled?, blocked?, limitMode?, limitMin?,
///                    schedule?:[{days,from,to}], password?, clearPassword?}
///   group-remove    {id}
///   screen-time-set {limitMin?, action?, enabled?, bedtime?:[{days,from,to}]}
///   bonus-add       {target: "screen" | grup id, minutes}
///   timer-add       {action: lock|shutdown|close-app, minutes, groupId?}
///   timer-cancel    {id}
///   relock          {groupId?}        Şifreyle açılmış uygulamaları yeniden kilitler
///   settings-get / settings-set {allowRemoteUnlock?, relockOnScreenLock?, parentPin?, clearParentPin?}
///   activity-get    {limit?}
///   requests-get / request-resolve {id, approve}
///   processes-list / process-kill {exe}
///   apps-installed  {refresh?}
///   usb-keys-get                      USB anahtarlar + takılı USB bellekler
///   usb-key-add     {name?, drive?}   Takılı USB belleği anahtar yapar
///   usb-key-remove  {id}
/// </summary>
public sealed partial class RuleCommands
{
    private static readonly HashSet<string> ReadOnly =
        ["rules-get", "settings-get", "activity-get", "requests-get", "processes-list", "apps-installed", "gate-status",
         "users-list", "alerts-get", "usb-keys-get"];
    private static readonly HashSet<string> Mutating =
        ["group-set", "group-remove", "screen-time-set", "bonus-add", "timer-add", "timer-cancel", "relock",
         "settings-set", "request-resolve", "process-kill", "gate-approve", "recovery-code-create",
         "site-set", "site-remove", "user-set", "clock-accept-zone", "usb-key-add", "usb-key-remove"];

    /// <summary>Activity types the phone shows as notifications.</summary>
    public static readonly HashSet<string> AlertTypes =
        ["clock-changed", "service-gap", "agent-restarted", "uninstall", "pair", "gate-password-fail", "main-password-fail",
         "password-lockout", "time-request"];

    private readonly RulesStore _store;
    private readonly ProcessGate _gate;
    private readonly ActivityLog _activity;
    private readonly AppCatalog _catalog;
    private readonly AgentHost _agent;
    private readonly GateManager _doors;
    private readonly SiteBlocker _sites;
    private readonly ClockKeeper _clock;
    private readonly UsbKeyWatcher _usbKeys;

    public RuleCommands(RulesStore store, ProcessGate gate, ActivityLog activity, AppCatalog catalog, AgentHost agent,
                        GateManager doors, SiteBlocker sites, ClockKeeper clock, UsbKeyWatcher usbKeys)
    {
        _sites = sites;
        _clock = clock;
        _usbKeys = usbKeys;
        _store = store;
        _gate = gate;
        _activity = activity;
        _catalog = catalog;
        _agent = agent;
        _doors = doors;
    }

    public static bool Handles(string cmd) => ReadOnly.Contains(cmd) || Mutating.Contains(cmd);

    public CommandResponse Execute(string cmd, JsonElement? args, CommandContext ctx)
    {
        if (Mutating.Contains(cmd) && !ctx.Device.AllowManage)
            return CommandResponse.Fail("forbidden", L.T("Bu cihazın kural yönetme izni yok.", "This phone isn't allowed to manage rules."));

        switch (cmd)
        {
            case "users-list":
                lock (_store.Sync) return Ok(UsersView());
            case "alerts-get":
                return Ok(Alerts(args));
            case "clock-accept-zone":
            {
                string zone = _clock.AcceptCurrentZone();
                _activity.Add("clock-changed", L.T($"Saat dilimi telefondan onaylandı: {zone}", $"Time zone confirmed from the phone: {zone}"));
                return Done(L.T($"Saat dilimi: {zone}", $"Time zone: {zone}"));
            }
            case "processes-list":
                return Ok(ListProcesses());
            case "process-kill":
                string exe = NormalizeExe(Str(args, "exe") ?? throw new ArgumentException(L.T("exe gerekli.", "exe required.")));
                int n = SessionProcesses.Kill(exe);
                _activity.Add("app-killed", L.T($"{exe} telefondan kapatıldı ({n})", $"{exe} closed from the phone ({n})"));
                return new CommandResponse { Ok = true, Message = n > 0 ? L.T($"{exe} kapatıldı.", $"{exe} closed.") : L.T($"{exe} çalışmıyor.", $"{exe} isn't running."), Data = ListProcesses() };
            case "apps-installed":
                return Ok(_catalog.Get(Bool(args, "refresh") == true));
            case "activity-get":
                return Ok(_activity.Recent(OptInt(args, "limit", 1, 500) ?? 100));
            case "requests-get":
                return Ok(_activity.Requests(pendingOnly: false).Take(30).ToList());
            case "relock":
                _gate.Relock(Str(args, "groupId"));
                return Done(L.T("Şifreli uygulamalar yeniden kilitlendi.", "Password-protected apps are locked again."));
            case "gate-status":
                return Ok(_doors.Status());
            case "gate-approve":
            {
                var (ok, message) = _doors.Approve(Str(args, "challenge"), OptInt(args, "minutes", 5, 240), ctx.Device.Name);
                return new CommandResponse { Ok = ok, Error = ok ? null : "bad-challenge", Message = message, Data = _doors.Status() };
            }
            case "recovery-code-create":
            {
                string code = RecoveryCodes.Generate();
                lock (_store.Sync)
                {
                    _store.Settings.RecoveryCode = PasswordHash.Create(RecoveryCodes.Normalize(code));
                    _store.SaveSettings();
                }
                _activity.Add("recovery-code", L.T($"{ctx.Device.Name} yeni kurtarma kodu oluşturdu", $"{ctx.Device.Name} created a new recovery code"));
                return new CommandResponse
                {
                    Ok = true,
                    Message = L.T("Yeni kurtarma kodu oluşturuldu. Eski kod artık geçersiz.", "New recovery code created. The old one no longer works."),
                    Data = new { code },
                };
            }
            case "usb-keys-get":
                return Ok(UsbKeysView());
            case "usb-key-add":
            {
                var key = _usbKeys.Add(Str(args, "drive"), Str(args, "name") ?? "");
                _activity.Add("usb-key", L.T($"{ctx.Device.Name} USB anahtar ekledi: {key.Name}", $"{ctx.Device.Name} added a USB key: {key.Name}"));
                return new CommandResponse
                {
                    Ok = true,
                    Message = L.T($"{key.Name} artık bir USB anahtar. Kapı ekranı açıkken takınca bilgisayar açılır.",
                                  $"{key.Name} is now a USB key. Plug it in while the gate screen is up to open the computer."),
                    Data = UsbKeysView(),
                };
            }
            case "usb-key-remove":
            {
                bool removed = _usbKeys.Remove(Str(args, "id") ?? "");
                if (removed) _activity.Add("usb-key", L.T($"{ctx.Device.Name} bir USB anahtarı kaldırdı", $"{ctx.Device.Name} removed a USB key"));
                return removed
                    ? new CommandResponse { Ok = true, Message = L.T("USB anahtar kaldırıldı.", "USB key removed."), Data = UsbKeysView() }
                    : CommandResponse.Fail("not-found", L.T("USB anahtar bulunamadı.", "USB key not found."));
            }
        }

        lock (_store.Sync)
        {
            string? viewUser = Str(args, "user") is string vu && vu.Length > 0 ? vu : _store.ActiveUser;
            CommandResponse response = cmd switch
            {
                "rules-get" => new CommandResponse { Ok = true },
                "site-set" => SetSite(args),
                "site-remove" => RemoveSite(args),
                "user-set" => SetUser(args),
                "settings-get" => Ok(SettingsView()),
                "settings-set" => SetSettings(args),
                "group-set" => SetGroup(args),
                "group-remove" => RemoveGroup(args),
                "screen-time-set" => SetScreenTime(args, viewUser),
                "bonus-add" => AddBonus(args, viewUser),
                "timer-add" => AddTimer(args, ctx.Device),
                "timer-cancel" => CancelTimer(args),
                "request-resolve" => ResolveRequest(args),
                _ => CommandResponse.Fail("unknown-command"),
            };
            if (Mutating.Contains(cmd) && response.Ok)
            {
                _store.SaveRules();
                _store.SaveUsage();
                _store.SaveSettings();
            }
            // Kural komutlarının yanıtı güncel durumu taşır; telefon ekranı tek istekle tazelenir.
            if (cmd is not ("settings-get" or "settings-set")) response.Data ??= BuildView(Clock.UtcNow, viewUser);
            if (cmd is "site-set" or "site-remove" or "user-set") _sites.Poke();
            return response;
        }
    }

    // ---- Gruplar ----------------------------------------------------------------

    private CommandResponse SetGroup(JsonElement? args)
    {
        string? id = Str(args, "id");
        var g = id is null ? null : _store.Rules.FindGroup(id) ?? throw new ArgumentException(L.T("Grup bulunamadı.", "Group not found."));
        bool isNew = g is null;
        g ??= new AppGroup { Id = RuleIds.New() };

        if (Str(args, "name") is string name) g.Name = Clip(name, 60);
        if (Bool(args, "single") is bool single) g.Single = single;
        if (Arr(args, "apps") is JsonElement apps)
        {
            var refs = new List<AppRef>();
            foreach (var a in apps.EnumerateArray().Take(50))
            {
                string exe = NormalizeExe(Str(a, "exe") ?? throw new ArgumentException(L.T("Uygulama exe adı gerekli.", "App exe name required.")));
                string? path = Str(a, "path");
                if (path is not null && (!File.Exists(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) path = null;
                if (refs.Any(r => r.Exe == exe)) continue;
                refs.Add(ProcInfoProvider.MakeRef(exe, path, Str(a, "name")));
            }
            if (refs.Count == 0) throw new ArgumentException(L.T("En az bir uygulama gerekli.", "At least one app is required."));
            g.Apps = refs;
        }
        if (g.Apps.Count == 0) throw new ArgumentException(L.T("En az bir uygulama gerekli.", "At least one app is required."));
        if (string.IsNullOrWhiteSpace(g.Name)) g.Name = g.Apps[0].DisplayName;

        if (Bool(args, "enabled") is bool enabled) g.Enabled = enabled;
        if (Bool(args, "blocked") is bool blocked) g.Blocked = blocked;
        if (Str(args, "limitMode") is string mode)
        {
            if (mode is not ("none" or "shared" or "each")) throw new ArgumentException("limitMode must be none, shared or each.");
            g.LimitMode = mode;
        }
        if (Has(args, "limitMin")) g.DailyLimitMin = OptInt(args, "limitMin", 1, 24 * 60);
        if (Arr(args, "schedule") is JsonElement sched) g.Schedule = ParseWindows(sched);
        if (Arr(args, "users") is JsonElement users)
            g.Users = users.EnumerateArray().Where(u => u.ValueKind == JsonValueKind.String).Select(u => u.GetString()!)
                           .Where(u => u.StartsWith("S-1-", StringComparison.Ordinal)).Distinct().Take(50).ToList();

        if (Bool(args, "clearPassword") == true) g.Password = null;
        if (Str(args, "password") is string pw) g.Password = PasswordHash.Create(ValidatePassword(pw));

        if (isNew) _store.Rules.Groups.Add(g);
        _gate.Relock(g.Id);  // kural değişti: açılmış kilit geçersiz
        return Done(L.T($"{g.Name} kaydedildi.", $"{g.Name} saved."));
    }

    private CommandResponse RemoveGroup(JsonElement? args)
    {
        string id = Str(args, "id") ?? throw new ArgumentException(L.T("id gerekli.", "id required."));
        int n = _store.Rules.Groups.RemoveAll(g => g.Id == id);
        _store.Rules.Timers.RemoveAll(t => t.GroupId == id);
        return n > 0 ? Done(L.T("Kural kaldırıldı.", "Rule removed.")) : CommandResponse.Fail("not-found", L.T("Kural bulunamadı.", "Rule not found."));
    }

    private CommandResponse SetScreenTime(JsonElement? args, string? user)
    {
        // A user with their own rules edits those; everyone else edits the computer-wide rule.
        var st = _store.Rules.ScreenTimeFor(Str(args, "user") is null ? null : user);
        if (Has(args, "limitMin")) st.DailyLimitMin = OptInt(args, "limitMin", 1, 24 * 60);
        if (Str(args, "action") is string action)
        {
            if (action is not ("lock" or "shutdown")) throw new ArgumentException("action must be lock or shutdown.");
            st.Action = action;
        }
        if (Bool(args, "enabled") is bool enabled) st.Enabled = enabled;
        if (Arr(args, "bedtime") is JsonElement bed) st.Bedtime = ParseWindows(bed);
        if (Arr(args, "allowedHours") is JsonElement hours) st.AllowedHours = ParseWindows(hours);
        return Done(L.T("Kullanım ayarları kaydedildi.", "Usage settings saved."));
    }

    private CommandResponse AddBonus(JsonElement? args, string? user)
    {
        string target = Str(args, "target") ?? throw new ArgumentException(L.T("target gerekli.", "target required."));
        int minutes = OptInt(args, "minutes", 1, 240) ?? throw new ArgumentException(L.T("minutes gerekli.", "minutes required."));
        if (target != Usage.ScreenKey && _store.Rules.FindGroup(target) is null) throw new ArgumentException(L.T("Grup bulunamadı.", "Group not found."));
        var usage = _store.Usages.For(user);
        EnsureToday(usage);
        usage.AddBonus(target, minutes);
        return Done(L.T($"{minutes} dakika ek süre verildi.", $"{minutes} extra minutes given."));
    }

    private CommandResponse AddTimer(JsonElement? args, Device device)
    {
        string action = Str(args, "action") ?? throw new ArgumentException(L.T("action gerekli.", "action required."));
        int minutes = OptInt(args, "minutes", 1, 24 * 60) ?? throw new ArgumentException(L.T("minutes gerekli.", "minutes required."));
        string? groupId = null;
        switch (action)
        {
            case "lock":
                break;
            case "shutdown":
                if (!device.AllowPower) return CommandResponse.Fail("forbidden", L.T("Bu cihazın güç yönetimi izni yok.", "This phone isn't allowed to shut down or restart."));
                break;
            case "close-app":
                groupId = Str(args, "groupId") ?? throw new ArgumentException("close-app needs groupId.");
                if (_store.Rules.FindGroup(groupId) is null) throw new ArgumentException(L.T("Grup bulunamadı.", "Group not found."));
                break;
            default:
                throw new ArgumentException("action must be lock, shutdown or close-app.");
        }
        if (_store.Rules.Timers.Count >= 20) return CommandResponse.Fail("too-many", L.T("En fazla 20 zamanlayıcı kurulabilir.", "Up to 20 timers."));

        _store.Rules.Timers.Add(new CountdownTimer
        {
            Id = RuleIds.New(),
            Action = action,
            GroupId = groupId,
            DueUtc = DateTimeOffset.UtcNow.AddMinutes(minutes),
        });
        return Done(L.T($"Zamanlayıcı kuruldu: {minutes} dakika.", $"Timer set: {minutes} minutes."));
    }

    private CommandResponse CancelTimer(JsonElement? args)
    {
        string id = Str(args, "id") ?? throw new ArgumentException(L.T("id gerekli.", "id required."));
        int n = _store.Rules.Timers.RemoveAll(t => t.Id == id);
        return n > 0 ? Done(L.T("Zamanlayıcı iptal edildi.", "Timer cancelled.")) : CommandResponse.Fail("not-found", L.T("Zamanlayıcı bulunamadı.", "Timer not found."));
    }

    private CommandResponse ResolveRequest(JsonElement? args)
    {
        string id = Str(args, "id") ?? throw new ArgumentException(L.T("id gerekli.", "id required."));
        bool approve = Bool(args, "approve") ?? throw new ArgumentException(L.T("approve gerekli.", "approve required."));
        var r = _activity.Resolve(id, approve);
        if (r is null) return CommandResponse.Fail("not-found", L.T("İstek bulunamadı veya zaten yanıtlandı.", "Request not found or already answered."));
        if (r.Kind == "unlock")
        {
            if (approve) _doors.Approve(null, OptInt(args, "minutes", 5, 240), "telefon");
            return Done(approve ? L.T("Bilgisayar açıldı.", "The computer is open.") : L.T("Açma isteği reddedildi.", "Unlock request declined."));
        }
        if (approve)
        {
            EnsureToday();
            _store.Usage.AddBonus(r.Target, r.Minutes);
        }
        return Done(approve ? L.T($"{r.TargetName}: +{r.Minutes} dk verildi.", $"{r.TargetName}: +{r.Minutes} min given.") : L.T("İstek reddedildi.", "Request declined."));
    }

    // ---- Web siteleri -------------------------------------------------------------

    private CommandResponse SetSite(JsonElement? args)
    {
        string? id = Str(args, "id");
        var s = id is null ? null : _store.Rules.Sites.FirstOrDefault(x => x.Id == id)
                                    ?? throw new ArgumentException(L.T("Site bulunamadı.", "Site not found."));
        bool isNew = s is null;
        s ??= new SiteRule { Id = RuleIds.New() };
        if (Str(args, "domain") is string domain) s.Domain = SiteBlocker.NormalizeDomain(domain);
        if (string.IsNullOrEmpty(s.Domain)) throw new ArgumentException(L.T("Alan adı gerekli.", "Domain required."));
        if (_store.Rules.Sites.Any(x => x.Domain == s.Domain && x.Id != s.Id))
            throw new ArgumentException(L.T($"{s.Domain} zaten listede.", $"{s.Domain} is already on the list."));
        if (Bool(args, "enabled") is bool enabled) s.Enabled = enabled;
        if (Bool(args, "always") is bool always) s.Always = always;
        if (Arr(args, "schedule") is JsonElement sched) s.Schedule = ParseWindows(sched);
        if (isNew)
        {
            if (_store.Rules.Sites.Count >= 200) return CommandResponse.Fail("too-many", L.T("En fazla 200 site eklenebilir.", "Up to 200 sites."));
            _store.Rules.Sites.Add(s);
        }
        _activity.Add("site", L.T($"Site kuralı kaydedildi: {s.Domain}", $"Site rule saved: {s.Domain}"));
        return Done(L.T($"{s.Domain} kaydedildi.", $"{s.Domain} saved."));
    }

    private CommandResponse RemoveSite(JsonElement? args)
    {
        string id = Str(args, "id") ?? throw new ArgumentException("id");
        int n = _store.Rules.Sites.RemoveAll(s => s.Id == id);
        return n > 0 ? Done(L.T("Site kaldırıldı.", "Site removed.")) : CommandResponse.Fail("not-found", L.T("Site bulunamadı.", "Site not found."));
    }

    // ---- Windows hesapları ----------------------------------------------------------

    public sealed record UserView(string Sid, string Name, bool Exempt, bool OwnRules, bool Current);

    private List<UserView> UsersView()
    {
        var accounts = Session.LocalAccounts();
        // Accounts with rules that no longer have a profile still show up, so they can be cleaned.
        foreach (var (sid, u) in _store.Rules.Users)
            if (accounts.All(a => a.Sid != sid)) accounts.Add(new Session.Account(sid, u.Name.Length > 0 ? u.Name : sid));
        return accounts.Select(a =>
        {
            _store.Rules.Users.TryGetValue(a.Sid, out var u);
            return new UserView(a.Sid, a.Name, u?.Exempt == true, u?.ScreenTime is not null, a.Sid == _store.ActiveUser);
        }).ToList();
    }

    private CommandResponse SetUser(JsonElement? args)
    {
        string sid = Str(args, "sid") ?? throw new ArgumentException("sid");
        if (!sid.StartsWith("S-1-", StringComparison.Ordinal)) throw new ArgumentException("sid");
        if (!_store.Rules.Users.TryGetValue(sid, out var u))
            _store.Rules.Users[sid] = u = new UserRule { Name = Session.AccountName(sid) };
        if (Bool(args, "exempt") is bool exempt) u.Exempt = exempt;
        if (Bool(args, "ownRules") is bool own)
        {
            if (own && u.ScreenTime is null)
            {
                // Start from a copy of the computer-wide rule.
                var src = _store.Rules.ScreenTime;
                u.ScreenTime = new ScreenTimeRule
                {
                    DailyLimitMin = src.DailyLimitMin, Action = src.Action, Enabled = src.Enabled,
                    Bedtime = src.Bedtime.Select(w => new TimeWindow { Days = [.. w.Days], From = w.From, To = w.To }).ToList(),
                    AllowedHours = src.AllowedHours.Select(w => new TimeWindow { Days = [.. w.Days], From = w.From, To = w.To }).ToList(),
                };
            }
            else if (!own) u.ScreenTime = null;
        }
        if (!u.Exempt && u.ScreenTime is null) _store.Rules.Users.Remove(sid);  // nothing special left
        _activity.Add("user", L.T($"Hesap ayarı değişti: {u.Name}", $"Account setting changed: {u.Name}"));
        return new CommandResponse { Ok = true, Message = L.T("Kaydedildi.", "Saved."), Data = BuildView(Clock.UtcNow, sid) };
    }

    // ---- USB anahtarlar -------------------------------------------------------------------

    private object UsbKeysView() => new { keys = _usbKeys.Keys(), drives = _usbKeys.Drives() };

    // ---- Telefona bildirimler -----------------------------------------------------------

    public sealed record AlertItem(string Id, string Kind, DateTimeOffset Ts, string Text);

    /// <summary>
    /// What the phone should notify about since <c>since</c> (unix ms): pending requests and
    /// notable events (clock changes, service stopped, new phone paired, wrong passwords…).
    /// </summary>
    private object Alerts(JsonElement? args)
    {
        long sinceMs = args is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty("since", out var s) &&
                       s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out long v) ? v : 0;
        var since = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(0, sinceMs));
        var items = new List<AlertItem>();
        foreach (var r in _activity.Requests(pendingOnly: true).Where(r => r.Ts > since))
            items.Add(new AlertItem("req-" + r.Id, r.Kind == "unlock" ? "unlock-request" : "time-request", r.Ts,
                r.Kind == "unlock"
                    ? L.T("Bilgisayarı açmak için onay istiyor", "Asking to unlock the computer") + (r.Note is null ? "" : $" ({r.Note})")
                    : L.T($"Ek süre istiyor: {r.TargetName} +{r.Minutes} dk", $"Asking for more time: {r.TargetName} +{r.Minutes} min") +
                      (r.Note is null ? "" : $" ({r.Note})")));
        foreach (var e in _activity.Recent(200).Where(e => e.Ts > since && AlertTypes.Contains(e.Type) && e.Type != "time-request"))
            items.Add(new AlertItem($"act-{e.Ts.ToUnixTimeMilliseconds()}-{e.Type}", e.Type, e.Ts, e.Text));
        return new { now = Clock.UtcNow.ToUnixTimeMilliseconds(), items = items.OrderBy(i => i.Ts).TakeLast(30).ToList() };
    }

    // ---- Ayarlar ----------------------------------------------------------------

    public sealed record SettingsData(bool AllowRemoteUnlock, bool RelockOnScreenLock, bool HasParentPin,
        string? Lan, string? Tailscale, bool InstantDetection, bool AgentConnected,
        bool HasGatePassword, bool HasRecoveryCode, bool RequireApprovalAtLogon, bool RequireApprovalAfterRemoteShutdown,
        bool LockWindowsToo, bool ShowWidget, string LockMode, string Theme, string? UpdateFeedUrl, bool AutoInstallUpdates,
        string Language, string TimeZone, double ClockSkewSec, string? Mac, string? Broadcast);

    private SettingsData SettingsView()
    {
        var s = _store.Settings;
        return new SettingsData(s.AllowRemoteUnlock, s.RelockOnScreenLock, s.ParentPin is not null,
            Net.LanAddress(), Net.TailscaleAddress(), _gate.InstantDetection, _agent.IsConnected,
            s.GatePassword is not null, s.RecoveryCode is not null, s.RequireApprovalAtLogon,
            s.RequireApprovalAfterRemoteShutdown, s.LockWindowsToo, s.ShowWidget, s.LockMode, s.Theme,
            s.UpdateFeedUrl ?? Updater.DefaultFeed, s.AutoInstallUpdates, s.Language, Clock.Zone.DisplayName,
            Math.Round(Clock.SystemSkew.TotalSeconds), Net.LanMac(), Net.LanBroadcast());
    }

    private CommandResponse SetSettings(JsonElement? args)
    {
        var s = _store.Settings;
        if (Bool(args, "allowRemoteUnlock") is bool remote) s.AllowRemoteUnlock = remote;
        if (Bool(args, "relockOnScreenLock") is bool relock) s.RelockOnScreenLock = relock;
        if (Bool(args, "clearParentPin") == true) s.ParentPin = null;
        if (Str(args, "parentPin") is string pin) s.ParentPin = PasswordHash.Create(ValidatePassword(pin));
        if (Bool(args, "clearGatePassword") == true) s.GatePassword = null;
        if (Str(args, "gatePassword") is string gp) s.GatePassword = PasswordHash.Create(ValidatePassword(gp));
        if (Bool(args, "requireApprovalAfterRemoteShutdown") is bool afterShutdown) s.RequireApprovalAfterRemoteShutdown = afterShutdown;
        if (Bool(args, "lockWindowsToo") is bool lockWin) s.LockWindowsToo = lockWin;
        if (Bool(args, "requireApprovalAtLogon") is bool atLogon)
        {
            // Telefon kaybolursa bilgisayara kilitli kalmamak için bir yedek yol şart.
            if (atLogon && s.GatePassword is null && s.ParentPin is null && s.RecoveryCode is null)
                throw new ArgumentException(L.T("Önce bir açma şifresi belirleyin veya kurtarma kodu oluşturun; telefona ulaşılamazsa bilgisayar açılamaz.", "Set an unlock password or create a recovery code first, or the computer can't be opened without the phone."));
            s.RequireApprovalAtLogon = atLogon;
        }
        bool widgetChanged = false;
        if (Bool(args, "showWidget") is bool widget && widget != s.ShowWidget)
        {
            s.ShowWidget = widget;
            widgetChanged = true;
        }
        if (widgetChanged) Task.Run(_agent.PushWidget);
        if (Str(args, "lockMode") is string mode)
        {
            if (!Settings.IsLockMode(mode)) throw new ArgumentException("lockMode must be input, suspend or close.");
            s.LockMode = mode;
        }
        if (Str(args, "theme") is string theme)
        {
            if (!Settings.IsTheme(theme)) throw new ArgumentException("theme must be system, light or dark.");
            s.Theme = theme;
            Task.Run(_agent.PushTheme);
        }
        if (Has(args, "updateFeedUrl"))
        {
            string? url = Str(args, "updateFeedUrl")?.Trim();
            if (string.IsNullOrEmpty(url)) s.UpdateFeedUrl = null;
            else if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
                throw new ArgumentException(L.T("Güncelleme adresi https:// ile başlamalı.", "The update address must start with https://."));
            else s.UpdateFeedUrl = url;
        }
        if (Bool(args, "autoInstallUpdates") is bool auto) s.AutoInstallUpdates = auto;
        if (Str(args, "language") is string language)
        {
            if (!L.IsLanguage(language)) throw new ArgumentException("language: system, tr, en");
            s.Language = language;
            L.Setting = language;
            Task.Run(() =>
            {
                _agent.PushLanguage();
                _agent.Send(_doors.ToAgentMessage());
            });
        }
        return new CommandResponse { Ok = true, Message = L.T("Ayarlar kaydedildi.", "Settings saved."), Data = SettingsView() };
    }

    // ---- Görünüm ------------------------------------------------------------------

    public sealed record WindowView(List<int> Days, string From, string To);
    public sealed record ScreenTimeView(int? LimitMin, string Action, bool Enabled, int BonusMin, double UsedSec,
        double? RemainingSec, List<WindowView> Bedtime, List<WindowView> AllowedHours);
    public sealed record AppView(string Exe, string Name, string? Path, double UsedSec, double? RemainingSec, string? BlockReason);
    public sealed record GroupView(string Id, string Name, bool Single, bool Enabled, bool Blocked, string LimitMode,
        int? LimitMin, int BonusMin, bool HasPassword, bool Unlocked, double UsedSec, double? RemainingSec,
        List<WindowView> Schedule, List<AppView> Apps, List<string> Users);
    public sealed record TimerView(string Id, string Action, string? GroupId, string? Name, DateTimeOffset DueUtc, double RemainingSec);
    public sealed record SiteView(string Id, string Domain, bool Enabled, bool Always, List<WindowView> Schedule, bool BlockedNow);
    public sealed record RulesView(string Date, ScreenTimeView ScreenTime, List<GroupView> Groups, List<TimerView> Timers, int PendingRequests,
        List<SiteView> Sites, List<UserView> Users, string? User, bool UserExempt, bool UserOwnRules);

    private RulesView BuildView(DateTimeOffset now, string? user = null)
    {
        var rules = _store.Rules;
        user ??= _store.ActiveUser;
        var usage = _store.Usages.For(user);
        EnsureToday(usage);
        var local = Clock.ToLocal(now);
        var unlocked = _gate.UnlockedGroups().ToHashSet();
        static List<WindowView> W(List<TimeWindow> ws) => ws.Select(w => new WindowView(w.Days, w.From, w.To)).ToList();

        var st = rules.ScreenTimeFor(user);
        var screen = new ScreenTimeView(st.DailyLimitMin, st.Action, st.Enabled, usage.Bonus(Usage.ScreenKey), usage.ScreenSec,
            st.DailyLimitMin is int sl ? Math.Max(0, (sl + usage.Bonus(Usage.ScreenKey)) * 60.0 - usage.ScreenSec) : null,
            W(st.Bedtime), W(st.AllowedHours));

        var groups = rules.Groups.Select(g =>
        {
            var apps = g.Apps.Select(a => new AppView(a.Exe, a.DisplayName, a.Path, usage.App(a.Exe),
                g.LimitMode == "each" && Engine.Remaining(g, a, usage) is double r ? Math.Max(0, r) : null,
                Engine.BlockReason(g, a, usage, now))).ToList();
            double? shared = g.LimitMode == "shared" && Engine.Remaining(g, null, usage) is double sr ? Math.Max(0, sr) : null;
            return new GroupView(g.Id, g.Name, g.Single, g.Enabled, g.Blocked, g.LimitMode, g.DailyLimitMin,
                usage.Bonus(g.Id), g.Password is not null, unlocked.Contains(g.Id), usage.Group(g.Id), shared,
                W(g.Schedule), apps, g.Users);
        }).ToList();

        var timers = rules.Timers.OrderBy(t => t.DueUtc)
            .Select(t => new TimerView(t.Id, t.Action, t.GroupId, t.GroupId is null ? null : rules.FindGroup(t.GroupId)?.Name,
                                       t.DueUtc, Math.Max(0, (t.DueUtc - now).TotalSeconds)))
            .ToList();

        var sites = rules.Sites.Select(s => new SiteView(s.Id, s.Domain, s.Enabled, s.Always, W(s.Schedule), s.IsBlocked(local))).ToList();
        return new RulesView(usage.Date, screen, groups, timers, _activity.Requests(pendingOnly: true).Count,
            sites, UsersView(), user, rules.IsExempt(user), user is not null && rules.Users.TryGetValue(user, out var ur) && ur.ScreenTime is not null);
    }

    public sealed record ProcessView(string Exe, string Name, string? Path, int Count, double MemoryMb, List<string> GroupIds);

    private List<ProcessView> ListProcesses()
    {
        var running = SessionProcesses.ListRunning();
        lock (_store.Sync)
        {
            return running.Select(r =>
            {
                var info = new ProcInfo(0, r.Exe, r.Path, r.Path is null ? null : ProcInfoProvider.Version(r.Path).Original);
                var groups = _store.Rules.Groups.Where(g => g.Match(info) is not null).Select(g => g.Id).ToList();
                return new ProcessView(r.Exe, r.Name, r.Path, r.Count, r.MemoryMb, groups);
            }).ToList();
        }
    }

    // ---- Yardımcılar -------------------------------------------------------------

    private static CommandResponse Ok(object data) => new() { Ok = true, Data = data };
    private static CommandResponse Done(string message) => new() { Ok = true, Message = message };

    private void EnsureToday() => EnsureToday(_store.Usage);

    private static void EnsureToday(Usage usage)
    {
        string today = Engine.DateKey(Clock.UtcNow);
        if (usage.Date != today) usage.Reset(today);
    }

    private static string Clip(string s, int max) => s.Trim()[..Math.Min(s.Trim().Length, max)];

    private static string ValidatePassword(string pw)
    {
        if (pw.Length is < 4 or > 64) throw new ArgumentException(L.T("Şifre 4-64 karakter olmalı.", "Passwords are 4-64 characters."));
        return pw;
    }

    private static List<TimeWindow> ParseWindows(JsonElement arr)
    {
        var list = new List<TimeWindow>();
        foreach (var w in arr.EnumerateArray().Take(20))
        {
            var days = Arr(w, "days") is JsonElement d
                ? d.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32())
                   .Where(x => x is >= 1 and <= 7).Distinct().Order().ToList()
                : [1, 2, 3, 4, 5, 6, 7];
            string from = Str(w, "from") ?? throw new ArgumentException(L.T("Saat aralığında from gerekli.", "Time range needs a start."));
            string to = Str(w, "to") ?? throw new ArgumentException(L.T("Saat aralığında to gerekli.", "Time range needs an end."));
            if (!TimeWindow.TryParseTime(from, out _) || !TimeWindow.TryParseTime(to, out _) || from == to || days.Count == 0)
                throw new ArgumentException(L.T("Geçersiz saat aralığı. Örnek: 22:00 - 07:00", "Invalid time range. Example: 22:00 - 07:00"));
            list.Add(new TimeWindow { Days = days, From = from, To = to });
        }
        return list;
    }

    [GeneratedRegex(@"^[a-z0-9 _\-\.\(\)\+]{1,100}\.exe$")]
    private static partial Regex ExeName();

    public static string NormalizeExe(string raw)
    {
        string exe = raw.Trim().ToLowerInvariant();
        if (!exe.EndsWith(".exe")) exe += ".exe";
        if (!ExeName().IsMatch(exe)) throw new ArgumentException(L.T("Geçersiz uygulama adı. Örnek: chrome.exe", "Invalid app name. Example: chrome.exe"));
        if (SessionProcesses.IsProtected(exe)) throw new ArgumentException(L.T($"{exe} bir sistem bileşeni; kural konulamaz.", $"{exe} is part of Windows; it can't have rules."));
        return exe;
    }

    private static bool Has(JsonElement? args, string name) =>
        args is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty(name, out _);

    private static string? Str(JsonElement? args, string name) =>
        args is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static JsonElement? Arr(JsonElement? args, string name) =>
        args is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v
            : null;

    private static bool? Bool(JsonElement? args, string name) =>
        args is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty(name, out var v) &&
        v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : null;

    /// <summary>Sayı veya null. Aralık dışıysa hata.</summary>
    private static int? OptInt(JsonElement? args, string name, int min, int max)
    {
        if (args is not { ValueKind: JsonValueKind.Object } a || !a.TryGetProperty(name, out var v) ||
            v.ValueKind == JsonValueKind.Null)
            return null;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n) || n < min || n > max)
            throw new ArgumentException(L.T($"{name} {min}-{max} arasında olmalı.", $"{name} must be between {min} and {max}."));
        return n;
    }
}
