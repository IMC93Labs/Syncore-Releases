using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Logging.Abstractions;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleEntryAndEditorRegressionTests
{
    private static readonly string Output=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/console-entry-editor-validation"));
    private static void Invoke(object target,string name,params object[] args)=>target.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(target,args);

    [Fact] public void ResidentEntryDoesNotShowActivateOrRestoreDesktop()=>WpfTestHost.Run(async()=>
    {
        foreach(var state in new[]{WindowState.Normal,WindowState.Minimized})
        {
            var window=new MainWindow(new MainViewModel(true),true){WindowState=state};
            var coordinator=new MainWindowCoordinator(null!,null!,null!,null!,new ShellSessionStateCoordinator());
            typeof(MainWindowCoordinator).GetField("window",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(coordinator,window);
            try
            {
                await coordinator.EnsureForConsoleAsync();Assert.False(window.IsVisible);Assert.False(window.IsActive);Assert.Equal(state,window.WindowState);
                window.RequestControllerConsoleEntry();await Task.Delay(20);Invoke(window,"ExitConsoleMode");Assert.False(window.IsVisible);Assert.False(window.IsActive);Assert.Equal(state,window.WindowState);
            }
            finally{window.Close();}
        }
    });

    [Fact] public void PersistedArtworkLoadsWithoutOnlineSearchAndMediaFocusDoesNotConfirm()=>WpfTestHost.Run(async()=>
    {
        Directory.CreateDirectory(Output);var current=Path.Combine(Output,"current.png");var alternative=Path.Combine(Output,"alternative.png");WriteImage(current,Brushes.SeaGreen);WriteImage(alternative,Brushes.SteelBlue);
        var paths=new AppPaths(true,explicitDataRoot:Path.Combine(Output,"isolated-profile"));var catalog=new AutomaticVisualSelectionCatalog(paths);var game=new Game{Name="Juego de prueba con multimedia guardada",CoverPath=current,FullscreenBackgroundPath=current};
        var types=new[]{VisualAssetLogicalType.Cover,VisualAssetLogicalType.FullscreenBackground,VisualAssetLogicalType.Logo};
        var rankings=types.ToDictionary(type=>type,type=>(IReadOnlyList<RankedVisualCandidate>)new[]{Rank(type,current,"current"),Rank(type,alternative,"alternative")});catalog.SetRankings(game.Id,rankings);
        foreach(var type in types)await catalog.SaveAsync(game.Id,new(type.ToString(),type.ToString(),"steamgriddb","current",null,current,800,200,4,"image/png","png","test",1,100,"saved",DateTimeOffset.UtcNow));
        using var http=new HttpClient(new NoNetwork());var selector=new UnifiedVisualAssetSelector(http,paths,new AutomaticVisualSelectionCatalog(paths),NullLogger<UnifiedVisualAssetSelector>.Instance);
        var editor=new ConsoleGameEditorOverlay();var window=new Window{Content=editor,Width=1920,Height=1080,Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            window.Show();window.Activate();editor.Open(new LibraryGameItem(game,null),Guid.NewGuid(),null!,selector,null!,(_,_)=>throw new InvalidOperationException("No guardar durante la prueba"));await Task.Delay(220);
            foreach(var name in new[]{"CoverPreview","BackgroundPreview","LogoPreview"})Assert.NotNull(((Image)editor.FindName(name)).Source);
            Assert.Null(game.LogoPath);Assert.All(types,type=>Assert.Equal(2,selector.GetRankings(game.Id)[type].Count));
            Invoke(editor,"ShowEditorTab",1,true);await Task.Delay(220);
            foreach(var size in new[]{new Size(1920,1080),new Size(3840,2160)})
            {
                editor.Measure(size);editor.Arrange(new Rect(size));editor.UpdateLayout();
                foreach(var name in new[]{"CoverButton","BackgroundButton","LogoButton"})
                {
                    var button=(Button)editor.FindName(name);button.Focus();button.BringIntoView(new Rect(-8,-8,button.ActualWidth+16,button.ActualHeight+16));await Task.Delay(30);
                    var status=(TextBlock)editor.FindName(name.Replace("Button","Status"));var statusBounds=status.TransformToAncestor(button).TransformBounds(new Rect(status.RenderSize));Assert.True(statusBounds.Bottom<=button.ActualHeight,$"{name} content: {statusBounds}");var chrome=(Border)button.Template.FindName("Chrome",button);var bounds=chrome.TransformToAncestor((ScrollViewer)editor.FindName("MultimediaScroll")).TransformBounds(new Rect(chrome.RenderSize));Assert.True(bounds.Top>=0&&bounds.Left>=0,$"{name}: {bounds}");
                }
                Capture(editor,$"editor-multimedia-{size.Width}.png",size);
            }
            foreach(var type in types)
            {
                Invoke(editor,"OpenMedia",type);await Task.Delay(250);var list=(ListBox)editor.FindName("MediaCandidates");Assert.Equal(2,list.Items.Count);Assert.True(((ConsoleVisualCandidateChoice)list.Items[0]).IsCurrent);
                editor.HandleAction(ConsoleAction.Right);Assert.Equal(1,list.SelectedIndex);var item=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);Assert.True(item.IsKeyboardFocusWithin,$"{type}; focused={System.Windows.Input.Keyboard.FocusedElement}; focusedIndex={list.ItemContainerGenerator.IndexFromContainer(System.Windows.Input.Keyboard.FocusedElement as DependencyObject??list)}; same={ReferenceEquals(item,System.Windows.Input.Keyboard.FocusedElement)}; active={window.IsActive}; listSize={list.RenderSize}; itemBounds={item.TranslatePoint(new Point(),list)}; visible={item.IsVisible}; enabled={item.IsEnabled}; focusable={item.Focusable}; panelVisible={editor.IsMediaOpen}");var border=(Border)item.Template.FindName("FocusBorder",item);Assert.NotEqual(Colors.Transparent,((SolidColorBrush)border.BorderBrush).Color);
                var changes=(System.Collections.IDictionary)typeof(ConsoleGameEditorOverlay).GetField("mediaChanges",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(editor)!;Assert.Empty(changes.Keys.Cast<object>());Assert.Null(game.LogoPath);editor.HandleAction(ConsoleAction.Back);await Task.Delay(200);
            }
            editor.Open(new LibraryGameItem(new Game{Name="Sin imágenes guardadas"},null),Guid.NewGuid(),null!,selector,null!,(_,_)=>throw new InvalidOperationException("No guardar durante la prueba"));await Task.Delay(220);Invoke(editor,"ShowEditorTab",1,true);await Task.Delay(220);
            foreach(var size in new[]{new Size(1920,1080),new Size(3840,2160)})
            {
                editor.Measure(size);editor.Arrange(new Rect(size));editor.UpdateLayout();
                foreach(var name in new[]{"Cover","Background","Logo"}){Assert.Null(((Image)editor.FindName(name+"Preview")).Source);var button=(Button)editor.FindName(name+"Button");button.Focus();button.BringIntoView(new Rect(-8,-8,button.ActualWidth+16,button.ActualHeight+16));await Task.Delay(30);var border=(Border)button.Template.FindName("Chrome",button);var bounds=border.TransformToAncestor((ScrollViewer)editor.FindName("MultimediaScroll")).TransformBounds(new Rect(border.RenderSize));Assert.True(bounds.Left>=0&&bounds.Top>=0);}
                Capture(editor,$"editor-empty-{size.Width}.png",size);
            }
        }
        finally{editor.ReleaseResources();window.Close();}
    });
    private static RankedVisualCandidate Rank(VisualAssetLogicalType type,string path,string id)=>new(new(type,"steamgriddb",id,"saved",null,path,type==VisualAssetLogicalType.Cover?600:1920,type==VisualAssetLogicalType.Cover?900:type==VisualAssetLogicalType.Logo?480:1080,"image/png",true,1,[]),100,"cached");
    private static void WriteImage(string path,Brush brush){var visual=new DrawingVisual();using(var drawing=visual.RenderOpen())drawing.DrawRectangle(brush,null,new Rect(0,0,240,360));var bitmap=new RenderTargetBitmap(240,360,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);encoder.Save(file);}
    private static void Capture(FrameworkElement element,string name,Size size){var bitmap=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(element);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(Output,name));encoder.Save(file);}
    private sealed class NoNetwork:HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>throw new InvalidOperationException("La carga inicial debe usar recursos locales");}
}
