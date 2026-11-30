using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using SynCore.Core;
using SynCore.App.Services;

namespace SynCore.App;
internal sealed partial class ConsoleAddGameView
{
    private readonly TextBlock candidateHeading=new(){Foreground=Brushes.LightGray,FontSize=18,Margin=new(5,8,5,5)};
    private GameCandidate[] allCandidates=[];
    private bool rebindingCandidates;
    private int lastMediaColumn;
    private void InitializeCandidateRow()
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(candidates,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(candidates,ScrollBarVisibility.Disabled);
        candidates.ItemsPanel=(ItemsPanelTemplate)XamlReader.Parse("<ItemsPanelTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><UniformGrid Rows=\"1\" Columns=\"3\"/></ItemsPanelTemplate>");
        candidates.DisplayMemberPath="";candidates.Height=470;candidates.Background=Brushes.Transparent;candidates.BorderThickness=new(0);candidates.Padding=new(0);
        candidates.ItemTemplate=CandidateTemplate();candidates.ItemContainerStyle=CandidateStyle();
        candidates.SelectionChanged+=(_,_)=>{if(!rebindingCandidates&&choosingMetadata&&candidates.SelectedItem is GameCandidate)BeginCandidatePreview();};
        candidates.PreviewMouseLeftButtonDown+=(_,_)=>userPickedCandidate=true;
        candidates.GotKeyboardFocus+=(_,_)=>{if(!rebindingCandidates)candidateNavigation=true;};
    }
    private DataTemplate CandidateTemplate()
    {
        static FrameworkElementFactory Text(string path,double size,Brush brush,double height)
        {
            var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(path));
            text.SetValue(TextBlock.FontSizeProperty,size);text.SetValue(TextBlock.ForegroundProperty,brush);text.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
            text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);text.SetValue(TextBlock.TextAlignmentProperty,TextAlignment.Center);text.SetValue(FrameworkElement.HeightProperty,height);return text;
        }
        var panel=new FrameworkElementFactory(typeof(StackPanel));panel.SetValue(FrameworkElement.MarginProperty,new Thickness(10));
        var frame=new FrameworkElementFactory(typeof(Grid));frame.SetValue(FrameworkElement.HeightProperty,330d);
        var empty=new FrameworkElementFactory(typeof(TextBlock));empty.SetValue(TextBlock.TextProperty,"Sin portada");empty.SetValue(TextBlock.ForegroundProperty,Brushes.Gray);empty.SetValue(TextBlock.FontSizeProperty,18d);
        empty.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);empty.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);frame.AppendChild(empty);
        var cover=new FrameworkElementFactory(typeof(Image));cover.SetValue(Image.StretchProperty,Stretch.Uniform);
        cover.AddHandler(FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,args)=>{_=ShowCoverAsync((Image)sender);}));
        frame.AppendChild(cover);panel.AppendChild(frame);
        panel.AppendChild(Text(nameof(GameCandidate.SuggestedName),22,Brushes.White,62));panel.AppendChild(Text(nameof(GameCandidate.Provenance),16,Brushes.LightGray,24));
        return new DataTemplate{VisualTree=panel};
    }
    // Store covers are web addresses; they go through the same cache as the desktop results.
    private static async Task ShowCoverAsync(Image image)
    {
        if(image.DataContext is not GameCandidate candidate){image.Source=null;return;}
        var path=candidate.PreviewImagePath;if(image.Tag as string==path&&image.Source is not null)return;image.Tag=path;image.Source=null;
        try
        {
            var loaded=await Services.VisualPreviewImageCache.LoadAsync(path);
            if(ReferenceEquals(image.DataContext,candidate)&&image.Tag as string==path)image.Source=loaded;
        }
        catch(System.Exception e)when(e is not System.OutOfMemoryException){System.Diagnostics.Debug.WriteLine("Candidate cover unavailable: "+e.Message);}
    }
    private static Style CandidateStyle()
    {
        var style=new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.TemplateProperty,(ControlTemplate)XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ListBoxItem">
  <Border x:Name="Chrome" Margin="4" CornerRadius="14" BorderThickness="3" BorderBrush="#284146" Background="#122229"><ContentPresenter/></Border>
  <ControlTemplate.Triggers>
    <Trigger Property="IsSelected" Value="True"><Setter TargetName="Chrome" Property="Background" Value="#28412A"/><Setter TargetName="Chrome" Property="BorderBrush" Value="#6E8F3A"/></Trigger>
    <Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter TargetName="Chrome" Property="BorderBrush" Value="#BBFA18"/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>
""")));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty,null));style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch));
        return style;
    }
    private void FocusCandidates()
    {
        candidateNavigation=true;
        bool Focus()
        {
            if(closed||!candidateNavigation||wizardPage!=0)return true;
            candidates.UpdateLayout();
            if(candidates.SelectedIndex<0||candidates.ItemContainerGenerator.ContainerFromIndex(candidates.SelectedIndex) is not ListBoxItem item)return false;
            return item.Focus();
        }
        if(!Focus()){candidates.Focus();Dispatcher.BeginInvoke(()=>Focus(),System.Windows.Threading.DispatcherPriority.Loaded);}
    }
    private void SetCandidates(GameCandidate[] values,GameCandidate? selected)
    {
        allCandidates=values;
        var index=selected is null?-1:Array.FindIndex(values,x=>x.ProviderId==selected.ProviderId&&x.ExternalId==selected.ExternalId&&x.SuggestedName==selected.SuggestedName);
        ShowCandidateIndex(Math.Max(0,index));
    }
    private void ShowCandidateIndex(int index)
    {
        var onCandidates=candidateNavigation;var previousFocus=focus;rebindingCandidates=true;
        try
        {
            var page=index/3;candidates.ItemsSource=allCandidates.Skip(page*3).Take(3).ToArray();
            candidates.SelectedItem=index<allCandidates.Length?allCandidates[index]:null;
            candidateHeading.Text=$"COINCIDENCIAS · {allCandidates.Length} · Página {page+1}/{Math.Max(1,(allCandidates.Length+2)/3)}";
        }
        finally
        {
            rebindingCandidates=false;
            // New results must not move the player away from where they are.
            if(onCandidates)FocusCandidates();else if(actions.Count>previousFocus){focus=previousFocus;FocusAction();}
        }
    }
    private void MoveCandidate(int delta)
    {
        if(allCandidates.Length==0)return;var current=Array.IndexOf(allCandidates,candidates.SelectedItem as GameCandidate);
        userPickedCandidate=true;ShowCandidateIndex((Math.Max(0,current)+delta%allCandidates.Length+allCandidates.Length)%allCandidates.Length);BeginCandidatePreview();
    }
    private void NavigateWizard(ConsoleAction action)
    {
        if(actions.Count==0)return;
        var current=actions[Math.Clamp(focus,0,actions.Count-1)];var row=rows.FindIndex(values=>values.Contains(current));if(row<0)return;var column=rows[row].IndexOf(current);
        // On the review page the four pictures are the first row.
        var pictures=wizardPage==1&&!final&&mediaImages.Count==4&&rows[0].Count==4;
        if(pictures&&row==0)lastMediaColumn=column;
        if(action is ConsoleAction.Left or ConsoleAction.Right)
        {
            var count=rows[row].Count;column=(column+(action==ConsoleAction.Left?count-1:1))%count;
            if(pictures&&row==0)lastMediaColumn=column;
        }
        else if(action==ConsoleAction.Up)
        {
            if(row==0){if(choosingMetadata&&allCandidates.Length>0){FocusCandidates();}return;}
            row--;column=pictures&&row==0?lastMediaColumn:0;
        }
        else
        {
            if(row==rows.Count-1)return;
            row++;column=0;
        }
        focus=actions.IndexOf(rows[row][column]);FocusAction();
    }
}
