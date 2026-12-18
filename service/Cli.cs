using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using QRCoder;

namespace PhoneControl;

public static class Cli
{
    private const string FirewallRule = "PhoneControl";

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0) return Usage();
        try
        {
            return args[0] switch
            {
                "pair" => Pair(args),
                "devices" => Devices(),
                "revoke" => Revoke(args),
                "install" => Install(),
                "uninstall" => Uninstall(args),
                "test-send" => await TestSendAsync(args),
                "lock-now" => Session.LockWorkStationDirect() ? 0 : 1,
                "agent" => Agent.AgentApp.Run(),
                "qr" => Qr(args),
                "recovery-code" => RecoveryCode(args),
                "version" => PrintVersion(),
                "apply-update" when args.Length >= 3 => Updater.Apply(args[1], args[2]),
                "app" => Agent.AgentApp.Run(showMain: true),
                "update-keygen" when args.Length >= 2 => UpdateKeygen(args[1]),
                "sign-manifest" when args.Length >= 3 => SignManifest(args[1], args[2]),
                "verify-manifest" when args.Length >= 2 => VerifyManifest(args[1]),
                "lan-ip" => PrintLanIp(),
                "uninstall-check" => UninstallCheck(args),
                "language" when args.Length >= 2 => SetLanguage(args[1]),
                _ => Usage(),
            };
        }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine("ERROR: Access denied. Run this from an elevated (administrator) terminal.");
            return 1;
        }
    }

    private static int Usage()
    {
        Console.WriteLine("""
            Pock

              app                             Open the Pock window
              install                         Install and start the service (admin)
              uninstall [--purge]             Remove the service; --purge also deletes pairings and rules
              pair [--name <name>] [--host <ip>] [--png <file>] [--invert] [--no-unlock] [--no-power] [--no-manage]
                                              Pair a new phone and show the QR code
              devices                         List paired phones
              revoke <device-id>              Remove a phone
              recovery-code [--if-missing] [--file <path>]
                                              Create a one-time recovery code
              test-send <cmd> [--device <id>] [--host <ip>] [--delay <s>] [--replay] [--bad-sig] [--old] [--args <json>]
                                              Send a signed test command, as a phone would
              serve                           Run the service in a console (development)
              version                         Print the version

            Commands: ping, status, lock, unlock, shutdown, restart, cancel-shutdown
            """);
        return 1;
    }

    // ---- Eslestirme ----------------------------------------------------------

    private static int Pair(string[] args)
    {
        var store = new DeviceStore();
        var config = store.LoadConfig();
        string name = Opt(args, "--name") ?? "Phone";
        string host = Opt(args, "--host") ?? GuessLanAddress() ?? "127.0.0.1";
        string? png = Opt(args, "--png");

        var (device, payload) = Pairing.Create(store, config, name, host, allowUnlock: !Has(args, "--no-unlock"),
                                               allowPower: !Has(args, "--no-power"), allowManage: !Has(args, "--no-manage"));

        using var generator = new QRCodeGenerator();
        using QRCodeData data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var ascii = new AsciiQRCode(data);
        Console.WriteLine(ascii.GetGraphicSmall(true, Has(args, "--invert")));

        if (png is not null)
        {
            using var pngQr = new PngByteQRCode(data);
            File.WriteAllBytes(png, pngQr.GetGraphic(10));
            Console.WriteLine($"QR PNG: {Path.GetFullPath(png)}");
        }

        Console.WriteLine($"Paired: {device.Name} ({device.Id})");
        Console.WriteLine($"Address: {host}:{config.Port}");
        if (Net.TailscaleAddress() is string ts) Console.WriteLine($"Tailscale: {ts}:{config.Port}");
        Console.WriteLine();
        Console.WriteLine("WARNING: this QR code contains the secret key that controls this computer.");
        Console.WriteLine("Don't screenshot or share it. If you saved a PNG, delete it after scanning.");
        Console.WriteLine("If the code won't scan, make the terminal font smaller or use --invert / --png.");
        return 0;
    }

    /// <summary>Kurulum betiği için: herhangi bir metni QR PNG'ye çevirir (ör. APK indirme adresi).</summary>
    private static int Qr(string[] args)
    {
        string? png = Opt(args, "--png");
        if (args.Length < 2 || png is null)
        {
            Console.Error.WriteLine("Usage: Pock qr <text> --png <file>");
            return 1;
        }
        using var generator = new QRCodeGenerator();
        using QRCodeData data = generator.CreateQrCode(args[1], QRCodeGenerator.ECCLevel.M);
        using var pngQr = new PngByteQRCode(data);
        File.WriteAllBytes(png, pngQr.GetGraphic(12));
        return 0;
    }

    /// <summary>
    /// Yeni tek kullanımlık kurtarma kodu üretir (yönetici). "--if-missing" ile yalnızca kod yoksa üretir.
    /// Servis çalışıyorsa ayarları dosyadan yeniden okuması için yeniden başlatılır.
    /// </summary>
    private static int RecoveryCode(string[] args)
    {
        if (!IsAdmin())
        {
            Console.Error.WriteLine("ERROR: Run this from an elevated (administrator) terminal.");
            return 1;
        }
        var devices = new DeviceStore();
        devices.EnsureDir();
        var store = new RulesStore(devices);
        if (Has(args, "--if-missing") && store.Settings.RecoveryCode is not null)
        {
            Console.WriteLine("A recovery code already exists.");
            return 2;
        }
        string code = RecoveryCodes.Generate();
        store.Settings.RecoveryCode = PasswordHash.Create(RecoveryCodes.Normalize(code));
        store.SaveSettings();

        // Kurulum sihirbazı için: kodu yalnızca dosyaya yaz (sihirbaz gösterip siler).
        if (Opt(args, "--file") is string outFile)
        {
            File.WriteAllText(outFile, code);
            return 0;
        }

        using (var svc = ServiceController.GetServices().FirstOrDefault(s => s.ServiceName == ServiceHost.ServiceName))
        {
            if (svc is not null && svc.Status == ServiceControllerStatus.Running)
            {
                svc.Stop();
                svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                svc.Start();
            }
        }

        Console.WriteLine();
        Console.WriteLine(L.T("KURTARMA KODU (tek kullanımlık):", "RECOVERY CODE (single use):"));
        Console.WriteLine();
        Console.WriteLine($"    {code}");
        Console.WriteLine();
        Console.WriteLine(L.T("Telefona ulaşılamazsa kapı ekranındaki şifre alanına girin. Kod bir kez kullanılınca geçersiz olur.", "If the phone can't be reached, type it into the password box on the gate screen. It stops working after one use."));
        Console.WriteLine(L.T("Bir kâğıda yazıp güvenli bir yerde saklayın. Bu kod bir daha gösterilmez.", "Write it down and keep it somewhere safe. It won't be shown again."));
        return 0;
    }

    private static int PrintVersion()
    {
        Console.WriteLine(Updater.CurrentVersion);
        return 0;
    }

    /// <summary>Güncelleme imza anahtar çifti üretir (paketle.ps1 ilk çalıştırmada). Özel anahtar paylaşılmamalı.</summary>
    private static int UpdateKeygen(string dir)
    {
        Directory.CreateDirectory(dir);
        string priv = Path.Combine(dir, "private.key"), pub = Path.Combine(dir, "public.key");
        if (File.Exists(priv))
        {
            Console.Error.WriteLine($"Already exists: {priv}");
            return 2;
        }
        var (privateKey, publicKey) = UpdateSignature.Generate();
        File.WriteAllText(priv, Convert.ToBase64String(privateKey));
        File.WriteAllText(pub, Convert.ToBase64String(publicKey));
        Console.WriteLine(Convert.ToBase64String(publicKey));
        return 0;
    }

    private static int SignManifest(string manifest, string privateKeyFile)
    {
        byte[] key = Convert.FromBase64String(File.ReadAllText(privateKeyFile).Trim());
        byte[] sig = UpdateSignature.Sign(File.ReadAllBytes(manifest), key);
        File.WriteAllText(manifest + ".sig", Convert.ToBase64String(sig));
        CryptographicOperations.ZeroMemory(key);
        return VerifyManifest(manifest);
    }

    private static int VerifyManifest(string manifest)
    {
        bool ok = UpdateSignature.Verify(File.ReadAllBytes(manifest), Convert.FromBase64String(File.ReadAllText(manifest + ".sig").Trim()));
        Console.WriteLine(ok ? "Signature OK (embedded public key)." : "SIGNATURE INVALID: does not verify with the embedded public key.");
        return ok ? 0 : 1;
    }

    private static int PrintLanIp()
    {
        string? ip = GuessLanAddress();
        if (ip is null) return 1;
        Console.WriteLine(ip);
        return 0;
    }

    private static int Devices()
    {
        var list = new DeviceStore().List();
        if (list.Count == 0)
        {
            Console.WriteLine("No paired devices.");
            return 0;
        }
        foreach (var d in list)
            Console.WriteLine($"{d.Id}  {d.Name,-20} {d.Created:yyyy-MM-dd HH:mm}  unlock={(d.AllowUnlock ? "yes" : "no")} power={(d.AllowPower ? "yes" : "no")} rules={(d.AllowManage ? "yes" : "no")}");
        return 0;
    }

    private static int Revoke(string[] args)
    {
        if (args.Length < 2) return Usage();
        bool removed = new DeviceStore().Remove(args[1]);
        Console.WriteLine(removed ? "Device removed." : "Device not found.");
        return removed ? 0 : 1;
    }

    private static string? GuessLanAddress() => Net.LanAddress();

    // ---- Kurulum -------------------------------------------------------------

    /// <summary>Kullanıcı oturumlarındaki ajanları ve eski sürüm süreçlerini kapatır (bu süreç hariç).</summary>
    private static void KillOtherInstances()
    {
        foreach (string name in new[] { "Pock", "PCKontrol", "PhoneControlService" })
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
            {
                using (p)
                {
                    try { if (p.Id != Environment.ProcessId) p.Kill(); } catch (Exception) { }
                }
            }
        }
    }

    private static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static int Install()
    {
        if (!IsAdmin())
        {
            Console.Error.WriteLine("ERROR: Installing needs an elevated (administrator) terminal.");
            return 1;
        }

        // Kurulum sihirbazı dosyaları Program Files'a koyar; servis bu exe'yi yerinde kullanır.
        // Servis SYSTEM olarak çalıştığından exe, kullanıcının yazamadığı bir klasörde olmalı.
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path not found.");
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!exe.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase))
            Console.WriteLine($"WARNING: the exe is outside Program Files ({exe}). That isn't safe for a SYSTEM service; use the installer.");
        string binPath = $"binPath= \"\\\"{exe}\\\"\"";

        // Zaten kuruluysa (güncelleme / eski sürümden geçiş): önce durdur.
        using var existing = ServiceController.GetServices().FirstOrDefault(s => s.ServiceName == ServiceHost.ServiceName);
        if (existing is not null && existing.Status != ServiceControllerStatus.Stopped)
        {
            Console.WriteLine("Stopping the existing service...");
            existing.Stop();
            existing.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
        }
        KillOtherInstances();

        var store = new DeviceStore();
        store.EnsureDir();
        int port = store.LoadConfig().Port;

        if (existing is null)
            Run("sc.exe", $"create {ServiceHost.ServiceName} {binPath} start= auto obj= LocalSystem DisplayName= \"Pock\"");
        else
            Run("sc.exe", $"config {ServiceHost.ServiceName} {binPath} start= auto obj= LocalSystem DisplayName= \"Pock\"");
        Run("sc.exe", $"description {ServiceHost.ServiceName} \"Pock: parental controls and remote locking from your phone\"");
        Run("sc.exe", $"failure {ServiceHost.ServiceName} reset= 86400 actions= restart/5000/restart/5000/restart/30000");
        Run("netsh.exe", $"advfirewall firewall delete rule name={FirewallRule}", quiet: true);
        Run("netsh.exe", $"advfirewall firewall delete rule name={FirewallRule}-Tailscale", quiet: true);
        Run("netsh.exe", $"advfirewall firewall delete rule name={UsbFirewall.RuleName}", quiet: true);
        Run("netsh.exe", $"advfirewall firewall add rule name={FirewallRule} dir=in action=allow protocol=TCP localport={port} profile=private program=\"{exe}\"");
        // Tailscale arayüzü "Genel" profilde görünebilir; yalnızca Tailscale adres aralığından izin ver.
        Run("netsh.exe", $"advfirewall firewall add rule name={FirewallRule}-Tailscale dir=in action=allow protocol=TCP localport={port} remoteip=100.64.0.0/10 program=\"{exe}\"");
        // Safe Mode: start the service there too, so the gate can't be skipped by booting into Safe Mode.
        foreach (string mode in new[] { "Minimal", "Network" })
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey($@"SYSTEM\CurrentControlSet\Control\SafeBoot\{mode}\{ServiceHost.ServiceName}");
            k.SetValue("", "Service");
        }
        // Wake-on-LAN: let wired/wireless adapters wake the computer with a magic packet (best effort;
        // the BIOS/UEFI setting is still needed on most machines).
        Run("powershell.exe", "-NoProfile -NonInteractive -Command \"Get-NetAdapter -Physical | ForEach-Object { " +
            "try { Set-NetAdapterPowerManagement -Name $_.Name -WakeOnMagicPacket Enabled -ErrorAction Stop } catch {} }\"", quiet: true);
        Run("sc.exe", $"start {ServiceHost.ServiceName}");

        Console.WriteLine(existing is null ? $"Installed: {exe}" : $"Updated: {exe}");
        Console.WriteLine($"Port {port} is open on the Private network profile only.");
        return 0;
    }

    private static int Uninstall(string[] args)
    {
        if (!IsAdmin())
        {
            Console.Error.WriteLine("ERROR: Run this from an elevated (administrator) terminal.");
            return 1;
        }
        using (var svc = ServiceController.GetServices().FirstOrDefault(s => s.ServiceName == ServiceHost.ServiceName))
        {
            if (svc is not null && svc.Status != ServiceControllerStatus.Stopped)
            {
                svc.Stop();
                svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
        }
        Run("sc.exe", $"delete {ServiceHost.ServiceName}", quiet: true);
        foreach (string mode in new[] { "Minimal", "Network" })
        {
            try { Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree($@"SYSTEM\CurrentControlSet\Control\SafeBoot\{mode}\{ServiceHost.ServiceName}", false); }
            catch (Exception) { }
        }
        SiteBlocker.Cleanup();
        Run("netsh.exe", $"advfirewall firewall delete rule name={FirewallRule}", quiet: true);
        Run("netsh.exe", $"advfirewall firewall delete rule name={FirewallRule}-Tailscale", quiet: true);
        Run("netsh.exe", $"advfirewall firewall delete rule name={UsbFirewall.RuleName}", quiet: true);
        KillOtherInstances();

        // Eski sürümün (betikle kurulan) klasörü.
        string legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PhoneControl");
        try { if (Directory.Exists(legacy)) Directory.Delete(legacy, recursive: true); }
        catch (Exception) { }

        if (Has(args, "--purge"))
        {
            string data = new DeviceStore().DataDir;
            if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
            Console.WriteLine("Pairings deleted.");
        }
        Console.WriteLine("Service removed.");
        return 0;
    }

    /// <summary>
    /// Asked by the uninstaller. Exit codes: 0 = go ahead, 2 = PIN required, 3 = wrong PIN.
    /// Once a phone is paired and a parent PIN or unlock password exists, uninstalling needs one of them
    /// (or the recovery code).
    /// </summary>
    private static int UninstallCheck(string[] args)
    {
        var devices = new DeviceStore();
        if (!Directory.Exists(devices.DataDir) || devices.List().Count == 0) return 0;
        var store = new RulesStore(devices);
        PasswordHash? parent, gate, recovery;
        lock (store.Sync)
        {
            parent = store.Settings.ParentPin;
            gate = store.Settings.GatePassword;
            recovery = store.Settings.RecoveryCode;
        }
        var activity = new ActivityLog(devices);
        if (parent is null && gate is null)
        {
            activity.Add("uninstall", L.T("Pock kaldırılıyor (PIN tanımlı değildi).", "Pock is being uninstalled (no PIN was set)."));
            return 0;
        }
        string? pin = Opt(args, "--pin");
        if (pin is null) return 2;
        bool ok = parent?.Verify(pin) == true || gate?.Verify(pin) == true ||
                  (recovery is not null && RecoveryCodes.LooksLikeCode(pin) && recovery.Verify(RecoveryCodes.Normalize(pin)));
        activity.Add("uninstall", ok
            ? L.T("Pock kaldırılıyor (PIN doğru girildi).", "Pock is being uninstalled (correct PIN).")
            : L.T("Pock kaldırılmaya çalışıldı: yanlış PIN.", "Someone tried to uninstall Pock: wrong PIN."));
        return ok ? 0 : 3;
    }

    /// <summary>Installer: use the language picked in setup (en / tr).</summary>
    private static int SetLanguage(string language)
    {
        if (!L.IsLanguage(language)) return 1;
        var devices = new DeviceStore();
        devices.EnsureDir();
        var store = new RulesStore(devices);
        lock (store.Sync)
        {
            store.Settings.Language = language;
            store.SaveSettings();
        }
        return 0;
    }

    private static void Run(string exe, string arguments, bool quiet = false)
    {
        var psi = new ProcessStartInfo(exe, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (!quiet && p.ExitCode != 0)
            Console.WriteLine($"[{Path.GetFileName(exe)} {arguments.Split(' ')[0]}] exit code {p.ExitCode}: {output.Trim()}");
    }

    // ---- Test istemcisi -------------------------------------------------------

    private static async Task<int> TestSendAsync(string[] args)
    {
        if (args.Length < 2) return Usage();
        var store = new DeviceStore();
        var devices = store.List();
        string? deviceId = Opt(args, "--device") ?? devices.FirstOrDefault()?.Id;
        Device? device = deviceId is null ? null : store.Find(deviceId);
        if (device is null)
        {
            Console.Error.WriteLine("ERROR: Device not found. Run 'pair' first.");
            return 1;
        }

        byte[] key = store.GetKey(device);
        string host = Opt(args, "--host") ?? "127.0.0.1";
        int port = store.LoadConfig().Port;
        string? delay = Opt(args, "--delay");

        bool v1 = Has(args, "--v1");
        byte[] encKey = Crypto.DeriveEncKey(key);
        var inner = new CommandInner
        {
            Cmd = args[1],
            DelaySec = delay is null ? null : int.Parse(delay),
            // "--args @dosya.json" dosyadan okur (PowerShell 5.1 boşluklu JSON argümanlarını bozar).
            Args = Opt(args, "--args") is string json
                ? JsonDocument.Parse(json.StartsWith('@') ? File.ReadAllText(json[1..]) : json).RootElement.Clone()
                : null,
        };
        var req = new CommandRequest
        {
            DeviceId = device.Id,
            Ts = Protocol.NowMs() - (Has(args, "--old") ? 60_000 : 0),
            Nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
        };
        if (v1)
        {
            req.Cmd = inner.Cmd;
            req.DelaySec = inner.DelaySec;
            req.Args = inner.Args;
        }
        else
        {
            req.V = 2;
            (req.Iv, req.Payload) = Crypto.Encrypt(encKey, JsonSerializer.SerializeToUtf8Bytes(inner, Protocol.Json), req.Nonce);
        }
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(req, Protocol.Json);
        string signature = Protocol.Sign(key, body);
        if (Has(args, "--bad-sig"))
        {
            byte[] s = Convert.FromBase64String(signature);
            s[0] ^= 0xFF;
            signature = Convert.ToBase64String(s);
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        int sends = Has(args, "--replay") ? 2 : 1;
        int exit = 0;
        for (int i = 1; i <= sends; i++)
        {
            using var content = new ByteArrayContent(body);
            content.Headers.ContentType = new("application/json");
            using var msg = new HttpRequestMessage(HttpMethod.Post, $"http://{host}:{port}{Protocol.CommandPath}") { Content = content };
            msg.Headers.Add(Protocol.SignatureHeader, signature);

            using var resp = await http.SendAsync(msg);
            byte[] respBody = await resp.Content.ReadAsByteArrayAsync();
            string? respSig = resp.Headers.TryGetValues(Protocol.SignatureHeader, out var v) ? v.FirstOrDefault() : null;
            string sigState = respSig is null ? "yok" : Protocol.VerifySignature(key, respBody, respSig) ? "valid" : "INVALID";

            string shown = Encoding.UTF8.GetString(respBody);
            if (!v1 && respSig is not null)
            {
                var env = JsonSerializer.Deserialize<EncryptedResponse>(respBody, Protocol.Json);
                byte[]? plain = env is null ? null : Crypto.Decrypt(encKey, env.Iv, env.Payload, req.Nonce);
                shown = plain is null ? "DECRYPT FAILED: " + shown : Encoding.UTF8.GetString(plain);
            }
            Console.WriteLine($"[{i}] HTTP {(int)resp.StatusCode}  response signature: {sigState}");
            Console.WriteLine($"    {shown}");
            if (!resp.IsSuccessStatusCode) exit = 1;
        }
        CryptographicOperations.ZeroMemory(key);
        return exit;
    }

    // ---- Yardimcilar ----------------------------------------------------------

    private static string? Opt(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static bool Has(string[] args, string name) => args.Contains(name);
}
