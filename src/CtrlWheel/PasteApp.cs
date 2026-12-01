using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using static CtrlWheel.Native;

namespace CtrlWheel;

/// <summary>
/// The tray app: what the clipboard holds → which sections, the hold → aim → let go loop,
/// the paste, the pipe and the tray menu. The key itself is watched by <see cref="CtrlVHook"/>.
/// </summary>
internal sealed class PasteApp : IDisposable
{
    readonly Application _app;
    readonly WheelWindow _wheel = new();
    readonly Forms.NotifyIcon _tray;
    readonly CtrlVHook _hook = new();
    readonly DispatcherTimer _aim = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
    /// <summary>A moment after the wheel closes: drop what this paste held.</summary>
    readonly DispatcherTimer _tidy = new() { Interval = TimeSpan.FromMilliseconds(2500) };

    /// <summary>One section on the wheel for this paste, and the text it pastes.</summary>
    sealed class Way
    {
        public required WheelItem Item;
        public ClipOut? Result;
        public required Func<CardInfo> Card;
    }

    List<Way> _ways = new();
    List<string> _historyShown = new();
    IntPtr _target;                       // the window that had the focus when the wheel opened

    public PasteApp(Application app, bool atStartup)
    {
        _app = app;
        _aim.Tick += (_, _) => _wheel.Track();
        _tidy.Tick += (_, _) => Tidy();

        _hook.Open += () => _app.Dispatcher.BeginInvoke(OnOpen);
        _hook.Release += click => _app.Dispatcher.BeginInvoke(() => OnRelease(click));
        _hook.Cancel += () => _app.Dispatcher.BeginInvoke(OnCancel);

        _tray = new Forms.NotifyIcon { Icon = AppIcon.Tray(), Visible = true };
                _wheel.Prepare();
        ClipboardHistory.Start();
        Apply();
        ListenForCommands();
        Startup.Repair();
        Log.Write($"CtrlWheel {AppIcon.Version} started ({(Settings.Current.On ? "on" : "off")}, hold {Settings.Current.HoldMs} ms)");

        if (!Settings.Current.Welcomed)
        {
            Settings.Current.Welcomed = true;
            Settings.Save(Settings.Current);
            // A tray tool is only useful if it's there after a restart: on by default, one click to undo.
            if (!Startup.Enabled) Startup.Set(true);
            Apply();
            Hello();
        }
        else if (!atStartup) Hello();
    }

    /// <summary>"CtrlWheel is running": shown on first start and whenever it's launched again.</summary>
    void Hello()
    {
        _tray.ShowBalloonTip(5000, "CtrlWheel is running in the tray",
            Settings.Current.On ? "Copy something, then hold Ctrl+V a moment longer." : "It's switched off: turn it on in the tray menu.",
            Forms.ToolTipIcon.None);
    }

    void Apply()
    {
        var s = Settings.Current;
        AccentPaint.ApplyHex(s.Accent);
        _hook.Enabled = s.On;
        _hook.HoldMs = s.HoldMs;
        _hook.TextSections = s.Plain || s.List || s.Recent || s.Table;
        _tray.Text = "CtrlWheel, Duneholy";
        var old = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = BuildMenu();
        old?.Dispose();
    }

    // ---- the wheel ------------------------------------------------------------------------------------

