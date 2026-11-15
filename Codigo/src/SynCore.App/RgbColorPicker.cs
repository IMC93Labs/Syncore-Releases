using System.Windows.Documents;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SynCore.App;

// One reusable, local WPF picker: no native dialogs, dependencies or hardware access.
public sealed class RgbColorPicker : Button
{
    private readonly Popup popup;
    private readonly ColorWheel wheel = new() { Width = 200, Height = 200 };
    private readonly Border swatch = new() { Width = 24, Height = 24, CornerRadius = new(5), Margin = new(0, 0, 10, 0) };
    private readonly TextBlock summary = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel recent = new();
    private readonly Slider shade = new() { Minimum = 0, Maximum = 100, Value = 100 };
    private readonly List<string> colors = [];
    private string color = "#80B838";
    private bool updating;
    internal FrameworkElement PaletteSurface => (FrameworkElement)popup.Child;
    internal bool IsPaletteOpen => popup.IsOpen;
    public Slider BrightnessControl { get; } = new() { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true };
    public Slider SpeedControl { get; } = new() { Minimum = 0, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true };
    public event EventHandler? SelectionChanged;
    public string ColorHex
    {
        get => color;
        set
        {
            var parsed = (Color)ColorConverter.ConvertFromString(value);
            color = $"#{parsed.R:X2}{parsed.G:X2}{parsed.B:X2}";
            updating = true;
            try { wheel.SetColor(parsed); shade.Value = wheel.Value * 100; swatch.Background = new SolidColorBrush(parsed); }
            finally { updating = false; }
            UpdateSummary(); SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    public RgbColorPicker()
    {
        SetResourceReference(StyleProperty, "SynCore.Button.Secondary");
        var label = new StackPanel { Orientation = Orientation.Horizontal }; label.Children.Add(swatch); label.Children.Add(summary); Content = label;
        ToolTip = "Elegir color, brillo y velocidad";
        SpeedControl.ToolTip = "Escala progresiva: más precisión a baja velocidad. El mínimo depende del controlador de la barra.";
        var content = new StackPanel();
        var title = new TextBlock { Text = "Color e intensidad", FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 8) };
        content.Children.Add(title); content.Children.Add(wheel);
        AddSlider(content, "Oscuro / claro", shade);
        AddSlider(content, "Brillo de la barra", BrightnessControl); AddSlider(content, "Velocidad del efecto", SpeedControl);
        content.Children.Add(new TextBlock { Text = "Colores de las escenas y recientes", Margin = new(0, 8, 0, 4) }); content.Children.Add(recent);
        var close = new Button { Content = "Listo", Margin = new(0, 8, 0, 0) }; close.SetResourceReference(StyleProperty, "SynCore.Button.Secondary");
        content.Children.Add(close);
        var chrome = new Border { Width = 310, Padding = new(14), CornerRadius = new(12), BorderThickness = new(1), Child = content };
        chrome.SetResourceReference(BackgroundProperty, "SynCore.Brush.Surface"); chrome.SetResourceReference(BorderBrushProperty, "SynCore.Brush.BorderStrong");
        chrome.SetResourceReference(TextElement.ForegroundProperty, "SynCore.Brush.TextPrimary");
        popup = new Popup { PlacementTarget = this, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, Child = chrome };
        close.Click += (_, _) => popup.IsOpen = false;
        Click += (_, _) =>
        {
            // Popup is a separate presentation root: carry the actual PC window theme into it.
            foreach (var key in new[] { "SynCore.Brush.Surface", "SynCore.Brush.BorderStrong", "SynCore.Brush.TextPrimary", "SynCore.Brush.TextSecondary", "SynCore.Brush.Accent", "SynCore.Brush.AccentForeground", "SynCore.Brush.Border", "SynCore.Brush.SurfaceHover", "SynCore.Button.Secondary", "SynCore.HelperText" })
                if (TryFindResource(key) is object resource) chrome.Resources[key] = resource;
            Remember(color); popup.IsOpen = true; wheel.Focus();
        };
        popup.Closed += (_, _) => { Remember(color); if (IsVisible) Focus(); };
        Unloaded += (_, _) => popup.IsOpen = false;
        IsVisibleChanged += (_, _) => { if (!IsVisible) popup.IsOpen = false; };
        chrome.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; } };
        wheel.ColorSelected += (_, _) => { if (!updating) SelectWheel(); };
        shade.ValueChanged += (_, _) => { if (!updating) { wheel.Value = shade.Value / 100; SelectWheel(); } };
        foreach (var slider in new[] { BrightnessControl, SpeedControl }) slider.ValueChanged += (_, _) => { UpdateSummary(); SelectionChanged?.Invoke(this, EventArgs.Empty); };
        ColorHex = color;
    }
    private void SelectWheel()
    {
        var value = wheel.SelectedColor; color = $"#{value.R:X2}{value.G:X2}{value.B:X2}"; swatch.Background = new SolidColorBrush(value);
        updating = true; shade.Value = wheel.Value * 100; updating = false; SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
    private void UpdateSummary() => summary.Text = $"Brillo {BrightnessControl.Value:0}% · Vel. {SpeedControl.Value:0}%";
    private static void AddSlider(Panel parent, string label, Slider slider)
    {
        var text = new TextBlock { Margin = new(0, 6, 0, 0) }; text.SetResourceReference(StyleProperty, "SynCore.HelperText");
        void Update() => text.Text = $"{label} · {slider.Value:0}%";
        slider.ValueChanged += (_, _) => Update(); Update(); parent.Children.Add(text); parent.Children.Add(slider);
    }
    public void SetRecentColors(IEnumerable<string> values) { foreach (var value in values.Reverse()) Remember(value); }
    private void Remember(string value)
    {
        colors.RemoveAll(item => item.Equals(value, StringComparison.OrdinalIgnoreCase)); colors.Insert(0, value);
        if (colors.Count > 8) colors.RemoveRange(8, colors.Count - 8); recent.Children.Clear();
        foreach (var hex in colors)
        {
            var button = new Button { Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new(2), Margin = new(0, 0, 5, 4), ToolTip = "Usar este color" };
            button.SetResourceReference(StyleProperty, "SynCore.Button.Secondary");
            button.Content = new Border { Width = 18, Height = 18, CornerRadius = new(3), Background = (Brush)new BrushConverter().ConvertFromString(hex)! };
            button.Click += (_, _) => ColorHex = hex; recent.Children.Add(button);
        }
    }
}

