using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using QRCoder;
using Windows.Devices.Radios;

namespace PhoneControl.Agent;

/// <summary>
/// Kapı ekranı: tüm monitörleri kaplayan, en üstte kalan tam ekran. Telefon onayı, QR okutma,
/// açma şifresi / ebeveyn PIN'i veya kurtarma kodu girilmeden kalkmaz. Kararı her zaman servis verir.
///
/// Kapı açıkken de erişilebilenler: Wi-Fi ve Bluetooth açma/kapatma, ağ / Bluetooth / kurtarma
/// ayarları. Ayarlar penceresine 3 dakikalığına yol verilir; başka bir pencereye geçilirse kapı geri gelir.
/// </summary>
internal sealed class GateController : IDisposable
{
    private static readonly TimeSpan SettingsAllowance = TimeSpan.FromMinutes(3);
    private static readonly HashSet<string> SettingsProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SystemSettings", "ApplicationFrameHost",
    };

    private readonly AgentPipe _pipe;
    private readonly List<GateForm> _forms = new();
    private readonly System.Windows.Forms.Timer _keepOnTop = new() { Interval = 400 };
    private AgentMessage? _state;
    private DateTimeOffset _settingsUntil = DateTimeOffset.MinValue;
    private ReturnBar? _returnBar;
    private bool _muted;

    public GateController(AgentPipe pipe)
    {
        _pipe = pipe;
        _keepOnTop.Tick += (_, _) => KeepOnTop();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) =>
        {
            if (_state?.Ok == true) Rebuild();
        };
    }

    public bool Visible => _forms.Count > 0;

    public void Apply(AgentMessage msg)
    {
        _state = msg;
        if (msg.Ok == true)
        {
            if (_forms.Count == 0) Rebuild();
            else foreach (var f in _forms) f.Update(msg);
            // "Yalnızca ekran ve giriş" modunda uygulamalar çalışır; sesleri kapatılır.
            if (msg.Mode == "input" && !_muted)
            {
                AudioMute.Mute();
                _muted = true;
            }
        }
        else
        {
            CloseAll();
        }
    }

    public void ShowResult(AgentMessage msg) => _forms.FirstOrDefault(f => f.IsPrimary)?.ShowResult(msg);

    private void Rebuild()
    {
        CloseAll(keepAudio: true);
        if (_state is null) return;
        foreach (var screen in Screen.AllScreens)
        {
            var f = new GateForm(screen, screen.Primary, _state);
            f.PasswordSubmitted += pw => _pipe.Send(new AgentMessage { Type = "gate-password", Password = pw });
            f.ApprovalRequested += () => _pipe.Send(new AgentMessage { Type = "gate-request" });
            f.SettingsRequested += OpenSettings;
            _forms.Add(f);
            f.Show();
        }
        KeyboardBlocker.Start();
        _keepOnTop.Start();
        KeepOnTop();
    }

    private void CloseAll(bool keepAudio = false)
    {
        _keepOnTop.Stop();
        KeyboardBlocker.Stop();
        EndSettings();
        foreach (var f in _forms) f.CloseForReal();
        _forms.Clear();
        MemoryTrim.After(TimeSpan.FromSeconds(3));
        if (!keepAudio && _muted)
        {
            AudioMute.Restore();
            _muted = false;
        }
    }

    /// <summary>Windows Ayarlar'ın bir sayfasını açar ve kapıyı kısa süreliğine o pencereye bırakır.</summary>
    private void OpenSettings(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception)
        {
            return;
        }
        _settingsUntil = DateTimeOffset.UtcNow + SettingsAllowance;
        foreach (var f in _forms) f.TopMost = false;
        _returnBar ??= new ReturnBar(EndSettings);
        _returnBar.Show();
    }

    private void EndSettings()
    {
        _settingsUntil = DateTimeOffset.MinValue;
        _returnBar?.Close();
        _returnBar = null;
    }

    /// <summary>Başka bir pencere öne geçerse kapıyı yeniden öne al (izin verilen Ayarlar penceresi hariç).</summary>
    private void KeepOnTop()
    {
        var now = DateTimeOffset.UtcNow;
        if (now < _settingsUntil)
        {
            _returnBar?.SetRemaining(_settingsUntil - now);
            string? fg = Foreground.ProcessName();
            if (Foreground.IsOwn() || (fg is not null && SettingsProcesses.Contains(fg))) return;
        }
        if (_settingsUntil != DateTimeOffset.MinValue) EndSettings();

        foreach (var f in _forms)
        {
            if (f.WindowState != FormWindowState.Normal) f.WindowState = FormWindowState.Normal;
            f.TopMost = true;
        }
        var primary = _forms.FirstOrDefault(f => f.IsPrimary);
        if (primary is not null && Form.ActiveForm is not GateForm)
        {
            primary.BringToFront();
            primary.Activate();
            primary.FocusInput();
        }
    }

    public void Dispose() => CloseAll();
}

