using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;
using QRCoder;

namespace PhoneControl.Agent;

internal static class AppIcon
{
    private static Icon? _icon;

    public static Icon Get()
    {
        if (_icon is not null) return _icon;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico");
        _icon = s is null ? SystemIcons.Shield : new Icon(s);
        return _icon;
    }
}

/// <summary>
/// Bilgisayardaki "Pock" ana penceresi (Başlat menüsü / tepsi). Durum, telefon eşleştirme,
/// telefon uygulamasını indirme, kurtarma kodu ve güncelleme. Ayrıntılı kurallar telefondan yönetilir.
/// Tüm işlemler servise sorulur; hassas olanlar ebeveyn PIN'i ister (ilk eşleştirme hariç).
/// </summary>
internal sealed class MainForm : Form
{
    private readonly AgentPipe _pipe;
    private readonly Func<AgentStatus?> _usage;
    private readonly Action _showUsage;
    private readonly Panel _content = new() { Dock = DockStyle.Fill, Padding = new Padding(24, 16, 24, 16), AutoScroll = true };
    private readonly Dictionary<string, Button> _nav = new();
    private AgentHost.MainStatus? _status;
    private string _page = "home";

    public MainForm(AgentPipe pipe, Func<AgentStatus?> usage, Action showUsage)
    {
        _pipe = pipe;
        _usage = usage;
        _showUsage = showUsage;
        Text = "Pock";
        Icon = AppIcon.Get();
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10f);
        ClientSize = new Size(860, 580);
        MinimumSize = new Size(760, 520);