internal sealed class ColorWheel : FrameworkElement
{
    private static readonly BitmapSource image = MakeImage();
    private double hue, saturation;
    internal double Value { get; set; } = 1;
    internal Color SelectedColor => FromHsv(hue, saturation, Value);
    internal event EventHandler? ColorSelected;
    public ColorWheel() { Focusable = true; Cursor = Cursors.Cross; }
    internal void SetColor(Color color)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d;
        var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b)); var delta = max - min;
        Value = max; saturation = max == 0 ? 0 : delta / max;
        hue = delta == 0 ? 0 : max == r ? 60 * ((g - b) / delta % 6) : max == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
        if (hue < 0) hue += 360; InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc); dc.DrawImage(image, new(0, 0, ActualWidth, ActualHeight));
        var radians = hue * Math.PI / 180; var radius = Math.Min(ActualWidth, ActualHeight) / 2 - 3;
        var point = new Point(ActualWidth / 2 + Math.Cos(radians) * saturation * radius, ActualHeight / 2 - Math.Sin(radians) * saturation * radius);
        dc.DrawEllipse(null, new(Brushes.Black, 3), point, 5, 5); dc.DrawEllipse(null, new(Brushes.White, 1), point, 5, 5);
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { base.OnMouseLeftButtonDown(e); Focus(); CaptureMouse(); Choose(e.GetPosition(this)); e.Handled = true; }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Choose(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); base.OnMouseLeftButtonUp(e); }
    private void Choose(Point point)
    {
        var x = point.X - ActualWidth / 2; var y = ActualHeight / 2 - point.Y;
        hue = (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
        saturation = Math.Clamp(Math.Sqrt(x * x + y * y) / Math.Max(1, Math.Min(ActualWidth, ActualHeight) / 2 - 3), 0, 1);
        if (Value == 0) Value = 1; InvalidateVisual(); ColorSelected?.Invoke(this, EventArgs.Empty);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right) hue = (hue + (e.Key == Key.Right ? 3 : 357)) % 360;
        else if (e.Key is Key.Up or Key.Down) saturation = Math.Clamp(saturation + (e.Key == Key.Up ? .03 : -.03), 0, 1);
        else { base.OnKeyDown(e); return; }
        InvalidateVisual(); ColorSelected?.Invoke(this, EventArgs.Empty); e.Handled = true;
    }
    internal static Color FromHsv(double hue, double saturation, double value)
    {
        hue = (hue % 360 + 360) % 360; saturation = Math.Clamp(saturation, 0, 1); value = Math.Clamp(value, 0, 1);
        var c = value * saturation; var x = c * (1 - Math.Abs(hue / 60 % 2 - 1)); var m = value - c;
        var (r, g, b) = hue switch { < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x) };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
    private static BitmapSource MakeImage()
    {
        const int size = 200; var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++) for (var x = 0; x < size; x++)
        {
            var dx = x - size / 2d; var dy = size / 2d - y; var saturation = Math.Sqrt(dx * dx + dy * dy) / (size / 2d - 3);
            if (saturation > 1) continue; var color = FromHsv(Math.Atan2(dy, dx) * 180 / Math.PI, saturation, 1); var i = (y * size + x) * 4;
            pixels[i] = color.B; pixels[i + 1] = color.G; pixels[i + 2] = color.R; pixels[i + 3] = 255;
        }
        var result = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4); result.Freeze(); return result;
    }
}
