using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.Wave;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class InterfacePolishOctoberTests
{
    private static string Root=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
    private static string Output=>Path.Combine(Root,"artifacts/quick-header-20261017/visual");

    [Fact] public void NormalNavigationDefaultPreservesExplicitPreferences()
    {
        Assert.Equal("Normal",new ConsolePreferences().StickRepeat);
        foreach(var speed in new[]{"Lenta","Normal","Rápida"})
            Assert.Equal(speed,System.Text.Json.JsonSerializer.Deserialize<ConsolePreferences>("{\"StickRepeat\":\""+speed+"\"}")!.StickRepeat);
        Assert.Equal("Normal",System.Text.Json.JsonSerializer.Deserialize<ConsolePreferences>("{}")!.StickRepeat);
    }

    [Fact] public void OnlyGameDetailsGetsTwoExtraLines()=>WpfTestHost.Run(()=>
    {
        var ctor=typeof(ThemedDialogWindow).GetConstructors(BindingFlags.NonPublic|BindingFlags.Instance).Single();
        var dialog=(ThemedDialogWindow)ctor.Invoke(new object[]{"Juego ficticio",new string('x',4000),true,new Theme(),"Historial de partidas","Cerrar",true,false,false});
        var scroll=(ScrollViewer)dialog.FindName("MessageScroll");var width=dialog.Width;var height=dialog.MaxHeight;var content=scroll.MaxHeight;
        dialog.ExpandGameDetails();Assert.Equal(width,dialog.Width);Assert.Equal(height+44,dialog.MaxHeight);Assert.Equal(content+44,scroll.MaxHeight);dialog.Close();
    });

    [Fact] public void HeldNavigationRepeatsFasterWithoutBurstOrRepeatedAcceptance()
    {
        var clock=new Clock();var input=new GamepadStateProcessor(clock);input.Configure(20,"Normal");
        var down=new GamepadReading(GamepadStateProcessor.DPadDown,0,0);
        Assert.Equal([ConsoleAction.Down],input.Process(down));clock.Time=TimeSpan.FromMilliseconds(239);Assert.Empty(input.Process(down));
        clock.Time+=TimeSpan.FromMilliseconds(1);Assert.Equal([ConsoleAction.Down],input.Process(down));
        for(int i=0;i<20;i++){clock.Time+=TimeSpan.FromMilliseconds(50);Assert.Equal([ConsoleAction.Down],input.Process(down));Assert.Empty(input.Process(down));}
        clock.Time+=TimeSpan.FromSeconds(10);Assert.Equal([ConsoleAction.Down],input.Process(down));Assert.Empty(input.Process(down));
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.QuickMenu);navigation.Move(ConsoleAction.Up,10);Assert.Equal(9,navigation.Index);navigation.Move(ConsoleAction.Down,10);Assert.Equal(0,navigation.Index);
    }

    [Fact] public void NavigationAudioCanFollowEveryRepeatAndHasBoundedOverlap()
    {
        var now=DateTimeOffset.UnixEpoch;int played=0;using var feedback=new ConsoleSystemFeedback(_=>{played++;return true;},null,()=>new ConsolePreferences{InterfaceSounds=true,InterfaceVibration=false},gate:new ConsoleFeedbackGate(()=>now));
        for(int i=0;i<30;i++){Assert.True(feedback.PlayUser(ConsoleFeedbackCue.Navigate));Assert.False(feedback.PlayUser(ConsoleFeedbackCue.Navigate));now+=TimeSpan.FromMilliseconds(50);}
        Assert.Equal(30,played);
        var count=(int)typeof(ConsoleAudioService).GetField("MoveVoiceCount",BindingFlags.NonPublic|BindingFlags.Static)!.GetRawConstantValue()!;
        using var wave=new WaveFileReader(Path.Combine(Root,"assets/Console/Audio/navigation.wav"));
        Assert.True(count>=Math.Ceiling(wave.TotalTime.TotalMilliseconds/35));Assert.InRange(ConsoleAudioService.Headroom(ConsoleUiSound.Move)*count,0,.81f);
    }

    [Fact] public void DesktopEditorCompactsMediaAndExposesAntiUacWithoutAnExpander()=>WpfTestHost.Run(()=>
    {
        var installation=new GameInstallation();var editor=new GameEditorWindow(new Game{Name="Juego ficticio"},installation,new Assets(),new Theme()){Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            editor.Show();editor.UpdateLayout();Assert.Equal(804,editor.Height);var advanced=(Expander)editor.FindName("AdvancedLaunchOptions");Assert.Equal(Visibility.Collapsed,advanced.Visibility);
            var model=(GameEditorModel)editor.DataContext;model.Game.Arguments="--fiction";model.Refresh();editor.UpdateLayout();Assert.Equal(Visibility.Visible,advanced.Visibility);
            ((Button)editor.FindName("MultimediaTabButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));editor.UpdateLayout();var media=(ScrollViewer)editor.FindName("MultimediaTabContent");Assert.True(media.ExtentHeight<=media.ViewportHeight+1,$"Media {media.ExtentHeight}/{media.ViewportHeight}");Capture(editor,"desktop-media");
            ((Button)editor.FindName("OptionsTabButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));editor.UpdateLayout();var option=(CheckBox)editor.FindName("ForceAntiUacCheckBox");Assert.True(option.IsVisible);Assert.DoesNotContain(Walk<Expander>((ScrollViewer)editor.FindName("OptionsTabContent")),_=>true);option.IsChecked=true;Assert.True(installation.ForceAntiUac);Capture(editor,"desktop-options");
        }finally{editor.Close();}
    });

    [Fact] public void QuickMenuFitsAndAddEntryStartsConsoleFlow()=>WpfTestHost.Run(()=>
    {
        var state=new LayoutState();var view=new ConsoleShellView{DataContext=state};var host=new Window{Content=view,Width=1920,Height=1080,Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            host.Show();view.UpdateLayout();var scroll=(ScrollViewer)view.FindName("QuickMenuScroller");Assert.True(scroll.ExtentHeight<=scroll.ViewportHeight+1,$"Quick menu {scroll.ExtentHeight}/{scroll.ViewportHeight}");
            Assert.DoesNotContain(Walk<TextBlock>(view),t=>t.IsVisible&&(t.Text=="SYNCORE · MENÚ RÁPIDO"||t.Text.Contains("Ajustar")));Assert.Contains(Walk<TextBlock>(view),t=>t.IsVisible&&t.Text=="Control rápido"&&t.Foreground is SolidColorBrush brush&&brush.Color==Colors.White);
            var add=(Button)view.FindName("QuickAddGameButton");Assert.True(add.IsVisible);Assert.True(add.IsEnabled);var requested=false;view.AddGameRequested+=()=>requested=true;add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.True(requested);var panel=(Panel)add.Parent;var before=Assert.IsType<Button>(panel.Children[panel.Children.IndexOf(add)-1]);Assert.Equal("CONTINUAR",before.Content);Capture(host,"quick-menu");
        }finally{host.Close();}
    });

    [Fact] public void DetailActionsRemainOneRowWhenFavoriteTextChanges()=>WpfTestHost.Run(()=>
    {
        var state=new LayoutState{IsDetails=true};var view=new ConsoleShellView{DataContext=state};var host=new Window{Content=view,Width=1920,Height=1080,Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            host.Show();view.UpdateLayout();var row=(System.Windows.Controls.Primitives.UniformGrid)view.FindName("DetailsActions");var buttons=row.Children.OfType<Button>().ToArray();Assert.Equal(6,buttons.Length);var widths=buttons.Select(b=>b.ActualWidth).ToArray();
            foreach(var text in new[]{"AÑADIR A FAVORITOS","QUITAR DE FAVORITOS","FAVORITO"})
            {
                state.FavoriteActionText=text;view.UpdateLayout();var y=buttons[0].TranslatePoint(new Point(),row).Y;
                for(int i=0;i<6;i++){Assert.Equal(widths[i],buttons[i].ActualWidth,2);var p=buttons[i].TranslatePoint(new Point(),row);Assert.Equal(y,p.Y,2);Assert.True(p.X+buttons[i].ActualWidth<=row.ActualWidth+1);Assert.True(buttons[i].ActualWidth>80);}
                Assert.Equal(text,buttons[3].Content);
            }
            Capture(host,"details-actions");
        }finally{host.Close();}
    });

    [Fact] public void LoadedTransparentThumbnailNeverShowsUnavailableMessage()=>WpfTestHost.Run(async()=>
    {
        var picker=new VisualCandidatePickerWindow(new Game{Name="Imagen ficticia"},VisualAssetLogicalType.Cover,new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>(),new Selector(),null,new Theme()){Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            var candidate=new UnifiedVisualCandidate(VisualAssetLogicalType.Cover,"fixture","id","fixture",null,null,600,900,"image/png",true,1,[]);
            var choice=new VisualCandidateChoice(new(new(candidate,1,"fixture"),null,false),Guid.NewGuid(),VisualAssetLogicalType.Cover);picker.Candidates.Add(choice);((Border)picker.FindName("EmptyResults")).Visibility=Visibility.Collapsed;picker.Show();picker.UpdateLayout();var placeholder=Walk<TextBlock>(picker).Single(t=>t.Name=="CandidatePreviewEmpty");Assert.Equal(Visibility.Visible,placeholder.Visibility);
            var image=BitmapSource.Create(2,2,96,96,PixelFormats.Pbgra32,null,new byte[16],8);image.Freeze();choice.ThumbnailImage=image;await picker.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.DataBind);picker.UpdateLayout();Assert.Equal(Visibility.Collapsed,placeholder.Visibility);Assert.Contains(Walk<Image>(picker),i=>ReferenceEquals(i.Source,image));Capture(picker,"transparent-preview");
            choice.ThumbnailImage=null;await picker.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.DataBind);Assert.Equal(Visibility.Visible,placeholder.Visibility);
        }finally{picker.Close();}
    });

    private static void Capture(Window window,string name){ConsoleUiMotion.Complete(window);window.UpdateLayout();Directory.CreateDirectory(Output);var image=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(window);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(Output,name+".png"));encoder.Save(file);}
    private static IEnumerable<T> Walk<T>(DependencyObject root)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T value)yield return value;foreach(var nested in Walk<T>(child))yield return nested;}}
    private sealed class Clock:IMonotonicGamepadClock{internal TimeSpan Time;public TimeSpan Now=>Time;}
    private sealed class Theme:IWindowThemeService{public void Attach(Window window){}}
    private sealed class Assets:ILibraryAssetService{public Task<string> CopyAsync(Guid id,string source,string kind,CancellationToken ct=default)=>Task.FromResult(source);}
    public sealed class LayoutState:INotifyPropertyChanged
    {
        public bool IsBooting=>false;public bool HasNotification=>false;public bool HasOrderNotice=>false;public bool HasInputDeviceNotice=>false;public bool ShowCommandBar=>false;public bool IsDisplayedFavorite=>true;public bool IsDetails{get;set;}public bool IsQuickMenu=>!IsDetails;public bool IsLibrary=>false;public bool IsSettings=>false;public bool IsCopies=>false;public bool IsSearch=>false;public bool IsActivity=>false;public bool IsIdle=>false;public bool IsGameDetailsVisible=>false;public bool IsGameActionsOpen=>false;public bool IsCloudPanelOpen=>false;public bool IsControllerInput=>true;public string QuickDeviceText=>"Xbox 1 · Alta";public ControllerControlCenterItem QuickController=>new("Xbox 1","fixture","Bluetooth","Alta","▰▰▰▰");public Brush CloudStatusBrush=>Brushes.LimeGreen;
        public string DisplayedTitle=>"Juego ficticio";public string DisplayedDescription=>"Prueba aislada de distribución y textos dinámicos.";public string CloudStatus=>"Estado ficticio";public string ControllerStatus=>"Xbox ficticio";public double InterfaceHorizontalOffset=>0;
        private string favorite="AÑADIR A FAVORITOS";public string FavoriteActionText{get=>favorite;set{favorite=value;PropertyChanged?.Invoke(this,new(nameof(FavoriteActionText)));}}public event PropertyChangedEventHandler? PropertyChanged;
    }
    private sealed class Selector:IUnifiedVisualAssetSelector
    {
        public Task<UnifiedVisualSelectionResult> SelectAndApplyAsync(Game game,GameMetadata? steam,SteamGridDbCandidateSet? steamGridDb,TheGamesDbCandidateSet? theGamesDb,string? executableIcon,CancellationToken ct=default)=>throw new NotSupportedException();
        public IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> GetRankings(Guid gameId)=>new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>();
        public AutomaticVisualAssetSelection? GetAppliedSelection(Guid gameId,VisualAssetLogicalType type)=>null;
        public Task<AutomaticVisualAssetSelection?> PrepareCandidateAsync(Guid gameId,VisualAssetLogicalType target,RankedVisualCandidate candidate,CancellationToken ct=default)=>Task.FromResult<AutomaticVisualAssetSelection?>(null);
        public Task ApplyPreparedManualAsync(Game game,VisualAssetLogicalType target,AutomaticVisualAssetSelection selection,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<bool> RestoreAutomaticAsync(Game game,VisualAssetLogicalType target,CancellationToken ct=default)=>Task.FromResult(false);
        public void CleanupUncommitted(Guid gameId){}
    }
}
