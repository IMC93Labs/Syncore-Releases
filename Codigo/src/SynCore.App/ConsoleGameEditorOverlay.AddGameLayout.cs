using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace SynCore.App;
public partial class ConsoleGameEditorOverlay
{
    private bool addGameFitLayout;
    private Grid? addGameRoot;
    private Viewbox? addGameViewport;
    private int addGameMediaIndex;private ConsoleCommandBar? addGameHints;private readonly System.Collections.Generic.List<TextBlock> hiddenAddGameHelp=[];
    internal void SetAddGameLayout(bool enabled,object? inputContext=null)
    {
        if(enabled==addGameFitLayout)return;addGameFitLayout=enabled;
        if(enabled)
        {
            addGameRoot=(Grid)Content;Content=null;addGameRoot.Width=1600;addGameRoot.Height=1200;
            addGameRoot.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});addGameRoot.RowDefinitions.Add(new(){Height=GridLength.Auto});addGameHints=new(){DataContext=inputContext};addGameHints.SetContextHints((Services.ConsoleAction.Accept,"Elegir"),(Services.ConsoleAction.Back,"Volver"),(Services.ConsoleAction.None,"Mover"));addGameHints.Margin=new(0,10,0,18);Grid.SetRow(addGameHints,1);addGameRoot.Children.Add(addGameHints);
            foreach(var text in AddGameHelpText(addGameRoot).Where(text=>text.Text.StartsWith("A/Enter")||text.Text.StartsWith("LB/RB cambia"))){hiddenAddGameHelp.Add(text);text.Visibility=Visibility.Collapsed;}
            addGameViewport=new(){Child=addGameRoot,Stretch=Stretch.Uniform};Content=addGameViewport;SetResourceReference(BackgroundProperty,"ConsoleVisualBackgroundBrush");
            EditorPanel.Width=1480;EditorPanel.Height=1060;EditorPanel.MaxWidth=1480;EditorPanel.MaxHeight=1060;EditorPanel.Margin=new(20);EditorPanel.Padding=new(20);
        }
        else if(addGameRoot is not null&&addGameViewport is not null)
        {
            if(addGameHints is not null)addGameRoot.Children.Remove(addGameHints);addGameRoot.RowDefinitions.Clear();foreach(var text in hiddenAddGameHelp)text.Visibility=Visibility.Visible;hiddenAddGameHelp.Clear();
            ClearValue(BackgroundProperty);Content=null;addGameViewport.Child=null;addGameRoot.Width=double.NaN;addGameRoot.Height=double.NaN;Content=addGameRoot;addGameViewport=null;
            EditorPanel.Width=double.NaN;EditorPanel.Height=double.NaN;EditorPanel.MaxWidth=1420;EditorPanel.MaxHeight=940;EditorPanel.Margin=new(44);EditorPanel.Padding=new(34);
            MediaCandidates.ItemsSource=Candidates;
        }
        foreach(var viewer in new[]{EditorScroll,OptionsScroll,MultimediaScroll})viewer.VerticalScrollBarVisibility=enabled?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto;
        ScrollViewer.SetVerticalScrollBarVisibility(MediaCandidates,enabled?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(KeyboardKeys,enabled?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto);
    }
    private static System.Collections.Generic.IEnumerable<TextBlock> AddGameHelpText(DependencyObject parent)
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);if(child is TextBlock text)yield return text;foreach(var nested in AddGameHelpText(child))yield return nested;}
    }
    private void ShowAddGameMediaPage(int index)
    {
        addGameMediaIndex=index;MediaCandidates.ItemsSource=Candidates.Skip(index).Take(1).ToArray();MediaCandidates.SelectedIndex=Candidates.Count>0?0:-1;
        MediaTitle.Text=$"{TypeName(mediaType)} · {index+1}/{System.Math.Max(1,Candidates.Count)}";
        if(index<Candidates.Count)PreviewCandidate(Candidates[index]);
    }
}
