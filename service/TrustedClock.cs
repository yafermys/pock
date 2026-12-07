using System.Net;
using System.Net.Sockets;

namespace PhoneControl;

/// <summary>
/// Time that the person at the keyboard can't move.
///
/// Usage hours, bedtime and daily limits all depend on the clock, and the easiest way around
/// them is to set the Windows clock back. This clock starts from network time (SNTP) when it can,
/// otherwise from the system clock (but never earlier than the last time it saw), and then
/// advances with the tick counter, which keeps counting through sleep and can't be changed.
/// The time zone is pinned the same way.
///
/// Engine code only uses <see cref="UtcNow"/> and <see cref="ToLocal"/>.
/// </summary>
public static class Clock
{
    private static readonly object Sync = new();
    private static DateTimeOffset _base = DateTimeOffset.UtcNow;
    private static long _baseTicks = Environment.TickCount64;
    private static TimeZoneInfo _zone = TimeZoneInfo.Local;
    private static bool _trusted;   // false: plain system clock (tests, dev)

    public static DateTimeOffset UtcNow
    {
        get
        {
            if (!_trusted) return DateTimeOffset.UtcNow;
            lock (Sync) return _base.AddMilliseconds(Environment.TickCount64 - _baseTicks);
        }
    }

    public static TimeZoneInfo Zone => _zone;

    public static DateTime ToLocal(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, _zone).DateTime;

    public static DateTime LocalNow => ToLocal(UtcNow);

    /// <summary>How far the system clock is from trusted time (positive = system clock ahead).</summary>
    public static TimeSpan SystemSkew => DateTimeOffset.UtcNow - UtcNow;

    internal static void Set(DateTimeOffset utc, TimeZoneInfo? zone = null)
    {
        lock (Sync)
        {
            _base = utc;
            _baseTicks = Environment.TickCount64;
            _trusted = true;
            if (zone is not null) _zone = zone;
        }
    }

    internal static void SetZone(TimeZoneInfo zone)
    {
        lock (Sync) _zone = zone;
    }

    /// <summary>Tests: back to the plain system clock.</summary>
    internal static void Reset()
    {
        lock (Sync)
        {
            _trusted = false;
            _zone = TimeZoneInfo.Local;
        }
    }
}

/// <summary>clock.json: last trusted time seen and the pinned time zone.</summary>
public sealed class ClockState
{
    public DateTimeOffset LastUtc { get; set; }
    public string? ZoneId { get; set; }
    /// <summary>Last time the service was known to be running (heartbeat), for spotting gaps.</summary>
    public DateTimeOffset LastAlive { get; set; }
}

