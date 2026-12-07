namespace PhoneControl;

public sealed class ActivityEntry
{
    public DateTimeOffset Ts { get; set; }
    /// <summary>app-blocked, password-ok, password-fail, password-lockout, remote-command, screen-time, timer, time-request …</summary>
    public string Type { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Detail { get; set; }
}

/// <summary>Bilgisayardan gönderilen ek süre isteği.</summary>
public sealed class TimeRequest
{
    public const string GateTarget = "gate";

    public string Id { get; set; } = "";
    /// <summary>time = ek süre, unlock = kapı ekranından açma isteği.</summary>
    public string Kind { get; set; } = "time";
    public DateTimeOffset Ts { get; set; }
    /// <summary>"screen" veya grup id.</summary>
    public string Target { get; set; } = Usage.ScreenKey;
    public string TargetName { get; set; } = L.T("Ekran süresi", "Screen time");
    public int Minutes { get; set; }
    public string? Note { get; set; }
    /// <summary>pending, approved, denied.</summary>
    public string Status { get; set; } = "pending";
}

/// <summary>Son 500 olay ve ek süre istekleri (activity.json, requests.json).</summary>
public sealed class ActivityLog
{
    private const int MaxEntries = 500;
    private readonly object _sync = new();
    private readonly string _activityPath;
    private readonly string _requestsPath;
    private readonly List<ActivityEntry> _entries;
    private readonly List<TimeRequest> _requests;

    /// <summary>Yeni ek süre isteği geldiğinde (ajan bildirimi vb. için).</summary>
    public event Action<TimeRequest>? RequestResolved;

    public ActivityLog(DeviceStore devices)
    {
        _activityPath = Path.Combine(devices.DataDir, "activity.json");
        _requestsPath = Path.Combine(devices.DataDir, "requests.json");
        _entries = RulesStore.Load<List<ActivityEntry>>(_activityPath) ?? new();
        _requests = RulesStore.Load<List<TimeRequest>>(_requestsPath) ?? new();
    }

    public void Add(string type, string text, string? detail = null)
    {
        lock (_sync)
        {
            _entries.Add(new ActivityEntry { Ts = DateTimeOffset.UtcNow, Type = type, Text = text, Detail = detail });
            if (_entries.Count > MaxEntries) _entries.RemoveRange(0, _entries.Count - MaxEntries);
            TrySave(_activityPath, _entries);
        }
    }

    public List<ActivityEntry> Recent(int limit)
    {
        lock (_sync) return _entries.AsEnumerable().Reverse().Take(Math.Clamp(limit, 1, MaxEntries)).ToList();
    }

    public TimeRequest AddRequest(string target, string targetName, int minutes, string? note, string kind = "time")
    {
        var r = new TimeRequest
        {
            Id = RuleIds.New(),
            Kind = kind,
            Ts = DateTimeOffset.UtcNow,
            Target = target,
            TargetName = targetName,
            Minutes = minutes,
            Note = note,
        };
        lock (_sync)
        {
            // Aynı hedef için bekleyen eski isteğin yerine geçer.
            _requests.RemoveAll(x => x.Status == "pending" && x.Target == target && x.Kind == kind);
            _requests.Add(r);
            _requests.RemoveAll(x => x.Status != "pending" && (DateTimeOffset.UtcNow - x.Ts).TotalDays > 2);
            TrySave(_requestsPath, _requests);
        }
        Add("time-request", kind == "unlock"
            ? L.T($"Bilgisayarın açılması istendi{(string.IsNullOrWhiteSpace(note) ? "" : $" ({note})")}", $"Asked to unlock the computer{(string.IsNullOrWhiteSpace(note) ? "" : $" ({note})")}")
            : L.T($"Ek süre istendi: {targetName} +{minutes} dk{(string.IsNullOrWhiteSpace(note) ? "" : $" ({note})")}", $"More time requested: {targetName} +{minutes} min{(string.IsNullOrWhiteSpace(note) ? "" : $" ({note})")}"));
        return r;
    }

    public List<TimeRequest> Requests(bool pendingOnly)
    {
        lock (_sync) return _requests.Where(r => !pendingOnly || r.Status == "pending").OrderByDescending(r => r.Ts).ToList();
    }

    public TimeRequest? Resolve(string id, bool approve)
    {
        TimeRequest? r;
        lock (_sync)
        {
            r = _requests.FirstOrDefault(x => x.Id == id && x.Status == "pending");
            if (r is null) return null;
            r.Status = approve ? "approved" : "denied";
            TrySave(_requestsPath, _requests);
        }
        Add("time-request", r.Kind == "unlock"
            ? L.T($"Açma isteği {(approve ? "onaylandı" : "reddedildi")}", $"Unlock request {(approve ? "approved" : "declined")}")
            : L.T($"Ek süre isteği {(approve ? "onaylandı" : "reddedildi")}: {r.TargetName} +{r.Minutes} dk", $"Extra time request {(approve ? "approved" : "declined")}: {r.TargetName} +{r.Minutes} min"));
        if (r.Kind == "time") RequestResolved?.Invoke(r);
        return r;
    }

    private static void TrySave<T>(string path, T value)
    {
        try { RulesStore.Save(path, value); }
        catch (IOException) { /* bir sonraki kayıtta yazılır */ }
    }
}