/// <summary>Ayarlar açıkken üstte duran "kilit ekranına dön" çubuğu.</summary>
internal sealed class ReturnBar : Form
{
    private readonly Label _text;

    public ReturnBar(Action onReturn)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Tag = "surface";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10f);
        Size = new Size(460, 44);
        var area = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + 8);

        _text = new Label { Bounds = new Rectangle(12, 12, 300, 22), Tag = "sub" };
        var back = new Button { Text = L.T("Kilit ekranına dön", "Back to the lock screen"), Bounds = new Rectangle(310, 6, 140, 32), Tag = "primary" };
        back.Click += (_, _) => onReturn();
        Controls.AddRange([_text, back]);
        Themes.Bind(this);
    }

    protected override bool ShowWithoutActivation => true;

    public void SetRemaining(TimeSpan t) => _text.Text = L.T($"Ayarlar açık · {t.Minutes}:{t.Seconds:00} sonra kapanır", $"Settings open · closes in {t.Minutes}:{t.Seconds:00}");
}

internal sealed class GateForm : Form
{
    private readonly Label _title;
    private readonly Label _message;
    private readonly PictureBox? _qr;
    private readonly Label? _how;
    private readonly TextBox? _password;
    private readonly Button? _open;
    private readonly Label? _result;
    private readonly Panel? _passwordPanel;
    private readonly Button? _request;
    private readonly FlowLayoutPanel? _system;
    private readonly Button? _wifi;
    private readonly Button? _bluetooth;
    private readonly Label? _note;
    private bool _allowClose;

    public bool IsPrimary { get; }
    public event Action<string>? PasswordSubmitted;
    public event Action? ApprovalRequested;
    public event Action<string>? SettingsRequested;

    public GateForm(Screen screen, bool primary, AgentMessage state)
    {
        IsPrimary = primary;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = screen.Bounds;
        TopMost = true;
        ShowInTaskbar = primary;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 11f);
        KeyPreview = true;
        Text = "Pock";