/// <summary>
/// Keeps <see cref="Clock"/> honest: network time at start and every few hours, a check every
/// 15 seconds for clock or time zone changes, and a heartbeat for spotting the service being
/// stopped while Windows kept running.
/// </summary>
public sealed class ClockKeeper : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SyncEvery = TimeSpan.FromHours(6);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(3);
    private static readonly string[] Servers = ["time.windows.com", "pool.ntp.org", "time.google.com"];

    private readonly ActivityLog _activity;
    private readonly ILogger<ClockKeeper> _log;
    private readonly string _path;
    private readonly ClockState _state;
    private DateTimeOffset _lastSync = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSkewReport = DateTimeOffset.MinValue;
    private string? _lastZoneReport;

    public ClockKeeper(DeviceStore devices, ActivityLog activity, ILogger<ClockKeeper> log)
    {
        _activity = activity;
        _log = log;
        _path = Path.Combine(devices.DataDir, "clock.json");
        _state = RulesStore.Load<ClockState>(_path) ?? new ClockState();
        Initialize();
    }

    /// <summary>Runs in the constructor so the clock is right before any rule is evaluated.</summary>
    private void Initialize()
    {
        var system = DateTimeOffset.UtcNow;
        var start = system;
        if (_state.LastUtc != default && system < _state.LastUtc - Tolerance)
        {
            // The clock went backwards while we weren't running.
            start = _state.LastUtc;
            _activity.Add("clock-changed", L.T(
                $"Bilgisayarın saati geri alınmış ({Clock.ToLocal(system):dd.MM HH:mm}). Son bilinen saat kullanılıyor.",
                $"The computer clock was set back ({Clock.ToLocal(system):dd.MM HH:mm}). Using the last known time."));
        }

        TimeZoneInfo zone = TimeZoneInfo.Local;
        if (_state.ZoneId is not null)
        {
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(_state.ZoneId); }
            catch (Exception) { zone = TimeZoneInfo.Local; }
        }
        Clock.Set(start, zone);
        _state.ZoneId = zone.Id;

        // Was the service stopped while Windows kept running?
        var bootUtc = system.AddMilliseconds(-Environment.TickCount64);
        if (_state.LastAlive != default && _state.LastAlive > bootUtc && start - _state.LastAlive > TimeSpan.FromMinutes(2))
        {
            int minutes = (int)Math.Round((start - _state.LastAlive).TotalMinutes);
            _activity.Add("service-gap", L.T(
                $"Pock servisi {minutes} dakika çalışmadı (Windows açıktı).",
                $"The Pock service was not running for {minutes} minutes while Windows was on."));
        }
        Save(start);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _ = Task.Run(() => SyncAsync(ct), ct);
        using var timer = new PeriodicTimer(CheckEvery);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    Check();
                    if (DateTimeOffset.UtcNow - _lastSync > SyncEvery) _ = Task.Run(() => SyncAsync(ct), ct);
                }
                catch (Exception ex) { _log.LogWarning(ex, "Clock check failed"); }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Save(Clock.UtcNow);
        }
    }

    private void Check()
    {
        var now = Clock.UtcNow;
        var skew = Clock.SystemSkew;
        if (skew.Duration() > Tolerance && DateTimeOffset.UtcNow - _lastSkewReport > TimeSpan.FromHours(1))
        {
            _lastSkewReport = DateTimeOffset.UtcNow;
            _activity.Add("clock-changed", L.T(
                $"Bilgisayarın saati {FormatSkew(skew)} değiştirilmiş. Pock gerçek saati kullanmaya devam ediyor.",
                $"The computer clock is off by {FormatSkew(skew)}. Pock keeps using the real time."));
            _log.LogWarning("System clock skew {Skew}", skew);
        }

        TimeZoneInfo.ClearCachedData();
        if (TimeZoneInfo.Local.Id != Clock.Zone.Id && _lastZoneReport != TimeZoneInfo.Local.Id)
        {
            _lastZoneReport = TimeZoneInfo.Local.Id;
            _activity.Add("clock-changed", L.T(
                $"Saat dilimi değiştirilmiş ({TimeZoneInfo.Local.DisplayName}). Kurallar {Clock.Zone.DisplayName} ile uygulanıyor.",
                $"The time zone was changed ({TimeZoneInfo.Local.DisplayName}). Rules still use {Clock.Zone.DisplayName}."));
        }
        Save(now);
    }

    /// <summary>Accept the current Windows time zone as the real one (from the phone).</summary>
    public string AcceptCurrentZone()
    {
        TimeZoneInfo.ClearCachedData();
        Clock.SetZone(TimeZoneInfo.Local);
        _lastZoneReport = null;
        Save(Clock.UtcNow);
        return TimeZoneInfo.Local.DisplayName;
    }

    private static string FormatSkew(TimeSpan skew)
    {
        var d = skew.Duration();
        string amount = d.TotalHours >= 1 ? L.T($"{d.TotalHours:0.#} saat", $"{d.TotalHours:0.#} hours")
                                          : L.T($"{d.TotalMinutes:0} dakika", $"{d.TotalMinutes:0} minutes");
        return skew > TimeSpan.Zero ? L.T($"{amount} ileri", $"{amount} ahead") : L.T($"{amount} geri", $"{amount} behind");
    }

    private async Task SyncAsync(CancellationToken ct)
    {
        _lastSync = DateTimeOffset.UtcNow;
        foreach (string server in Servers)
        {
            try
            {
                if (await QueryAsync(server, ct) is DateTimeOffset network)
                {
                    Clock.Set(network);
                    _log.LogInformation("Network time from {Server}; system clock skew {Skew}", server, DateTimeOffset.UtcNow - network);
                    Save(network);
                    return;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogDebug(ex, "SNTP {Server} failed", server);
            }
        }
        _lastSync = DateTimeOffset.UtcNow - SyncEvery + TimeSpan.FromMinutes(10);  // retry in 10 min
    }

    /// <summary>Minimal SNTP (RFC 4330) query.</summary>
    internal static async Task<DateTimeOffset?> QueryAsync(string server, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(server, AddressFamily.InterNetwork, ct);
        if (addresses.Length == 0) return null;
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        var request = new byte[48];
        request[0] = 0x1B;  // LI = 0, VN = 3, Mode = 3 (client)
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        long sent = Environment.TickCount64;
        await udp.SendAsync(request, new IPEndPoint(addresses[0], 123), timeout.Token);
        var result = await udp.ReceiveAsync(timeout.Token);
        long roundTrip = Environment.TickCount64 - sent;
        byte[] r = result.Buffer;
        if (r.Length < 48) return null;
        ulong seconds = (ulong)r[40] << 24 | (ulong)r[41] << 16 | (ulong)r[42] << 8 | r[43];
        ulong fraction = (ulong)r[44] << 24 | (ulong)r[45] << 16 | (ulong)r[46] << 8 | r[47];
        if (seconds == 0) return null;
        var epoch = new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var time = epoch.AddSeconds(seconds).AddMilliseconds(fraction * 1000.0 / 0x1_0000_0000L);
        return time.AddMilliseconds(roundTrip / 2.0);
    }

    private void Save(DateTimeOffset now)
    {
        if (now > _state.LastUtc) _state.LastUtc = now;
        _state.LastAlive = now;
        _state.ZoneId = Clock.Zone.Id;
        try { RulesStore.Save(_path, _state); }
        catch (IOException) { }
    }
}
