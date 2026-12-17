using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ObdScanner.Coding;
using ObdScanner.Obd;
using Path = System.IO.Path;

namespace ObdScanner;

public partial class MainWindow
{
    private readonly ServiceConfig _svc = ServiceConfig.Load();

    private void InitMore()
    {
        GraphBox.ItemsSource = Pids.LiveSet.Select(p => p.Name).ToList();
        GraphBox.SelectedIndex = 2;
        GraphBox.SelectionChanged += (_, _) => RefreshGraph();
        ScanBtn.Click += async (_, _) => await ScanModules();
        VoltBtn.Click += async (_, _) => { var v = await VoltageAsync(); VoltText.Text = v == null ? "no reading" : $"{v:0.0} V"; };
        RestBtn.Click += async (_, _) => { _restV = Avg(await Sample(4000)); BattSummary(); };
        CrankBtn.Click += async (_, _) => { BattText.Text = "Start the engine now…"; var s = await Sample(15000); _crankV = s.Count > 0 ? s.Min() : null; BattSummary(); };
        ChargeBtn.Click += async (_, _) => { _chargeV = Avg(await Sample(10000)); BattSummary(); };
        BuildServices();
    }

    // ================= live graph =================
    private readonly Dictionary<byte, List<double>> _history = new();

    private void Record(byte pid, double v)
    {
        if (!_history.TryGetValue(pid, out var l)) _history[pid] = l = new List<double>();
        l.Add(v);
        if (l.Count > 300) l.RemoveAt(0);
    }

    private void RefreshGraph()
    {
        if (!GraphPage.IsVisible || GraphBox.SelectedIndex < 0) return;
        var p = Pids.LiveSet[GraphBox.SelectedIndex];
        if (!_history.TryGetValue(p.Pid, out var l) || l.Count == 0) return;
        var data = l.Select(v => Conv(p.Pid, v)).ToArray();
        Chart.Data = data; Chart.InvalidateVisual();
        GraphStats.Text = $"{p.Name}: now {data[^1]:0.#} {UnitFor(p)}    min {data.Min():0.#}    max {data.Max():0.#}    avg {data.Average():0.#}";
    }

    // ================= battery / charging =================
    private double? _restV, _crankV, _chargeV;

    private async Task<double?> VoltageAsync()
    {
        if (_client == null) return null;
        try
        {
            if (_client is Elm327 e)                       // ATRV = voltage at the adapter's OBD pin 16
            {
                var m = Regex.Match(await e.RawAsync("ATRV"), @"\d+(\.\d+)?");
                if (m.Success) return double.Parse(m.Value, CultureInfo.InvariantCulture);
            }
            var d = await _client.QueryAsync(0x01, 0x42);  // control module voltage
            if (d is { Length: >= 2 }) return (d[0] * 256 + d[1]) / 1000.0;
        }
        catch { }
        return null;
    }