        var side = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            Width = 210,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(12, 16, 12, 12),
            Tag = "surface",
        };
        side.Controls.Add(new Label
        {
            Text = "Pock",
            Font = new Font("Segoe UI Semibold", 15f),
            AutoSize = true,
            Margin = new Padding(4, 0, 0, 16),
        });
        foreach (var (key, title) in new[]
                 {
                     ("home", L.T("Durum", "Status")), ("phones", L.T("Telefonlar", "Phones")), ("app", L.T("Telefon uygulaması", "Phone app")),
                     ("security", L.T("Güvenlik", "Security")), ("update", L.T("Güncelleme", "Updates")),
                     ("general", L.T("Dil ve destek", "Language & help")),
                 })
        {
            var b = new Button
            {
                Text = title,
                Width = 184,
                Height = 38,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 0, 0, 6),
            };
            b.Click += (_, _) => ShowPage(key);
            _nav[key] = b;
            side.Controls.Add(b);
        }

        Controls.Add(_content);
        Controls.Add(side);
        Themes.Bind(this);
        Shown += async (_, _) => await RefreshAsync();
        Activated += async (_, _) => await RefreshAsync();
    }

    private bool _refreshing;

    private async Task RefreshAsync()
    {
        // Activated sık tetiklenir: aynı anda tek yenileme; hata pencereyi düşürmesin.
        if (_refreshing || IsDisposed) return;
        _refreshing = true;
        try
        {
            var r = await _pipe.RequestAsync(new AgentMessage { Type = "main-status" }, TimeSpan.FromSeconds(8));
            if (r?.Data is JsonElement d) _status = d.Deserialize<AgentHost.MainStatus>(Protocol.Json);
        }
        catch (Exception) { /* durum okunamadı: eldeki son durumla göster */ }
        finally
        {
            _refreshing = false;
        }
        if (!IsDisposed) ShowPage(_page);
    }

    private void ShowPage(string page)
    {
        _page = page;
        foreach (var (k, b) in _nav) b.Tag = k == page ? "primary" : null;
        _content.SuspendLayout();
        _content.Controls.Clear();
        var flow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        _content.Controls.Add(flow);

        if (_status is null)
        {
            H(flow, L.T("Servise bağlanılıyor…", "Connecting to the service…"));
            P(flow, L.T("Pock servisi çalışmıyorsa bilgisayarı yeniden başlatın veya uygulamayı yeniden kurun.", "If the Pock service isn't running, restart the computer or reinstall Pock."));
        }
        else
        {
            switch (page)
            {
                case "home": HomePage(flow, _status); break;
                case "phones": PhonesPage(flow, _status); break;
                case "app": AppPage(flow, _status); break;
                case "security": SecurityPage(flow, _status); break;
                case "update": UpdatePage(flow, _status); break;
                case "general": GeneralPage(flow, _status); break;
            }
        }
        _content.ResumeLayout();
        Themes.Style(this);
    }

    // ---- Sayfalar ----------------------------------------------------------------------

    private void HomePage(FlowLayoutPanel f, AgentHost.MainStatus s)
    {
        H(f, L.T("Durum", "Status"));
        Row(f, L.T("Sürüm", "Version"), s.Version);
        Row(f, L.T("Bilgisayar", "Computer"), s.Machine);
        Row(f, L.T("Yerel ağ", "Local network"), s.Lan is null ? L.T("Bağlı değil", "Not connected") : $"{s.Lan}:{s.Port}");
        Row(f, "Tailscale", s.Tailscale ?? L.T("Yok", "None"));
        Row(f, L.T("Eşleşmiş telefon", "Paired phones"), s.Devices.Count == 0 ? L.T("Yok", "None") : string.Join(", ", s.Devices.Select(d => d.Name)));
        Row(f, L.T("Kapı ekranı", "Gate screen"), s.Gate.Active ? L.T($"Açık: {s.Gate.Message}", $"On: {s.Gate.Message}") : L.T("Kapalı", "Off"));
        if (s.Update.Available) Row(f, L.T("Güncelleme", "Updates"), L.T($"Yeni sürüm hazır: {s.Update.LatestVersion}", $"New version ready: {s.Update.LatestVersion}"));

        if (_usage() is AgentStatus u)
        {
            H(f, L.T("Bugün", "Today"));
            P(f, StatusText.Total(u));
            foreach (var t in u.Targets.Take(6)) Row(f, t.Name, StatusText.Target(t));
        }
        Btn(f, L.T("Kalan süreleri göster", "Show time left"), _showUsage);

        if (s.Devices.Count == 0)
        {
            H(f, L.T("Başlarken", "Getting started"));
            P(f, L.T("1. \"Telefon uygulaması\" bölümünden uygulamayı telefona indirin.\n", "1. Get the app on your phone from \"Phone app\".\n") +
                 L.T("2. \"Telefonlar\" bölümünden telefonu eşleştirin.\n", "2. Pair the phone under \"Phones\".\n") +
                 L.T("3. Kuralları, kullanım saatlerini ve kilitleme ayarlarını telefondan yapın.", "3. Set up rules, usage hours and locking from the phone."));
            Btn(f, L.T("Telefon uygulamasını indir", "Get the phone app"), () => ShowPage("app"), primary: true);
        }
    }

    private void PhonesPage(FlowLayoutPanel f, AgentHost.MainStatus s)
    {
        H(f, L.T("Telefonlar", "Phones"));
        if (s.Devices.Count == 0) P(f, L.T("Henüz eşleşmiş telefon yok.", "No phones paired yet."));
        foreach (var d in s.Devices)
        {
            var perms = string.Join(", ", new[] { d.AllowUnlock ? L.T("kilit açma", "unlock") : null, d.AllowPower ? L.T("güç", "power") : null, d.AllowManage ? L.T("kurallar", "rules") : null }
                .Where(x => x is not null));
            var row = Row(f, d.Name, $"{d.Created.ToLocalTime():dd.MM.yyyy} · {perms}");
            var remove = new Button { Text = L.T("Kaldır", "Remove"), AutoSize = true, Margin = new Padding(12, 0, 0, 0) };
            remove.Click += async (_, _) => await RevokeAsync(d);
            row.Controls.Add(remove);
        }
        Btn(f, L.T("Telefon eşleştir", "Pair a phone"), async () => await PairAsync(s), primary: true);
        P(f, L.T("Eşleştirme QR kodu bilgisayarı kontrol etmeye yetecek anahtarı içerir; yalnızca kendi telefonunuzla okutun.", "The pairing QR code holds the key to control this computer. Only scan it with your own phone."));
    }

    private void AppPage(FlowLayoutPanel f, AgentHost.MainStatus s)
    {
        H(f, L.T("Telefon uygulaması", "Phone app"));
        P(f, L.T("Telefon bilgisayarla aynı Wi-Fi ağında olmalı. QR'ı telefonun kamerasıyla okutun, indirilen dosyayı açıp kurun. ", "The phone has to be on the same Wi-Fi as the computer. Scan the QR code with the phone's camera, then open the downloaded file to install it. ") +
             L.T("Android \"bilinmeyen uygulamalar\" izni isteyebilir.", "Android may ask you to allow installing unknown apps."));
        if (!s.ApkAvailable)
        {
            P(f, L.T("Bu kurulumda telefon uygulaması dosyası yok.", "This installation doesn't include the phone app."));
            return;
        }
        Btn(f, L.T("İndirme QR'ını göster", "Show download QR code"), async () =>
        {
            var r = await _pipe.RequestAsync(new AgentMessage { Type = "apk-share" });
            if (r?.Ok == true && r.Body is not null)
                QrDialog.ShowFor(this, L.T("Telefon uygulamasını indir", "Get the phone app"), L.T($"Bağlantı 15 dakika geçerli:\n{r.Body}", $"The link works for 15 minutes:\n{r.Body}"), r.Body);
            else Error(r?.Message);
        }, primary: true);
    }

    private void SecurityPage(FlowLayoutPanel f, AgentHost.MainStatus s)
    {
        H(f, L.T("Kurtarma kodu", "Recovery code"));
        P(f, s.HasRecoveryCode
            ? L.T("Bir kurtarma kodu var. Telefona ulaşılamazsa kapı ekranındaki şifre alanına girin; bir kez kullanılır.", "A recovery code is set. If the phone can't be reached, type it into the password box on the gate screen. It works once.")
            : L.T("Kurtarma kodu yok. Telefona ulaşılamazsa bilgisayarı açabilmek için bir tane oluşturun.", "No recovery code yet. Create one so you can still get in if the phone isn't around."));
        Btn(f, s.HasRecoveryCode ? L.T("Yeni kurtarma kodu oluştur", "Create a new recovery code") : L.T("Kurtarma kodu oluştur", "Create a recovery code"), async () =>
        {
            string? pin = s.Devices.Count > 0 ? PinDialog.Ask(this) : null;
            if (s.Devices.Count > 0 && pin is null) return;
            var r = await _pipe.RequestAsync(new AgentMessage { Type = "recovery-create", Password = pin });
            if (r?.Ok == true && r.Body is not null) CodeDialog.ShowCode(this, r.Body);
            else Error(r?.Message);
            await RefreshAsync();
        });

        H(f, L.T("Ayarlar", "Settings"));
        P(f, L.T($"Kilitleme modu: {s.LockMode switch { "suspend" => "uygulamaları dondur", "close" => "uygulamaları kapat", _ => "yalnızca ekran ve giriş" }}\n", $"Lock mode: {s.LockMode switch { "suspend" => "pause apps", "close" => "close apps", _ => "screen and input only" }}\n") +
             L.T("Kurallar, kullanım saatleri, kilitleme modu, tema, açma şifresi ve ebeveyn PIN'i telefondaki Pock uygulamasından yönetilir.", "Rules, usage hours, lock mode, theme, unlock password and parent PIN are managed from the Pock app on the phone."));

        H(f, L.T("Windows kilidini telefondan açma (deneysel)", "Unlock Windows from the phone (experimental)"));
        P(f, L.T("Telefondan \"Kilidi aç\" denince Windows'un kendi kilit ekranını da açan eklenti. Önce bir sanal makinede deneyin.", "An add-on that also unlocks the Windows lock screen when you tap \"Unlock\" on the phone. Try it in a virtual machine first."));
        string script = Path.Combine(AppContext.BaseDirectory, "araclar", "kilitacma.ps1");
        if (File.Exists(script))
        {
            Btn(f, L.T("Eklentiyi kur…", "Install the add-on…"), () =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"")
                    {
                        UseShellExecute = true,
                        Verb = "runas",
                    })?.Dispose();
                }
                catch (Exception) { /* yönetici izni verilmedi */ }
            });
        }
    }

    private void UpdatePage(FlowLayoutPanel f, AgentHost.MainStatus s)
    {
        H(f, L.T("Güncelleme", "Updates"));
        Row(f, L.T("Kurulu sürüm", "Installed version"), s.Version);
        Row(f, L.T("Kaynak", "Source"), s.Update.FeedUrl ?? L.T("Ayarlanmadı (telefondan girilir)", "Not set (set it from the phone)"));
        Row(f, L.T("Durum", "Status"), s.Update.Error ?? (s.Update.Available ? L.T($"Yeni sürüm: {s.Update.LatestVersion}", $"New version: {s.Update.LatestVersion}") :
            s.Update.LastCheck is null ? L.T("Henüz denetlenmedi", "Not checked yet") : L.T("Güncel", "Up to date")));
        if (s.Update.Notes is not null && s.Update.Available) P(f, s.Update.Notes);
        if (s.Update.FeedUrl is not null)
        {
            Btn(f, L.T("Güncellemeleri denetle", "Check for updates"), async () =>
            {
                await _pipe.RequestAsync(new AgentMessage { Type = "update-check" }, TimeSpan.FromSeconds(60));
                await RefreshAsync();
            });
        }
        if (s.Update.Available)
        {
            Btn(f, L.T("Şimdi kur", "Install now"), async () =>
            {
                var r = await _pipe.RequestAsync(new AgentMessage { Type = "update-install" }, TimeSpan.FromMinutes(10));
                MessageBox.Show(this, r?.Message ?? L.T("Yanıt alınamadı.", "No response."), L.T("Güncelleme", "Updates"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }, primary: true);
        }
    }

    private void GeneralPage(FlowLayoutPanel f, AgentHost.MainStatus s)
    {
        H(f, L.T("Dil", "Language"));
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Margin = new Padding(0, 0, 0, 8) };
        var options = new[] { ("system", L.T("Windows diliyle aynı", "Same as Windows")), ("tr", "Türkçe"), ("en", "English") };
        foreach (var (_, title) in options) combo.Items.Add(title);
        combo.SelectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Item1 == s.Language));
        combo.SelectedIndexChanged += async (_, _) =>
        {
            string lang = options[combo.SelectedIndex].Item1;
            if (lang == s.Language) return;
            await _pipe.RequestAsync(new AgentMessage { Type = "language-set", Language = lang });
        };
        f.Controls.Add(combo);
        P(f, L.T("Telefondaki uygulamanın dili telefonun kendi ayarlarından seçilir.",
                 "The phone app has its own language setting."));

        H(f, L.T("Sorun mu var?", "Something wrong?"));
        P(f, L.T("Tanılama raporu; sürüm, ayarların özeti (şifreler hariç) ve son günlerin kayıtlarını içeren bir zip dosyasıdır. " +
                 "Bir sorunu bildirirken ekleyin.",
                 "The diagnostics report is a zip with the version, a summary of the settings (no passwords) and the last few days of logs. " +
                 "Attach it when you report a problem."));
        Btn(f, L.T("Tanılama raporu oluştur…", "Create diagnostics report…"), async () =>
        {
            var r = await _pipe.RequestAsync(new AgentMessage { Type = "diagnostics" }, TimeSpan.FromSeconds(30));
            if (r?.Ok != true || r.Body is null)
            {
                Error(r?.Message);
                return;
            }
            using var save = new SaveFileDialog
            {
                FileName = $"Pock-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip",
                Filter = "Zip (*.zip)|*.zip",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            };
            if (save.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                File.WriteAllBytes(save.FileName, Convert.FromBase64String(r.Body));
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{save.FileName}\"") { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { Error(ex.Message); }
        });
    }

    // ---- İşlemler --------------------------------------------------------------------

    private async Task PairAsync(AgentHost.MainStatus s)
    {
        string? name = InputDialog.Ask(this, L.T("Telefon eşleştir", "Pair a phone"), L.T("Telefona bir ad verin:", "Give the phone a name:"), L.T("Telefonum", "My phone"));
        if (name is null) return;
        string? pin = null;
        if (s.Devices.Count > 0)
        {
            pin = PinDialog.Ask(this);
            if (pin is null) return;
        }
        var r = await _pipe.RequestAsync(new AgentMessage { Type = "pair-create", Title = name, Password = pin });
        if (r?.Ok == true && r.Body is not null)
        {
            QrDialog.ShowFor(this, L.T("Telefon eşleştir", "Pair a phone"),
                L.T("Telefonda: Pock > Bilgisayar ekle > bu QR'ı okutun.\n", "On the phone: Pock > Add computer > scan this code.\n") +
                L.T("Bu kod bilgisayarı kontrol etmeye yetecek anahtarı içerir. Fotoğrafını çekmeyin, paylaşmayın.", "This code holds the key to control this computer. Don't photograph it or share it."), r.Body);
            await RefreshAsync();
        }
        else Error(r?.Message);
    }

    private async Task RevokeAsync(AgentHost.DeviceView d)
    {
        if (MessageBox.Show(this, L.T($"{d.Name} bu bilgisayarı artık kontrol edemeyecek. Devam edilsin mi?", $"{d.Name} won't be able to control this computer anymore. Continue?"), L.T("Telefonu kaldır", "Remove phone"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        string? pin = PinDialog.Ask(this);
        if (pin is null) return;
        var r = await _pipe.RequestAsync(new AgentMessage { Type = "revoke-device", Target = d.Id, Password = pin });
        if (r?.Ok != true) Error(r?.Message);
        await RefreshAsync();
    }

    private void Error(string? message) =>
        MessageBox.Show(this, message ?? L.T("Servise ulaşılamadı.", "Couldn't reach the Pock service."), "Pock", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    // ---- Basit yerleşim yardımcıları -----------------------------------------------------

    private static void H(FlowLayoutPanel f, string text) =>
        f.Controls.Add(new Label { Text = text, Font = new Font("Segoe UI Semibold", 14f), AutoSize = true, Margin = new Padding(0, 12, 0, 8) });

    private void P(FlowLayoutPanel f, string text) =>
        f.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(_content.ClientSize.Width - 60, 0), Tag = "sub", Margin = new Padding(0, 0, 0, 8) });

    private static FlowLayoutPanel Row(FlowLayoutPanel f, string key, string value)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
        row.Controls.Add(new Label { Text = key, Width = 170, Tag = "sub" });
        row.Controls.Add(new Label { Text = value, AutoSize = true, MaximumSize = new Size(420, 0) });
        f.Controls.Add(row);
        return row;
    }

    private static void Btn(FlowLayoutPanel f, string text, Action onClick, bool primary = false)
    {
        var b = new Button { Text = text, AutoSize = true, Padding = new Padding(12, 4, 12, 4), Margin = new Padding(0, 8, 0, 4), Tag = primary ? "primary" : null };
        b.Click += (_, _) => onClick();
        f.Controls.Add(b);
    }
}

