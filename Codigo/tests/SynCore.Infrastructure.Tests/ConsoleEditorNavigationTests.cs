using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Logging.Abstractions;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleEditorNavigationTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-console-nav-"+Guid.NewGuid().ToString("N"));

    private sealed class NoNetwork:HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>throw new InvalidOperationException("Sin red en la prueba");}
    private sealed class Search(IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings,Task gate):IGameMultimediaRefreshService
    {
        public async Task<GameMultimediaRefreshResult> RefreshAsync(Game game,GameMetadata? steamMetadata=null,string? executableIcon=null,CancellationToken ct=default)
        {await gate;return new(false,true,rankings.Sum(value=>value.Value.Count),rankings);}
    }

    private static string Image(string path)
    {
        var visual=new DrawingVisual();using(var drawing=visual.RenderOpen())drawing.DrawRectangle(Brushes.SteelBlue,null,new Rect(0,0,240,360));
        var bitmap=new RenderTargetBitmap(240,360,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(path);encoder.Save(file);return path;
    }

    private async Task WithEditor(double width,double height,Func<ConsoleGameEditorOverlay,Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>,Task> test,Task? gate=null)
    {
        Directory.CreateDirectory(root);var picture=Image(Path.Combine(root,"picture.png"));
        // Each alternative needs its own file: the picker merges entries that share one.
        string Alternative(VisualAssetLogicalType type,int index){var path=Path.Combine(root,$"{type}-{index}.png");File.Copy(picture,path,true);return path;}
        var rankings=new[]{VisualAssetLogicalType.Cover,VisualAssetLogicalType.FullscreenBackground,VisualAssetLogicalType.Logo}.ToDictionary(type=>type,type=>(IReadOnlyList<RankedVisualCandidate>)
            Enumerable.Range(0,8).Select(index=>new RankedVisualCandidate(new(type,"steamgriddb",$"{type}-{index}","saved",null,Alternative(type,index),type==VisualAssetLogicalType.Cover?600:1920,type==VisualAssetLogicalType.Cover?900:type==VisualAssetLogicalType.Logo?480:1080,"image/png",true,1,[]),100-index,"cached")).ToArray());
        var paths=new AppPaths(true,explicitDataRoot:Path.Combine(root,"profile"));
        using var http=new HttpClient(new NoNetwork());var selector=new UnifiedVisualAssetSelector(http,paths,new AutomaticVisualSelectionCatalog(paths),NullLogger<UnifiedVisualAssetSelector>.Instance);
        var editor=new ConsoleGameEditorOverlay();var window=new Window{Content=editor,Width=width,Height=height,Left=-10000,WindowStyle=WindowStyle.None,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            window.Show();window.Activate();
            var game=new Game{Name="Juego de prueba",CoverPath=picture,FullscreenBackgroundPath=picture};
            editor.Open(new LibraryGameItem(game,null),Guid.NewGuid(),null!,selector,new Search(rankings,gate??Task.CompletedTask),(_,_)=>throw new InvalidOperationException("No guardar durante la prueba"));
            await Settle(editor);await test(editor,rankings);
        }
        finally{editor.ReleaseResources();window.Close();}
    }

    private static async Task Settle(ConsoleGameEditorOverlay editor){await Task.Delay(120);editor.CompleteMotion();editor.UpdateLayout();}
    private static T Named<T>(ConsoleGameEditorOverlay editor,string name)=>(T)editor.FindName(name);
    private static string Focused()=>(Keyboard.FocusedElement as FrameworkElement)?.Name??Keyboard.FocusedElement?.ToString()??"nada";
    private static async Task Press(ConsoleGameEditorOverlay editor,ConsoleAction action,string expected){editor.HandleAction(action);await Settle(editor);Assert.Equal(expected,Focused());}
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T:DependencyObject
    {for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);if(child is T match)yield return match;foreach(var nested in Descendants<T>(child))yield return nested;}}
    // The area that is really painted: a list clips here, not at its outer edge.
    private static ScrollContentPresenter Viewport(DependencyObject list)=>Descendants<ScrollContentPresenter>(list).First();

    private static async Task OpenMultimedia(ConsoleGameEditorOverlay editor){editor.HandleAction(ConsoleAction.NextPage);await Settle(editor);Assert.Equal("CoverButton",Focused());}

    [Fact]
    public void ImagesMoveSidewaysInTheirRowAndDownJumpsToTheNextRow()=>WpfTestHost.Run(()=>WithEditor(1707,960,async(editor,_)=>
    {
        await OpenMultimedia(editor);
        await Press(editor,ConsoleAction.Down,"SearchImagesButton");
        await Press(editor,ConsoleAction.Up,"CoverButton");
        await Press(editor,ConsoleAction.Right,"BackgroundButton");
        await Press(editor,ConsoleAction.Down,"SearchImagesButton");
        await Press(editor,ConsoleAction.Right,"SearchImagesButton");
        await Press(editor,ConsoleAction.Up,"BackgroundButton");
        await Press(editor,ConsoleAction.Right,"LogoButton");
        await Press(editor,ConsoleAction.Right,"LogoButton");
        await Press(editor,ConsoleAction.Down,"SearchImagesButton");
        await Press(editor,ConsoleAction.Down,"SaveButton");
        await Press(editor,ConsoleAction.Left,"CancelButton");
        await Press(editor,ConsoleAction.Down,"CancelButton");
        await Press(editor,ConsoleAction.Right,"SaveButton");
        await Press(editor,ConsoleAction.Up,"SearchImagesButton");
    }));

    [Theory]
    [InlineData(1707,960)]
    [InlineData(1280,720)]
    public void TheFocusedImageKeepsItsWholeBorder(double width,double height)=>WpfTestHost.Run(()=>WithEditor(width,height,async(editor,_)=>
    {
        await OpenMultimedia(editor);var viewport=Viewport(Named<ScrollViewer>(editor,"MultimediaScroll"));
        foreach(var name in new[]{"CoverButton","BackgroundButton","LogoButton"})
        {
            var button=Named<Button>(editor,name);button.Focus();await Settle(editor);
            var chrome=(Border)button.Template.FindName("Chrome",button);var bounds=chrome.TransformToAncestor(viewport).TransformBounds(new Rect(chrome.RenderSize));
            Assert.True(bounds.Left>=0&&bounds.Right<=viewport.ActualWidth&&bounds.Top>=0&&bounds.Bottom<=viewport.ActualHeight,$"{name}: {bounds} en {viewport.ActualWidth}x{viewport.ActualHeight}");
        }
    }));

    [Theory]
    [InlineData(1707,960)]
    [InlineData(1280,720)]
    public void ListsNeverShowHalfARow(double width,double height)=>WpfTestHost.Run(()=>WithEditor(width,height,async(editor,rankings)=>
    {
        void Whole(DependencyObject list,IEnumerable<FrameworkElement> rows,string where)
        {
            var viewport=Viewport(list);
            foreach(var row in rows)
            {
                var bounds=row.TransformToAncestor(viewport).TransformBounds(new Rect(row.RenderSize));
                var inside=bounds.Top>=-1&&bounds.Bottom<=viewport.ActualHeight+1;var outside=bounds.Bottom<=1||bounds.Top>=viewport.ActualHeight-1;
                Assert.True(inside||outside,$"{where}: {row.Name} {bounds.Top:0.#}-{bounds.Bottom:0.#} en {viewport.ActualHeight:0.#}");
            }
        }
        var information=Named<ScrollViewer>(editor,"EditorScroll");
        string[] names=["NameButton","SortNameButton","ShortDescriptionButton","DescriptionButton","DeveloperButton","PublisherButton","CategoriesButton","GenresButton","PlatformsButton","ReleaseYearButton"];
        var fields=names.Select(name=>(FrameworkElement)Named<Button>(editor,name)).ToArray();
        foreach(var next in names.Skip(1)){Whole(information,fields,"antes de "+next);await Press(editor,ConsoleAction.Down,next);}
        Whole(information,fields,"final");
        foreach(var previous in names.Reverse().Skip(1)){await Press(editor,ConsoleAction.Up,previous);Whole(information,fields,"subiendo a "+previous);}

        editor.HandleAction(ConsoleAction.NextPage);await Settle(editor);
        Named<Button>(editor,"SearchImagesButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(350);await Settle(editor);
        Assert.True(editor.IsMediaOpen);
        var panel=Named<Border>(editor,"MediaPanel");var panelBounds=panel.TransformToAncestor(editor).TransformBounds(new Rect(panel.RenderSize));
        Assert.True(panelBounds.Left>=0&&panelBounds.Right<=editor.ActualWidth&&panelBounds.Top>=0&&panelBounds.Bottom<=editor.ActualHeight,$"Selector: {panelBounds} en {editor.ActualWidth}x{editor.ActualHeight}");
        var candidates=Named<ListBox>(editor,"MediaCandidates");
        Assert.True(candidates.Items.Count>=6,$"Opciones: {candidates.Items.Count}");
        for(var step=1;step<candidates.Items.Count;step++)
        {
            editor.HandleAction(ConsoleAction.Down);await Settle(editor);
            var rows=Enumerable.Range(0,candidates.Items.Count).Select(index=>candidates.ItemContainerGenerator.ContainerFromIndex(index)).OfType<ListBoxItem>()
                .Select(item=>(FrameworkElement)item.Template.FindName("FocusBorder",item));
            Whole(candidates,rows,"selector paso "+step);
        }
    }));

    [Theory]
    [InlineData(1707,960)]
    [InlineData(1280,720)]
    public void TheOnScreenKeyboardFitsTheScreen(double width,double height)=>WpfTestHost.Run(()=>WithEditor(width,height,async(editor,_)=>
    {
        editor.OpenTextKeyboard("Nombre del juego","Juego de prueba",_=>{},()=>{});await Settle(editor);
        var panel=Named<Border>(editor,"KeyboardPanel");var bounds=panel.TransformToAncestor(editor).TransformBounds(new Rect(panel.RenderSize));
        Assert.True(bounds.Left>=0&&bounds.Right<=editor.ActualWidth&&bounds.Top>=0&&bounds.Bottom<=editor.ActualHeight,$"Teclado: {bounds}");
        var keys=Named<ListBox>(editor,"KeyboardKeys");var viewport=Viewport(keys);
        foreach(var key in Enumerable.Range(0,keys.Items.Count).Select(index=>(ListBoxItem)keys.ItemContainerGenerator.ContainerFromIndex(index)))
        {
            var area=key.TransformToAncestor(viewport).TransformBounds(new Rect(key.RenderSize));
            Assert.True(area.Left>=-1&&area.Right<=viewport.ActualWidth+1&&area.Top>=-1&&area.Bottom<=viewport.ActualHeight+1,$"Tecla {key.Content}: {area} en {viewport.ActualWidth}x{viewport.ActualHeight}");
        }
    }));

    [Fact]
    public void SearchingKeepsAVisibleFocusAndUpdatesTheCounters()
    {
        var gate=new TaskCompletionSource();
        WpfTestHost.Run(()=>WithEditor(1707,960,async(editor,_)=>
        {
            await OpenMultimedia(editor);await Press(editor,ConsoleAction.Down,"SearchImagesButton");
            Assert.Contains("0 alternativa",Named<TextBlock>(editor,"CoverStatus").Text);
            editor.HandleAction(ConsoleAction.Accept);await Settle(editor);
            var search=Named<Button>(editor,"SearchImagesButton");
            Assert.Equal("SearchImagesButton",Focused());Assert.Equal("Buscando…",search.Content);
            gate.SetResult();await Task.Delay(350);await Settle(editor);
            Assert.Equal("Buscar nuevas imágenes",search.Content);
            editor.HandleAction(ConsoleAction.Back);await Settle(editor);
            Assert.Contains("8 alternativa",Named<TextBlock>(editor,"CoverStatus").Text);
            Assert.Equal("SearchImagesButton",Focused());
        },gate.Task));
    }

    private static async Task PressPhysical(ConsoleGameEditorOverlay editor,Key key)
    {
        // The same route the window follows: the editor first, then the controller action for that key.
        var args=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(editor)!,0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent};
        if(!editor.HandlePhysicalKey(args)&&!editor.IsNativeTextInputFocused)editor.HandleAction(new ConsoleInputService().FromKeyboard(key));
        await Settle(editor);
    }
    private static async Task Click(ConsoleGameEditorOverlay editor,string key)
    {
        var item=(ListBoxItem)Named<ListBox>(editor,"KeyboardKeys").ItemContainerGenerator.ContainerFromItem(key);
        foreach(var routed in new[]{UIElement.PreviewMouseDownEvent,UIElement.PreviewMouseUpEvent})item.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=routed});
        await Settle(editor);
    }

    [Fact]
    public void EnterPressesTheHighlightedKeyAndOnlyAcceptsTypedText()=>WpfTestHost.Run(()=>WithEditor(1707,960,async(editor,_)=>
    {
        string? accepted=null;editor.OpenTextKeyboard("Buscar juego","",value=>accepted=value,()=>{});await Settle(editor);
        var text=Named<TextBox>(editor,"KeyboardText");
        await PressPhysical(editor,Key.Enter);Assert.True(editor.IsKeyboardOpen);Assert.Equal("A",text.Text);
        await PressPhysical(editor,Key.Right);await PressPhysical(editor,Key.Enter);Assert.Equal("AB",text.Text);Assert.Null(accepted);
        // Someone typing on the real keyboard finishes with Enter.
        await PressPhysical(editor,Key.C);await PressPhysical(editor,Key.Enter);Assert.False(editor.IsKeyboardOpen);Assert.Equal("ABc",accepted);
    }));

    [Fact]
    public void TheOnScreenKeyboardAnswersToTheMouse()=>WpfTestHost.Run(()=>WithEditor(1707,960,async(editor,_)=>
    {
        string? accepted=null;editor.OpenTextKeyboard("Buscar juego","",value=>accepted=value,()=>{});await Settle(editor);
        var text=Named<TextBox>(editor,"KeyboardText");
        await Click(editor,"S");await Click(editor,"I");await Click(editor,"M");await Click(editor,"BORRAR");Assert.Equal("SI",text.Text);
        await Click(editor,"ACEPTAR");Assert.False(editor.IsKeyboardOpen);Assert.Equal("SI",accepted);
    }));

    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch(IOException){}}
}
