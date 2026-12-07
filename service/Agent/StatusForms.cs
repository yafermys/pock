using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

namespace PhoneControl.Agent;

internal static class StatusText
{
    public static string Format(double sec)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, sec));
        if (t.TotalMinutes < 1) return sec <= 0 ? L.T("0 dk", "0 min") : L.T("1 dk'dan az", "under 1 min");
        return t.TotalHours >= 1 ? L.T($"{(int)t.TotalHours} sa {t.Minutes} dk", $"{(int)t.TotalHours} h {t.Minutes} min") : L.T($"{t.Minutes} dk", $"{t.Minutes} min");
    }

    /// <summary>"Toplam" satırı: kullanım saati bitişi ve/veya günlük sınır.</summary>
    public static string Total(AgentStatus s)
    {
        var parts = new List<string> { L.T($"Bugün {Format(s.ScreenUsedSec)}", $"Today {Format(s.ScreenUsedSec)}") };
        if (s.ScreenRemainingSec is double r) parts.Add(L.T($"kalan {Format(r)}", $"{Format(r)} left"));
        if (s.HoursEnd is not null && s.HoursRemainingSec is double h) parts.Add(L.T($"{s.HoursEnd}'e kadar ({Format(h)})", $"until {s.HoursEnd} ({Format(h)})"));
        return string.Join(" · ", parts);
    }

    public static string Target(AgentTarget t) =>
        t.BlockReason is not null ? t.BlockReason
        : t.RemainingSec is double r ? L.T($"{Format(r)} kaldı", $"{Format(r)} left")
        : L.T($"{Format(t.UsedSec)} kullanıldı", $"{Format(t.UsedSec)} used");

    public static int Percent(AgentTarget t) =>
        t.LimitSec is double l && l > 0 ? (int)Math.Clamp(t.UsedSec / l * 100, 0, 100) : 0;
}

/// <summary>Tepsi menüsünden açılan "Kalan süreler" penceresi: toplam + uygulama / grup başına.</summary>
internal sealed class StatusForm : Form
{
    private readonly FlowLayoutPanel _list;
    private readonly Label _total;
    public event Action? RequestTime;

    public StatusForm()
    {
        Text = L.T("Pock - Kalan süreler", "Pock - Time left");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10f);
        ClientSize = new Size(440, 480);
        Icon = SystemIcons.Shield;

        var header = new Label { Text = L.T("Toplam", "Total"), Font = new Font("Segoe UI Semibold", 12f), Bounds = new Rectangle(16, 12, 400, 24) };
        _total = new Label { Bounds = new Rectangle(16, 38, 408, 40), Tag = "sub" };
        var apps = new Label { Text = L.T("Uygulamalar ve gruplar", "Apps and groups"), Font = new Font("Segoe UI Semibold", 12f), Bounds = new Rectangle(16, 84, 400, 24) };
        _list = new FlowLayoutPanel
        {
            Bounds = new Rectangle(16, 112, 412, 310),
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
        };
        var request = new Button { Text = L.T("Ek süre iste…", "Ask for more time…"), Bounds = new Rectangle(16, 432, 140, 34) };
        request.Click += (_, _) => RequestTime?.Invoke();
        var close = new Button { Text = L.T("Kapat", "Close"), Bounds = new Rectangle(328, 432, 96, 34), DialogResult = DialogResult.Cancel };
        close.Click += (_, _) => Close();
        CancelButton = close;
        Controls.AddRange([header, _total, apps, _list, request, close]);
        Themes.Bind(this);
    }

    public void Apply(AgentStatus s)
    {
        _total.Text = StatusText.Total(s);
        _list.SuspendLayout();
        _list.Controls.Clear();
        if (s.Targets.Count == 0)
            _list.Controls.Add(new Label { Text = L.T("Kural tanımlı uygulama yok.", "No apps with rules."), AutoSize = true, Tag = "sub" });
        foreach (var t in s.Targets)
        {
            var row = new Panel { Size = new Size(388, 52), Margin = new Padding(0, 0, 0, 6) };
            row.Controls.Add(new Label { Text = t.Name, Bounds = new Rectangle(0, 0, 230, 20), AutoEllipsis = true });
            row.Controls.Add(new Label
            {
                Text = StatusText.Target(t),
                Bounds = new Rectangle(230, 0, 158, 20),
                TextAlign = ContentAlignment.TopRight,
                Tag = t.BlockReason is not null ? "error" : null,
            });
            if (t.LimitSec is not null)
                row.Controls.Add(new ProgressBar { Bounds = new Rectangle(0, 24, 388, 10), Value = StatusText.Percent(t) });
            _list.Controls.Add(row);
        }
        _list.ResumeLayout();
        Themes.Style(this);
    }
}

