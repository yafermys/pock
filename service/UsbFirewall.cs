using System.Diagnostics;
using System.Net.NetworkInformation;

namespace PhoneControl;

/// <summary>
/// Approvals over a USB cable: when the phone shares its connection over USB ("USB tethering"),
/// Windows sees a new network adapter. That network usually lands in the Public profile, where the
/// normal Pock rule (Private only) doesn't apply, so while such an adapter is up this opens the port
/// to that one link only (remote = the cable's subnet, local = the PC's address on it). The rule is
/// removed again when the cable is unplugged. Every request is still signed with the pairing key.
/// </summary>
public sealed class UsbFirewall : BackgroundService
{
    public const string RuleName = "PhoneControl-USB";

    private readonly int _port;
    private readonly ILogger<UsbFirewall> _log;
    private readonly SemaphoreSlim _changed = new(0);
    private string _applied = "";

    public UsbFirewall(ServiceConfig config, ILogger<UsbFirewall> log)
    {
        _port = config.Port;
        _log = log;
    }

    /// <summary>The netsh arguments for the links, or null when there is no cable (rule removed).</summary>
    public static string? RuleArguments(IReadOnlyList<Net.UsbLink> links, int port, string exe)
    {
        if (links.Count == 0) return null;
        string remote = string.Join(",", links.Select(l => l.Cidr).Distinct());
        string local = string.Join(",", links.Select(l => l.Local.ToString()).Distinct());
        return $"advfirewall firewall add rule name={RuleName} dir=in action=allow protocol=TCP localport={port} " +
               $"localip={local} remoteip={remote} profile=any program=\"{exe}\"";
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        void OnChange(object? s, EventArgs e) => _changed.Release();
        NetworkChange.NetworkAddressChanged += OnChange;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                Apply();
                // Address changes wake us right away; the timer is only a safety net.
                try { await _changed.WaitAsync(TimeSpan.FromSeconds(30), stop); }
                catch (OperationCanceledException) { break; }
                await Task.Delay(1500, stop).ContinueWith(_ => { }); // let DHCP settle
                while (_changed.CurrentCount > 0) _changed.Wait(0);
            }
        }
        finally
        {
            NetworkChange.NetworkAddressChanged -= OnChange;
            if (_applied.Length > 0) Netsh($"advfirewall firewall delete rule name={RuleName}");
        }
    }

    private void Apply()
    {
        string exe = Environment.ProcessPath ?? "";
        string? args = RuleArguments(Net.UsbLinks(), _port, exe);
        string want = args ?? "";
        if (want == _applied) return;

        Netsh($"advfirewall firewall delete rule name={RuleName}");
        if (args is not null && !Netsh(args)) return; // try again on the next change
        _applied = want;
        _log.LogInformation(args is null ? "USB link gone; USB firewall rule removed." : "USB link up; firewall opened for it: {Args}", args);
    }

    private bool Netsh(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo("netsh.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(10_000);
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "netsh failed");
            return false;
        }
    }
}
