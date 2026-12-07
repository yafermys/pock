using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace PhoneControl;

public sealed class Actions
{
    private const string UnlockPipeName = "PhoneUnlockCP";   // PhoneUnlockCP.dll ile aynı
    private static readonly byte[] UnlockMessage = Encoding.ASCII.GetBytes("UNLOCK");

    private readonly ILogger<Actions> _log;
    private readonly RuleCommands _rules;
    private readonly RulesStore _store;
    private readonly GateManager _doors;
    private readonly Updater _updater;

    public Actions(ILogger<Actions> log, RuleCommands rules, RulesStore store, GateManager doors, Updater updater)
    {
        _log = log;
        _rules = rules;
        _store = store;
        _doors = doors;
        _updater = updater;
    }

    public async Task<CommandResponse> ExecuteAsync(CommandRequest req, CommandContext ctx)
    {
        string cmd = req.Cmd.ToLowerInvariant();
        var device = ctx.Device;

        if (RuleCommands.Handles(cmd))
        {
            try { return _rules.Execute(cmd, req.Args, ctx); }
            catch (ArgumentException ex) { return CommandResponse.Fail("bad-args", ex.Message); }
            catch (Exception ex)
            {
                _log.LogError(ex, "Rule command failed: {Cmd}", cmd);
                return CommandResponse.Fail("internal", ex.Message);
            }
        }

        if (cmd is "update-status" or "update-check" or "update-install")
        {
            if (cmd == "update-install" && !device.AllowManage)
                return CommandResponse.Fail("forbidden", L.T("Bu cihazın güncelleme kurma izni yok.", "This phone isn't allowed to install updates."));
            if (cmd == "update-install")
            {
                var (ok, message) = await _updater.InstallAsync();
                return new CommandResponse { Ok = ok, Error = ok ? null : "update-failed", Message = message, Data = _updater.Status() };
            }
            var status = cmd == "update-check" ? await _updater.CheckAsync() : _updater.Status();
            return new CommandResponse { Ok = true, Data = status };
        }

        bool isPower = cmd is "shutdown" or "restart" or "cancel-shutdown";
        if (cmd == "unlock")
        {
            if (!device.AllowUnlock) return CommandResponse.Fail("forbidden", L.T("Bu cihazın kilit açma izni yok.", "This phone isn't allowed to unlock."));
        }
        if (isPower && !device.AllowPower) return CommandResponse.Fail("forbidden", L.T("Bu cihazın güç yönetimi izni yok.", "This phone isn't allowed to shut down or restart."));

        try
        {
            return cmd switch
            {
                "hello" => Hello(),
                "ping" or "status" => Ok(L.T("Bağlantı tamam.", "Connected.")),
                "lock" => Lock(device, req.Args is { ValueKind: System.Text.Json.JsonValueKind.Object } a &&
                                       a.TryGetProperty("mode", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String
                                       ? m.GetString() : null),
                "unlock" => await UnlockAsync(ctx),
                "shutdown" => RemotePower("/s", req.DelaySec, L.T("Bilgisayar kapatılacak.", "The computer will shut down.")),
                "restart" => RemotePower("/r", req.DelaySec, L.T("Bilgisayar yeniden başlatılacak.", "The computer will restart.")),
                "cancel-shutdown" => RunShutdown(["/a"], L.T("Planlanan kapatma iptal edildi.", "Scheduled shutdown cancelled.")),
                _ => CommandResponse.Fail("unknown-command", L.T($"Bilinmeyen komut: {req.Cmd}", $"Unknown command: {req.Cmd}")),
            };
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Command failed: {Cmd}", cmd);
            return CommandResponse.Fail("internal", ex.Message);
        }
    }

    public sealed record HelloData(int Version, string[] Features, string Machine, string? Lan, string? Tailscale, GateStatus Gate,
        string AppVersion, UpdateStatus Update, string? Mac, string? Broadcast);

    private CommandResponse Hello() => new()
    {
        Ok = true,
        Locked = IsLocked(),
        Data = new HelloData(Protocol.Version, Protocol.Features, Environment.MachineName, Net.LanAddress(),
                             Net.TailscaleAddress(), _doors.Status(), Updater.CurrentVersion, _updater.Status(),
                             Net.LanMac(), Net.LanBroadcast()),
    };

    /// <summary>Windows kilitli veya kapı ekranı açık.</summary>
    private bool? IsLocked() => _doors.Active ? true : Session.IsConsoleLocked();

    private CommandResponse Ok(string message) => new() { Ok = true, Message = message, Locked = IsLocked() };

    private CommandResponse Lock(Device device, string? mode)
    {
        if (mode is not null && !Settings.IsLockMode(mode))
            return CommandResponse.Fail("bad-args", "mode must be input, suspend or close.");
        bool windowsToo;
        lock (_store.Sync) windowsToo = _store.Settings.LockWindowsToo;
        _doors.Engage("manual", L.T($"{device.Name} tarafından kilitlendi.", $"Locked by {device.Name}."), mode);
        if (windowsToo)
        {
            try { Session.LockConsole(); }
            catch (Exception ex) { _log.LogDebug(ex, "Could not lock Windows"); }
        }
        return new CommandResponse { Ok = true, Message = L.T("Kilitlendi.", "Locked."), Locked = true };
    }

    private CommandResponse RemotePower(string mode, int? delaySec, string message)
    {
        var r = Power(mode, delaySec, message);
        if (r.Ok) _doors.MarkRemoteShutdown();
        return r;
    }

    private async Task<CommandResponse> UnlockAsync(CommandContext ctx)
    {
        // Kapı ekranı her yoldan (yerel ağ / Tailscale / Bluetooth) telefon onayıyla kalkar.
        bool hadGate = _doors.Active;
        if (hadGate) _doors.Approve(null, null, ctx.Device.Name);

        if (Session.IsConsoleLocked() != true)
            return new CommandResponse { Ok = true, Message = hadGate ? L.T("Bilgisayar açıldı.", "The computer is open.") : L.T("Ekran zaten açık.", "The screen is already unlocked."), Locked = false };

        // Windows kilit ekranı: Credential Provider ile. Uzaktan (Tailscale) yalnızca ayar açıksa.
        bool remoteAllowed;
        lock (_store.Sync) remoteAllowed = _store.Settings.AllowRemoteUnlock;
        if (ctx.Transport == Transport.Tailscale && !remoteAllowed)
            return new CommandResponse
            {
                Ok = hadGate,
                Error = hadGate ? null : "forbidden",
                Message = hadGate
                    ? L.T("Kapı ekranı kaldırıldı. Windows kilidi uzaktan açılamaz (ayarlardan izin verebilirsiniz).", "The gate screen is gone. Windows can't be unlocked remotely (you can allow it in settings).")
                    : L.T("Uzaktan (Tailscale) Windows kilidi açma kapalı. Ayarlardan açabilirsiniz.", "Unlocking Windows remotely (Tailscale) is off. You can turn it on in settings."),
                Locked = true,
            };

        try
        {
            using var pipe = new NamedPipeClientStream(".", UnlockPipeName, PipeDirection.Out);
            await pipe.ConnectAsync(3000);
            await pipe.WriteAsync(UnlockMessage);
            await pipe.FlushAsync();
        }
        catch (TimeoutException)
        {
            return CommandResponse.Fail("unlock-unavailable",
                L.T("Kilit ekranı eklentisine ulaşılamadı. KilitAcma-Kur.cmd ile kurulu ve kilit ekranı açık mı?", "Couldn't reach the lock screen add-on. Is it installed and is the lock screen showing?"));
        }
        catch (UnauthorizedAccessException)
        {
            return CommandResponse.Fail("unlock-denied", L.T("Pipe erişimi reddedildi. Servis SYSTEM olarak çalışmalı.", "Pipe access denied. The service has to run as SYSTEM."));
        }

        for (int i = 0; i < 16; i++)
        {
            await Task.Delay(500);
            if (Session.IsConsoleLocked() == false)
                return new CommandResponse { Ok = true, Message = L.T("Kilit açıldı.", "Unlocked."), Locked = false };
        }
        return CommandResponse.Fail("unlock-timeout",
            L.T("Sinyal gönderildi ama oturum açılmadı. Kayıtlı parola hatalı olabilir.", "The signal was sent but Windows didn't sign in. The stored password may be wrong."));
    }

    private static CommandResponse Power(string mode, int? delaySec, string message)
    {
        int delay = Math.Clamp(delaySec ?? 10, 0, 3600);
        return RunShutdown(
            [mode, "/t", delay.ToString(), "/c", L.T("PhoneControl: telefondan gönderilen komut", "Pock: command from the phone")],
            delay > 0 ? $"{message} ({delay} sn)" : message);
    }

    private static CommandResponse RunShutdown(string[] args, string message)
    {
        var psi = new ProcessStartInfo("shutdown.exe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("shutdown.exe could not be started.");
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(10_000);
        return p.ExitCode == 0
            ? new CommandResponse { Ok = true, Message = message }
            : CommandResponse.Fail("shutdown-failed", err.Trim());
    }
}
