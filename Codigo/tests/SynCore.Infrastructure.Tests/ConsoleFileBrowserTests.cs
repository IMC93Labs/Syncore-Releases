using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ConsoleFileBrowserTests
{
    private static string Temp(){var p=Path.Combine(Path.GetTempPath(),"SynCore-ConsoleBrowser",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(p);return p;}
    [Theory][InlineData("a.exe",true)][InlineData("b.EXE",true)][InlineData("c.lnk",true)][InlineData("a.bat",true)][InlineData("a.cmd",true)][InlineData("a.txt",false)][InlineData("a.dll",false)]
    public void UsesExistingLauncherFileTypes(string path,bool expected)=>Assert.Equal(expected,ConsoleFileBrowser.Compatible(path));
    [Fact] public async Task ProgressiveEnumerationIsReadOnlyAndHasNoFileCountLimit()
    {
        var root=Temp();Directory.CreateDirectory(Path.Combine(root,"Carpeta á漢"));
        for(int i=0;i<1150;i++)await File.WriteAllTextAsync(Path.Combine(root,$"Juego{i:0000}.exe"),"not executable");
        await File.WriteAllTextAsync(Path.Combine(root,"ignore.txt"),"preserve");
        var before=SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root,"Juego0000.exe")));
        var items=new List<ConsoleFileEntry>();var batches=0;
        await foreach(var batch in ConsoleFileBrowser.EnumerateAsync(root,false)){Assert.InRange(batch.Count,1,128);items.AddRange(batch);batches++;}
        Assert.Equal(1151,items.Count);Assert.True(batches>1);Assert.DoesNotContain(items,x=>x.Path.EndsWith(".txt"));
        Assert.Equal(before,SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root,"Juego0000.exe"))));
        Assert.Equal("preserve",await File.ReadAllTextAsync(Path.Combine(root,"ignore.txt")));
    }
    [Fact] public async Task FolderPickerCannotSelectExecutablesAndCancellationStopsEnumeration()
    {
        var root=Temp();Directory.CreateDirectory(Path.Combine(root,"Saves"));await File.WriteAllTextAsync(Path.Combine(root,"game.exe"),"test");
        var result=new List<ConsoleFileEntry>();await foreach(var b in ConsoleFileBrowser.EnumerateAsync(root,true))result.AddRange(b);
        Assert.Single(result);Assert.All(result,x=>Assert.True(x.Directory));
        using var cts=new CancellationTokenSource();cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>{await foreach(var b in ConsoleFileBrowser.EnumerateAsync(root,false,cts.Token)){} });
    }
    [Fact] public async Task MissingLocationReturnsAnErrorInsteadOfFalseEmptySuccess()
    {
        await Assert.ThrowsAnyAsync<IOException>(async()=>{await foreach(var b in ConsoleFileBrowser.EnumerateAsync(Path.Combine(Temp(),"missing"),false)){} });
    }
    [Fact] public async Task FavoritesRecentAndViewPersistAcrossRestartWithoutDuplicates()
    {
        var root=Temp();var browser=new ConsoleFileBrowser(root);await browser.LoadAsync();var folder=Path.Combine(root,"Juegos");Directory.CreateDirectory(folder);
        await browser.ToggleFavoriteAsync(folder);await browser.RememberAsync(folder);await browser.RememberAsync(folder);
        browser.Preferences.Grid=false;browser.Preferences.Descending=true;await browser.SaveAsync();
        var restart=new ConsoleFileBrowser(root);await restart.LoadAsync();Assert.Equal(folder,restart.Preferences.LastLocation);Assert.Single(restart.Preferences.Favorites);Assert.Single(restart.Preferences.Recent);Assert.False(restart.Preferences.Grid);Assert.True(restart.Preferences.Descending);
        await restart.ToggleFavoriteAsync(folder);Assert.Empty(restart.Preferences.Favorites);
    }
    [Fact] public async Task BrokenPreferencesRecoverFromBackup()
    {
        var root=Temp();var b=new ConsoleFileBrowser(root);await b.RememberAsync(root);await b.SaveAsync();await File.WriteAllTextAsync(Path.Combine(root,"console-file-browser.json"),"broken");
        var next=new ConsoleFileBrowser(root);await next.LoadAsync();Assert.Equal(root,next.Preferences.LastLocation);
    }
    [Theory][InlineData(1920,1080)][InlineData(1536,864)][InlineData(1280,720)][InlineData(2560,1440)]
    public void BrowserLayoutNavigationSearchAndSelectionStayInsideScreen(int width,int height)=>WpfTestHost.Run(async()=>
    {
        var root=Temp();var folder=Path.Combine(root,"Juegos");Directory.CreateDirectory(folder);await File.WriteAllTextAsync(Path.Combine(folder,"Ficticio.exe"),"not executed");Directory.CreateDirectory(Path.Combine(folder,"Saves"));
        using var view=new ConsoleFileBrowserView(Path.Combine(root,"settings"));var host=new Window{Content=view,Width=width,Height=height,Left=-10000,ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None};
        host.Show();await view.OpenAsync();await view.NavigateAsync(folder);host.UpdateLayout();Assert.Equal(2,view.VisibleCount);
        string? selection=null;view.SelectedPath+=p=>selection=p;
        view.KeyboardRequested+=(title,value,commit,closed)=>{commit("Ficticio");closed();};view.HandleAction(ConsoleAction.Copies);
        await PumpUntil(()=>view.VisibleCount==1);view.HandleAction(ConsoleAction.Accept);Assert.Equal(Path.Combine(folder,"Ficticio.exe"),selection);
        foreach(var text in Walk<TextBlock>(view).Where(x=>x.IsVisible&&x.Text.StartsWith("A Abrir"))){var point=text.TranslatePoint(new Point(),view);Assert.True(point.Y+text.ActualHeight<=view.ActualHeight+1);}
        var output=Path.GetFullPath("artifacts/console-file-browser-20261025/visual");Directory.CreateDirectory(output);var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(host);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using(var f=File.Create(Path.Combine(output,$"browser-{width}.png")))png.Save(f);host.Close();
    });
    [Fact] public void FolderPickerSupportsControllerConfirmationAndBackCancel()=>WpfTestHost.Run(async()=>
    {
        var root=Temp();Directory.CreateDirectory(Path.Combine(root,"Child"));using var view=new ConsoleFileBrowserView(Path.Combine(Temp(),"settings"));var host=new Window{Content=view,Width=1280,Height=720,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();await view.OpenAsync(true);await view.NavigateAsync(root);
        string? selected=null;view.SelectedPath+=p=>selected=p;view.HandleAction(ConsoleAction.Up);view.HandleAction(ConsoleAction.Accept);Assert.Equal(root,selected);
        var cancelled=false;view.Cancelled+=()=>cancelled=true;await view.OpenAsync();view.HandleAction(ConsoleAction.Back);Assert.True(cancelled);host.Close();
    });
    [Fact] public void LaterNavigationWinsAndClosedBrowserCannotPublishStaleResults()=>WpfTestHost.Run(async()=>
    {
        var root=Temp();var first=Path.Combine(root,"First");var second=Path.Combine(root,"Second");Directory.CreateDirectory(first);Directory.CreateDirectory(second);for(int i=0;i<300;i++)File.WriteAllText(Path.Combine(first,$"g{i}.exe"),"x");File.WriteAllText(Path.Combine(second,"only.exe"),"x");
        using var v=new ConsoleFileBrowserView(Path.Combine(Temp(),"settings"));var host=new Window{Content=v,Width=1280,Height=720,Left=-10000,ShowActivated=false};host.Show();await v.OpenAsync();var old=v.NavigateAsync(first);await v.NavigateAsync(second);await old;Assert.Equal(second,v.CurrentLocation);Assert.Equal(1,v.VisibleCount);v.Close();Assert.False(v.IsOpen);host.Close();
    });
    [Fact] public void ControllerOptionsChangeViewAndSortOnlyAfterAcceptAndFavoritePersists()=>WpfTestHost.Run(async()=>
    {
        var root=Temp();var config=Temp();var folder=Path.Combine(root,"Carpeta");Directory.CreateDirectory(folder);using var view=new ConsoleFileBrowserView(config);var host=new Window{Content=view,Width=1280,Height=720,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();await view.OpenAsync();await view.NavigateAsync(root);
        view.HandleAction(ConsoleAction.Details);
        var backend=(ConsoleFileBrowser)typeof(ConsoleFileBrowserView).GetField("browser",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!;await backend.SaveAsync();
        view.HandleAction(ConsoleAction.Menu);view.HandleAction(ConsoleAction.Accept);view.HandleAction(ConsoleAction.Right);view.HandleAction(ConsoleAction.Accept);view.HandleAction(ConsoleAction.Back);
        await backend.SaveAsync();var preference=new ConsoleFileBrowser(config);await preference.LoadAsync();Assert.False(preference.Preferences.Grid);Assert.True(preference.Preferences.Descending);Assert.Contains(folder,preference.Preferences.Favorites);
        view.HandleAction(ConsoleAction.Accept);await PumpUntil(()=>view.CurrentLocation==folder);Assert.Equal(0,view.VisibleCount);view.HandleAction(ConsoleAction.Back);await PumpUntil(()=>view.CurrentLocation==root&&view.VisibleCount==1);host.Close();
    });
    [ReleaseAppFact] public void ExecutableIconsAreExtractedAsFrozenImagesWithoutRunningTheFile()=>WpfTestHost.Run(async()=>
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);while(dir is not null&&!File.Exists(Path.Combine(dir.FullName,"VERSION")))dir=dir.Parent;
        var executable=Path.Combine(dir!.FullName,"src/SynCore.App/bin/Release/net8.0-windows10.0.26100.0/win-x64/SynCore.exe");
        var before=SHA256.HashData(await File.ReadAllBytesAsync(executable));var icon=await Task.Run(()=>ConsoleFileIconReader.Read(executable));Assert.NotNull(icon);Assert.True(icon.IsFrozen);Assert.Equal(before,SHA256.HashData(await File.ReadAllBytesAsync(executable)));
    });
    [Fact] public void LargeDirectoriesUseBoundedPagesWithoutLosingEntries()=>WpfTestHost.Run(async()=>
    {
        var root=Temp();for(var i=0;i<75;i++)await File.WriteAllTextAsync(Path.Combine(root,$"Game-{i:D3}.exe"),"not executable");
        using var view=new ConsoleFileBrowserView(Path.Combine(Temp(),"settings"));var host=new Window{Content=view,Width=1280,Height=720,WindowStyle=WindowStyle.None,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();await view.OpenAsync();await view.NavigateAsync(root);host.UpdateLayout();
        var list=Walk<ListBox>(view).Single();var first=list.Items[0];Assert.Equal(75,view.VisibleCount);Assert.InRange(list.Items.Count,1,5);view.HandleAction(ConsoleAction.End);Assert.NotSame(first,list.Items[0]);Assert.InRange(list.Items.Count,1,5);
        view.HandleAction(ConsoleAction.Home);Assert.Equal(75,view.VisibleCount);Assert.All(Walk<ScrollViewer>(list),scroll=>Assert.Equal(ScrollBarVisibility.Disabled,scroll.VerticalScrollBarVisibility));host.Close();
    });

    private static async Task PumpUntil(Func<bool> condition){var deadline=DateTime.UtcNow.AddSeconds(5);while(!condition()&&DateTime.UtcNow<deadline)await Task.Delay(10);Assert.True(condition());}
    private static IEnumerable<T> Walk<T>(DependencyObject parent)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var c=VisualTreeHelper.GetChild(parent,i);if(c is T value)yield return value;foreach(var n in Walk<T>(c))yield return n;}}
}
