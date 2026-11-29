using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SynCore.App.Services;

namespace SynCore.App;

public partial class ThemedDialogWindow : Window
{
    public enum Choice{Primary,Secondary,Tertiary,Closed}
    public sealed record OptionResult(bool Confirmed,bool OptionSelected,bool Cancelled=false);
    private Choice choice=Choice.Closed;
    private readonly bool confirmation;
    public sealed record VersionOption(string Id,string Title,string Details);
    private string? selectedVersion;
    private ThemedDialogWindow(string title,string message,bool confirmation,IWindowThemeService theme,string acceptText,string cancelText,bool acceptPrimary,bool focusAccept=false,bool acceptDanger=false)
    {
        InitializeComponent();this.confirmation=confirmation;Title=title;TitleText.Text=title;MessageText.Text=message;AcceptButton.Content=acceptText;CancelButton.Content=cancelText;CancelButton.Visibility=confirmation?Visibility.Visible:Visibility.Collapsed;AcceptButton.Style=(Style)FindResource(acceptDanger?"DangerButtonStyle":acceptPrimary?"PrimaryButtonStyle":"SecondaryButtonStyle");theme.Attach(this);
        Loaded+=(_,_)=>Dispatcher.BeginInvoke(()=>(confirmation&&!focusAccept?CancelButton:AcceptButton).Focus());
        Closed+=(_,_)=>Dispatcher.BeginInvoke(()=>{if(Owner is {IsVisible:true} owner){owner.Activate();owner.Focus();}},System.Windows.Threading.DispatcherPriority.Input);
        PreviewKeyDown+=Dialog_PreviewKeyDown;
    }
    private void Accept_Click(object sender,RoutedEventArgs e){choice=Choice.Primary;DialogResult=true;}
    private void Cancel_Click(object sender,RoutedEventArgs e){choice=Choice.Secondary;DialogResult=false;}
    private void Extra_Click(object sender,RoutedEventArgs e){choice=Choice.Tertiary;DialogResult=true;}
    private void Close_Click(object sender,RoutedEventArgs e){choice=Choice.Closed;Close();}
    private void Dialog_PreviewKeyDown(object sender,KeyEventArgs e)
    {
        var action=e.Key switch{Key.Left or Key.Up=>ConsoleAction.Left,Key.Right or Key.Down=>ConsoleAction.Right,Key.Enter or Key.Space=>ConsoleAction.Accept,Key.Escape=>ConsoleAction.Back,_=>ConsoleAction.None};
        if(action!=ConsoleAction.None){HandleConsoleAction(action);e.Handled=true;}
    }
    internal void HandleConsoleAction(ConsoleAction action)
    {
        var controls=VersionOptions.Children.OfType<Button>().Cast<Control>().Concat(new Control[]{OptionCheckBox,RecoveryCheckBox,CancelButton,AcceptButton,ExtraButton}).Where(value=>value.IsVisible&&value.IsEnabled).ToArray();
        if(action==ConsoleAction.Back){choice=Choice.Closed;Close();return;}
        if(action==ConsoleAction.Accept)
        {
            if(Keyboard.FocusedElement is CheckBox option&&controls.Contains(option)){option.IsChecked=option.IsChecked!=true;return;}
            if(Keyboard.FocusedElement is Button focused&&controls.Contains(focused)){focused.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
            return;
        }
        if(action is not (ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down)||controls.Length==0)return;
        var index=Array.IndexOf(controls,Keyboard.FocusedElement as Control);if(index<0)index=confirmation?Array.IndexOf(controls,CancelButton):0;
        index=(index+(action is ConsoleAction.Left or ConsoleAction.Up?-1:1)+controls.Length)%controls.Length;controls[index].Focus();controls[index].BringIntoView();
    }
    public static string? ShowVersionChoice(string title,string message,IReadOnlyList<VersionOption> versions,Window owner)
    {
        var theme=App.WindowTheme;if(theme is null)return null;
        var dialog=new ThemedDialogWindow(title,message,true,theme,"Elegir","Cancelar",true);
        ApplyOwnerTheme(dialog,owner);if(owner.IsVisible)dialog.Owner=owner;
        var console=owner is ConsoleShellWindow;
        dialog.Width=Math.Min(console?960:760,Math.Max(520,owner.ActualWidth*.8));
        dialog.MaxHeight=Math.Max(300,Math.Min(820,owner.ActualHeight*.85));
        dialog.MessageScroll.MaxHeight=Math.Max(160,dialog.MaxHeight-160);
        dialog.AcceptButton.Visibility=Visibility.Collapsed;
        dialog.VersionOptions.Visibility=Visibility.Visible;
        if(console){dialog.DialogSurface.Background=(System.Windows.Media.Brush)dialog.FindResource("ConsoleVisualSurfaceStrongBrush");dialog.DialogSurface.BorderBrush=(System.Windows.Media.Brush)dialog.FindResource("ConsoleVisualBorderBrush");dialog.TitleText.FontSize=30;}
        foreach(var version in versions)
        {
            var content=new StackPanel();
            content.Children.Add(new TextBlock{Text=version.Title,FontSize=console?24:19,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
            content.Children.Add(new TextBlock{Text=version.Details,FontSize=console?19:15,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)});
            var button=new Button{Content=content,Style=(Style)dialog.FindResource("SecondaryButtonStyle"),HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(18),Margin=new Thickness(6,5,6,5)};
            button.Click+=(_,_)=>{dialog.selectedVersion=version.Id;dialog.DialogResult=true;};
            button.GotKeyboardFocus+=(_,_)=>button.BringIntoView();
            dialog.VersionOptions.Children.Add(button);
        }
        dialog.ShowDialog();return dialog.selectedVersion;
    }
    public static bool Show(string title,string message,bool confirmation=false,Window? owner=null,string acceptText="Aceptar",string cancelText="Cancelar",bool acceptPrimary=true,bool focusAccept=false,bool acceptDanger=false,bool gameDetails=false)
    {
        var theme=App.WindowTheme;if(theme is null){var buttons=confirmation?MessageBoxButton.YesNo:MessageBoxButton.OK;var result=owner is null?MessageBox.Show(message,title,buttons,MessageBoxImage.None):MessageBox.Show(owner,message,title,buttons,MessageBoxImage.None);return result==(confirmation?MessageBoxResult.Yes:MessageBoxResult.OK);}
        var dialog=new ThemedDialogWindow(title,message,confirmation,theme,acceptText,cancelText,acceptPrimary,focusAccept,acceptDanger);if(gameDetails)dialog.ExpandGameDetails();owner??=Application.Current?.Windows.OfType<Window>().FirstOrDefault(window=>window.IsActive)??Application.Current?.MainWindow;ApplyOwnerTheme(dialog,owner);if(owner is not null&&owner.IsVisible)dialog.Owner=owner;return dialog.ShowDialog()==true;
    }
    internal void ExpandGameDetails(){MessageScroll.MaxHeight+=44;MaxHeight+=44;}
    public static OptionResult ShowWithOption(string title,string message,string optionText,Window? owner=null,string acceptText="Aceptar",string cancelText="Cancelar",bool optionEnabled=true,string? optionUnavailableText=null)
    {
        var theme=App.WindowTheme;if(theme is null)return new(Show(title,message,true,owner,acceptText,cancelText),false);var dialog=new ThemedDialogWindow(title,message,true,theme,acceptText,cancelText,true);dialog.OptionCheckBox.Content=optionText;dialog.OptionCheckBox.IsChecked=false;dialog.OptionCheckBox.IsEnabled=optionEnabled;dialog.OptionCheckBox.Visibility=Visibility.Visible;if(!optionEnabled&&!string.IsNullOrWhiteSpace(optionUnavailableText)){dialog.OptionHintText.Text=optionUnavailableText;dialog.OptionHintText.Visibility=Visibility.Visible;}owner??=Application.Current?.MainWindow;ApplyOwnerTheme(dialog,owner);if(owner is not null&&owner.IsVisible)dialog.Owner=owner;var confirmed=dialog.ShowDialog()==true;return new(confirmed,confirmed&&optionEnabled&&dialog.OptionCheckBox.IsChecked==true,dialog.choice==Choice.Closed);
    }
    public static OptionResult ShowPathMigrationChoice(Window? owner=null)
    {
        var theme=App.WindowTheme;if(theme is null)return new(false,true);
        var dialog=new ThemedDialogWindow("Partidas distintas en la nueva ubicación",
            "Se utilizarán los archivos existentes en la nueva ubicación. La partida activa anterior será sustituida por ellos. Puedes conservar la partida anterior como versión recuperable. La migración quedará pendiente hasta verificar la nueva copia en Drive y ambos junctions.",
            true,theme,"Utilizar nuevas partidas","Cancelar",true);
        dialog.OptionCheckBox.Content="Utilizar las partidas de la nueva ubicación";
        dialog.OptionCheckBox.IsChecked=false;dialog.OptionCheckBox.Visibility=Visibility.Visible;
        dialog.RecoveryCheckBox.Content="Guardar una copia de recuperación de la partida anterior";
        dialog.RecoveryCheckBox.IsChecked=true;dialog.RecoveryCheckBox.Visibility=Visibility.Visible;
        dialog.AcceptButton.IsEnabled=false;
        dialog.OptionCheckBox.Checked+=(_,_)=>dialog.AcceptButton.IsEnabled=true;
        dialog.OptionCheckBox.Unchecked+=(_,_)=>dialog.AcceptButton.IsEnabled=false;
        owner??=Application.Current?.MainWindow;ApplyOwnerTheme(dialog,owner);if(owner is not null&&owner.IsVisible)dialog.Owner=owner;
        var confirmed=dialog.ShowDialog()==true&&dialog.OptionCheckBox.IsChecked==true;
        return new(confirmed,dialog.RecoveryCheckBox.IsChecked==true,dialog.choice==Choice.Closed);
    }
    public static Choice ShowChoice(string title,string message,string primaryText,string secondaryText,string tertiaryText,Window? owner=null)
    {
        var theme=App.WindowTheme;if(theme is null){var result=MessageBox.Show(owner,message,title,MessageBoxButton.YesNoCancel);return result==MessageBoxResult.Yes?Choice.Primary:result==MessageBoxResult.No?Choice.Secondary:Choice.Tertiary;}
        var dialog=new ThemedDialogWindow(title,message,true,theme,primaryText,secondaryText,true);dialog.ExtraButton.Content=tertiaryText;dialog.ExtraButton.Visibility=Visibility.Visible;dialog.Width=ThreeChoiceWidth;owner??=Application.Current?.MainWindow;ApplyOwnerTheme(dialog,owner);if(owner is not null&&owner.IsVisible)dialog.Owner=owner;dialog.ShowDialog();return dialog.choice;
    }
    // Three actions need more room than the standard dialog; longer captions still wrap to a second row.
    internal const double ThreeChoiceWidth=680;
    public static Choice ShowOldSaveSource(Window owner)
    {
        const string message="Se conserva el origen. La ruta local del juego se configurará después.";
        var theme=App.WindowTheme;
        if(theme is null)
        {
            var result=MessageBox.Show(owner,message,"Importar partidas antiguas",MessageBoxButton.YesNoCancel);
            return result==MessageBoxResult.Yes?Choice.Primary:result==MessageBoxResult.No?Choice.Secondary:Choice.Closed;
        }
        var dialog=new ThemedDialogWindow("Importar partidas antiguas",message,true,theme,"Seleccionar carpeta","Seleccionar ZIP",true);
        dialog.Width=540;
        dialog.AcceptButton.MinWidth=205;
        dialog.CancelButton.MinWidth=205;
        dialog.AcceptButton.Style=dialog.CancelButton.Style;
        dialog.AcceptButton.Width=dialog.CancelButton.Width=205;
        dialog.AcceptButton.Margin=dialog.CancelButton.Margin=new Thickness(6,0,6,0);
        ((FrameworkElement)dialog.AcceptButton.Parent).HorizontalAlignment=HorizontalAlignment.Center;
        ApplyOwnerTheme(dialog,owner);
        if(owner.IsVisible)dialog.Owner=owner;
        dialog.ShowDialog();
        return dialog.choice;
    }
    private static void ApplyOwnerTheme(ThemedDialogWindow dialog,Window? owner){if(owner is ConsoleShellWindow console)ConsoleThemeService.ApplyToConsoleDialog(dialog.Resources,console.ViewModel.Preferences.ConsoleTheme);}
}
