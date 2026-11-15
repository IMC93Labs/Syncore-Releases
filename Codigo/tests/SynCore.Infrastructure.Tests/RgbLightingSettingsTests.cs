using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RgbLightingSettingsTests
{
    [Theory]
    [InlineData(720, 1d)] [InlineData(1100, 1d)] [InlineData(1500, 1.5d)]
    public void SettingsUseRealStylesAndPersistOnlyRgbKey(int width, double scale) => WpfTestHost.Run(async () =>
    {
        var settings = new Settings(); var output = new Output();
        using var service = new RgbLightingService(settings, output, hardwareAllowed: false);
        var view = new RgbLightingSettingsView(service) { Margin = new(24), LayoutTransform = new ScaleTransform(scale, scale) };
        var scroll = new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var window = new Window { Content = scroll, Width = width, Height = 800, Left = -10000, ShowActivated = false,
            Background = (Brush)WpfTestHost.Application.FindResource("SynCore.Brush.Background") };
        window.Show(); window.UpdateLayout();
        var expander=Descendants<Expander>(view).Single();Assert.False(expander.IsExpanded);Assert.Contains("Experimental (SOYO B650)",Assert.IsType<TextBlock>(expander.Header).Text);expander.IsExpanded=true;window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var buttons = Descendants<Button>(view).ToArray();
        Assert.True(buttons.Length>=3); Assert.All(buttons, button => Assert.NotNull(button.Style));
        var combos = Descendants<ComboBox>(view).ToArray();
        Assert.Equal(6, combos.Length);
        Assert.Single(combos,box=>box.Items.Count==5);Assert.Equal(5,combos.Count(box=>box.Items.Count==7));Assert.All(combos,box=>Assert.NotNull(box.SelectedItem));
        foreach(var effects in combos.Where(box=>box.Items.Count==7))
        {
            var options=effects.Items.Cast<ComboBoxItem>().ToArray();
            Assert.All(options,option=>Assert.True(option.IsEnabled));
            Assert.Equal(new[]{"Apagado","Fijo","Respiración","Cycling","Rainbow","Spring","Water"},options.Select(option=>option.Content));
        }
        Assert.Empty(Descendants<TextBox>(view));
        var pickers=Descendants<RgbColorPicker>(view).ToArray();Assert.Equal(5,pickers.Length);
        Assert.All(pickers,picker=>{Assert.InRange(picker.BrightnessControl.Value,0,100);Assert.InRange(picker.SpeedControl.Value,0,100);});
        Assert.InRange(expander.DesiredSize.Height,1,500);
        var enabled = Descendants<CheckBox>(view).First(); Assert.False(enabled.IsChecked);
        enabled.IsChecked = true;
        buttons.Single(b => Equals(b.Content, "Guardar preferencias")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.True(service.Preferences.Enabled);
        enabled.IsChecked=false;Assert.True(view.HasUnsavedChanges);
        view.UnsavedPrompt=()=>MessageBoxResult.Cancel;Assert.False(view.ConfirmLeave());Assert.True(view.HasUnsavedChanges);
        view.UnsavedPrompt=()=>MessageBoxResult.OK;Assert.True(view.ConfirmLeave());Assert.False(view.HasUnsavedChanges);Assert.True(enabled.IsChecked);
        Assert.Equal("rgb.soyo-b650-itx.v1", settings.LastKey);
        Assert.Equal(0, output.Writes);
        Assert.InRange(view.ActualWidth, 1, scroll.ViewportWidth / scale);
        var directory = Path.Combine(FindCodigo(), "artifacts/rgb-palette-20261106/visual");
        Directory.CreateDirectory(directory);
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(window); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using (var file = File.Create(Path.Combine(directory, $"settings-{width}-{scale}.png"))) encoder.Save(file);
        window.Close();
    });

    [Fact]
    public void SelectingScenePreviewsItsSavedEffectWithoutSavingAndLeavingRestoresActualContext()=>WpfTestHost.Run(async()=>
    {
        var output=new Output();using var service=new RgbLightingService(new Settings(),output);
        await service.SaveAsync(new(){Enabled=true,AutomaticScenes=false});
        var view=new RgbLightingSettingsView(service);var window=new Window{Content=view,Left=-10000,ShowActivated=false};
        try
        {
            window.Show();window.UpdateLayout();
            await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Descendants<Expander>(view).Single().IsExpanded=true;window.UpdateLayout();
            var scenes=Descendants<ComboBox>(view).Single(box=>box.Items.Count==5);scenes.SelectedIndex=3;
            await Task.Delay(250);
            Assert.True(service.HasPreview);Assert.False(view.HasUnsavedChanges);
            Assert.Equal(service.Preferences.Playing.ToFrame(),output.LastFrame);
            Assert.True(view.ConfirmLeave());await Task.Delay(100);
            Assert.False(service.HasPreview);Assert.Equal(service.Preferences.Desktop.ToFrame(),output.LastFrame);
        }
        finally{window.Close();}
    });

    [Fact]
    public void LegacyCyclingKeepsItsStoredCommandWithoutADuplicateOption()=>WpfTestHost.Run(async()=>
    {
        using var service=new RgbLightingService(new Settings(),new Output(),hardwareAllowed:false);
        await service.SaveAsync(new(){Desktop=new(){Effect=SoyoRgbEffect.Random}});
        var view=new RgbLightingSettingsView(service);var window=new Window{Content=view,Left=-10000,ShowActivated=false};
        try
        {
            window.Show();window.UpdateLayout();
            await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Descendants<Expander>(view).Single().IsExpanded=true;window.UpdateLayout();
            var editor=Descendants<ComboBox>(view).First(box=>box.Items.Count==7);
            var selected=Assert.IsType<ComboBoxItem>(editor.SelectedItem);
            Assert.Equal("Cycling",selected.Content);Assert.Equal(SoyoRgbEffect.Random,selected.Tag);
            Assert.Single(editor.Items.Cast<ComboBoxItem>(),option=>Equals(option.Content,"Cycling"));
            Descendants<Button>(view).Single(button=>Equals(button.Content,"Guardar preferencias")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(SoyoRgbEffect.Random,service.Preferences.Desktop.Effect);
        }
        finally{window.Close();}
    });

    [Fact]
    public void WheelColorRoundtripAndPopupAllowContinuousColorsWithoutHexEntry()=>WpfTestHost.Run(()=>
    {
        var picker=new RgbColorPicker();var window=new Window{Content=picker,Width=400,Height=150,Left=-10000,ShowActivated=false};
        try
        {
            window.Show();window.UpdateLayout();var changes=0;picker.SelectionChanged+=(_,_)=>changes++;
            foreach(var hex in new[]{"#000000","#FFFFFF","#164878","#107C10","#D927AB"})
            {
                picker.ColorHex=hex;Assert.Equal(hex,picker.ColorHex);
                var wheel=new ColorWheel();wheel.SetColor((Color)ColorConverter.ConvertFromString(hex));
                var expected=(Color)ColorConverter.ConvertFromString(hex);Assert.Equal(expected,wheel.SelectedColor);
            }
            picker.BrightnessControl.Value=35;picker.SpeedControl.Value=76;Assert.True(changes>=7);
            picker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.True(picker.IsPaletteOpen);
            picker.PaletteSurface.UpdateLayout();Assert.InRange(picker.PaletteSurface.ActualWidth,300,320);Assert.InRange(picker.PaletteSurface.ActualHeight,200,600);
            Assert.Empty(Descendants<TextBox>(picker.PaletteSurface));
            var directory=Path.Combine(FindCodigo(),"artifacts/rgb-palette-20261106/visual");Directory.CreateDirectory(directory);
            var surface=picker.PaletteSurface;var image=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(surface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using(var file=File.Create(Path.Combine(directory,"palette.png")))encoder.Save(file);
            Descendants<Button>(surface).Single(button=>Equals(button.Content,"Listo")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.False(picker.IsPaletteOpen);
            Assert.Equal(Color.FromRgb(255,0,0),ColorWheel.FromHsv(0,1,1));Assert.Equal(Color.FromRgb(0,255,0),ColorWheel.FromHsv(120,1,1));Assert.Equal(Color.FromRgb(0,0,255),ColorWheel.FromHsv(240,1,1));
        }
        finally{window.Close();}
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is T item) yield return item; foreach (var nested in Descendants<T>(child)) yield return nested; }
    }
    private static string FindCodigo()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "SynCore.sln"))) root = root.Parent;
        return root?.FullName ?? throw new InvalidOperationException("No se encontró el proyecto.");
    }
    private sealed class Settings : ISettingsRepository
    {
        public string? LastKey;
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task SetAsync(string key, string value, CancellationToken ct = default) { LastKey = key; return Task.CompletedTask; }
    }
    private sealed class Output : IRgbLightingOutput
    {
        public int Writes;
        public SoyoRgbFrame? LastFrame;
        public Task ApplyAsync(SoyoRgbFrame frame, CancellationToken ct) { Writes++; LastFrame=frame; return Task.CompletedTask; }
    }
}