/// <summary>
/// Masaüstü widget'ı: küçük, sürüklenebilir, her zaman üstte kalan kalan-süre özeti.
/// Telefondan Ayarlar &gt; "Masaüstü widget'ı" ile açılır; konumu hatırlanır.
/// </summary>
internal sealed class WidgetForm : Form
{
    private static readonly string PositionFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCKontrol", "widget.json");

    private readonly Label _total;
    private readonly FlowLayoutPanel _rows;
    private Point _dragStart;

    public event Action? OpenDetails;

    public WidgetForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Opacity = 0.92;
        Tag = "surface";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        Width = 260;

        var title = new Label { Text = "Pock", Font = new Font("Segoe UI Semibold", 10f), Bounds = new Rectangle(12, 8, 236, 18) };
        _total = new Label { Bounds = new Rectangle(12, 28, 236, 34), Tag = "sub" };
        _rows = new FlowLayoutPanel { Bounds = new Rectangle(12, 64, 236, 10), FlowDirection = FlowDirection.TopDown, WrapContents = false };
        Controls.AddRange([title, _total, _rows]);

        var menu = new ContextMenuStrip();
        menu.Items.Add(L.T("Ayrıntılar", "Details"), null, (_, _) => OpenDetails?.Invoke());
        menu.Items.Add(L.T("Bu oturumda gizle", "Hide for this session"), null, (_, _) => Hide());
        ContextMenuStrip = menu;

        foreach (Control c in new Control[] { this, title, _total, _rows })
        {
            c.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) _dragStart = e.Location; };
            c.MouseMove += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                Location = new Point(Location.X + e.X - _dragStart.X, Location.Y + e.Y - _dragStart.Y);
            };
            c.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) SavePosition(); };
            c.DoubleClick += (_, _) => OpenDetails?.Invoke();
        }
        Location = LoadPosition();
        Themes.Bind(this);
    }

    protected override bool ShowWithoutActivation => true;

    public void Apply(AgentStatus s)
    {
        _total.Text = StatusText.Total(s);
        _rows.SuspendLayout();
        _rows.Controls.Clear();
        foreach (var t in s.Targets.OrderBy(t => t.RemainingSec ?? double.MaxValue).Take(6))
        {
            _rows.Controls.Add(new Label
            {
                Text = $"{t.Name}: {StatusText.Target(t)}",
                AutoSize = false,
                AutoEllipsis = true,
                Size = new Size(236, 18),
                Tag = t.BlockReason is not null ? "error" : "sub",
            });
        }
        _rows.Height = Math.Max(0, _rows.Controls.Count * 20);
        _rows.ResumeLayout();
        Height = 64 + _rows.Height + 10;
        Themes.Style(this);
        EnsureOnScreen();
    }

    private void EnsureOnScreen()
    {
        var area = Screen.FromPoint(Location).WorkingArea;
        if (!area.Contains(new Rectangle(Location, Size)))
            Location = new Point(Math.Clamp(Location.X, area.Left, area.Right - Width), Math.Clamp(Location.Y, area.Top, area.Bottom - Height));
    }

    private static Point LoadPosition()
    {
        try
        {
            if (File.Exists(PositionFile) && JsonSerializer.Deserialize<int[]>(File.ReadAllText(PositionFile)) is [int x, int y])
                return new Point(x, y);
        }
        catch (Exception) { }
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        return new Point(area.Right - 272, area.Top + 12);
    }

    private void SavePosition()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PositionFile)!);
            File.WriteAllText(PositionFile, JsonSerializer.Serialize(new[] { Location.X, Location.Y }));
        }
        catch (Exception) { }
    }
}
