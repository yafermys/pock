using System.Drawing;
using System.Windows.Forms;

namespace PhoneControl.Agent;

/// <summary>Şifreli uygulama açılırken gösterilen pencere. Uygulama bu sırada dondurulmuş bekler.</summary>
internal sealed class PasswordForm : Form
{
    private readonly TextBox _password;
    private readonly Label _error;
    private readonly Button _ok;
    private bool _closingSilently;

    public event Action<string>? Submitted;
    public event Action? Cancelled;

    public PasswordForm(string title, string app)
    {
        Text = "Pock";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10f);
        ClientSize = new Size(380, 200);
        Icon = SystemIcons.Shield;

        var header = new Label
        {
            Text = L.T($"{title} şifre ile korunuyor", $"{title} is password protected"),
            Font = new Font("Segoe UI Semibold", 12f),
            AutoSize = false,
            Bounds = new Rectangle(20, 16, 340, 28),
        };
        var sub = new Label
        {
            Text = string.IsNullOrEmpty(app) ? L.T("Devam etmek için şifreyi girin.", "Enter the password to continue.") : L.T($"{app} açılıyor. Devam etmek için şifreyi girin.", $"{app} is opening. Enter the password to continue."),
            AutoSize = false,
            Bounds = new Rectangle(20, 46, 340, 40),
            Tag = "sub",
        };
        _password = new TextBox { UseSystemPasswordChar = true, Bounds = new Rectangle(20, 90, 340, 28), MaxLength = 64 };
        _error = new Label { AutoSize = false, Bounds = new Rectangle(20, 122, 340, 22), Tag = "error" };
        _ok = new Button { Text = L.T("Aç", "Open"), Bounds = new Rectangle(176, 152, 88, 32), DialogResult = DialogResult.None };
        var cancel = new Button { Text = L.T("İptal", "Cancel"), Bounds = new Rectangle(272, 152, 88, 32) };

        _ok.Click += (_, _) => Submit();
        cancel.Click += (_, _) => Close();
        AcceptButton = _ok;
        CancelButton = cancel;
        Controls.AddRange([header, sub, _password, _error, _ok, cancel]);
        Shown += (_, _) => _password.Focus();
        Themes.Bind(this);
    }

    private void Submit()
    {
        if (_password.TextLength == 0) return;
        _ok.Enabled = false;
        _error.Text = L.T("Kontrol ediliyor…", "Checking…");
        Submitted?.Invoke(_password.Text);
    }

    public void ShowError(string message, int? attemptsLeft)
    {
        _error.Text = attemptsLeft is int n ? $"{message} Kalan deneme: {n}" : message;
        _password.Clear();
        _password.Focus();
        _ok.Enabled = true;
    }

    public void CloseSilently()
    {
        _closingSilently = true;
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (!_closingSilently) Cancelled?.Invoke();
        base.OnFormClosed(e);
    }
}

/// <summary>Sağ alt köşede birkaç saniye görünen bildirim.</summary>
internal sealed class NotifyForm : Form
{
    private static readonly List<NotifyForm> Open = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 8000 };

    private NotifyForm(string title, string message)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Tag = "surface";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10f);
        Padding = new Padding(16);

        var titleLabel = new Label
        {
            Text = title,
            Font = new Font("Segoe UI Semibold", 11f),
            AutoSize = true,
            MaximumSize = new Size(320, 0),
            Location = new Point(16, 12),
        };
        var body = new Label
        {
            Text = message,
            AutoSize = true,
            MaximumSize = new Size(320, 0),
            Tag = "sub",
            Location = new Point(16, 40),
        };
        Controls.Add(titleLabel);
        Controls.Add(body);
        ClientSize = new Size(352, Math.Max(80, 40 + TextRenderer.MeasureText(message, Font, new Size(320, 0),
                                                       TextFormatFlags.WordBreak).Height + 20));

        Click += (_, _) => Close();
        body.Click += (_, _) => Close();
        _timer.Tick += (_, _) => Close();
        Themes.Bind(this);
    }

    protected override bool ShowWithoutActivation => true;

    public static void Show(string title, string message)
    {
        var f = new NotifyForm(title, message);
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        int bottom = area.Bottom - 12 - Open.Sum(o => o.Height + 8);
        f.Location = new Point(area.Right - f.Width - 12, bottom - f.Height);
        Open.Add(f);
        f.FormClosed += (_, _) => Open.Remove(f);
        f.Show();
        f._timer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Tepsi menüsünden ek süre isteme.</summary>
internal sealed class TimeRequestForm : Form
{
    private readonly ComboBox _target;
    private readonly ComboBox _minutes;
    private readonly TextBox _note;
    private readonly List<(string Id, string Name)> _targets;

    public string Target => _targets[Math.Max(0, _target.SelectedIndex)].Id;
    public int Minutes => (int)_minutes.SelectedItem!;
    public string? Note => string.IsNullOrWhiteSpace(_note.Text) ? null : _note.Text.Trim();

    public TimeRequestForm(List<(string Id, string Name)> targets)
    {
        _targets = targets;
        Text = L.T("Ek süre iste", "Ask for more time");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10f);
        ClientSize = new Size(360, 230);

        Controls.Add(new Label { Text = L.T("Ne için?", "For what?"), Bounds = new Rectangle(16, 16, 320, 22) });
        _target = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(16, 40, 328, 28) };
        _target.Items.AddRange(targets.Select(t => (object)t.Name).ToArray());
        _target.SelectedIndex = 0;

        Controls.Add(new Label { Text = L.T("Ne kadar?", "How long?"), Bounds = new Rectangle(16, 74, 320, 22) });
        _minutes = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(16, 98, 120, 28) };
        _minutes.Items.AddRange([15, 30, 45, 60]);
        _minutes.SelectedIndex = 0;

        _note = new TextBox { PlaceholderText = L.T("Not (isteğe bağlı)", "Note (optional)"), Bounds = new Rectangle(16, 136, 328, 28), MaxLength = 200 };
        var ok = new Button { Text = L.T("Gönder", "Send"), DialogResult = DialogResult.OK, Bounds = new Rectangle(160, 184, 88, 32) };
        var cancel = new Button { Text = L.T("İptal", "Cancel"), DialogResult = DialogResult.Cancel, Bounds = new Rectangle(256, 184, 88, 32) };
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.AddRange([_target, _minutes, _note, ok, cancel]);
        Themes.Bind(this);
    }
}