internal static class QrDialog
{
    public static void ShowFor(IWin32Window owner, string title, string text, string payload)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        using var ms = new MemoryStream(png.GetGraphic(10));
        using var img = Image.FromStream(ms);

        using var dlg = new Form
        {
            Text = title,
            Icon = AppIcon.Get(),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi,
            Font = new Font("Segoe UI", 10f),
            ClientSize = new Size(440, 560),
        };
        var pic = new PictureBox { Image = img, SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(40, 16, 360, 360), BackColor = Color.White };
        var label = new Label { Text = text, Bounds = new Rectangle(20, 388, 400, 110), Tag = "sub" };
        var ok = new Button { Text = L.T("Kapat", "Close"), Bounds = new Rectangle(320, 510, 100, 34), DialogResult = DialogResult.OK, Tag = "primary" };
        dlg.Controls.AddRange([pic, label, ok]);
        dlg.AcceptButton = ok;
        Themes.Bind(dlg);
        dlg.ShowDialog(owner);
    }
}

internal static class CodeDialog
{
    public static void ShowCode(IWin32Window owner, string code)
    {
        using var dlg = new Form
        {
            Text = L.T("Kurtarma kodu", "Recovery code"),
            Icon = AppIcon.Get(),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi,
            Font = new Font("Segoe UI", 10f),
            ClientSize = new Size(460, 250),
        };
        var box = new TextBox
        {
            Text = code,
            ReadOnly = true,
            Font = new Font("Consolas", 20f, FontStyle.Bold),
            TextAlign = HorizontalAlignment.Center,
            Bounds = new Rectangle(20, 20, 420, 44),
        };
        var info = new Label
        {
            Text = L.T("Telefona ulaşılamazsa kapı ekranındaki şifre alanına girin. Bir kez kullanılınca geçersiz olur.\n\n", "If the phone can't be reached, type this into the password box on the gate screen. It stops working after one use.\n\n") +
                   L.T("Bir kâğıda yazıp güvenli bir yerde saklayın; bu kod bir daha gösterilmez.", "Write it down and keep it somewhere safe. It won't be shown again."),
            Bounds = new Rectangle(20, 80, 420, 110),
            Tag = "sub",
        };
        var ok = new Button { Text = L.T("Yazdım", "I wrote it down"), Bounds = new Rectangle(340, 200, 100, 34), DialogResult = DialogResult.OK, Tag = "primary" };
        dlg.Controls.AddRange([box, info, ok]);
        dlg.AcceptButton = ok;
        Themes.Bind(dlg);
        dlg.ShowDialog(owner);
    }
}