        _title = new Label { Text = L.T("Bu bilgisayar kilitli", "This computer is locked"), Font = new Font("Segoe UI Semibold", 28f), AutoSize = true };
        _message = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(Math.Min(900, screen.Bounds.Width - 80), 0),
            Font = new Font("Segoe UI", 13f),
            Tag = "sub",
        };
        Controls.Add(_title);
        Controls.Add(_message);

        if (primary)
        {
            _qr = new PictureBox { Size = new Size(220, 220), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White };
            _how = new Label
            {
                Text = L.T("Açmak için telefondaki Pock uygulamasında bu bilgisayarı açın ve \"Kilidi aç\" deyin,\n", "To unlock, open this computer in the Pock app on your phone and tap \"Unlock\",\n") +
                       L.T("veya ana ekrandan \"Kilit ekranı QR'ını okut\" ile bu kodu okutun.", "or tap \"Scan lock screen QR\" on the home screen and scan this code."),
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Tag = "sub",
            };

            _passwordPanel = new Panel { Size = new Size(420, 72) };
            _password = new TextBox
            {
                UseSystemPasswordChar = true,
                PlaceholderText = L.T("Açma şifresi, ebeveyn PIN'i veya kurtarma kodu", "Unlock password, parent PIN or recovery code"),
                Bounds = new Rectangle(0, 0, 300, 32),
                MaxLength = 64,
                Font = new Font("Segoe UI", 12f),
            };
            _open = new Button { Text = L.T("Aç", "Unlock"), Bounds = new Rectangle(308, 0, 112, 32), Tag = "primary" };
            _result = new Label { Bounds = new Rectangle(0, 40, 420, 24), Tag = "error" };
            _open.Click += (_, _) => Submit();
            _password.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                Submit();
            };
            _passwordPanel.Controls.AddRange([_password, _open, _result]);

            _request = new Button { Text = L.T("Telefondan onay iste", "Ask the phone for approval"), AutoSize = true, Padding = new Padding(12, 4, 12, 4) };
            _request.Click += (_, _) =>
            {
                ApprovalRequested?.Invoke();
                _request.Enabled = false;
                _request.Text = L.T("İstek gönderildi", "Request sent");
            };

            // Kapı açıkken de erişilebilen sistem denetimleri.
            _system = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight };
            _wifi = SystemButton("Wi-Fi", (_, _) => _ = ToggleRadio(RadioKind.WiFi, _wifi!, "Wi-Fi"));
            _bluetooth = SystemButton("Bluetooth", (_, _) => _ = ToggleRadio(RadioKind.Bluetooth, _bluetooth!, "Bluetooth"));
            _system.Controls.AddRange([
                _wifi,
                _bluetooth,
                SystemButton(L.T("Ağ ayarları", "Network settings"), (_, _) => SettingsRequested?.Invoke("ms-settings:network-wifi")),
                SystemButton(L.T("Bluetooth ayarları", "Bluetooth settings"), (_, _) => SettingsRequested?.Invoke("ms-settings:bluetooth")),
                SystemButton(L.T("Kurtarma seçenekleri", "Recovery options"), (_, _) => SettingsRequested?.Invoke("ms-settings:recovery")),
            ]);
            _note = new Label { AutoSize = true, Tag = "sub" };

            Controls.AddRange([_qr, _how, _passwordPanel, _request, _system, _note]);
            _ = RefreshRadios();
        }

        Update(state);
        Themes.Bind(this);
        Resize += (_, _) => Arrange();
        Shown += (_, _) => Arrange();
    }

    private static Button SystemButton(string text, EventHandler onClick)
    {
        var b = new Button { Text = text, AutoSize = true, Padding = new Padding(10, 4, 10, 4), Margin = new Padding(4) };
        b.Click += onClick;
        return b;
    }

    private async Task RefreshRadios()
    {
        if (_wifi is null || _bluetooth is null) return;
        var wifi = await RadioSwitch.GetAsync(RadioKind.WiFi);
        var bt = await RadioSwitch.GetAsync(RadioKind.Bluetooth);
        if (IsDisposed) return;
        _wifi.Text = wifi is null ? L.T("Wi-Fi yok", "No Wi-Fi") : L.T($"Wi-Fi: {(wifi.Value ? "Açık" : "Kapalı")}", $"Wi-Fi: {(wifi.Value ? "On" : "Off")}");
        _wifi.Enabled = wifi is not null;
        _bluetooth.Text = bt is null ? L.T("Bluetooth yok", "No Bluetooth") : L.T($"Bluetooth: {(bt.Value ? "Açık" : "Kapalı")}", $"Bluetooth: {(bt.Value ? "On" : "Off")}");
        _bluetooth.Enabled = bt is not null;
        Arrange();
    }

    private async Task ToggleRadio(RadioKind kind, Button button, string name)
    {
        button.Enabled = false;
        bool? on = await RadioSwitch.GetAsync(kind);
        if (on is not null && !await RadioSwitch.SetAsync(kind, !on.Value) && _result is not null)
            _result.Text = L.T($"{name} değiştirilemedi.", $"Couldn't change {name}.");
        await Task.Delay(800);
        await RefreshRadios();
    }

    public void Update(AgentMessage state)
    {
        _message.Text = string.IsNullOrWhiteSpace(state.Message) ? L.T("Devam etmek için telefondan onay gerekiyor.", "Approval from the phone is needed to continue.") : state.Message;
        if (state.Mode == "suspend") _message.Text += L.T("\nAçık uygulamalar donduruldu; kilit açılınca kaldıkları yerden devam edecek.", "\nOpen apps are paused and will pick up where they left off once unlocked.");
        if (_qr is not null && state.Qr is not null)
        {
            using var gen = new QRCodeGenerator();
            using var data = gen.CreateQrCode(state.Qr, QRCodeGenerator.ECCLevel.M);
            using var png = new PngByteQRCode(data);
            using var ms = new MemoryStream(png.GetGraphic(8));
            var old = _qr.Image;
            _qr.Image = Image.FromStream(ms);
            old?.Dispose();
        }
        if (_passwordPanel is not null) _passwordPanel.Visible = state.HasPassword == true;
        if (_note is not null) _note.Text = state.Note ?? "";
        Arrange();
    }

    public void ShowResult(AgentMessage msg)
    {
        if (_result is null || _password is null || _open is null) return;
        if (msg.Ok == true)
        {
            _result.Tag = "success";
            _result.Text = msg.Message ?? L.T("Açılıyor…", "Unlocking…");
            Themes.Style(_passwordPanel!);
            return;
        }
        _result.Tag = "error";
        Themes.Style(_passwordPanel!);
        _result.Text = msg.AttemptsLeft is int n ? $"{msg.Message} Kalan deneme: {n}" : msg.Message ?? L.T("Şifre yanlış.", "Wrong password.");
        _password.Clear();
        _open.Enabled = true;
        FocusInput();
    }

    public void FocusInput()
    {
        if (_password is { Visible: true } && !_password.Focused) _password.Focus();
    }

    private void Submit()
    {
        if (_password is null || _open is null || _password.TextLength == 0) return;
        _open.Enabled = false;
        if (_result is not null) _result.Text = L.T("Kontrol ediliyor…", "Checking…");
        PasswordSubmitted?.Invoke(_password.Text);
    }

    /// <summary>Öğeleri ekranın ortasında alt alta dizer.</summary>
    private void Arrange()
    {
        int cx = ClientSize.Width / 2;
        int y = Math.Max(30, ClientSize.Height / 2 - (IsPrimary ? 380 : 60));
        void Place(Control? c, int gap)
        {
            if (c is null || !c.Visible) return;
            c.Location = new Point(cx - c.Width / 2, y);
            y += c.Height + gap;
        }
        Place(_title, 12);
        Place(_message, 24);
        if (!IsPrimary) return;
        Place(_qr, 12);
        Place(_how, 24);
        Place(_passwordPanel, 8);
        Place(_request, 28);
        Place(_system, 8);
        Place(_note, 0);
    }

    public void CloseForReal()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 vb. ile kapatılamaz; Windows kapanıyorsa engelleme.
        if (!_allowClose && e.CloseReason != CloseReason.WindowsShutDown && e.CloseReason != CloseReason.TaskManagerClosing)
            e.Cancel = true;
        base.OnFormClosing(e);
    }
}

/// <summary>Kapı ekranı açıkken Win tuşu, Alt+Tab, Alt+Esc, Ctrl+Esc ve Alt+F4'ü engeller.</summary>
internal static class KeyboardBlocker
{
    private const int WH_KEYBOARD_LL = 13;
    private const int LLKHF_ALTDOWN = 0x20;
    private const int VK_TAB = 0x09, VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_F4 = 0x73, VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_CONTROL = 0x11;

    private static IntPtr _hook;
    private static readonly HookProc Proc = Hook;

    private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public int vkCode, scanCode, flags, time;
        public IntPtr extra;
    }

    public static void Start()
    {
        if (_hook != IntPtr.Zero) return;
        using var module = Process.GetCurrentProcess().MainModule;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, Proc, GetModuleHandle(module?.ModuleName), 0);
    }

    public static void Stop()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private static IntPtr Hook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            bool alt = (k.flags & LLKHF_ALTDOWN) != 0;
            bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            if (k.vkCode is VK_LWIN or VK_RWIN) return 1;
            if (alt && k.vkCode is VK_TAB or VK_ESCAPE or VK_F4 or VK_SPACE) return 1;
            if (ctrl && k.vkCode == VK_ESCAPE) return 1;
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
