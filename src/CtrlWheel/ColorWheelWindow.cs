using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace CtrlWheel;

/// <summary>A circular hue/saturation wheel with a brightness slider, opened from the tray.</summary>
internal sealed class ColorWheelWindow : Window
{
    public Color Chosen { get; private set; }

    const int N = 280;
    const double Radius = 128;
    const double Cx = 139.5, Cy = 139.5;

    readonly Canvas _canvas = new() { Width = N, Height = N, Background = Brushes.Transparent, Cursor = Cursors.Cross };
    readonly Image _image = new() { Width = N, Height = N, Stretch = Stretch.None, IsHitTestVisible = false };
    readonly Ellipse _marker = new()
    {
        Width = 16, Height = 16, Stroke = Brushes.White, StrokeThickness = 2, Fill = Brushes.Transparent, IsHitTestVisible = false,
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 3, ShadowDepth = 0, Opacity = 0.85 },
    };
    readonly Slider _bright = new() { Minimum = 0, Maximum = 1, Width = N, TickFrequency = 0.01, IsSnapToTickEnabled = false };
    readonly Border _swatch = new()
    {
        Width = 28, Height = 28, CornerRadius = new CornerRadius(14),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0x38, 0x38)), BorderThickness = new Thickness(1),
    };
    readonly TextBlock _hex = new()
    {
        Foreground = Brushes.White, FontFamily = new FontFamily("Segoe UI"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12, 0, 0, 0),
    };
    readonly Border _select = new()
    {
        Height = 40, CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, Margin = new Thickness(0, 16, 0, 0),
        Child = new TextBlock
        {
            Text = "Select", Foreground = Brushes.White, FontSize = 14, FontFamily = new FontFamily("Segoe UI"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        },
    };

    double _hue, _sat, _val = 1;
    bool _drag;

    public ColorWheelWindow(Color start)
    {
        Chosen = start;
        _select.Background = new SolidColorBrush(start);
        var hsv = AccentPaint.ToHsv(start);
        _hue = hsv.H;
        _sat = hsv.S;
        _val = hsv.V;

        Title = "Section color";
        Width = 360;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x17));
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI");
        ShowInTaskbar = true;

        var root = new StackPanel { Margin = new Thickness(28, 22, 28, 22) };
        root.Children.Add(new TextBlock
        {
            Text = "Section color",
            Foreground = Brushes.White,
            FontSize = 18,
            Margin = new Thickness(0, 0, 0, 16),
        });

        _canvas.Children.Add(_image);
        _canvas.Children.Add(_marker);
        _canvas.MouseLeftButtonDown += (_, e) => { _drag = true; _canvas.CaptureMouse(); Pick(e.GetPosition(_canvas)); };
        _canvas.MouseMove += (_, e) => { if (_drag) Pick(e.GetPosition(_canvas)); };
        _canvas.MouseLeftButtonUp += (_, _) => { _drag = false; _canvas.ReleaseMouseCapture(); };
        root.Children.Add(_canvas);

        root.Children.Add(new TextBlock
        {
            Text = "Brightness",
            Foreground = new SolidColorBrush(Color.FromRgb(0x98, 0x98, 0x98)),
            Margin = new Thickness(0, 16, 0, 6),
        });
        _bright.Value = _val;
        _bright.ValueChanged += (_, e) => { _val = e.NewValue; Paint(); ShowColor(); };
        root.Children.Add(_bright);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        row.Children.Add(_swatch);
        row.Children.Add(_hex);
        root.Children.Add(row);

        _select.MouseLeftButtonUp += (_, _) => Accept();
        root.Children.Add(_select);
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { DialogResult = false; Close(); }
            else if (e.Key == Key.Enter) Accept();
        };
        Loaded += (_, _) => { Paint(); ShowColor(); PlaceMarker(); };
    }

    void Accept()
    {
        Chosen = AccentPaint.FromHsv(_hue, _sat, _val);
        DialogResult = true;
        Close();
    }

    void Pick(Point p)
    {
        double dx = p.X - Cx, dy = p.Y - Cy;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist > Radius && dist > 0)
        {
            dx *= Radius / dist;
            dy *= Radius / dist;
            dist = Radius;
        }
        _sat = Radius <= 0 ? 0 : dist / Radius;
        _hue = (Math.Atan2(dy, dx) / (Math.PI * 2) + 1) % 1;
        PlaceMarker();
        ShowColor();
    }

    void PlaceMarker()
    {
        double ang = _hue * Math.PI * 2;
        double dist = _sat * Radius;
        Canvas.SetLeft(_marker, Cx + Math.Cos(ang) * dist - _marker.Width / 2);
        Canvas.SetTop(_marker, Cy + Math.Sin(ang) * dist - _marker.Height / 2);
    }

    void ShowColor()
    {
        var c = AccentPaint.FromHsv(_hue, _sat, _val);
        var brush = new SolidColorBrush(c);
        _swatch.Background = brush;
        _select.Background = brush;
        _hex.Text = "#" + AccentPaint.ToHex(c);
    }

    void Paint()
    {
        int stride = N * 4;
        var pixels = new byte[stride * N];
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                double dx = x - Cx, dy = y - Cy;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > Radius + 0.6) continue;
                double edge = dist > Radius ? Math.Clamp(Radius + 0.6 - dist, 0, 1) : 1;
                double sat = Math.Min(1, dist / Radius);
                double hue = (Math.Atan2(dy, dx) / (Math.PI * 2) + 1) % 1;
                var c = AccentPaint.FromHsv(hue, sat, _val);
                int i = y * stride + x * 4;
                pixels[i] = c.B;
                pixels[i + 1] = c.G;
                pixels[i + 2] = c.R;
                pixels[i + 3] = (byte)(edge * 255);
            }
        }
        var bmp = new WriteableBitmap(N, N, 96, 96, PixelFormats.Bgra32, null);
        bmp.WritePixels(new Int32Rect(0, 0, N, N), pixels, stride, 0);
        _image.Source = bmp;
    }
}
