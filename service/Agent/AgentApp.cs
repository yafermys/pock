using System.Drawing;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace PhoneControl.Agent;

/// <summary>
/// Kullanıcı oturumunda çalışan ajan ("Pock.exe agent"). Servis tarafından başlatılır
/// ve kapanırsa yeniden başlatılır. Ana pencere, şifre penceresi, bildirimler, tepsi menüsü ve Bluetooth.
/// Hiçbir güvenlik kararı burada verilmez; şifreler servise iletilir ve orada doğrulanır.
///
/// "Pock.exe app" (Başlat menüsü kısayolu): ajan çalışıyorsa ana pencereyi öne getirir,
/// çalışmıyorsa ajanı ana pencereyle başlatır.
/// </summary>
public static class AgentApp
{
    private const string ShowMainEvent = @"Local\PCKontrolShowMain";

    public static int Run(bool showMain = false)
    {
        using var mutex = new Mutex(true, @"Local\PhoneControlAgent", out bool first);
        if (!first)
        {
            // Zaten çalışıyor: Başlat menüsünden açıldıysa ana pencereyi göstermesini iste.
            if (showMain && EventWaitHandle.TryOpenExisting(ShowMainEvent, out var ev))
            {
                using (ev) ev.Set();
            }
            return 0;
        }

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowMainEvent);
        var thread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.SetCompatibleTextRenderingDefault(false);
            // Bir penceredeki beklenmedik hata ajanı (kapı ekranını, tepsi simgesini) düşürmesin.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => AgentContext.Current?.ReportError(e.Exception);
            Application.Run(new AgentContext(showEvent, showMain));
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return 0;
    }
}

internal sealed class AgentContext : ApplicationContext
{
    private readonly NotifyIcon _tray;
    private readonly AgentPipe _pipe;
    private readonly SynchronizationContext _ui;
    private readonly Dictionary<string, PasswordForm> _prompts = new();
    private readonly Control _invoker = new();
    private readonly GateController _gate;
    private BleServer? _ble;
    private AgentStatus? _lastStatus;
    private StatusForm? _statusForm;
    private WidgetForm? _widget;
    private MainForm? _main;

    public static AgentContext? Current { get; private set; }

    /// <summary>Sends an unexpected UI error to the service log.</summary>
    public void ReportError(Exception ex) => _pipe.Send(new AgentMessage { Type = "log", Message = ex.ToString() });