    private async Task<List<double>> Sample(int ms)
    {
        var list = new List<double>();
        if (_client == null) { BattText.Text = "Connect first."; return list; }
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            var v = await VoltageAsync();
            if (v != null) { list.Add(v.Value); VoltText.Text = $"{v:0.0} V"; }
            await Task.Delay(100);
        }
        if (list.Count == 0) BattText.Text = "No voltage reading from this adapter.";
        return list;
    }

    private static double? Avg(List<double> l) => l.Count > 0 ? l.Average() : null;

    private void BattSummary()
    {
        var sb = new StringBuilder();
        if (_restV != null) sb.AppendLine($"Resting: {_restV:0.00} V   " + (_restV >= 12.4 ? "good" : _restV >= 12.0 ? "partly discharged, charge it" : "weak or discharged"));
        if (_crankV != null) sb.AppendLine($"Cranking minimum: {_crankV:0.00} V   " + (_crankV >= 9.6 ? "good" : _crankV >= 9.0 ? "marginal" : "weak battery, or starter/cable problem"));
        if (_chargeV != null) sb.AppendLine($"Charging: {_chargeV:0.00} V   " + (_chargeV < 13.2 ? "low: check alternator, belt, wiring" : _chargeV <= 14.9 ? "normal" : "too high: regulator fault"));
        if (sb.Length == 0) return;
        sb.Append("Rules of thumb only. Readings are sampled about 5-10 times a second, so the cranking dip is approximate.");
        BattText.Text = sb.ToString();
    }

    // ================= all-system scan + topology =================
    private record FoundModule(uint Req, uint Resp, string Info);
    private readonly List<FoundModule> _modules = new();
    private CancellationTokenSource? _scanCts;

    private static string ModuleName(uint req) => req switch
    { 0x7E0 => "Engine (ECM)", 0x7E1 => "Transmission (TCM)", _ => "Module" };

    private async Task ScanModules()
    {
        if (_scanCts != null) { _scanCts.Cancel(); return; }
        if (RequireElm() is not { } c) { ModStatus.Text = "Connect an ELM327 or J2534 adapter on a CAN car first."; return; }
        _scanCts = new CancellationTokenSource(); var ct = _scanCts.Token;
        ScanBtn.Content = "■ Stop scan";
        _modules.Clear(); ModList.Children.Clear(); Topo.Children.Clear();
        try
        {
            var pairs = new List<(uint req, uint resp)>();
            for (uint r = 0x700; r <= 0x7E7; r++)
            {
                if (r == 0x7DF) continue;
                pairs.Add((r, r + 8));                                   // standard UDS / OBD pairing
                if (r + 0x6A <= 0x7FF) pairs.Add((r, r + 0x6A));         // VAG-style pairing
            }
            int i = 0;
            foreach (var (req, resp) in pairs)
            {
                ct.ThrowIfCancellationRequested();
                ModStatus.Text = $"Scanning… {++i}/{pairs.Count}    found {_modules.Count}";
                if (_modules.Any(m => m.Req == req)) continue;
                if (!await c.ProbeAsync(req, resp, 80, ct)) continue;
                var mod = new FoundModule(req, resp, await ReadInfo(c, req, resp));
                _modules.Add(mod); AddModuleCard(mod); DrawTopology();
            }
            ModStatus.Text = $"Done: {_modules.Count} module(s) answered.";
        }
        catch (OperationCanceledException) { ModStatus.Text = $"Stopped: {_modules.Count} module(s) found."; }
        catch (Exception ex) { ModStatus.Text = "Error: " + ex.Message; }
        finally
        {
            try { await c.DeselectModuleAsync(); } catch { }
            _scanCts = null; ScanBtn.Content = "Scan all modules";
        }
    }

    private static async Task<string> ReadInfo(IUdsClient c, uint req, uint resp)
    {
        var parts = new List<string>();
        try
        {
            await c.SelectModuleAsync(req.ToString("X3"), resp.ToString("X3"));
            foreach (var (did, label) in new[] { (0xF187, "Part"), (0xF189, "Software"), (0xF19E, "ID") })
                try
                {
                    var r = await c.UdsAsync(new byte[] { 0x22, (byte)(did >> 8), (byte)did }, 1500);
                    var s = new string(r.Skip(3).Where(b => b >= 0x20 && b < 0x7F).Select(b => (char)b).ToArray()).Trim();
                    if (s.Length > 0) parts.Add($"{label} {s}");
                }
                catch { }
        }
        catch { }
        return parts.Count > 0 ? string.Join("   ·   ", parts) : "no ID data";
    }

    private void DrawTopology()
    {
        Topo.Children.Clear();
        double cx = 360, cy = 150; int n = _modules.Count;
        var line = new SolidColorBrush(Color.Parse("#7D8A9A"));
        var pos = new List<Point>();
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / Math.Max(n, 1) - Math.PI / 2;
            pos.Add(new Point(cx + 270 * Math.Cos(a), cy + 108 * Math.Sin(a)));
        }
        foreach (var p in pos) Topo.Children.Add(new Avalonia.Controls.Shapes.Line { StartPoint = new Point(cx, cy), EndPoint = p, Stroke = line, StrokeThickness = 1.5 });

        Border Node(string text, double x, double y, double w, bool hub)
        {
            var b = new Border { Classes = { "card" }, Width = w, Height = 44, Padding = new Thickness(4), CornerRadius = new CornerRadius(12),
                Child = new TextBlock { Text = text, FontSize = 11, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap } };
            if (hub) b.BorderBrush = Brush.Parse("#4DA6FF");
            Canvas.SetLeft(b, x - w / 2); Canvas.SetTop(b, y - 22);
            return b;
        }
        for (int i = 0; i < n; i++) Topo.Children.Add(Node($"{ModuleName(_modules[i].Req)}\n{_modules[i].Req:X3}", pos[i].X, pos[i].Y, 118, false));
        Topo.Children.Add(Node("OBD-II port", cx, cy, 110, true));
    }

    private void AddModuleCard(FoundModule m)
    {
        var info = new StackPanel { Spacing = 3 };
        info.Children.Add(new TextBlock { Text = $"{ModuleName(m.Req)}   {m.Req:X3} → {m.Resp:X3}", FontWeight = FontWeight.SemiBold });
        info.Children.Add(new TextBlock { Text = m.Info, Opacity = 0.7, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        var outp = new TextBlock { FontFamily = new FontFamily("Menlo,Consolas,monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        info.Children.Add(outp);
        var read = new Button { Content = "Read faults", Classes = { "ghost" } };
        var clear = new Button { Content = "Clear faults", Classes = { "ghost" } };
        read.Click += async (_, _) => { outp.IsVisible = true; outp.Text = await WithModule(m, ModuleFaults); };
        clear.Click += async (_, _) => { outp.IsVisible = true; outp.Text = await WithModule(m, ModuleClear); };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { read, clear } };
        var dock = new DockPanel();
        DockPanel.SetDock(btns, Dock.Right);
        dock.Children.Add(btns); dock.Children.Add(info);
        ModList.Children.Add(new Border { Classes = { "card" }, Child = dock });
    }

    private async Task<string> WithModule(FoundModule m, Func<IUdsClient, Task<string>> work)
    {
        if (RequireElm() is not { } c) return "Not connected.";
        try { await c.SelectModuleAsync(m.Req.ToString("X3"), m.Resp.ToString("X3")); return await work(c); }
        catch (Exception ex) { return "Error: " + ex.Message; }
        finally { try { await c.DeselectModuleAsync(); } catch { } }
    }

    private static async Task<string> ModuleFaults(IUdsClient c)
    {
        var r = await c.UdsAsync(new byte[] { 0x19, 0x02, 0xFF });        // ReadDTCInformation, all statuses
        var sb = new StringBuilder();
        for (int i = 3; i + 3 < r.Length; i += 4)                         // 3-byte DTC + 1 status byte each
            sb.AppendLine($"{Elm327.DecodeDtc(r[i], r[i + 1])}-{r[i + 2]:X2}   status {r[i + 3]:X2}");
        return sb.Length == 0 ? "No faults stored." : sb.ToString().TrimEnd();
    }

    private static async Task<string> ModuleClear(IUdsClient c)
    {
        await c.UdsAsync(new byte[] { 0x14, 0xFF, 0xFF, 0xFF });          // ClearDiagnosticInformation, all groups
        return "Fault memory cleared.";
    }

    // ================= service functions / bidirectional recipes =================
    private void BuildServices()
    {
        SvcList.Children.Clear();
        foreach (var r in _svc.Services)
        {
            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = r.Name, FontWeight = FontWeight.SemiBold });
            if (r.Description != "") info.Children.Add(new TextBlock { Text = r.Description, Opacity = 0.75, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            if (r.Warning != "") info.Children.Add(new TextBlock { Text = "⚠ " + r.Warning, Foreground = Brush.Parse("#FF6B6B"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var run = new Button { Content = "Run…", Classes = { "primary" }, VerticalAlignment = VerticalAlignment.Center };
            run.Click += async (_, _) => await RunService(r);
            var dock = new DockPanel();
            DockPanel.SetDock(run, Dock.Right);
            dock.Children.Add(run); dock.Children.Add(info);
            SvcList.Children.Add(new Border { Classes = { "card" }, Child = dock });
        }
    }

    private static byte[] H(string s) => Convert.FromHexString(s.Replace(" ", ""));

    private async Task RunService(ServiceRecipe r)
    {
        if (RequireElm() is not { } c) { SvcOut.Text = "Connect an ELM327 or J2534 adapter first."; return; }
        var steps = string.Join("\n", r.Steps.Select(s => "  " + s.Send));
        if (!await Confirm($"{r.Name}\n\n{r.Warning}\n\nModule {r.RequestId} will receive:\n{steps}\n\nIgnition on, engine off, battery healthy. Continue?", "Run")) return;

        var log = new StringBuilder($"{r.Name}\n");
        SvcOut.Text = log.ToString();
        try
        {
            await c.SelectModuleAsync(r.RequestId, r.ResponseId);
            foreach (var s in r.Steps)
            {
                var resp = await c.UdsAsync(H(s.Send));
                log.AppendLine($"> {s.Send}\n< {Convert.ToHexString(resp)}");
                if (s.Expect != "" && !Convert.ToHexString(resp).StartsWith(s.Expect.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"Unexpected reply (wanted {s.Expect}).");
                if (s.DelayMs > 0) await Task.Delay(s.DelayMs);
                SvcOut.Text = log.ToString();
            }
            log.AppendLine("✔ Finished.");
        }
        catch (Exception ex) { log.AppendLine("✖ " + ex.Message); }
        finally
        {
            foreach (var s in r.Finally)
                try { var resp = await c.UdsAsync(H(s.Send)); log.AppendLine($"> {s.Send}\n< {Convert.ToHexString(resp)}"); }
                catch (Exception ex) { log.AppendLine($"> {s.Send}  failed: {ex.Message}"); }
            try { await c.DeselectModuleAsync(); } catch { }
            SvcOut.Text = log.ToString();
        }
    }

        // ================= Mode 06 =================
        private async Task<string> Mode06Text()
        {
            if (_client is not Elm327 e) return "Mode 06 needs an ELM327 or J2534 connection (not raw K-line).";
            var d = await e.Mode06Async();
            if (d is not { Length: > 0 }) return "No Mode 06 data (not supported on this car, or no CAN).";
            var sb = new StringBuilder("Raw bytes (layout is ECU-specific; values are usually scaled, see your service manual):\n");
            sb.AppendLine(Convert.ToHexString(d));
            sb.AppendLine();
            for (int i = 0; i + 3 < d.Length; i += 4)
                sb.AppendLine($"TID {d[i]:X2}  CID {d[i + 1]:X2}{d[i + 2]:X2}  value {d[i + 3]:X2}");
            return sb.ToString();
        }

        // ================= guided report =================
        private async Task<string> GenerateReport()
        {
            if (_client == null) return "Connect first.";
            var sb = new StringBuilder();
            sb.AppendLine($"OBD Scanner report — {DateTime.Now:yyyy-MM-dd HH:mm}");
            sb.AppendLine($"Adapter: {_client.Version}   Protocol: {_client.Protocol}");
            try { sb.AppendLine("VIN: " + (await _client.ReadVinAsync() ?? "not available")); } catch { }
            sb.AppendLine();
            sb.AppendLine("== Readiness ==");
            try { var d = await _client.QueryAsync(0x01, 0x01); sb.AppendLine(d is { Length: >= 4 } ? Readiness.Describe(d) : "not available"); } catch (Exception ex) { sb.AppendLine("error: " + ex.Message); }
            sb.AppendLine("== Stored codes ==");
            try { sb.AppendLine(await CodesText(0x03, "Stored")); } catch (Exception ex) { sb.AppendLine("error: " + ex.Message); }
            sb.AppendLine("== Pending codes ==");
            try { sb.AppendLine(await CodesText(0x07, "Pending")); } catch (Exception ex) { sb.AppendLine("error: " + ex.Message); }
            sb.AppendLine("== Permanent codes ==");
            try { sb.AppendLine(await CodesText(0x0A, "Permanent")); } catch (Exception ex) { sb.AppendLine("error: " + ex.Message); }
            sb.AppendLine("== Freeze frame ==");
            try { sb.AppendLine(await FreezeText()); } catch (Exception ex) { sb.AppendLine("error: " + ex.Message); }
            if (_modules.Count > 0)
            {
                sb.AppendLine("== Modules found in last scan ==");
                foreach (var m in _modules) sb.AppendLine($"{ModuleName(m.Req)} {m.Req:X3}   {m.Info}");
            }

            var dir = Path.Combine(AppSettings.Folder, "reports"); Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"report_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            await File.WriteAllTextAsync(path, sb.ToString());
            return $"Saved: {path}\n\n{sb}";
        }

        // ================= custom dashboard =================
        private void InitGaugePicker()
        {
            GaugePicker.Children.Clear();
            var hidden = (_settings.HiddenGauges ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            foreach (var p in Pids.LiveSet)
            {
                if (!_gauges.ContainsKey(p.Pid)) continue;        // only PIDs that actually have a gauge control
                var cb = new CheckBox { Content = p.Name, IsChecked = !hidden.Contains(p.Pid.ToString()), Margin = new Thickness(0, 0, 14, 6) };
                cb.IsCheckedChanged += (_, _) =>
                {
                    var g = _gauges[p.Pid];
                    ((Border)g.Parent!).IsVisible = cb.IsChecked == true;
                    var set = (_settings.HiddenGauges ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                    if (cb.IsChecked == true) set.Remove(p.Pid.ToString()); else set.Add(p.Pid.ToString());
                    _settings.HiddenGauges = string.Join(",", set); _settings.Save();
                };
                if (hidden.Contains(p.Pid.ToString()) && _gauges[p.Pid].Parent is Border b0) b0.IsVisible = false;
                GaugePicker.Children.Add(cb);
            }
        }
    
}
