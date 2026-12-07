using System.Diagnostics;

namespace PhoneControl;

/// <summary>Her 5 saniyede kullanımı ölçer, kural motorunu ve şifre kapısını çalıştırır, ajanı ayakta tutar.</summary>
public sealed class UsageMonitor : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(30);

    private readonly RulesStore _store;
    private readonly ProcessGate _gate;
    private readonly AgentHost _agent;
    private readonly ActivityLog _activity;
    private readonly GateManager _doors;
    private readonly ILogger<UsageMonitor> _log;
    private readonly Engine _engine = new();

    public UsageMonitor(RulesStore store, ProcessGate gate, AgentHost agent, ActivityLog activity, GateManager doors,
                        ILogger<UsageMonitor> log)
    {
        _store = store;
        _gate = gate;
        _agent = agent;
        _activity = activity;
        _doors = doors;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _gate.Start();
        DateTimeOffset last = Clock.UtcNow;
        DateTimeOffset lastSave = last;
        using var timer = new PeriodicTimer(Interval);

        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                DateTimeOffset now = Clock.UtcNow;
                // Uyku / askıya alma sonrası büyük boşlukları kullanım sayma.
                double dt = Math.Clamp((now - last).TotalSeconds, 0, 15);
                last = now;

                try
                {
                    _agent.EnsureRunning();
                    string? user = Session.ConsoleUserSid();
                    var snap = new Snapshot(now, Session.IsConsoleLocked(), ProcInfoProvider.ConsoleSession(), user);
                    List<EngineAction> actions;
                    lock (_store.Sync)
                    {
                        if (user is not null) _store.ActiveUser = user;
                        actions = _engine.Tick(_store.Rules, _store.Usage, snap, dt, out bool rulesChanged);
                        if (rulesChanged) _store.SaveRules();
                        if (now - lastSave >= SaveInterval)
                        {
                            _store.SaveUsage();
                            lastSave = now;
                        }
                    }
                    foreach (var action in actions) Apply(action);
                    _doors.EndTick();
                    _gate.Sweep(snap);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Usage tick failed");
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_store.Sync) _store.SaveUsage();
        }
    }

    private void Apply(EngineAction action)
    {
        try
        {
            switch (action)
            {
                case NotifyAction n:
                    _agent.Notify(n.Title, n.Message);
                    break;
                case KillAction k:
                    int count = SessionProcesses.KillPids(k.Pids);
                    if (count > 0) _log.LogInformation("Rule closed {Label} ({Count})", k.Label, count);
                    break;
                case LockAction:
                    Session.LockConsole();
                    break;
                case ShutdownAction s:
                    var psi = new ProcessStartInfo("shutdown.exe") { CreateNoWindow = true, UseShellExecute = false };
                    foreach (var a in new[] { "/s", "/t", s.DelaySec.ToString(), "/c", s.Reason }) psi.ArgumentList.Add(a);
                    Process.Start(psi)?.Dispose();
                    break;
                case LogAction l:
                    _activity.Add(l.Type, l.Text);
                    break;
                case GateAction g when g.Reason == "manual":
                    _doors.Engage(g.Reason, g.Message);
                    break;
                case GateAction g:
                    _doors.RequestTimeGate(g.Reason, g.Message);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not apply {Action}", action);
        }
    }
}
