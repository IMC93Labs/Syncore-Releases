using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using SynCore.App.Services;

namespace SynCore.App;

public partial class ScraperMultimediaSettingsView:UserControl
{
    private bool syncing;
    public ScraperMultimediaSettingsView()=>InitializeComponent();
    private SteamGridDbSettingsViewModel? ViewModel=>DataContext as SteamGridDbSettingsViewModel;
    private async void View_Loaded(object sender,RoutedEventArgs e){UpdateHeaderWidths();if(ViewModel is null)return;await ViewModel.InitializeAsync();SyncPassword();}
    private void View_SizeChanged(object sender,SizeChangedEventArgs e)=>UpdateHeaderWidths();
    private async void DriveCredentialSync_Click(object sender,RoutedEventArgs e)
    {
        if(ViewModel is null)return;
        DriveCredentialSync.IsEnabled=false;
        try { await ViewModel.SetCredentialSyncAsync(DriveCredentialSync.IsChecked==true);SyncPassword(); }
        catch(Exception error)
        {
            DriveCredentialSync.IsChecked=ViewModel.SyncCredentialsWithDrive;
            MessageBox.Show(error.Message,"Sincronización de claves",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally { DriveCredentialSync.IsEnabled=true; }
    }
    private bool consolePresentation;
    public event Action<Control>? ConsoleKeyEditRequested;
    private readonly Dictionary<Control,Button> keyActions=new();
    private Button? steamRow;
    public Control KeyReturnTarget(Control field)=>keyActions.TryGetValue(field,out var button)?button:field;
    public IReadOnlyList<Control> ConsoleNavigationControls
    {
        get
        {
            var expanded=new[]{TheGamesDbExpander,SteamGridDbExpander}.FirstOrDefault(value=>value.IsExpanded);
            if(expanded?.Content is Border {Child:StackPanel actions})return actions.Children.OfType<Button>().Cast<Control>().ToArray();
            return new Control[]{DriveCredentialSync,steamRow!,TheGamesDbExpander,SteamGridDbExpander}.Where(value=>value is not null).ToArray();
        }
    }
    public bool CloseConsoleProvider()
    {
        var expanded=new[]{TheGamesDbExpander,SteamGridDbExpander}.FirstOrDefault(value=>value.IsExpanded);
        if(expanded is null)return false;expanded.IsExpanded=false;expanded.Focus();return true;
    }
    private void BuildConsoleProvider(Expander expander,PasswordBox field,TextBox visible,RoutedEventHandler validate,RoutedEventHandler show,RoutedEventHandler remove)
    {
        var border=(Border)expander.Content;var old=(StackPanel)border.Child;
        var actions=new StackPanel();border.Child=actions;
        Button Add(string title,RoutedEventHandler click){var button=new Button{Content=title,HorizontalContentAlignment=HorizontalAlignment.Left,Margin=new Thickness(4,6,4,6),MinHeight=52};button.Click+=click;actions.Children.Add(button);return button;}
        var edit=Add("Editar clave",(_,_)=>ConsoleKeyEditRequested?.Invoke(field));keyActions[field]=edit;
        Add("Validar conexión",validate);Add("Mostrar clave",(sender,args)=>{show(sender,args);var parent=(Grid)field.Parent;parent.Visibility=visible.Visibility==Visibility.Visible?Visibility.Visible:Visibility.Collapsed;visible.IsReadOnly=true;((Button)sender).Content=visible.Visibility==Visibility.Visible?"Ocultar clave":"Mostrar clave";});Add("Eliminar clave",remove);
        var grid=(Grid)field.Parent;old.Children.Remove(grid);actions.Children.Add(grid);field.Focusable=false;visible.Focusable=false;grid.Visibility=Visibility.Collapsed;
        // Keep the original fields and bindings as the single credential editing path.
        var detail=old.Children.OfType<TextBlock>().LastOrDefault();if(detail is not null){old.Children.Remove(detail);detail.TextWrapping=TextWrapping.Wrap;detail.Margin=new Thickness(8);actions.Children.Add(detail);}
        expander.Expanded+=(_,_)=>{foreach(var other in new[]{TheGamesDbExpander,SteamGridDbExpander})if(other!=expander)other.IsExpanded=false;expander.UpdateLayout();edit.Focus();};
    }
    public void UseConsolePresentation()
    { if(consolePresentation)return;consolePresentation=true;if(Content is StackPanel root){if(root.Children[0] is TextBlock title)title.Visibility=Visibility.Collapsed;foreach(var row in root.Children.OfType<Border>()){row.Style=null;row.Background=(System.Windows.Media.Brush)FindResource("ConsoleVisualSurfaceBrush");row.CornerRadius=new CornerRadius(12);row.Padding=new Thickness(20);if(row.Child is Grid grid)foreach(var badge in grid.Children.OfType<Border>()){badge.Style=null;badge.Background=System.Windows.Media.Brushes.Transparent;badge.BorderThickness=new Thickness(0);}}}foreach(var expander in new[]{TheGamesDbExpander,SteamGridDbExpander}){expander.Style=(Style)FindResource("ConsoleScraperExpander");expander.Margin=new Thickness(0,16,0,0);expander.Padding=new Thickness(16);expander.Foreground=(System.Windows.Media.Brush)FindResource("ConsoleVisualTextPrimaryBrush");expander.Background=(System.Windows.Media.Brush)FindResource("ConsoleVisualSurfaceBrush");if(expander.Content is Border border){border.Style=null;border.Padding=new Thickness(0,16,0,12);border.Background=System.Windows.Media.Brushes.Transparent;border.BorderThickness=new Thickness(0);}}
        if(Content is StackPanel panel)
        {
            var steam=panel.Children.OfType<Border>().First();
            var index=panel.Children.IndexOf(steam);panel.Children.Remove(steam);
            steam.Child=null;
            var steamContent=new Grid();steamContent.ColumnDefinitions.Add(new ColumnDefinition());steamContent.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            var identity=new StackPanel();identity.Children.Add(new TextBlock{Text="Steam",FontSize=24});identity.Children.Add(new TextBlock{Text="Proveedor base · Sin configuración",FontSize=20});steamContent.Children.Add(identity);
            var active=new TextBlock{Text="Activo",FontSize=20,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(active,1);steamContent.Children.Add(active);
            steamRow=new Button{Content=steamContent,HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(4,8,4,8),MinHeight=94,Height=double.NaN};
            panel.Children.Insert(index,steamRow);
            panel.Children.Remove(DriveCredentialSync);
            var sync=new Grid{Margin=new Thickness(4,12,4,12)};
            sync.ColumnDefinitions.Add(new ColumnDefinition());sync.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            sync.Children.Add(new TextBlock{Name="ConsoleCredentialSyncLabel",Text="Sincronizar mis claves API con Google Drive",FontSize=24,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,28,0)});
            DriveCredentialSync.Content=null;DriveCredentialSync.Style=(Style)FindResource("ConsoleToggle");Grid.SetColumn(DriveCredentialSync,1);sync.Children.Add(DriveCredentialSync);panel.Children.Insert(1,sync);
        }
        BuildConsoleProvider(TheGamesDbExpander,TheGamesDbHiddenKey,TheGamesDbVisibleKey,ValidateTheGamesDb_Click,ToggleTheGamesDbKey_Click,RemoveTheGamesDb_Click);
        BuildConsoleProvider(SteamGridDbExpander,SteamGridDbHiddenKey,SteamGridDbVisibleKey,ValidateSteamGridDb_Click,ToggleSteamGridDbKey_Click,RemoveSteamGridDb_Click);
        foreach(var (header,path) in new[]{(TheGamesDbHeader,"TheGamesDbStatus"),(SteamGridDbHeader,"Status")})
            header.Children.OfType<TextBlock>().Single().SetBinding(TextBlock.TextProperty,new Binding(path){Converter=new ConsoleProviderStatusConverter()});
        UpdateHeaderWidths(); }
    private void UpdateHeaderWidths(){if(TheGamesDbExpander is null||SteamGridDbExpander is null)return;TheGamesDbHeader.Width=consolePresentation?double.NaN:Math.Max(0,TheGamesDbExpander.ActualWidth-64);SteamGridDbHeader.Width=consolePresentation?double.NaN:Math.Max(0,SteamGridDbExpander.ActualWidth-64);}
    private void SteamGridDbHiddenKey_PasswordChanged(object sender,RoutedEventArgs e){if(!syncing&&ViewModel is not null)ViewModel.ApiKey=SteamGridDbHiddenKey.Password;}
    private void ToggleSteamGridDbKey_Click(object sender,RoutedEventArgs e){if(ViewModel is null)return;ViewModel.IsKeyVisible=!ViewModel.IsKeyVisible;SteamGridDbVisibleKey.Visibility=ViewModel.IsKeyVisible?Visibility.Visible:Visibility.Collapsed;SteamGridDbHiddenKey.Visibility=ViewModel.IsKeyVisible?Visibility.Collapsed:Visibility.Visible;if(sender is Button button)button.Content=ViewModel.IsKeyVisible?"Ocultar":"Mostrar";}
    private void GetSteamGridDbKey_Click(object sender,RoutedEventArgs e)=>SteamGridDbSettingsViewModel.OpenApiKeyPage();
    private async void ValidateSteamGridDb_Click(object sender,RoutedEventArgs e){if(ViewModel is not null)await ViewModel.ValidateAsync();}
    private async void RemoveSteamGridDb_Click(object sender,RoutedEventArgs e){if(ViewModel is null)return;try{await ViewModel.RemoveAsync();SyncPassword();}catch{MessageBox.Show("No se pudo retirar la clave de Drive. La clave local se ha conservado.","Clave de scraper",MessageBoxButton.OK,MessageBoxImage.Warning);}}
    private void TheGamesDbHiddenKey_PasswordChanged(object sender,RoutedEventArgs e){if(!syncing&&ViewModel is not null)ViewModel.TheGamesDbApiKey=TheGamesDbHiddenKey.Password;}
    private void ToggleTheGamesDbKey_Click(object sender,RoutedEventArgs e){if(ViewModel is null)return;ViewModel.IsTheGamesDbKeyVisible=!ViewModel.IsTheGamesDbKeyVisible;TheGamesDbVisibleKey.Visibility=ViewModel.IsTheGamesDbKeyVisible?Visibility.Visible:Visibility.Collapsed;TheGamesDbHiddenKey.Visibility=ViewModel.IsTheGamesDbKeyVisible?Visibility.Collapsed:Visibility.Visible;if(sender is Button button)button.Content=ViewModel.IsTheGamesDbKeyVisible?"Ocultar":"Mostrar";}
    private void GetTheGamesDbKey_Click(object sender,RoutedEventArgs e)=>SteamGridDbSettingsViewModel.OpenTheGamesDbApiKeyPage();
    private async void ValidateTheGamesDb_Click(object sender,RoutedEventArgs e){if(ViewModel is not null)await ViewModel.ValidateTheGamesDbAsync();}
    private async void RemoveTheGamesDb_Click(object sender,RoutedEventArgs e){if(ViewModel is null)return;try{await ViewModel.RemoveTheGamesDbAsync();SyncPassword();}catch{MessageBox.Show("No se pudo retirar la clave de Drive. La clave local se ha conservado.","Clave de scraper",MessageBoxButton.OK,MessageBoxImage.Warning);}}
    private void SyncPassword(){if(ViewModel is null)return;syncing=true;try{SteamGridDbHiddenKey.Password=ViewModel.ApiKey;TheGamesDbHiddenKey.Password=ViewModel.TheGamesDbApiKey;}finally{syncing=false;}if(consolePresentation)foreach(var (field,visible,show) in new[]{(SteamGridDbHiddenKey,SteamGridDbVisibleKey,ViewModel.IsKeyVisible),(TheGamesDbHiddenKey,TheGamesDbVisibleKey,ViewModel.IsTheGamesDbKeyVisible)}){var grid=(Grid)field.Parent;grid.Visibility=show?Visibility.Visible:Visibility.Collapsed;visible.Visibility=show?Visibility.Visible:Visibility.Collapsed;field.Visibility=show?Visibility.Collapsed:Visibility.Visible;if(keyActions.TryGetValue(field,out var edit)&&edit.Parent is StackPanel actions&&actions.Children[2] is Button toggle)toggle.Content=show?"Ocultar clave":"Mostrar clave";}}
}

internal sealed class ConsoleProviderStatusConverter:IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>value?.ToString() switch{"No configurado"=>"Sin configurar","Clave no válida"=>"Error",var status=>status??"Sin configurar"};
    public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
}
