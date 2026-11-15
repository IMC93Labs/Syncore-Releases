using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SynCore.Infrastructure;

namespace SynCore.App;

public sealed class RgbLightingSettingsView : UserControl
{
    private readonly CheckBox enabled = new() { Content = "Controlar la barra RGB frontal desde SYNCORE" };
    private readonly CheckBox automatic = new() { Content = "Escenas automáticas según el modo, el juego y la batería" };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
    private readonly Button save = new() { Content = "Guardar preferencias", Margin = new(0, 10, 10, 0) };
    private readonly Dictionary<RgbLightingScene, (ComboBox Effect, RgbColorPicker Color, Slider Brightness, Slider Speed)> fields = [];
    private RgbLightingService? service;
    private bool hydrated, updating, dirty;
    private CancellationTokenSource? pendingPreview;
    internal Func<MessageBoxResult>? UnsavedPrompt { get; set; }
    internal bool HasUnsavedChanges => dirty;
    private static readonly KeyValuePair<SoyoRgbEffect, string>[] Effects =
    [new(SoyoRgbEffect.Off,"Apagado"), new(SoyoRgbEffect.Static,"Fijo"), new(SoyoRgbEffect.Breathing,"Respiración"),
        new(SoyoRgbEffect.Cycling,"Cycling"),
        new(SoyoRgbEffect.Rainbow,"Rainbow"), new(SoyoRgbEffect.Spring,"Spring"), new(SoyoRgbEffect.Water,"Water")];
    private readonly ComboBox scenes = new() { Width = 225, Margin = new(0, 0, 10, 0), ToolTip = "Escena de iluminación" };
    private readonly Dictionary<RgbLightingScene, FrameworkElement> editors = [];
    public RgbLightingSettingsView() : this(null) { }
    internal RgbLightingSettingsView(RgbLightingService? lighting)
    {
        service = lighting;
        var content = new StackPanel();
        var expander = new Expander { Header = new TextBlock { Text = "Iluminación RGB · Experimental (SOYO B650)", FontSize = 18, FontWeight = FontWeights.SemiBold }, IsExpanded = false, VerticalAlignment = VerticalAlignment.Top, Content = content };
        expander.SetResourceReference(StyleProperty, "SynCore.Settings.Expander");
        var info = new TextBlock { Text = "Elige una escena y pulsa su color para ajustar paleta, brillo y velocidad. Vista previa inmediata; guarda para conservar los cambios.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 8) };
        info.SetResourceReference(StyleProperty, "SynCore.HelperText"); content.Children.Add(info);
        foreach (var option in new[] { enabled, automatic })
        { option.SetResourceReference(StyleProperty, "SynCore.Toggle.CheckBox"); content.Children.Add(option); option.Checked += GeneralChanged; option.Unchecked += GeneralChanged; }
        scenes.SetResourceReference(StyleProperty, "SynCore.Input.ComboBox");
        scenes.ItemsSource = Enum.GetValues<RgbLightingScene>().Select(RgbLightingService.SceneLabel).ToArray();
        var sceneRow = new WrapPanel { Margin = new(0, 10, 0, 0) }; sceneRow.Children.Add(scenes);
        var editorArea = new Grid(); sceneRow.Children.Add(editorArea); content.Children.Add(sceneRow);
        foreach (var scene in Enum.GetValues<RgbLightingScene>())
        {
            var row = new WrapPanel { Visibility = Visibility.Collapsed };
            var effect = new ComboBox { Width = 235, Margin = new(0, 0, 10, 0), ToolTip = "Efecto de iluminación" };
            foreach (var option in Effects) effect.Items.Add(new ComboBoxItem { Content = option.Value, Tag = option.Key });
            effect.SetResourceReference(StyleProperty, "SynCore.Input.ComboBox");
            var color = new RgbColorPicker { MinWidth = 185, Margin = new(0) };
            row.Children.Add(effect); row.Children.Add(color);
            fields.Add(scene, (effect, color, color.BrightnessControl, color.SpeedControl));
            effect.SelectionChanged += (_, _) => Changed(scene); color.SelectionChanged += (_, _) => Changed(scene);
            editors.Add(scene, row); editorArea.Children.Add(row);
        }
        scenes.SelectionChanged += (_, _) =>
        {
            var selected = Enum.GetValues<RgbLightingScene>()[Math.Max(0, scenes.SelectedIndex)];
            foreach (var (key, editor) in editors) editor.Visibility = key == selected ? Visibility.Visible : Visibility.Collapsed;
            if (hydrated && !updating) Changed(selected);
        };
        scenes.SelectedIndex = 0;
        var actions = new WrapPanel();
        save.SetResourceReference(StyleProperty, "SynCore.Button.Secondary"); save.Click += Save_Click;
        var discard = new Button { Content = "Descartar cambios", Margin = new(0, 10, 10, 0) };
        discard.SetResourceReference(StyleProperty, "SynCore.Button.Secondary"); discard.Click += async (_, _) => await DiscardAsync();
        var retry = new Button { Content = "Reaplicar preferencias", Margin = new(0, 10, 0, 0) };
        retry.SetResourceReference(StyleProperty, "SynCore.Button.Secondary"); retry.Click += async (_, _) => { if (service is not null) { await DiscardAsync(); await service.ReapplyAsync(); } };
        actions.Children.Add(save); actions.Children.Add(discard); actions.Children.Add(retry); content.Children.Add(actions);
        status.SetResourceReference(StyleProperty, "SynCore.HelperText"); content.Children.Add(status);
        var footer = new TextBlock { Text = "Control exclusivo de la barra SOYO comprobada, con OpenRGB cerrado. Los recorridos desde/hacia el centro no están disponibles. No se cambia firmware ni el inicio de Windows.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
        footer.SetResourceReference(StyleProperty, "SynCore.HelperText"); content.Children.Add(footer);
        Content = expander; Loaded += OnLoaded;
        Unloaded += (_, _) => { pendingPreview?.Cancel(); if (service is not null) { service.StatusChanged -= StatusChanged; if (service.HasPreview) _ = service.DiscardPreviewAsync(); } };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        service ??= (Application.Current as App)?.RgbLighting;
        if (service is null) { status.Text = "Control RGB no disponible en este proceso."; save.IsEnabled = false; return; }
        service.StatusChanged -= StatusChanged; service.StatusChanged += StatusChanged;
        try { await service.InitializeAsync(); if (!hydrated) Hydrate(); status.Text = service.Status.Message; }
        catch (Exception ex) { status.Text = "No se pudieron cargar los ajustes RGB: " + ex.Message; }
    }
    private void Hydrate()
    {
        if (service is null) return;
        updating = true;
        try
        {
            var value = service.Preferences; enabled.IsChecked = value.Enabled; automatic.IsChecked = value.AutomaticScenes;
            foreach (var (scene, row) in fields)
            {
                var style = value.Style(scene);
                row.Effect.Items.Clear();
                foreach (var entry in Effects) row.Effect.Items.Add(new ComboBoxItem { Content = entry.Value, Tag = entry.Key });
                var option = row.Effect.Items.Cast<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, style.Effect));
                if (option is null)
                {
                    // Preserve old numeric preferences without offering duplicate modes to new configurations.
                    if (style.Effect == SoyoRgbEffect.Random)
                    {
                        option = row.Effect.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, SoyoRgbEffect.Cycling));
                        option.Tag = style.Effect;
                    }
                    else
                    {
                        option = new ComboBoxItem { Content = "Wave (guardado)", Tag = style.Effect };
                        row.Effect.Items.Add(option);
                    }
                }
                row.Effect.SelectedItem = option;
                row.Color.ColorHex = style.Color;
                row.Color.SetRecentColors(Enum.GetValues<RgbLightingScene>().Select(key => value.Style(key).Color)); row.Brightness.Value = style.BrightnessPercent; row.Speed.Value = style.SpeedPercent;
            }
            hydrated = true; dirty = false;
        }
        finally { updating = false; }
    }
    private RgbLightingPreferences Read()
    {
        RgbSceneStyle Scene(RgbLightingScene scene)
        {
            var row = fields[scene]; return new() { Effect = (SoyoRgbEffect)((ComboBoxItem)row.Effect.SelectedItem).Tag,
                Color = row.Color.ColorHex, BrightnessPercent = (int)row.Brightness.Value, SpeedPercent = (int)row.Speed.Value };
        }
        return new() { Enabled = enabled.IsChecked == true, AutomaticScenes = automatic.IsChecked == true,
            Desktop = Scene(RgbLightingScene.Desktop), Console = Scene(RgbLightingScene.Console), Launching = Scene(RgbLightingScene.Launching), Playing = Scene(RgbLightingScene.Playing), LowBattery = Scene(RgbLightingScene.LowBattery) };
    }
    private void GeneralChanged(object sender, RoutedEventArgs e) => Changed(null);
    private async void Changed(RgbLightingScene? scene)
    {
        if (!hydrated || updating || service is null) return;
        pendingPreview?.Cancel(); pendingPreview?.Dispose(); pendingPreview = new(); var token = pendingPreview.Token;
        var selectedScene = scene ?? Enum.GetValues<RgbLightingScene>()[Math.Max(0, scenes.SelectedIndex)];
        var selected = Read();
        dirty = selected != service.Preferences; status.Text = dirty ? "Vista previa · cambios sin guardar" : service.Status.Message;
        try { await Task.Delay(80, token); await service.PreviewAsync(Read(), selectedScene); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { status.Text = "No se pudo previsualizar: " + ex.Message; }
    }
    private void StatusChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => { if (IsLoaded && service is not null) status.Text = service.Status.Message + (dirty ? " · sin guardar" : ""); });
    }
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (service is null || !hydrated) return;
        pendingPreview?.Cancel(); save.IsEnabled = false;
        try { await service.SaveAsync(Read()); dirty = false; status.Text = service.Status.Message; }
        catch (Exception ex) { status.Text = "No se guardaron los ajustes RGB: " + ex.Message; }
        finally { save.IsEnabled = true; }
    }
    private async Task DiscardAsync()
    {
        pendingPreview?.Cancel(); if (service is null) return;
        Hydrate(); await service.DiscardPreviewAsync();
    }
    internal bool ConfirmLeave()
    {
        if (!dirty) { pendingPreview?.Cancel(); if (service?.HasPreview == true) _ = service.DiscardPreviewAsync(); return true; }
        var result = UnsavedPrompt?.Invoke() ?? MessageBox.Show("Los cambios RGB de la vista previa no se guardarán. Pulsa Cancelar para volver y guardarlos, o Aceptar para descartarlos.", "SYNCORE · Cambios RGB sin guardar", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (result != MessageBoxResult.OK) return false;
        _ = DiscardAsync(); return true;
    }
}
