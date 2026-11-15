using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PcModeVisualFunctionalPolishR5Tests
{
    private static readonly string Root=FindRoot();
    private static string App(string file)=>File.ReadAllText(Path.Combine(Root,"Codigo","src","SynCore.App",file));
    private static string FindRoot(){var value=new DirectoryInfo(AppContext.BaseDirectory);while(value is not null&&!Directory.Exists(Path.Combine(value.FullName,"Codigo","src","SynCore.App")))value=value.Parent;return value?.FullName??throw new DirectoryNotFoundException();}

    [Fact] public void CaptionHostedDesktopSurfaceRestoresPointerInput(){var x=App("MainWindow.xaml");Assert.Contains("WindowChrome CaptionHeight=\"44\"",x);Assert.DoesNotContain("MainDesktopSurface\" Grid.Column=\"1\" Grid.Row=\"0\" Grid.RowSpan=\"2\" Background=\"{DynamicResource SynCore.Brush.Background}\" shell:WindowChrome.IsHitTestVisibleInChrome",x);}

    [Fact] public void ConsoleButtonIsEnabledHitTestableAndRequestsEntryOnce(){WpfTestHost.Run(()=>{var model=new MainViewModel(true);var window=new MainWindow(model,true);window.Show();model.NavigateCommand.Execute("Library");window.UpdateLayout();var button=Assert.IsType<Button>(window.FindName("LibraryConsoleButton"));var surface=Assert.IsType<Grid>(window.FindName("MainDesktopSurface"));Assert.True(button.IsEnabled);Assert.True(button.IsHitTestVisible);Assert.False(WindowChrome.GetIsHitTestVisibleInChrome(surface));Assert.True(button.TranslatePoint(new Point(),window).Y>=44);var entries=0;model.PropertyChanged+=Changed;var peer=new ButtonAutomationPeer(button);((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);Assert.Equal("Console",model.CurrentPage);Assert.Equal(1,entries);window.Close();void Changed(object? _,PropertyChangedEventArgs e){if(e.PropertyName==nameof(MainViewModel.CurrentPage)&&model.CurrentPage=="Console")entries++;}});}

    [Fact] public void AddButtonOpensSingleOwnedWizardWindow(){var x=App("MainWindow.xaml");var c=App("MainWindow.xaml.cs");Assert.Contains("x:Name=\"LibraryAddGameButton\"",x);Assert.Contains("Click=\"AddManualFile_Click\"",x);Assert.Equal(1,Count(c,"private async void AddManualFile_Click"));var start=c.IndexOf("private async void AddManualFile_Click",StringComparison.Ordinal);var end=c.IndexOf("private async void AddManualInfo_Click",start,StringComparison.Ordinal);var flow=c[start..end];Assert.Contains("CreateDraft(candidate)",flow);Assert.Contains("{Owner=this}",flow);Assert.Contains("wizard.ShowDialog()!=true",flow);Assert.DoesNotContain("ShowIntegratedAddWizardAsync",c);}

    [Fact] public void NewGameWizardRemainsFreshAndWindowOwned(){WpfTestHost.Run(()=>{var model=new MainViewModel(true);var old=new Game{Id=Guid.NewGuid(),Name="Juego editado"};model.LibraryGames.Add(new LibraryGameItem(old,null));var window=new MainWindow(model,true);window.Show();var fresh=new Game{Id=Guid.NewGuid(),Name="Alta nueva"};var wizard=new AddGameWizardWindow(fresh,new GameInstallation{GameId=fresh.Id},new StubTheme()){Owner=window};Assert.Equal("Alta nueva",wizard.Game.Name);Assert.NotEqual(old.Id,wizard.Game.Id);Assert.Same(window,wizard.Owner);window.Close();});}

    [Fact] public void RestoredAndMaximizedFramesHaveCompleteGeometry(){var x=App("MainWindow.xaml");Assert.Contains("Property=\"BorderThickness\" Value=\"2\"",x);Assert.Contains("Property=\"Padding\" Value=\"0\"",x);Assert.Contains("Property=\"CornerRadius\" Value=\"16\"",x);foreach(var value in new[]{"CornerRadius\" Value=\"0","BorderThickness\" Value=\"0","Padding\" Value=\"0"})Assert.Contains(value,x);}

    [Fact] public void PrimaryButtonsKeepReadableWhiteTextInEveryState(){var tokens=App(Path.Combine("Themes","SynCore.Tokens.xaml"));var controls=App(Path.Combine("Themes","SynCore.Controls.xaml"));Assert.Contains("SynCore.Color.AccentForeground\">#FFFFFFFF",tokens);Assert.Contains("SynCore.Color.Primary\">#FF131617",tokens);Assert.Contains("SynCore.Color.Accent\">#FFB7F52A",tokens);Assert.Contains("Property=\"BorderBrush\" Value=\"{DynamicResource SynCore.Brush.Accent}\"",controls);Assert.Contains("FontWeight\" Value=\"Bold",controls);Assert.Contains("TextFormattingMode=\"Display\"",controls);Assert.Contains("TextOptions.TextRenderingMode=\"ClearType\"",controls);Assert.DoesNotContain("LabelBackdrop",controls);Assert.DoesNotContain("DropShadowEffect",controls);foreach(var state in new[]{"IsMouseOver","IsPressed","IsKeyboardFocused","IsEnabled"})Assert.Contains(state,controls);}

    [Fact] public void AboutFooterFocusIsInsetAndContained(){var x=App("MainWindow.xaml");var controls=App(Path.Combine("Themes","SynCore.Controls.xaml"));Assert.DoesNotContain("x:Name=\"AboutFooter\"",x);Assert.Contains("Pc.Navigation",x);Assert.Contains("FocusVisualStyle\" Value=\"{x:Null}\"",controls);Assert.Contains("BasedOn=\"{StaticResource SynCore.NavigationItem}\"",controls);}

    [Fact] public void RequiredPcButtonGroupsUseSharedEightPixelGaps(){var x=App("MainWindow.xaml");var tokens=App(Path.Combine("Themes","SynCore.Tokens.xaml"));Assert.Contains("SynCore.ButtonGap.Wrap\">8,4,0,4",tokens);Assert.Contains("x:Name=\"LibraryTopActions\"",x);Assert.Contains("x:Name=\"SettingsAddGameButton\"",x);Assert.Contains("x:Name=\"AboutActions\"",x);Assert.Contains("Margin=\"{DynamicResource SynCore.ButtonGap.Wrap}\"",x);foreach(var file in new[]{"GameEditorWindow.xaml","ThemedDialogWindow.xaml"})Assert.Contains("SynCore.ButtonGap.Left",App(file));}

    [Fact] public void RequiredPcSurfacesRenderAtAllSizesAndDpis(){WpfTestHost.Run(()=>{var model=new MainViewModel(true);var window=new MainWindow(model,true);window.Show();foreach(var page in new[]{"Library","Settings","About"})foreach(var size in new[]{new Size(1920,1080),new Size(2560,1440),new Size(3840,2160)})foreach(var dpi in new[]{96d,120d,144d,192d}){model.NavigateCommand.Execute(page);window.Measure(size);window.Arrange(new Rect(size));window.UpdateLayout();var image=new RenderTargetBitmap((int)Math.Min(size.Width,1920),(int)Math.Min(size.Height,1080),dpi,dpi,PixelFormats.Pbgra32);image.Render(window);Assert.True(window.ActualWidth>0);Assert.True(window.ActualHeight>0);}window.Close();});}

    private static int Count(string source,string value){var count=0;var index=0;while((index=source.IndexOf(value,index,StringComparison.Ordinal))>=0){count++;index+=value.Length;}return count;}
    private sealed class StubTheme:IWindowThemeService{public void Attach(Window window){}}
}
