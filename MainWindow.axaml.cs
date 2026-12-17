using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ObdScanner.Coding;
using ObdScanner.Controls;
using ObdScanner.Obd;
using ObdScanner.Transport;

namespace ObdScanner;

public partial class MainWindow : Window
{
    private IAsyncDisposable? _link;
    private IObdClient? _client;
    private CancellationTokenSource? _liveCts;
    private readonly Dictionary<byte, Gauge> _gauges = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly CodingConfig _cfg = CodingConfig.Load();
    private byte[] _orig = Array.Empty<byte>(), _coding = Array.Empty<byte>();
    private Control[] _pages = null!;
    private Button[] _navs = null!;

    public MainWindow()
    {
        InitializeComponent();
        _gauges[0x0C] = RpmG; _gauges[0x0D] = SpeedG; _gauges[0x05] = CoolG; _gauges[0x04] = LoadG;
        _gauges[0x11] = ThrG; _gauges[0x0F] = IatG;   _gauges[0x10] = MafG;
        _pages = new Control[] { DashPage, GraphPage, CodesPage, InfoPage, ModulesPage, ServicesPage, BatteryPage, ToolsPage, CodingPage, ConnectPage, SettingsPage };
        _navs = new[] { NavDash, NavGraph, NavCodes, NavInfo, NavModules, NavServices, NavBattery, NavTools, NavCoding, NavConnect, NavSettings };
        for (int i = 0; i < _navs.Length; i++) { int p = i; _navs[i].Click += (_, _) => Show(p); }

        ConnectBtn.Click += OnConnect;
        LiveBtn.Click += OnLive;
        DtcBtn.Click += OnScan;
        ClearBtn.Click += async (_, _) => await Run(async () =>
        {
            await _client!.ClearDtcsAsync();
            Log("Codes cleared.");
            CodesList.Children.Clear();
            SetSummary("Codes cleared. Scan again to confirm.", null);
        });
        VinBtn.Click += async (_, _) => await Run(async () => Log("VIN: " + (await _client!.ReadVinAsync() ?? "not available")));
        PortsBtn.Click += (_, _) => Log(ModeBox.SelectedIndex == 3
            ? "J2534 devices: " + (J2534Registry.List() is { Count: > 0 } l ? string.Join(", ", l.Select(d => d.Name)) : "none found (Windows only)")
            : "Ports: " + string.Join(", ", SerialTransport.ListPorts()));
        ModeBox.SelectionChanged += (_, _) =>
        {
            switch (ModeBox.SelectedIndex)
            {
                case 0: HostBox.Text = "192.168.0.10"; PortBox.Text = "35000"; PortBox.IsEnabled = true; break;
                case 1: HostBox.Text = "/dev/cu.OBDII"; PortBox.Text = "38400"; PortBox.IsEnabled = true; break;
                case 3: HostBox.Text = "Launch"; PortBox.Text = ""; PortBox.IsEnabled = false; break;
                default: HostBox.Text = "/dev/cu.usbserial-"; PortBox.Text = "10400"; PortBox.IsEnabled = false; break;
            }
        };

        InitSettingsPage();
        InitCodingPage();
        InitExtras();
        InitMore();
        InitGaugePicker();
    }

    // ================= navigation / helpers =================
    private void Show(int page)
    {
        for (int i = 0; i < _pages.Length; i++) { _pages[i].IsVisible = i == page; _navs[i].Classes.Set("active", i == page); }
    }

    private void Log(string s) => Dispatcher.UIThread.Post(() => LogBox.Text += s + "\n");

    private void SetStatus(string text, bool connected)
    {
        SideStatus.Text = text;
        SideDot.Fill = Brush.Parse(connected ? "#2ED47A" : "#E5484D");
    }

