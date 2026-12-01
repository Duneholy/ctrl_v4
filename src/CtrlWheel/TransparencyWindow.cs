using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CtrlWheel;

/// <summary>Slider from 10% to 100%. 100% is fully opaque. Nothing is saved until OK.</summary>
internal sealed class TransparencyWindow : Window
{
    public int Value { get; private set; }

    readonly Slider _slider;
    readonly TextBlock _readout;
    readonly Border _ok;

    public TransparencyWindow(int current)
    {
        Value = Math.Clamp(current, 10, 100);
        Title = "Section Transparency";
        Width = 360;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x17));
        Topmost = true;
        ShowInTaskbar = true;
        FontFamily = new FontFamily("Segoe UI");

        var root = new StackPanel { Margin = new Thickness(28, 22, 28, 22) };
        root.Children.Add(new TextBlock
        {
            Text = "Section Transparency",
            Foreground = Brushes.White,
            FontSize = 18,
            Margin = new Thickness(0, 0, 0, 8),
        });
        root.Children.Add(new TextBlock
        {
            Text = "100% is fully opaque",
            Foreground = new SolidColorBrush(Color.FromRgb(0x98, 0x98, 0x98)),
            Margin = new Thickness(0, 0, 0, 16),
        });

        _readout = new TextBlock { Foreground = Brushes.White, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center };
        root.Children.Add(_readout);

        _slider = new Slider
        {
            Minimum = 10,
            Maximum = 100,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            Value = Value,
            Margin = new Thickness(0, 12, 0, 0),
        };
        _slider.ValueChanged += (_, e) => ShowValue((int)Math.Round(e.NewValue));
        root.Children.Add(_slider);

        _ok = new Border
        {
            Height = 40,
            CornerRadius = new CornerRadius(8),
            Cursor = Cursors.Hand,
            Margin = new Thickness(0, 20, 0, 0),
            Background = new SolidColorBrush(AccentPaint.Base),
            Child = new TextBlock
            {
                Text = "OK",
                Foreground = Brushes.White,
                FontSize = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            },
        };
        _ok.MouseLeftButtonUp += (_, _) => Accept();
        root.Children.Add(_ok);
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Accept();
            else if (e.Key == Key.Escape) { DialogResult = false; Close(); }
        };
        ShowValue(Value);
    }

    void ShowValue(int percent)
    {
        percent = Math.Clamp(percent, 10, 100);
        _readout.Text = percent + "%";
    }

    void Accept()
    {
        Value = Math.Clamp((int)Math.Round(_slider.Value), 10, 100);
        DialogResult = true;
        Close();
    }
}