    public AgentContext(EventWaitHandle showEvent, bool showMain)
    {
        Current = this;
        _invoker.CreateControl();
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _tray = new NotifyIcon
        {
            Icon = AppIcon.Get(),
            Text = "Pock",
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowStatus();
        };
        _tray.DoubleClick += (_, _) => ShowMain();

        // Başlat menüsünden ikinci kez açılınca ana pencereyi göster.
        var waiter = new Thread(() =>
        {
            while (showEvent.WaitOne()) _ui.Post(_ => ShowMain(), null);
        }) { IsBackground = true };
        waiter.Start();
        if (showMain) _ui.Post(_ => ShowMain(), null);

        _pipe = new AgentPipe(msg => _ui.Post(_ => Handle(msg), null));
        _gate = new GateController(_pipe);
        // "Sistem" teması seçiliyken Windows teması değişirse pencereleri yeniden boya.
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && Themes.Setting == "system")
            {
                Themes.Setting = "light";
                Themes.Setting = "system";
            }
        };
        _pipe.Start();
        _ = StartBleAsync();
        MemoryTrim.After(TimeSpan.FromSeconds(20));
    }

    private async Task StartBleAsync()
    {
        try
        {
            var ble = new BleServer(_pipe);
            if (await ble.StartAsync()) _ble = ble;
        }
        catch (Exception)
        {
            // Bluetooth yok veya çevresel rol desteklenmiyor: sessizce devam.
        }
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        var open = menu.Items.Add(L.T("Pock'u aç", "Open Pock"), null, (_, _) => ShowMain());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Kalan süreler", "Time left"), null, (_, _) => ShowStatus());
        menu.Items.Add(L.T("Ek süre iste…", "Ask for more time…"), null, (_, _) => ShowTimeRequest());
        menu.Items.Add(L.T("Widget'ı göster / gizle", "Show / hide widget"), null, (_, _) => ToggleWidget());
        return menu;
    }

    private void Handle(AgentMessage msg)
    {
        switch (msg.Type)
        {
            case "ping":
                // Answered from the UI thread on purpose: the service restarts us if this thread hangs.
                _pipe.Send(new AgentMessage { Type = "pong" });
                break;

            case "language":
                string previous = L.Current;
                L.Setting = msg.Language ?? "system";
                if (L.Current != previous && _main is { IsDisposed: false, Visible: true })
                {
                    _main.Close();
                    _main = null;
                    ShowMain();
                }
                if (_statusForm is { IsDisposed: false }) _statusForm.Close();
                var oldMenu = _tray.ContextMenuStrip;
                _tray.ContextMenuStrip = BuildMenu();
                oldMenu?.Dispose();
                break;

            case "notify":
                NotifyForm.Show(msg.Title ?? "Pock", msg.Message ?? "");
                break;

            case "prompt" when msg.Id is not null:
                if (_prompts.ContainsKey(msg.Id)) break;
                var form = new PasswordForm(msg.Title ?? L.T("Uygulama", "App"), msg.App ?? "");
                form.Submitted += pw => _pipe.Send(new AgentMessage { Type = "password", Id = msg.Id, Password = pw });
                form.Cancelled += () =>
                {
                    _pipe.Send(new AgentMessage { Type = "cancel", Id = msg.Id });
                    _prompts.Remove(msg.Id);
                };
                _prompts[msg.Id] = form;
                form.Show();
                form.Activate();
                break;

            case "prompt-result" when msg.Id is not null && _prompts.TryGetValue(msg.Id, out var f):
                if (msg.Ok == true || msg.Close == true)
                {
                    _prompts.Remove(msg.Id);
                    f.CloseSilently();
                    if (msg.Ok != true && msg.Message is not null) NotifyForm.Show(L.T("Şifre", "Password"), msg.Message);
                }
                else
                {
                    f.ShowError(msg.Message ?? L.T("Şifre yanlış.", "Wrong password."), msg.AttemptsLeft);
                }
                break;

            case "prompt-close" when msg.Id is not null && _prompts.Remove(msg.Id, out var closing):
                closing.CloseSilently();
                break;

            case "status" when msg.Data is JsonElement data:
                _lastStatus = data.Deserialize<AgentStatus>(Protocol.Json);
                if (_lastStatus is null) break;
                if (_statusForm is { IsDisposed: false }) _statusForm.Apply(_lastStatus);
                if (_widget is { IsDisposed: false }) _widget.Apply(_lastStatus);
                break;

            case "gate":
                _gate.Apply(msg);
                if (msg.Ok == true && _statusForm is { IsDisposed: false }) _statusForm.Close();
                if (msg.Ok == true && _main is { IsDisposed: false }) _main.Close();
                break;

            case "gate-result":
                _gate.ShowResult(msg);
                break;

            case "widget":
                SetWidget(msg.Ok == true);
                break;

            case "theme":
                Themes.Setting = msg.Theme ?? "system";
                break;

            case "ble-response" when msg.Id is not null:
                _pipe.CompleteBle(msg.Id, msg.Body ?? "");
                break;
        }
    }

    private void ShowMain()
    {
        if (_gate.Visible) return;  // kapı ekranı açıkken ana pencere açılmaz
        if (_main is null || _main.IsDisposed)
        {
            _main = new MainForm(_pipe, () => _lastStatus, ShowStatus);
            _main.FormClosed += (_, _) =>
            {
                _main = null;
                MemoryTrim.After(TimeSpan.FromSeconds(2));
            };
        }
        if (!_main.Visible) _main.Show();
        if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
        _main.Activate();
    }

    private void ShowStatus()
    {
        if (_gate.Visible) return;
        if (_statusForm is null || _statusForm.IsDisposed)
        {
            _statusForm = new StatusForm();
            _statusForm.FormClosed += (_, _) => MemoryTrim.After(TimeSpan.FromSeconds(2));
            _statusForm.RequestTime += ShowTimeRequest;
        }
        if (_lastStatus is not null) _statusForm.Apply(_lastStatus);
        _statusForm.Show();
        _statusForm.Activate();
        _pipe.Send(new AgentMessage { Type = "status-request" });
    }

    private void SetWidget(bool show)
    {
        if (show)
        {
            if (_widget is null || _widget.IsDisposed)
            {
                _widget = new WidgetForm();
                _widget.OpenDetails += ShowStatus;
            }
            if (_lastStatus is not null) _widget.Apply(_lastStatus);
            _widget.Show();
            _pipe.Send(new AgentMessage { Type = "status-request" });
        }
        else
        {
            _widget?.Close();
            _widget = null;
        }
    }

    private void ToggleWidget() => SetWidget(_widget is null || _widget.IsDisposed || !_widget.Visible);

    private void ShowTimeRequest()
    {
        var targets = new List<(string Id, string Name)> { (Usage.ScreenKey, L.T("Ekran süresi", "Screen time")) };
        if (_lastStatus is not null) targets.AddRange(_lastStatus.Targets.Select(t => (t.Id, t.Name)));
        using var dlg = new TimeRequestForm(targets);
        if (dlg.ShowDialog() == DialogResult.OK)
            _pipe.Send(new AgentMessage { Type = "time-request", Target = dlg.Target, Minutes = dlg.Minutes, Note = dlg.Note });
        _pipe.Send(new AgentMessage { Type = "status-request" });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _pipe.Dispose();
            _ble?.Dispose();
            _gate.Dispose();
            _invoker.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Servisle named pipe bağlantısı; koparsa yeniden bağlanır.</summary>
internal sealed class AgentPipe : IDisposable
{
    private readonly Action<AgentMessage> _onMessage;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, TaskCompletionSource<string>> _ble = new();
    private PipeOutbox? _outbox;

    public AgentPipe(Action<AgentMessage> onMessage) => _onMessage = onMessage;

    public void Start() => _ = Task.Run(LoopAsync);

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", AgentMessage.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(5000, _cts.Token);
                using var reader = new StreamReader(pipe, new UTF8Encoding(false));
                // Yazma kuyruktan ayrı görevle yapılır: servis de aynı anda yazarken kilitlenme olmaz.
                Volatile.Write(ref _outbox, new PipeOutbox(pipe, _cts.Token));
                Send(new AgentMessage { Type = "hello" });
                Send(new AgentMessage { Type = "status-request" });

                while (!_cts.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(_cts.Token);
                    if (line is null) break;
                    if (AgentMessage.FromLine(line) is not AgentMessage msg) continue;
                    // Ana pencerenin istek/yanıtları doğrudan bekleyene gider.
                    if (msg.Id is not null && msg.Type.EndsWith("-result") && TryComplete(msg)) continue;
                    _onMessage(msg);
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { break; }
            catch (Exception) { /* servis yok / yeniden başlıyor */ }
            finally
            {
                Interlocked.Exchange(ref _outbox, null)?.Complete();
            }
            await Task.Delay(2000).ConfigureAwait(false);
        }
    }

    /// <summary>Mesajı gönderim kuyruğuna ekler; hiçbir zaman beklemez. Servise bağlı değilse false.</summary>
    public bool Send(AgentMessage msg) => Volatile.Read(ref _outbox)?.Post(msg.ToLine()) ?? false;

    /// <summary>Bluetooth'tan gelen çerçeveli isteği servise iletir, yanıtı bekler.</summary>
    public async Task<string?> BleRequestAsync(string framed)
    {
        string id = RuleIds.New();
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_ble) _ble[id] = tcs;
        try
        {
            if (!Send(new AgentMessage { Type = "ble-request", Id = id, Body = framed })) return null;
            var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(20)));
            return done == tcs.Task ? tcs.Task.Result : null;
        }
        finally
        {
            lock (_ble) _ble.Remove(id);
        }
    }

    private readonly Dictionary<string, TaskCompletionSource<AgentMessage>> _requests = new();

    /// <summary>Servise istek gönderir ve aynı kimlikli yanıtı bekler. Servise ulaşılamazsa null.</summary>
    public async Task<AgentMessage?> RequestAsync(AgentMessage msg, TimeSpan? timeout = null)
    {
        msg.Id = RuleIds.New() + RuleIds.New();
        var tcs = new TaskCompletionSource<AgentMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_requests) _requests[msg.Id] = tcs;
        try
        {
            if (!Send(msg)) return null;
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout ?? TimeSpan.FromSeconds(20)));
            return done == tcs.Task ? tcs.Task.Result : null;
        }
        finally
        {
            lock (_requests) _requests.Remove(msg.Id);
        }
    }

    private bool TryComplete(AgentMessage msg)
    {
        lock (_requests)
        {
            if (!_requests.TryGetValue(msg.Id!, out var tcs)) return false;
            tcs.TrySetResult(msg);
            return true;
        }
    }

    public void CompleteBle(string id, string body)
    {
        lock (_ble)
        {
            if (_ble.TryGetValue(id, out var tcs)) tcs.TrySetResult(body);
        }
    }

    public void Dispose() => _cts.Cancel();
}
