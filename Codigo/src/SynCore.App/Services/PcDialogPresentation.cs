using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SynCore.App.Services;

// Presentation only. Scope shared dialogs by their actual owner before touching resources.
internal static class PcDialogPresentation
{
    private static readonly Uri Theme=new("/SynCore;component/Themes/SynCore.Pc.Dialogs.xaml",UriKind.Relative);
    internal static void Attach(Window window)=>window.SourceInitialized+=(_,_)=>Apply(window);
    internal static bool IsDesktopDialog(Window window)
    {
        if(window is MainWindow or ConsoleShellWindow or ConsoleStartupIntroWindow)return false;
        for(var owner=window.Owner;owner is not null;owner=owner.Owner)
        {
            if(owner is ConsoleShellWindow or ConsoleStartupIntroWindow)return false;
            if(owner is MainWindow)return true;
        }
        return window is AddGameWizardWindow or GameEditorWindow or ConfigureThisDeviceWindow or KnownSavePathsWindow or KnownSavePathEditorWindow or FirstRunWindow;
    }
    internal static void Apply(Window window)
    {
        if(!IsDesktopDialog(window)||window.Resources.MergedDictionaries.Any(d=>d.Source==Theme))return;
        var keys=new object[]{typeof(Button),"PrimaryButtonStyle","SecondaryButtonStyle","DangerButtonStyle","SynCore.Button.Primary",typeof(TextBox),"SynCore.Input.TextBox"};
        var old=keys.Select(key=>(Key:key,Style:window.TryFindResource(key) as Style)).ToArray();
        window.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=Theme});
        window.SetResourceReference(Control.FontFamilyProperty,"SynCore.Font.Family");
        window.SetResourceReference(Control.ForegroundProperty,"SynCore.Brush.TextPrimary");
        if(!window.AllowsTransparency)window.SetResourceReference(Control.BackgroundProperty,"Pc.Ambient");
        if(window.Content is Border border)border.SetResourceReference(Border.BackgroundProperty,"Pc.Ambient");
        else if(window.Content is Panel panel)panel.SetResourceReference(Panel.BackgroundProperty,"Pc.Ambient");
        // Existing explicit legacy references were resolved at XAML load; replace only exact styles.
        void RestyleControls()
        {
            foreach(var button in Descendants<Control>(window))
            {
                var match=old.FirstOrDefault(pair=>pair.Style is not null&&ReferenceEquals(pair.Style,button.Style));
                if(match.Key is not null)button.Style=(Style)window.FindResource(Equals(match.Key,"SynCore.Button.Primary")?"Pc.DialogPrimary":match.Key is Type type&&type==typeof(TextBox)||Equals(match.Key,"SynCore.Input.TextBox")?"Pc.DialogTextBox":match.Key);
            }
        }
        RestyleControls();
        if(!window.IsLoaded)window.Loaded+=(_,_)=>RestyleControls();
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        var pending=new Stack<DependencyObject>();var visited=new HashSet<DependencyObject>();pending.Push(root);
        while(pending.TryPop(out var current))
        {
            if(!visited.Add(current))continue;if(current is T match)yield return match;
            foreach(var child in LogicalTreeHelper.GetChildren(current).OfType<DependencyObject>())pending.Push(child);
            if(current is Visual)for(var index=0;index<VisualTreeHelper.GetChildrenCount(current);index++)pending.Push(VisualTreeHelper.GetChild(current,index));
        }
    }
}
