using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ctrl_v4;

/// <summary>One way to paste on the wheel.</summary>
internal sealed class WheelItem
{
    public required string Id;
    public required string Label;
    public required string Glyph;      // Segoe Fluent Icons
}

/// <summary>What the card under the wheel says about the aimed-at section.</summary>
internal readonly record struct CardInfo(string Title, string Meta, string Body, bool Mono = false);

/// <summary>
/// The paste wheel: blooms around the mouse while V is held, the section in the mouse's direction lights up
/// (with a preview of what would be pasted on a card underneath), and it folds away when V is let go.
/// Sections bloom, pop out on hover and ripple when picked, in a dark palette with the chosen accent.
///
/// The window never activates and is click-through (WS_EX_NOACTIVATE | WS_EX_TRANSPARENT): the app you
/// were in keeps the focus the whole time, so the paste lands there.
/// </summary>
internal sealed class WheelWindow : Window
{
    // Geometry (DIPs). The wheel centre sits on the mouse; the card (and the recent-copies dropdown) hangs underneath it.
    const double W = 720, H = 720, OuterR = 128, InnerR = 50, Gap = 4, Corner = 7, PopOut = 5;
    static readonly Point C = new(W / 2, 236);
    const double CardTop = 236 + OuterR + 18;
    const double MenuW = 400, MenuRowH = 22, MenuHeadH = 20, MenuPreviewH = 36;
    // Border thickness + padding + header + gap + preview + gap, so a row's hit target matches its pixels.
    const double MenuChrome = 1 + 8 + MenuHeadH + 4 + MenuPreviewH + 6;

    static Color Accent => AccentPaint.Base;
    static readonly Color Ink = Color.FromRgb(0xEE, 0xEE, 0xEE);
    static readonly Color Muted = Color.FromRgb(0x98, 0x98, 0x98);
    static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    const double BudScale = 0.62, BudTurn = -40, FoldScale = 0.5;

    sealed class Section
    {
        public required WheelItem Item;
        public required double Mid;
        public required Canvas Group;
        public required Path Highlight;
        public required TranslateTransform Shift;
        public required ScaleTransform Grow;
        public required RotateTransform Spin;
        public required FrameworkElement Label;
        public required TranslateTransform Lift;
        public required SolidColorBrush Ink;
    }

    enum State { Hidden, Open, Closing }
    State _state;
    int _generation;

    readonly Canvas _root = new() { Width = W, Height = H };
    readonly Canvas _wheel = new();
    readonly Canvas _backdrop = new();
    readonly ScaleTransform _backdropScale = new(1, 1, C.X, C.Y);
    Ellipse? _glow;
    readonly ScaleTransform _glowScale = new(1, 1, OuterR + 1, OuterR + 1);
    readonly Border _pill;
    readonly TextBlock _pillText;
    readonly Border _card;
    readonly TextBlock _cardTitle, _cardBody, _cardMeta;
    readonly TranslateTransform _cardRise = new();
    readonly Border _hint;
    readonly TextBlock _hintText;
    readonly Border _menu;
    readonly TextBlock _menuTitle;
    readonly TextBlock _menuPreview;
    readonly StackPanel _menuRows;
    readonly List<Border> _historyRows = new();
    List<string> _history = new();
    int _historyRow = -1;
    bool _menuOpen;
    double _menuX, _menuY;
    Rect _menuRect, _bridgeRect;

    readonly List<Section> _sections = new();
    List<WheelItem> _items = new();
    Func<WheelItem, CardInfo> _cardFor = _ => default;
    int _hover = -1;