    void OnOpen()
    {
        if (_wheel.IsUp) { _hook.PasteNormally(); return; }
        _target = GetForegroundWindow();
        ClipboardHistory.NoteCurrent();
        _historyShown = ClipboardHistory.Snapshot();
        _ways = WaysForClipboard();
        if (_ways.Count == 0)
        {
            Log.Write("nothing on the clipboard the wheel can use: normal paste");
            _hook.PasteNormally();
            return;
        }
        _tidy.Stop();
        GetCursorPos(out var at);
        _wheel.Open(_ways.Select(w => w.Item).ToList(), at, item => _ways.First(w => w.Item == item).Card(), _historyShown);
        _aim.Start();

        // V may already have come up while the wheel was being built.
        if (!_hook.Holding) OnRelease(false);
        Log.Write($"wheel opened: {string.Join(", ", _ways.Select(w => w.Item.Id))} (animation {(WheelWindow.Motion ? "on" : "off: Windows' animation effects are off")}, render tier {System.Windows.Media.RenderCapability.Tier >> 16})");
    }

    void OnRelease(bool click)
    {
        if (!_wheel.IsOpen) return;
        _aim.Stop();
        var item = _wheel.Aimed();
        if (item == null)
        {
            _wheel.Cancel();
            Log.Write("let go in the middle: nothing pasted");
            _tidy.Start();
            return;
        }
        var way = _ways.First(w => w.Item == item);

        if (way.Item.Id == "history")
        {
            int row = _wheel.HistoryRow;
            if ((uint)row >= (uint)_historyShown.Count)
            {
                _wheel.Cancel();
                Log.Write("recent: nothing picked");
                _tidy.Start();
                return;
            }
            _wheel.PickOut();
            Deliver(Transforms.Plain(_historyShown[row]), "history", click);
            _tidy.Start();
            return;
        }

        if (way.Result == null)
        {
            _wheel.Cancel();
            _tidy.Start();
            return;
        }
        _wheel.PickOut();
        Deliver(way.Result, way.Item.Id, click);
        _tidy.Start();
    }

    void Deliver(ClipOut result, string id, bool click)
    {
        if (GetForegroundWindow() != _target)
        {
            // You've moved on while it was working: never paste somewhere else. Leave it on the clipboard.
            Paster.Keep(result);
            _tray.ShowBalloonTip(4000, "CtrlWheel", "You'd switched windows, so nothing was pasted. The result is on the clipboard.", Forms.ToolTipIcon.None);
            Log.Write($"{id}: window changed, result left on the clipboard");
            return;
        }
        bool ok = Paster.Paste(result);
        Log.Write(ok ? $"pasted {id} ({result.Text.Length} characters{(result.Html != null ? ", html" : "")}{(result.Rtf != null ? ", rtf" : "")}{(click ? ", by click" : "")})" : $"{id}: clipboard busy, nothing pasted");
    }

    void OnCancel()
    {
        _aim.Stop();
        if (_wheel.IsUp)
        {
            _wheel.Cancel();
            Log.Write("cancelled: nothing pasted");
        }
        _tidy.Start();
    }

    /// <summary>Once the wheel has been closed for a moment, forget this paste's sections.</summary>
    void Tidy()
    {
        _tidy.Stop();
        if (_wheel.IsUp) return;
        _ways = new();
    }

    // ---- what the clipboard holds → sections -------------------------------------------------------------

    List<Way> WaysForClipboard()
    {
        var s = Settings.Current;
        string? text = null;
        bool rich = false;
        Paster.Try(() =>
        {
            if (Clipboard.ContainsText(TextDataFormat.UnicodeText)) text = Clipboard.GetText(TextDataFormat.UnicodeText);
            rich = Clipboard.ContainsText(TextDataFormat.Html) || Clipboard.ContainsText(TextDataFormat.Rtf);
        });
        var ways = new List<Way>();

        if (!string.IsNullOrEmpty(text))
        {
            string t = text;
            var rows = s.Table ? Transforms.ParseTable(t) : null;
            var tableWay = rows == null ? null : new Way
            {
                Item = new WheelItem { Id = "table", Label = "As a table", Glyph = "" },
                Result = Transforms.Table(rows),
                Card = () => new CardInfo("As a table", $"{rows.Count} rows × {rows[0].Length} columns · a real table where the app takes one",
                    Transforms.Table(rows.Take(6).ToList()).Text, Mono: true),
            };
            if (tableWay != null) ways.Add(tableWay);   // table-shaped text: table first (the top section)

            if (s.Plain)
            {
                var r = Transforms.Plain(t);
                ways.Add(new Way
                {
                    Item = new WheelItem { Id = "plain", Label = "Plain text", Glyph = "" },
                    Result = r,
                    Card = () => new CardInfo("Plain text", rich ? "formatting removed" : $"{t.Length} characters, no formatting", Preview(t)),
                });
            }
            if (s.List)
            {
                var items = Transforms.ListItems(t);
                if (items.Count > 0)
                    ways.Add(new Way
                    {
                        Item = new WheelItem { Id = "list", Label = "As a list", Glyph = "" },
                        Result = Transforms.List(t),
                        Card = () => new CardInfo("As a list", $"{items.Count} {(items.Count == 1 ? "item" : "items")} · one bullet per line",
                            string.Join("\n", items.Take(8).Select(i => "•  " + i))),
                    });
            }
            AddRecent(ways);
        }
        return ways;

        void AddRecent(List<Way> into)
        {
            if (!s.Recent || _historyShown.Count == 0) return;
            var shown = _historyShown;
            into.Add(new Way
            {
                Item = new WheelItem { Id = "history", Label = "Recent", Glyph = "\uE81C" },
                Card = () =>
                {
                    int i = _wheel.HistoryRow;
                    if ((uint)i >= (uint)shown.Count) i = 0;
                    return new CardInfo("Recent copies", $"{i + 1} of {shown.Count} · let go of V pastes this", Preview(shown[i]));
                },
            });
        }
    }

    /// <summary>The start of a long text, for a preview card (WPF measuring megabytes of text would stall the wheel).</summary>
    static string Preview(string t, int max = 1500) => t.Length > max ? t[..max] + "…" : t;

    // ---- commands from a second launch (CtrlWheel.exe --quit / --reload) ------------------------------------------------------------------

    void ListenForCommands()
    {
        Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync();
                    using var reader = new StreamReader(server);
                    string command = ((await reader.ReadLineAsync()) ?? "").Trim().ToLowerInvariant();
                    Log.Write($"pipe command: {command}");
                    _ = _app.Dispatcher.BeginInvoke(() =>
                    {
                        switch (command)
                        {
                            case "quit": Quit(); break;
                            case "hello": Hello(); break;
                            case "reload": Settings.Reload(); Apply(); break;
                            case "describe": Log.Write("wheel: " + _wheel.Describe()); break;
                        }
                    });
                }
                catch (Exception ex)
                {
                    Log.Write($"pipe: {ex.Message}");
                    await Task.Delay(500);
                }
            }
        });
    }

    // ---- tray -----------------------------------------------------------------------------------------

    void Change(Action<Settings> change)
    {
        change(Settings.Current);
        Settings.Save(Settings.Current);
        // The menu is still handling this click. Rebuilding it now disposes the open menu and the new label never shows.
        _app.Dispatcher.BeginInvoke(Apply);
    }

    void PickColor()
    {
        var dlg = new ColorWheelWindow(AccentPaint.Base);
        if (dlg.ShowDialog() == true)
            Change(x => x.Accent = AccentPaint.ToHex(dlg.Chosen));
    }

    void PickTransparency()
    {
        var dlg = new TransparencyWindow(Settings.Current.Opacity);
        if (dlg.ShowDialog() == true)
            Change(x => x.Opacity = dlg.Value);
    }

    Forms.ContextMenuStrip BuildMenu()
    {
        var s = Settings.Current;
        var menu = new Forms.ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Drawing.Font("Segoe UI", 9.5f) };
        menu.Items.Add(new Forms.ToolStripLabel("CtrlWheel, Duneholy") { ForeColor = DarkRenderer.Muted });
        menu.Items.Add(new Forms.ToolStripMenuItem(s.On ? "On" : "Off", null, (_, _) => Change(x => x.On = !x.On)) { ForeColor = DarkRenderer.Text });

        var hold = new Forms.ToolStripMenuItem("Hold for");
        foreach (int ms in new[] { 200, 300, 400, 500, 700 })
            hold.DropDownItems.Add(new Forms.ToolStripMenuItem(ms == 300 ? $"{ms} ms (default)" : $"{ms} ms", null, (_, _) => Change(x => x.HoldMs = ms))
                { Checked = s.HoldMs == ms, ForeColor = DarkRenderer.Text });
        menu.Items.Add(hold);

        var sections = new Forms.ToolStripMenuItem("Sections");
        void Section(string name, bool on, Action<Settings, bool> set) =>
            sections.DropDownItems.Add(new Forms.ToolStripMenuItem(name, null, (_, _) => Change(x => set(x, !on))) { Checked = on, ForeColor = DarkRenderer.Text });
        Section("As a table", s.Table, (x, v) => x.Table = v);
        Section("Plain text", s.Plain, (x, v) => x.Plain = v);
        Section("As a list", s.List, (x, v) => x.List = v);
        Section("Recent copies", s.Recent, (x, v) => x.Recent = v);
        menu.Items.Add(sections);
        menu.Items.Add("Section color\u2026", null, (_, _) => _app.Dispatcher.BeginInvoke(PickColor));
        menu.Items.Add("Section Transparency\u2026", null, (_, _) => _app.Dispatcher.BeginInvoke(PickTransparency));

        menu.Items.Add(new Forms.ToolStripMenuItem(Startup.Enabled ? "Start with Windows: yes" : "Start with Windows: no", null, (_, _) =>
        {
            Startup.Set(!Startup.Enabled);
            _app.Dispatcher.BeginInvoke(Apply);
        }) { ForeColor = DarkRenderer.Text });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit CtrlWheel", null, (_, _) => Quit());
        return menu;
    }

    void Quit() => _app.Shutdown();

    public void Dispose()
    {
        ClipboardHistory.Stop();
        _hook.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        Log.Write("CtrlWheel quit");
    }
}