    private async Task Run(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Log("Error: " + ex.Message); CodStatus.Text = "Error: " + ex.Message; }
    }

    // ================= settings / themes =================
    private static readonly string[] Accents = { "#1E7BFF", "#2ED47A", "#FFB020", "#B07CFF", "#FF5C8A", "#FF6B3D" };

    private void InitSettingsPage()
    {
        ThemeBox.SelectedIndex = _settings.Theme switch { "Light" => 1, "System" => 2, _ => 0 };
        ApplyTheme(); ApplyAccent(); InitUnits();
        ThemeBox.SelectionChanged += (_, _) =>
        {
            _settings.Theme = new[] { "Dark", "Light", "System" }[Math.Max(0, ThemeBox.SelectedIndex)];
            ApplyTheme(); _settings.Save();
        };
        foreach (var hex in Accents)
        {
            var b = new Button { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Background = Brush.Parse(hex) };
            b.Click += (_, _) => { _settings.Accent = hex; ApplyAccent(); _settings.Save(); };
            AccentPanel.Children.Add(b);
        }
        FolderText.Text = AppSettings.Folder;
    }

    private void ApplyTheme() =>
        Application.Current!.RequestedThemeVariant = _settings.Theme switch
        { "Light" => ThemeVariant.Light, "System" => ThemeVariant.Default, _ => ThemeVariant.Dark };

    private void ApplyAccent() =>
        Application.Current!.Resources["Accent"] = new SolidColorBrush(Color.Parse(_settings.Accent));

    // ================= connect =================
    private async void OnConnect(object? s, RoutedEventArgs e)
    {
        if (_link != null) { await Disconnect(); return; }
        bool ok = false;
        await Run(async () =>
        {
            SetStatus("Connecting… (K-line can take ~10 s)", false);
            int proto = ProtoBox.SelectedIndex;
            string host = HostBox.Text!.Trim();
            int.TryParse(PortBox.Text, out var n);

            if (ModeBox.SelectedIndex == 2)
            {
                var init = proto == 3 ? KLineInit.Fast : proto == 0 ? KLineInit.Auto : KLineInit.FiveBaud;
                var k = new KLineClient(host, init);
                _link = k; _client = k;
            }
            else if (ModeBox.SelectedIndex == 3)
            {
                var j = new J2534Client(J2534Registry.Resolve(host));
                _link = j; _client = j;
            }
            else
            {
                IObdTransport t = ModeBox.SelectedIndex == 0
                    ? new TcpTransport(host, n == 0 ? 35000 : n)
                    : new SerialTransport(host, n == 0 ? 38400 : n);
                _link = t;
                await t.OpenAsync();
                _client = new Elm327(t) { ForcedProtocol = proto == 0 ? 0 : proto + 2 };
            }

            await _client.InitAsync();
            SetStatus($"{_client.Version}\n{_client.Protocol}", true);
            Log($"Connected: {_client.Version} | {_client.Protocol}");
            ConnectBtn.Content = "Disconnect";
            LiveBtn.IsEnabled = DtcBtn.IsEnabled = ClearBtn.IsEnabled = VinBtn.IsEnabled = true;
            ok = true;
            Show(0);
        });
        if (!ok) { await Disconnect(); Show(Array.IndexOf(_pages, ConnectPage)); }
    }

    private async Task Disconnect()
    {
        _liveCts?.Cancel(); _liveCts = null;
        _csv?.Dispose(); _csv = null; RecBtn.Content = "● Record"; _perfState = 0;
        if (_link != null) await _link.DisposeAsync();
        _link = null; _client = null;
        ConnectBtn.Content = "Connect";
        LiveBtn.Content = "▶  Start live data";
        LiveBtn.IsEnabled = DtcBtn.IsEnabled = ClearBtn.IsEnabled = VinBtn.IsEnabled = false;
        foreach (var g in _gauges.Values) g.Value = 0;
        SetStatus("Not connected", false);
    }

    // ================= trouble codes =================
    private void SetSummary(string text, string? tint)
    {
        CodesSummary.Text = text;
        if (tint == null) CodesBanner.ClearValue(Border.BackgroundProperty);
        else CodesBanner.Background = Brush.Parse(tint);
    }

    private async void OnScan(object? s, RoutedEventArgs e) => await Run(async () =>
    {
        SetSummary("Scanning…", null);
        var codes = await _client!.ReadDtcsAsync();
        CodesList.Children.Clear();
        if (codes.Count == 0) { SetSummary("✔  No fault codes stored", "#332ED47A"); return; }
        SetSummary($"⚠  {codes.Count} fault code{(codes.Count == 1 ? "" : "s")} found", "#33E5484D");
        foreach (var code in codes)
        {
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(new TextBlock { Text = code, FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Brush.Parse("#FF6B6B") });
            row.Children.Add(new TextBlock { Text = DtcInfo.Describe(code), Opacity = 0.85, TextWrapping = TextWrapping.Wrap });
            CodesList.Children.Add(new Border { Classes = { "card" }, Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 8), Child = row });
        }
    });

    // ================= live data =================
    private void StartLive()
    {
        if (_liveCts != null || _client == null) return;
        _liveCts = new CancellationTokenSource();
        LiveBtn.Content = "■  Stop";
        _ = PollLoop(_liveCts.Token);
    }

    private void OnLive(object? s, RoutedEventArgs e)
    {
        if (_liveCts != null) { _liveCts.Cancel(); _liveCts = null; LiveBtn.Content = "▶  Start live data"; }
        else StartLive();
    }

    private async Task PollLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_perfState != 0)                       // acceleration timer: poll speed only, as fast as possible
                {
                    var sp = await _client!.QueryAsync(0x01, 0x0D, ct);
                    if (sp is { Length: > 0 }) PerfStep(sp[0]);
                    continue;
                }
                var row = new List<string>();
                foreach (var p in Pids.LiveSet)
                {
                    var d = await _client!.QueryAsync(0x01, p.Pid, ct);
                    double? v = d is { Length: > 0 } ? Val(p, d) : null;
                    if (v != null)
                    {
                        _latest[p.Pid] = v.Value; Record(p.Pid, v.Value);
                        if (_gauges.TryGetValue(p.Pid, out var g)) g.Value = Conv(p.Pid, v.Value);
                    }
                    row.Add(v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "");
                    if (_perfState != 0) break;
                }
                if (_perfState == 0) _csv?.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + "," + string.Join(",", row));
                UpdateFuel(); RefreshGraph();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log("Live data stopped: " + ex.Message); }
    }

    // ================= units =================
    private bool Imperial => _settings.Units == "Imperial";

    private double Conv(byte pid, double v) => !Imperial ? v : pid switch
    { 0x0D => v * 0.621371, 0x05 or 0x0F => v * 1.8 + 32, _ => v };

    private string UnitFor(PidInfo p) => !Imperial ? p.Unit : p.Pid switch
    { 0x0D => "mph", 0x05 or 0x0F => "°F", _ => p.Unit };

    private static double? Val(PidInfo p, byte[] d) { try { return p.Decode(d); } catch { return null; } }

    private void InitUnits()
    {
        UnitsBox.SelectedIndex = Imperial ? 1 : 0;
        ApplyUnits();
        UnitsBox.SelectionChanged += (_, _) =>
        {
            _settings.Units = UnitsBox.SelectedIndex == 1 ? "Imperial" : "Metric";
            ApplyUnits(); _settings.Save();
        };
    }

    private void ApplyUnits()
    {
        SpeedG.Unit = Imperial ? "mph" : "km/h"; SpeedG.Maximum = Imperial ? 150 : 240;
        CoolG.Unit = Imperial ? "°F" : "°C";     CoolG.Maximum = Imperial ? 270 : 130;
        IatG.Unit = Imperial ? "°F" : "°C";      IatG.Maximum = Imperial ? 212 : 100;
    }

    // ================= vehicle info / tools =================
    private readonly Dictionary<byte, double> _latest = new();
    private StreamWriter? _csv;
    private int _perfState;            // 0 idle, 1 armed, 3 ready, 2 timing
    private double _perfTarget = 100;
    private readonly Stopwatch _perfSw = new();

    private void InitExtras()
    {
        ReadyBtn.Click += async (_, _) => await InfoRun(async () =>
        {
            var d = await _client!.QueryAsync(0x01, 0x01);
            return d is { Length: >= 4 } ? Readiness.Describe(d) : "Not available on this vehicle.";
        });
        FreezeBtn.Click += async (_, _) => await InfoRun(FreezeText);
        PendingBtn.Click += async (_, _) => await InfoRun(() => CodesText(0x07, "Pending codes"));
        PermBtn.Click += async (_, _) => await InfoRun(() => CodesText(0x0A, "Permanent codes"));
        PidsBtn.Click += async (_, _) => await InfoRun(SupportedPids);
        Mode06Btn.Click += async (_, _) => await InfoRun(Mode06Text);
        ReportBtn.Click += async (_, _) => await InfoRun(GenerateReport);
        RecBtn.Click += (_, _) => ToggleRecord();
        PerfBtn.Click += (_, _) => ArmPerf();
        SendBtn.Click += async (_, _) => await SendRaw();
    }

    private async Task InfoRun(Func<Task<string>> work)
    {
        if (_client == null) { InfoBox.Text = "Connect first."; return; }
        InfoBox.Text = "Reading…";
        try { InfoBox.Text = await work(); }
        catch (Exception ex) { InfoBox.Text = "Error: " + ex.Message; }
    }

    private async Task<string> CodesText(byte mode, string title)
    {
        var codes = await _client!.ReadDtcsAsync(default, mode);
        return codes.Count == 0 ? $"{title}: none"
            : $"{title}:\n" + string.Join("\n", codes.Select(c => $"  {c}   {DtcInfo.Describe(c)}"));
    }

    private async Task<string> FreezeText()
    {
        var dtc = await _client!.FreezeFrameAsync(0x02);
        if (dtc is not { Length: >= 2 } || (dtc[0] | dtc[1]) == 0) return "No freeze frame stored.";
        var code = Elm327.DecodeDtc(dtc[0], dtc[1]);
        var sb = new StringBuilder($"Triggered by: {code}   {DtcInfo.Describe(code)}\n\n");
        foreach (var p in Pids.LiveSet)
        {
            var d = await _client.FreezeFrameAsync(p.Pid);
            var v = d is { Length: > 0 } ? Val(p, d) : null;
            if (v != null) sb.AppendLine($"{p.Name,-16} {Conv(p.Pid, v.Value),8:0.#} {UnitFor(p)}");
        }
        return sb.ToString();
    }

    private async Task<string> SupportedPids()
    {
        var list = new List<byte>();
        for (int basePid = 0x00; basePid <= 0xC0; basePid += 0x20)
        {
            var d = await _client!.QueryAsync(0x01, (byte)basePid);
            if (d is not { Length: >= 4 }) break;
            uint mask = ((uint)d[0] << 24) | ((uint)d[1] << 16) | ((uint)d[2] << 8) | d[3];
            for (int i = 0; i < 32; i++)
                if (((mask >> (31 - i)) & 1) != 0) list.Add((byte)(basePid + i + 1));
            if ((mask & 1) == 0) break;                      // no further range
        }
        return list.Count == 0 ? "No answer." : $"{list.Count} PIDs supported (hex):\n" + string.Join(" ", list.Select(b => b.ToString("X2")));
    }

    private void ToggleRecord()
    {
        if (_csv != null) { _csv.Dispose(); _csv = null; RecBtn.Content = "● Record"; Log("Recording saved."); return; }
        if (_client == null) { Log("Connect first."); return; }
        var dir = Path.Combine(AppSettings.Folder, "logs"); Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"log_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        _csv = new StreamWriter(path) { AutoFlush = true };
        _csv.WriteLine("time," + string.Join(",", Pids.LiveSet.Select(p => $"{p.Name} ({p.Unit})")));   // values are always metric
        RecBtn.Content = "■ Stop recording";
        Log("Recording to " + path);
        StartLive();
    }

    private void ArmPerf()
    {
        if (_client == null) { PerfText.Text = "Connect first."; return; }
        _perfTarget = PerfBox.SelectedIndex == 0 ? 100 : 96.56;       // 60 mph in km/h
        _perfState = 1; PerfText.Text = "Armed…";
        StartLive();
    }

    private void PerfStep(double kmh)
    {
        switch (_perfState)
        {
            case 1:
                if (kmh == 0) { _perfState = 3; PerfText.Text = "Ready: go!"; } else PerfText.Text = "Come to a complete stop…";
                break;
            case 3:
                if (kmh > 0) { _perfSw.Restart(); _perfState = 2; }
                break;
            case 2:
                PerfText.Text = $"{_perfSw.Elapsed.TotalSeconds:0.00} s";
                if (kmh >= _perfTarget) { _perfSw.Stop(); PerfText.Text += "  ✔"; _perfState = 0; }
                else if (kmh == 0 && _perfSw.ElapsedMilliseconds > 3000) { _perfState = 0; PerfText.Text = "Aborted"; }
                break;
        }
    }

    private void UpdateFuel()
    {
        if (!_latest.TryGetValue(0x10, out var maf)) { FuelText.Text = "This car doesn't report MAF."; return; }
        double lph = maf * 3600 / (14.7 * 745);                         // petrol: g/s of air -> L/h of fuel
        _latest.TryGetValue(0x0D, out var spd);
        string txt = spd > 5
            ? (Imperial ? $"{235.215 / (lph / spd * 100):0.0} mpg" : $"{lph / spd * 100:0.0} L/100 km")
            : $"{lph * (Imperial ? 0.264172 : 1):0.0} {(Imperial ? "gal/h" : "L/h")}";
        FuelText.Text = txt + "   (estimate from MAF, petrol)";
    }

    private async Task SendRaw()
    {
        if (_client is not Elm327 e) { TermOut.Text += "Needs an ELM327 connection.\n"; return; }
        var cmd = CmdBox.Text?.Trim() ?? "";
        if (cmd == "") return;
        try { TermOut.Text += $"> {cmd}\n{await e.RawAsync(cmd)}\n"; }
        catch (Exception ex) { TermOut.Text += "Error: " + ex.Message + "\n"; }
    }

    // ================= car coding =================
    private CodingModule? Module => ModuleBox.SelectedIndex >= 0 ? _cfg.Modules[ModuleBox.SelectedIndex] : null;

    private void InitCodingPage()
    {
        ModuleBox.ItemsSource = _cfg.Modules.Select(m => m.Name).ToList();
        if (_cfg.Modules.Count > 0) ModuleBox.SelectedIndex = 0;
        ModuleBox.SelectionChanged += (_, _) => { _orig = _coding = Array.Empty<byte>(); BuildBits(); BuildRecipes(); };
        ReadCodBtn.Click += OnReadCoding;
        WriteCodBtn.Click += OnWriteCoding;
        ResetCodBtn.Click += (_, _) => { _coding = (byte[])_orig.Clone(); BuildBits(); };
        BuildRecipes();
    }

    private IUdsClient? RequireElm()
    {
        if (_client is IUdsClient e) return e;
        CodStatus.Text = "Connect with an ELM327 or J2534 adapter first (coding needs a CAN car; raw K-line isn't supported).";
        return null;
    }

    private static byte[] DidBytes(CodingModule m) => Convert.FromHexString(m.Did);

    private async Task<byte[]> ReadCodingFromCar(IUdsClient elm, CodingModule m)
    {
        await elm.SelectModuleAsync(m.Request, m.Response);
        try
        {
            var did = DidBytes(m);
            var r = await elm.UdsAsync(new byte[] { 0x22, did[0], did[1] });
            return r[3..];                                         // 62 DID <data>
        }
        finally { await elm.DeselectModuleAsync(); }
    }

    private string SaveBackup(CodingModule m, byte[] data)
    {
        var dir = Path.Combine(AppSettings.Folder, "backups"); Directory.CreateDirectory(dir);
        var safe = new string(m.Name.Where(char.IsLetterOrDigit).ToArray());
        var path = Path.Combine(dir, $"{safe}_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        File.WriteAllText(path, $"{m.Name}\nrequest {m.Request} response {m.Response} DID {m.Did}\n{Convert.ToHexString(data)}\n");
        return path;
    }

    private async void OnReadCoding(object? s, RoutedEventArgs e) => await Run(async () =>
    {
        var elm = RequireElm(); var m = Module; if (elm == null || m == null) return;
        CodStatus.Text = "Reading…";
        _orig = await ReadCodingFromCar(elm, m);
        _coding = (byte[])_orig.Clone();
        var path = SaveBackup(m, _orig);
        BuildBits();
        CodStatus.Text = $"Read {_orig.Length} bytes: {Convert.ToHexString(_orig)}\nBackup saved: {path}";
    });

    private async void OnWriteCoding(object? s, RoutedEventArgs e) => await Run(async () =>
    {
        var elm = RequireElm(); var m = Module; if (elm == null || m == null) return;
        if (_orig.Length == 0) { CodStatus.Text = "Read the coding first."; return; }
        int diff = DiffBits();
        if (diff == 0) { CodStatus.Text = "Nothing changed."; return; }
        var path = SaveBackup(m, _orig);
        if (!await Confirm($"Write {diff} changed bit(s) to:\n{m.Name}\n\nOld: {Convert.ToHexString(_orig)}\nNew: {Convert.ToHexString(_coding)}\n\nBackup: {path}\nKeep the ignition on and the battery healthy. Continue?")) return;

        CodStatus.Text = "Writing…";
        await elm.SelectModuleAsync(m.Request, m.Response);
        try
        {
            await elm.UdsAsync(new byte[] { 0x10, 0x03 });          // extended diagnostic session
            var did = DidBytes(m);
            var req = new byte[] { 0x2E, did[0], did[1] }.Concat(_coding).ToArray();
            await elm.UdsAsync(req);
        }
        finally { await elm.DeselectModuleAsync(); }

        var check = await ReadCodingFromCar(elm, m);
        bool same = check.SequenceEqual(_coding);
        _orig = check; _coding = (byte[])check.Clone(); BuildBits();
        CodStatus.Text = same ? "✔ Written and verified. Restart the car / module if needed." : $"⚠ Written but read-back differs: {Convert.ToHexString(check)}";
    });

    private async Task<bool> Confirm(string text, string yesLabel = "Write to car")
    {
        var w = new Window { Width = 520, Height = 330, Title = "Confirm coding write", CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var yes = new Button { Content = yesLabel, Classes = { "primary" } };
        var no = new Button { Content = "Cancel", Classes = { "ghost" } };
        yes.Click += (_, _) => w.Close(true);
        no.Click += (_, _) => w.Close(false);
        w.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 16,
            Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                         new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { no, yes } } }
        };
        return await w.ShowDialog<bool>(this);
    }

    private int DiffBits()
    {
        int n = 0;
        for (int i = 0; i < Math.Min(_orig.Length, _coding.Length); i++) n += BitOperations.PopCount((uint)(_orig[i] ^ _coding[i]));
        return n;
    }

    private void BuildBits()
    {
        BitsPanel.Children.Clear();
        for (int i = 0; i < _coding.Length; i++)
        {
            int bi = i;
            var label = new TextBlock { Width = 120, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Menlo,Consolas,monospace") };
            void Upd() => label.Text = $"Byte {bi,2}   {_coding[bi]:X2}" + (_coding[bi] != _orig[bi] ? " *" : "");
            Upd();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(label);
            for (int bit = 7; bit >= 0; bit--)
            {
                int bt = bit;
                var cb = new CheckBox { Content = bt.ToString(), IsChecked = ((_coding[bi] >> bt) & 1) == 1 };
                cb.IsCheckedChanged += (_, _) =>
                {
                    if (cb.IsChecked == true) _coding[bi] |= (byte)(1 << bt); else _coding[bi] &= (byte)~(1 << bt);
                    Upd();
                };
                row.Children.Add(cb);
            }
            BitsPanel.Children.Add(row);
        }
    }

    private void BuildRecipes()
    {
        RecipePanel.Children.Clear();
        var list = _cfg.Recipes.Where(r => r.Module == Module?.Name).ToList();
        if (list.Count == 0)
            RecipePanel.Children.Add(new TextBlock { Text = $"No recipes for this module yet. Add them to {CodingConfig.PathOnDisk}", Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        foreach (var r in list)
        {
            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = r.Name, FontWeight = FontWeight.SemiBold });
            info.Children.Add(new TextBlock { Text = $"byte {r.Byte}, bit {r.Bit} → {r.Value}. {r.Note}", Opacity = 0.7, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var apply = new Button { Content = "Apply", Classes = { "ghost" }, VerticalAlignment = VerticalAlignment.Center };
            apply.Click += (_, _) =>
            {
                if (_coding.Length == 0) { CodStatus.Text = "Read the coding first."; return; }
                if (r.Byte < 0 || r.Byte >= _coding.Length || r.Bit is < 0 or > 7) { CodStatus.Text = "Recipe points outside this coding."; return; }
                if (r.Value == 1) _coding[r.Byte] |= (byte)(1 << r.Bit); else _coding[r.Byte] &= (byte)~(1 << r.Bit);
                BuildBits();
                CodStatus.Text = $"Applied \"{r.Name}\" in the editor. Review, then press Write to car.";
            };
            var dock = new DockPanel();
            DockPanel.SetDock(apply, Dock.Right);
            dock.Children.Add(apply); dock.Children.Add(info);
            RecipePanel.Children.Add(new Border { Classes = { "card" }, Child = dock });
        }
    }
}