    /// <summary>Windows' "Animation effects", read fresh each time (WPF's cached copy can lag behind the setting).</summary>
    internal static bool Motion => !SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, out bool on, 0) || on;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SystemParametersInfo(uint action, uint param, out bool value, uint winIni);

    public WheelWindow()
    {
        Title = "ctrl_v4";
        Width = W; Height = H;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

        _backdrop.RenderTransform = _backdropScale;
        _root.Children.Add(_wheel);

        // The centre pill: "Paste", the hovered section's name, or what's being worked on.
        _pillText = new TextBlock
        {
            FontFamily = UiFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Ink),
            TextAlignment = TextAlignment.Center, MaxWidth = 78, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _pill = new Border
        {
            CornerRadius = new CornerRadius(15), Padding = new Thickness(11, 5, 11, 6), BorderThickness = new Thickness(1),
            MinWidth = 58, Background = Solid(Color.FromArgb(245, 0x1F, 0x1F, 0x1F)), BorderBrush = Solid(Color.FromRgb(0x38, 0x38, 0x38)),
            Child = _pillText, RenderTransformOrigin = new Point(0.5, 0.5),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var pillHost = new Grid { Width = InnerR * 2, Height = InnerR * 2, Children = { _pill } };
        Canvas.SetLeft(pillHost, C.X - InnerR);
        Canvas.SetTop(pillHost, C.Y - InnerR);
        _root.Children.Add(pillHost);

        // The card under the wheel with the hovered snippet's full text (house-style card).
        _cardTitle = new TextBlock { FontFamily = UiFont, FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = new SolidColorBrush(Muted) };
        _cardMeta = new TextBlock { FontFamily = UiFont, FontSize = 11.5, Foreground = Solid(Color.FromRgb(0x63, 0x63, 0x63)), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
        _cardBody = new TextBlock
        {
            FontFamily = UiFont, FontSize = 14, Foreground = new SolidColorBrush(Ink), TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 6 * 19.5, LineHeight = 19.5, Margin = new Thickness(0, 6, 0, 0),
        };
        var head = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_cardMeta, Dock.Right);
        head.Children.Add(_cardMeta);
        head.Children.Add(_cardTitle);
        _card = new Border
        {
            CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), Padding = new Thickness(18, 14, 18, 16),
            Background = Solid(Color.FromArgb(250, 0x17, 0x17, 0x17)), BorderBrush = Solid(Color.FromRgb(0x29, 0x29, 0x29)),
            MinWidth = 220, MaxWidth = 400, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new StackPanel { Children = { head, _cardBody } }, Opacity = 0, RenderTransform = _cardRise,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black },
        };
        _hintText = new TextBlock { FontFamily = UiFont, FontSize = 12, Foreground = new SolidColorBrush(Muted) };
        _hint = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 6, 14, 7), BorderThickness = new Thickness(1),
            Background = Solid(Color.FromArgb(235, 0x17, 0x17, 0x17)), BorderBrush = Solid(Color.FromRgb(0x29, 0x29, 0x29)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Opacity = 0,
            Child = _hintText,
        };
        var below = new Grid { Width = W, Children = { _hint, _card } };
        Canvas.SetTop(below, CardTop);
        _root.Children.Add(below);

        _menuTitle = new TextBlock
        {
            FontFamily = UiFont, FontSize = 12, FontWeight = FontWeights.SemiBold, Height = MenuHeadH,
            Foreground = new SolidColorBrush(Muted), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 6, 0),
        };
        _menuPreview = new TextBlock
        {
            FontFamily = UiFont, FontSize = 12.5, Foreground = new SolidColorBrush(Ink), Height = MenuPreviewH,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(6, 0, 6, 0),
        };
        _menuRows = new StackPanel();
        var menuLayout = new Grid();
        menuLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(MenuHeadH) });
        menuLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4) });
        menuLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(MenuPreviewH) });
        menuLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
        menuLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_menuTitle, 0);
        Grid.SetRow(_menuPreview, 2);
        Grid.SetRow(_menuRows, 4);
        menuLayout.Children.Add(_menuTitle);
        menuLayout.Children.Add(_menuPreview);
        menuLayout.Children.Add(_menuRows);
        _menu = new Border
        {
            Width = MenuW, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1),
            Padding = new Thickness(8), Opacity = 0, IsHitTestVisible = false,
            Background = Solid(Color.FromArgb(250, 0x17, 0x17, 0x17)),
            BorderBrush = Solid(Color.FromRgb(0x29, 0x29, 0x29)),
            Child = menuLayout,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black },
        };
        Panel.SetZIndex(_menu, 4);
        _root.Children.Add(_menu);

        Content = _root;
        _root.Visibility = Visibility.Hidden;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE,
                new IntPtr(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT));
        };
    }

    public bool IsOpen => _state == State.Open;
    /// <summary>The recent-copies row under the pointer, or -1 when that section isn't aimed at.</summary>
    public int HistoryRow => _historyRow;
    /// <summary>The wheel is on screen.</summary>
    public bool IsUp => _state == State.Open;

    // ───────────────────────── lifecycle ─────────────────────────

    /// <summary>Create the window off-screen now, so the first bloom is instant.</summary>
    public void Prepare()
    {
        Left = -10000; Top = -10000;
        Show();
        Hide();
    }

    /// <summary>Bloom the wheel around a screen point (physical pixels).</summary>
    public void Open(List<WheelItem> items, Native.POINT at, Func<WheelItem, CardInfo> cardFor, IReadOnlyList<string>? history = null)
    {
        _items = items;
        _cardFor = cardFor;
        LoadHistory(history ?? Array.Empty<string>());
        _generation++;
        StopAnimations();
        _root.Visibility = Visibility.Hidden;
        if (!IsVisible) Show();
        PlaceAt(at);
        Build();
        _root.Visibility = Visibility.Visible;
        _state = State.Open;
        Bloom(switching: false);
    }

    /// <summary>Follow the mouse: light the section it points at.</summary>
    public void Track()
    {
        if (_state != State.Open) return;
        Native.GetCursorPos(out var c);
        Point p;
        try { p = _root.PointFromScreen(new Point(c.X, c.Y)); } catch { return; }
        double dx = p.X - C.X, dy = p.Y - C.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < InnerR * 0.6) { SetHover(-1); return; }

        if (_menuOpen && HitHistory(p, out int row))
        {
            SetHistoryRow(row);
            return;
        }

        int aim = AimAt(p);
        // The corridor under the ring stays on Recent so the pointer can reach a row.
        // Crossing another section's label still switches, and aiming from anywhere else does too.
        if (_menuOpen && _hover >= 0 && _hover < _sections.Count && _sections[_hover].Item.Id == "history")
        {
            double labelOuter = (InnerR + OuterR) / 2 + 6;
            bool onOtherLabel = aim >= 0 && aim != _hover && dist >= InnerR * 0.8 && dist <= labelOuter;
            bool towardMenu = p.Y > C.Y + InnerR * 0.6 && Math.Abs(p.X - C.X) < MenuW / 2 + 48;
            if (towardMenu && !onOtherLabel) return;
        }
        SetHover(aim);
    }

    /// <summary>V was let go (or a click): the aimed-at section, or null (in the middle). Doesn't close the wheel.</summary>
    public WheelItem? Aimed()
    {
        if (_state != State.Open) return null;
        Track();
        return _hover >= 0 ? _sections[_hover].Item : null;
    }

    /// <summary>Done: fold the wheel away with the pick ripple on the aimed-at section.</summary>
    public void PickOut()
    {
        if (_state == State.Open && _hover >= 0) Close(_hover);
        else Cancel();
    }

    public void Cancel()
    {
        if (_state == State.Open) Close(-1);
    }

    /// <summary>For tests and the log: what the wheel shows right now.</summary>
    public string Describe() => _state == State.Open
        ? $"{_state.ToString().ToLowerInvariant()}, sections [{string.Join(", ", _sections.Select(p => p.Item.Label))}], hover {(_hover >= 0 ? _sections[_hover].Item.Label : "-")}"
        : _state.ToString().ToLowerInvariant();

    void Close(int picked)
    {
        HideHistoryMenu();
        if (picked < 0 && _hover >= 0) SetHover(-1);
        _state = State.Closing;
        int gen = ++_generation;
        Action done = () =>
        {
            if (gen != _generation || _state != State.Closing) return;
            _root.Visibility = Visibility.Hidden;
            Hide();
            _state = State.Hidden;
        };
        HideCard();
        _hint.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(90)));
        if (picked >= 0) PickOut(picked, done); else Fold(done);
    }

    void PlaceAt(Native.POINT pt)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // Move first so the window lands on the target monitor, then size it for that monitor's DPI.
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, pt.X, pt.Y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        double scale = Native.GetDpiForWindow(hwnd) / 96.0;
        int w = (int)(W * scale), h = (int)(H * scale);
        int cxOff = (int)(C.X * scale), cyOff = (int)(C.Y * scale);

        // Near a screen edge, slide the wheel inwards so it's never cut off (aiming is relative to the
        // wheel's centre, not the mouse, so that's fine). Room is kept underneath for the card.
        var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y)).WorkingArea;
        int side = (int)((W / 2 - 4) * scale);
        int above = (int)((C.Y - 4) * scale);
        int below = (int)((H - C.Y - 4) * scale);
        int cx = Math.Clamp(pt.X, area.Left + side, Math.Max(area.Left + side, area.Right - side));
        int cy = Math.Clamp(pt.Y, area.Top + above, Math.Max(area.Top + above, area.Bottom - below));
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, cx - cxOff, cy - cyOff, w, h, Native.SWP_NOACTIVATE);
    }

    // ───────────────────────── aiming ─────────────────────────

    /// <summary>The section in the mouse's direction from the centre, or -1 while still near the middle.</summary>
    int AimAt(Point p)
    {
        int n = _sections.Count;
        double dx = p.X - C.X, dy = p.Y - C.Y;
        if (n == 0 || Math.Sqrt(dx * dx + dy * dy) < InnerR * 0.6) return -1;
        double span = 360.0 / n;
        double rel = ((Math.Atan2(dy, dx) * 180 / Math.PI + 90 + span / 2) % 360 + 360) % 360;
        return (int)(rel / span) % n;
    }

    void SetHover(int i)
    {
        if (i == _hover) return;
        if (_hover >= 0 && _hover < _sections.Count) AnimateSection(_sections[_hover], false);
        _hover = i;
        if (i >= 0) AnimateSection(_sections[i], true);
        if (i >= 0 && _sections[i].Item.Id == "history")
        {
            ShowHistoryMenu();
            if (_historyRow < 0) ApplyHistoryRow(0);
        }
        else if (_menuOpen) HideHistoryMenu();
        UpdatePill();
        UpdateCard();
    }

    void AnimateSection(Section p, bool lit)
    {
        var d = Ms(lit ? 110 : 200);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        p.Highlight.BeginAnimation(OpacityProperty, new DoubleAnimation(lit ? 1 : 0, d) { EasingFunction = ease });
        double rad = p.Mid * Math.PI / 180, off = lit ? PopOut : 0;
        var back = new BackEase { Amplitude = 0.6, EasingMode = EasingMode.EaseOut };
        Animate(p.Shift, TranslateTransform.XProperty, off * Math.Cos(rad), Ms(lit ? 160 : 220), back);
        Animate(p.Shift, TranslateTransform.YProperty, off * Math.Sin(rad), Ms(lit ? 160 : 220), back);
        p.Ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(lit ? Colors.White : Ink, d) { EasingFunction = ease });
        Panel.SetZIndex(p.Group, lit ? 1 : 0);
    }

    void UpdatePill()
    {
        string text = _hover < 0 ? "Paste"
            : _sections[_hover].Item.Id == "history" && _historyRow >= 0 && _history.Count > 0
                ? $"{_historyRow + 1} / {_history.Count}"
                : _sections[_hover].Item.Label;
        if (_pillText.Text == text) return;
        _pillText.Text = text;
        var st = new ScaleTransform(0.94, 0.94);
        _pill.RenderTransform = st;
        var ease = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut };
        Animate(st, ScaleTransform.ScaleXProperty, 1, Ms(160), ease);
        Animate(st, ScaleTransform.ScaleYProperty, 1, Ms(160), ease);
        _pillText.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, Ms(120)));
    }

    void UpdateCard()
    {
        if (_hover >= 0 && _sections[_hover].Item.Id == "history")
        {
            _hint.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(80)));
            HideCard();
            return;
        }
        if (_hover < 0)
        {
            HideCard();
            if (_state == State.Open) _hint.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(160)) { BeginTime = At(60) });
            return;
        }
        _hint.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(80)));
        var info = _cardFor(_sections[_hover].Item);
        string body = info.Body.Replace("\r\n", "\n").TrimEnd('\n');
        _cardTitle.Text = info.Title;
        _cardMeta.Text = info.Meta;
        _cardBody.Text = body;
        _cardBody.FontFamily = info.Mono ? new FontFamily("Cascadia Mono, Consolas") : UiFont;
        _cardBody.FontSize = info.Mono ? 12.5 : 14;
        _cardBody.TextTrimming = TextTrimming.CharacterEllipsis;
        _cardBody.FlowDirection = IsRtl(body) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        double from = _card.Opacity < 0.05 ? 6 : _cardRise.Y;
        _card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(150)) { EasingFunction = ease });
        _cardRise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, Ms(220)) { EasingFunction = ease });
    }

    void HideCard() => _card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(110)));

    /// <summary>The first letter that has a direction decides: Arabic/Hebrew reads right to left.</summary>
    internal static bool IsRtl(string text)
    {
        foreach (char ch in text)
        {
            if (ch is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= '﻿') return true;
            if (char.IsLetter(ch)) return false;
        }
        return false;
    }

    // ───────────────────────── recent copies ─────────────────────────

    void LoadHistory(IReadOnlyList<string> items)
    {
        _history = items.Take(ClipboardHistory.Capacity).ToList();
        _historyRow = -1;
        _menuOpen = false;
        _menu.BeginAnimation(OpacityProperty, null);
        _menu.Opacity = 0;
        _menuRows.Children.Clear();
        _historyRows.Clear();
        _menuTitle.Text = _history.Count == 1 ? "Recent copy" : $"{_history.Count} recent copies";
        _menuPreview.Text = "";
        for (int n = 0; n < _history.Count; n++)
        {
            string line = SingleLine(_history[n]);
            var num = new TextBlock
            {
                Text = (n + 1).ToString(), FontFamily = UiFont, FontSize = 11, Foreground = Solid(Muted),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 6, 0),
            };
            var label = new TextBlock
            {
                Text = line, FontFamily = UiFont, FontSize = 12.5, Foreground = new SolidColorBrush(Ink),
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                FlowDirection = IsRtl(line) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(label, 1);
            grid.Children.Add(num);
            grid.Children.Add(label);
            var row = new Border
            {
                Height = MenuRowH, CornerRadius = new CornerRadius(5), Padding = new Thickness(4, 0, 6, 0),
                Background = Brushes.Transparent, Child = grid,
            };
            _menuRows.Children.Add(row);
            _historyRows.Add(row);
        }
        _menu.Height = MenuChrome + _history.Count * MenuRowH + 9;
    }

    void ShowHistoryMenu()
    {
        if (_history.Count == 0) return;
        PositionHistoryMenu();
        if (_menuOpen) return;
        _menuOpen = true;
        _menu.BeginAnimation(OpacityProperty, new DoubleAnimation(_menu.Opacity, 1, Ms(120)));
    }

    void HideHistoryMenu()
    {
        if (!_menuOpen && _menu.Opacity < 0.01) { _historyRow = -1; return; }
        _menuOpen = false;
        _historyRow = -1;
        foreach (var row in _historyRows) row.Background = Brushes.Transparent;
        _menu.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(90)));
    }

    void PositionHistoryMenu()
    {
        double h = _menu.Height;
        double left = Math.Clamp(C.X - MenuW / 2, 12, W - MenuW - 12);
        double top = CardTop;
        Canvas.SetLeft(_menu, left);
        Canvas.SetTop(_menu, top);
        _menuX = left;
        _menuY = top;
        _menuRect = new Rect(left - 8, top - 12, MenuW + 16, h + 20);
        double bridgeTop = C.Y + OuterR - 8;
        _bridgeRect = new Rect(left - 24, bridgeTop, MenuW + 48, Math.Max(8, top + 16 - bridgeTop));
    }

    bool HitHistory(Point p, out int row)
    {
        row = Math.Max(_historyRow, 0);
        if (!_menuOpen || _history.Count == 0) return false;
        if (_menuRect.Contains(p))
        {
            double local = p.Y - _menuY - MenuChrome;
            if (local >= 0)
                row = Math.Clamp((int)(local / MenuRowH), 0, _history.Count - 1);
            return true;
        }
        return _bridgeRect.Contains(p);
    }

    void SetHistoryRow(int row)
    {
        if (!ApplyHistoryRow(row)) return;
        UpdatePill();
    }

    bool ApplyHistoryRow(int row)
    {
        if (_history.Count == 0) return false;
        row = Math.Clamp(row, 0, _history.Count - 1);
        if (row == _historyRow) return false;
        _historyRow = row;
        for (int i = 0; i < _historyRows.Count; i++)
            _historyRows[i].Background = i == row ? Solid(Color.FromArgb(235, Accent.R, Accent.G, Accent.B)) : Brushes.Transparent;
        string full = _history[row].Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        _menuPreview.Text = full.Length > 280 ? full[..280] + "…" : full;
        _menuPreview.FlowDirection = IsRtl(full) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        return true;
    }

    static string SingleLine(string text)
    {
        var sb = new StringBuilder();
        bool space = false;
        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0) space = true;
                continue;
            }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(ch);
            if (sb.Length >= 80) { sb.Append('…'); break; }
        }
        return sb.ToString();
    }

    // ───────────────────────── build ─────────────────────────

    void Build()
    {
        var items = _items;
        _wheel.Children.Clear();
        _backdrop.Children.Clear();
        _wheel.Children.Add(_backdrop);
        _sections.Clear();
        _hover = -1;

        // Flat disk, 90% transparent (alpha 26 of 255). No shadow and no thick light rim.
        var ring = new GeometryGroup { FillRule = FillRule.EvenOdd };
        ring.Children.Add(new EllipseGeometry(C, OuterR, OuterR));
        ring.Children.Add(new EllipseGeometry(C, InnerR, InnerR));
        _backdrop.Children.Add(new Path { Data = ring, Fill = Solid(Color.FromArgb(26, 0x22, 0x22, 0x22)) });

        _glow = new Ellipse
        {
            Width = (OuterR + 1) * 2, Height = (OuterR + 1) * 2, Stroke = new SolidColorBrush(Accent), StrokeThickness = 1,
            Opacity = 0, RenderTransform = _glowScale,
        };
        Canvas.SetLeft(_glow, C.X - OuterR - 1);
        Canvas.SetTop(_glow, C.Y - OuterR - 1);
        _backdrop.Children.Add(_glow);

        int n = items.Count;
        double span = n == 0 ? 360 : 360.0 / n;
        var sectionFill = Solid(Color.FromArgb(0, 0, 0, 0));
        var sectionEdge = Solid(Color.FromArgb(36, 255, 255, 255));
        var accentFill = AccentFill();
        var accentEdge = Solid(Accent);
        for (int i = 0; i < n; i++)
        {
            var item = items[i];
            double a0 = -90 - span / 2 + i * span, a1 = a0 + span, mid = a0 + span / 2;
            var geometry = n == 1 ? FullRing() : SectionGeometry(a0, a1);
            var shift = new TranslateTransform();
            var grow = new ScaleTransform(1, 1, C.X, C.Y);
            var spin = new RotateTransform(0, C.X, C.Y);
            var group = new Canvas { RenderTransform = new TransformGroup { Children = { grow, spin, shift } } };
            group.Children.Add(new Path { Data = geometry, Fill = sectionFill, Stroke = sectionEdge, StrokeThickness = 0.6 });
            var highlight = new Path { Data = geometry, Fill = accentFill, Stroke = accentEdge, StrokeThickness = 1.25, Opacity = 0 };
            group.Children.Add(highlight);

            var ink = new SolidColorBrush(Ink);
            var lp = Polar((InnerR + OuterR) / 2 + 2, n == 1 ? -90 : mid);
            var label = Label(item, ink, lp, n);
            var lift = new TranslateTransform();
            label.RenderTransform = lift;
            group.Children.Add(label);

            _wheel.Children.Add(group);
            _sections.Add(new Section { Item = item, Mid = mid, Group = group, Highlight = highlight, Shift = shift, Grow = grow, Spin = spin, Label = label, Lift = lift, Ink = ink });
        }
        if (n == 0)
            _wheel.Children.Add(new Path { Data = FullRing(), Fill = sectionFill, Stroke = sectionEdge, StrokeThickness = 0.75, Opacity = 0.5 });

        _pillText.Text = "";
        UpdatePill();
        _card.BeginAnimation(OpacityProperty, null);
        _card.Opacity = 0;
        _hintText.Text = "aim · let go of V to paste · Esc or the middle pastes nothing";
    }

    FrameworkElement Label(WheelItem item, Brush ink, Point at, int count)
    {
        double width = Math.Clamp(2 * Math.PI * ((InnerR + OuterR) / 2) / Math.Max(1, count) - 8, 54, 84);
        var panel = new StackPanel { Width = width };
        panel.Children.Add(new TextBlock
        {
            Text = item.Glyph, FontFamily = IconFont, FontSize = 20, Foreground = ink,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4),
        });
        panel.Children.Add(new TextBlock
        {
            Text = item.Label, FontFamily = UiFont, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = ink,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, LineHeight = 13,
        });
        panel.Measure(new Size(width, double.PositiveInfinity));
        Canvas.SetLeft(panel, at.X - width / 2);
        Canvas.SetTop(panel, at.Y - panel.DesiredSize.Height / 2);
        return panel;
    }

    // ───────────────────────── motion  ─────────────────────────

    void Bloom(bool switching)
    {
        var settle = new CubicEase { EasingMode = EasingMode.EaseOut };
        var spring = new BackEase { Amplitude = switching ? 0.2 : 0.42, EasingMode = EasingMode.EaseOut };
        _root.Opacity = 1;

        var ringSpring = new BackEase { Amplitude = switching ? 0.15 : 0.32, EasingMode = EasingMode.EaseOut };
        Animate(_backdropScale, ScaleTransform.ScaleXProperty, switching ? 0.96 : 0.45, 1, Ms(switching ? 200 : 320), ringSpring);
        Animate(_backdropScale, ScaleTransform.ScaleYProperty, switching ? 0.96 : 0.45, 1, Ms(switching ? 200 : 320), ringSpring);
        _backdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(switching ? 0.8 : 0, 1, Ms(switching ? 100 : 150)) { EasingFunction = settle });

        int stagger = switching ? 8 : 22;
        double bud = switching ? 0.86 : BudScale, turn = switching ? -10 : BudTurn;
        var grow = Ms(switching ? 220 : 340);
        for (int i = 0; i < _sections.Count; i++)
        {
            var p = _sections[i];
            var begin = At(stagger * i);
            p.Group.Opacity = 0;
            p.Grow.ScaleX = p.Grow.ScaleY = bud;
            p.Spin.Angle = turn;
            p.Label.Opacity = 0;
            p.Lift.Y = 5;
            p.Grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, grow) { BeginTime = begin, EasingFunction = spring });
            p.Grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, grow) { BeginTime = begin, EasingFunction = spring });
            p.Spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, grow) { BeginTime = begin, EasingFunction = settle });
            p.Group.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(110)) { BeginTime = begin, EasingFunction = settle });
            if (!switching)
            {
                // A faint accent glint as each section lands, so the bloom reads as a sweep round the ring.
                var glint = new DoubleAnimationUsingKeyFrames { BeginTime = begin + At(90) };
                glint.KeyFrames.Add(new EasingDoubleKeyFrame(0, Kt(0)));
                glint.KeyFrames.Add(new EasingDoubleKeyFrame(0.3, Kt(60), settle));
                glint.KeyFrames.Add(new EasingDoubleKeyFrame(0, Kt(200), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                p.Highlight.BeginAnimation(OpacityProperty, glint);
            }
            var labelBegin = begin + At(switching ? 40 : 150);
            p.Label.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Ms(170)) { BeginTime = labelBegin, EasingFunction = settle });
            p.Lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Ms(220)) { BeginTime = labelBegin, EasingFunction = settle });
        }

        if (_glow != null && !switching)
        {
            var pulse = new DoubleAnimationUsingKeyFrames { BeginTime = At(140) };
            pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0, Kt(0)));
            pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0.8, Kt(150), settle));
            pulse.KeyFrames.Add(new EasingDoubleKeyFrame(0, Kt(520), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            _glow.BeginAnimation(OpacityProperty, pulse);
            Animate(_glowScale, ScaleTransform.ScaleXProperty, 0.96, 1.07, Ms(660), settle);
            Animate(_glowScale, ScaleTransform.ScaleYProperty, 0.96, 1.07, Ms(660), settle);
        }

        var centreDelay = At(switching ? 0 : 90);
        var pillScale = new ScaleTransform(0.6, 0.6);
        _pill.RenderTransform = pillScale;
        var pop = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut };
        pillScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, Ms(260)) { BeginTime = centreDelay, EasingFunction = pop });
        pillScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, Ms(260)) { BeginTime = centreDelay, EasingFunction = pop });
        _pill.Opacity = 0;
        _pill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(160)) { BeginTime = centreDelay });
        if (!switching)
        {
            _hint.Opacity = 0;
            _hint.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(220)) { BeginTime = centreDelay + At(200) });
        }
    }

    void Fold(Action done)
    {
        var settle = new CubicEase { EasingMode = EasingMode.EaseOut };
        var accelerate = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        int n = _sections.Count;
        const int wind = 50, travel = 170;
        int stagger = n > 1 ? Math.Min(16, 150 / (n - 1)) : 0;

        var breathe = new DoubleAnimationUsingKeyFrames();
        breathe.KeyFrames.Add(new EasingDoubleKeyFrame(1.035, Kt(wind), settle));
        breathe.KeyFrames.Add(new EasingDoubleKeyFrame(0.4, Kt(wind + travel + stagger * Math.Max(0, n - 1) * 0.6), accelerate));
        _backdropScale.BeginAnimation(ScaleTransform.ScaleXProperty, breathe);
        _backdropScale.BeginAnimation(ScaleTransform.ScaleYProperty, breathe);
        var ringFade = new DoubleAnimationUsingKeyFrames();
        ringFade.KeyFrames.Add(new DiscreteDoubleKeyFrame(_backdrop.Opacity, Kt(0)));
        ringFade.KeyFrames.Add(new EasingDoubleKeyFrame(_backdrop.Opacity, Kt(wind + 80)));
        ringFade.KeyFrames.Add(new EasingDoubleKeyFrame(0, Kt(wind + travel + stagger * Math.Max(0, n - 1) * 0.6), accelerate));
        _backdrop.BeginAnimation(OpacityProperty, ringFade);

        for (int k = 0; k < n; k++)
        {
            var p = _sections[n - 1 - k];   // last section first: anticlockwise, the bloom rewound
            double begin = wind + stagger * k;
            p.Label.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(70)) { BeginTime = At(stagger * k * 0.4) });
            p.Lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, Ms(110)) { BeginTime = At(stagger * k * 0.4), EasingFunction = accelerate });
            var glint = new DoubleAnimationUsingKeyFrames { BeginTime = At(begin - 20) };
            glint.KeyFrames.Add(new EasingDoubleKeyFrame(0.3, Kt(30), settle));
            glint.KeyFrames.Add(new EasingDoubleKeyFrame(0, Kt(100), accelerate));
            p.Highlight.BeginAnimation(OpacityProperty, glint);
            var fold = new DoubleAnimationUsingKeyFrames { BeginTime = At(begin) };
            fold.KeyFrames.Add(new EasingDoubleKeyFrame(1.05, Kt(40), settle));
            fold.KeyFrames.Add(new EasingDoubleKeyFrame(FoldScale, Kt(travel), accelerate));
            p.Grow.BeginAnimation(ScaleTransform.ScaleXProperty, fold);
            p.Grow.BeginAnimation(ScaleTransform.ScaleYProperty, fold);
            p.Spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(BudTurn * 0.8, Ms(travel - 40)) { BeginTime = At(begin + 40), EasingFunction = accelerate });
            p.Group.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(travel - 60)) { BeginTime = At(begin + 60), EasingFunction = accelerate });
        }

        if (_glow != null)
        {
            var flash = new DoubleAnimationUsingKeyFrames();
            flash.KeyFrames.Add(new EasingDoubleKeyFrame(0.6, Kt(70), settle));
            flash.KeyFrames.Add(new EasingDoubleKeyFrame(0, Kt(250), accelerate));
            _glow.BeginAnimation(OpacityProperty, flash);
            Animate(_glowScale, ScaleTransform.ScaleXProperty, 1.02, 0.8, Ms(250), accelerate);
            Animate(_glowScale, ScaleTransform.ScaleYProperty, 1.02, 0.8, Ms(250), accelerate);
        }
        var pillScale = _pill.RenderTransform as ScaleTransform ?? new ScaleTransform(1, 1);
        _pill.RenderTransform = pillScale;
        pillScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.6, Ms(140)) { BeginTime = At(40), EasingFunction = accelerate });
        pillScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.6, Ms(140)) { BeginTime = At(40), EasingFunction = accelerate });
        _pill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(140)) { BeginTime = At(40), EasingFunction = accelerate });

        After(wind + stagger * Math.Max(0, n - 1) + travel + 10, done);
    }

    void PickOut(int picked, Action done)
    {
        const int stagger = 4, travel = 140;
        var accelerate = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var settle = new CubicEase { EasingMode = EasingMode.EaseOut };
        int n = _sections.Count, step = 0;
        for (int k = 0; k < n; k++)
        {
            int idx = (picked + n - 1 - k) % n;   // fold away from the chosen one, round the ring
            if (idx != picked) FoldSection(_sections[idx], At(stagger * step++), travel, accelerate);
        }
        var p = _sections[picked];
        Panel.SetZIndex(p.Group, 2);
        p.Highlight.BeginAnimation(OpacityProperty, null);
        p.Highlight.Opacity = 1;
        p.Ink.BeginAnimation(SolidColorBrush.ColorProperty, null);
        p.Ink.Color = Colors.White;

        var swell = new DoubleAnimationUsingKeyFrames();
        swell.KeyFrames.Add(new EasingDoubleKeyFrame(1.14, Kt(130), new BackEase { Amplitude = 0.6, EasingMode = EasingMode.EaseOut }));
        swell.KeyFrames.Add(new EasingDoubleKeyFrame(1.24, Kt(330), settle));
        p.Grow.BeginAnimation(ScaleTransform.ScaleXProperty, swell);
        p.Grow.BeginAnimation(ScaleTransform.ScaleYProperty, swell);
        p.Group.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(160)) { BeginTime = At(170), EasingFunction = accelerate });

        // A ripple spreading from the chosen section.
        var at = Polar((InnerR + OuterR) / 2, n == 1 ? -90 : p.Mid);
        var rippleScale = new ScaleTransform(0.4, 0.4, 30, 30);
        var ripple = new Ellipse { Width = 60, Height = 60, Stroke = new SolidColorBrush(Accent), StrokeThickness = 1.25, RenderTransform = rippleScale };
        Canvas.SetLeft(ripple, at.X - 30);
        Canvas.SetTop(ripple, at.Y - 30);
        _wheel.Children.Add(ripple);
        Animate(rippleScale, ScaleTransform.ScaleXProperty, 2.6, Ms(380), settle);
        Animate(rippleScale, ScaleTransform.ScaleYProperty, 2.6, Ms(380), settle);
        ripple.BeginAnimation(OpacityProperty, new DoubleAnimation(0.9, 0, Ms(380)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });

        _backdropScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.3, Ms(170)) { BeginTime = At(90), EasingFunction = accelerate });
        _backdropScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.3, Ms(170)) { BeginTime = At(90), EasingFunction = accelerate });
        _backdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(150)) { BeginTime = At(110), EasingFunction = accelerate });
        _glow?.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(80)));
        _pill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(90)));
        After(380, done);
    }

    void FoldSection(Section p, TimeSpan begin, int travel, IEasingFunction ease)
    {
        p.Grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(FoldScale, Ms(travel)) { BeginTime = begin, EasingFunction = ease });
        p.Grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(FoldScale, Ms(travel)) { BeginTime = begin, EasingFunction = ease });
        p.Spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(BudTurn * 0.8, Ms(travel)) { BeginTime = begin, EasingFunction = ease });
        p.Group.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(travel - 40)) { BeginTime = begin + At(40), EasingFunction = ease });
        p.Label.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(70)) { BeginTime = begin });
    }

    void StopAnimations()
    {
        _root.BeginAnimation(OpacityProperty, null);
        _backdrop.BeginAnimation(OpacityProperty, null);
        _backdropScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _backdropScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _pill.BeginAnimation(OpacityProperty, null);
        _hint.BeginAnimation(OpacityProperty, null);
        _card.BeginAnimation(OpacityProperty, null);
        _root.Opacity = _backdrop.Opacity = _pill.Opacity = 1;
        _card.Opacity = _hint.Opacity = 0;
        _backdropScale.ScaleX = _backdropScale.ScaleY = 1;
    }

    // "Reduce motion" (Windows' animation effects off): everything happens at once.
    static double Speed => Motion ? 1 : 0.01;
    static Duration Ms(double ms) => new(TimeSpan.FromMilliseconds(ms * Speed));
    static TimeSpan At(double ms) => TimeSpan.FromMilliseconds(Math.Max(0, ms) * Speed);
    static KeyTime Kt(double ms) => KeyTime.FromTimeSpan(At(ms));

    static void After(int ms, Action action)
    {
        var timer = new DispatcherTimer { Interval = At(ms) + TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    static void Animate(Animatable target, DependencyProperty prop, double to, Duration d, IEasingFunction ease) =>
        target.BeginAnimation(prop, new DoubleAnimation(to, d) { EasingFunction = ease });

    static void Animate(Animatable target, DependencyProperty prop, double from, double to, Duration d, IEasingFunction ease) =>
        target.BeginAnimation(prop, new DoubleAnimation(from, to, d) { EasingFunction = ease });

    // ───────────────────────── geometry and colours ─────────────────────────

    static Point Polar(double r, double deg)
    {
        double a = deg * Math.PI / 180;
        return new Point(C.X + r * Math.Cos(a), C.Y + r * Math.Sin(a));
    }

    static double AngleOf(Point p) => Math.Atan2(p.Y - C.Y, p.X - C.X) * 180 / Math.PI;

    /// <summary>A ring segment with a constant-width gap to its neighbours and softly rounded corners .</summary>
    static Geometry SectionGeometry(double a0, double a1)
    {
        const double h = Gap / 2;
        static Point Edge(double a, double r, int side)
        {
            double rad = a * Math.PI / 180;
            double t = Math.Sqrt(r * r - h * h);
            double nx = -Math.Sin(rad) * side, ny = Math.Cos(rad) * side;
            return new Point(C.X + t * Math.Cos(rad) + h * nx, C.Y + t * Math.Sin(rad) + h * ny);
        }
        Point o0 = Edge(a0, OuterR, 1), o1 = Edge(a1, OuterR, -1);
        Point i0 = Edge(a0, InnerR, 1), i1 = Edge(a1, InnerR, -1);
        double dO = Corner / OuterR * 180 / Math.PI, dI = Corner / InnerR * 180 / Math.PI;
        bool large = a1 - a0 > 180;
        var fig = new PathFigure { StartPoint = Edge(a0, InnerR + Corner, 1), IsClosed = true };
        fig.Segments.Add(new LineSegment(Edge(a0, OuterR - Corner, 1), true));
        fig.Segments.Add(new QuadraticBezierSegment(o0, Polar(OuterR, AngleOf(o0) + dO), true));
        fig.Segments.Add(new ArcSegment(Polar(OuterR, AngleOf(o1) - dO), new Size(OuterR, OuterR), 0, large, SweepDirection.Clockwise, true));
        fig.Segments.Add(new QuadraticBezierSegment(o1, Edge(a1, OuterR - Corner, -1), true));
        fig.Segments.Add(new LineSegment(Edge(a1, InnerR + Corner, -1), true));
        fig.Segments.Add(new QuadraticBezierSegment(i1, Polar(InnerR, AngleOf(i1) - dI), true));
        fig.Segments.Add(new ArcSegment(Polar(InnerR, AngleOf(i0) + dI), new Size(InnerR, InnerR), 0, large, SweepDirection.Counterclockwise, true));
        fig.Segments.Add(new QuadraticBezierSegment(i0, Edge(a0, InnerR + Corner, 1), true));
        var g = new PathGeometry(new[] { fig });
        g.Freeze();
        return g;
    }

    static Geometry FullRing()
    {
        var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
        g.Children.Add(new EllipseGeometry(C, OuterR, OuterR));
        g.Children.Add(new EllipseGeometry(C, InnerR, InnerR));
        g.Freeze();
        return g;
    }

    static Brush AccentFill()
    {
        // Flat wash at 90% transparency. The aimed section is told apart by a thin stroke, not a wide light rim.
        var c = Accent;
        var b = new SolidColorBrush(Color.FromArgb(26, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    static SolidColorBrush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