internal static class InputDialog
{
    public static string? Ask(IWin32Window owner, string title, string prompt, string initial = "", bool password = false)
    {
        using var dlg = new Form
        {
            Text = title,
            Icon = AppIcon.Get(),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent,
            AutoScaleMode = AutoScaleMode.Dpi,
            Font = new Font("Segoe UI", 10f),
            ClientSize = new Size(400, 150),
        };
        var label = new Label { Text = prompt, Bounds = new Rectangle(16, 14, 368, 40), Tag = "sub" };
        var box = new TextBox { Text = initial, Bounds = new Rectangle(16, 58, 368, 28), UseSystemPasswordChar = password, MaxLength = 64 };
        var ok = new Button { Text = L.T("Tamam", "OK"), Bounds = new Rectangle(188, 104, 96, 32), DialogResult = DialogResult.OK, Tag = "primary" };
        var cancel = new Button { Text = L.T("İptal", "Cancel"), Bounds = new Rectangle(290, 104, 96, 32), DialogResult = DialogResult.Cancel };
        dlg.Controls.AddRange([label, box, ok, cancel]);
        dlg.AcceptButton = ok;
        dlg.CancelButton = cancel;
        Themes.Bind(dlg);
        return dlg.ShowDialog(owner) == DialogResult.OK && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }
}

internal static class PinDialog
{
    public static string? Ask(IWin32Window owner) =>
        InputDialog.Ask(owner, L.T("Ebeveyn onayı", "Parent approval"), L.T("Bu işlem için ebeveyn PIN'ini veya bilgisayar açma şifresini girin:", "Enter the parent PIN or the computer's unlock password:"), password: true);
}
