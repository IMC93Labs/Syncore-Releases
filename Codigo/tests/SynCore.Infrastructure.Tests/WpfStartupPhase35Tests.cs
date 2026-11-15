using System.Diagnostics;
using System.Windows;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class WpfStartupPhase35Tests
{
    [Fact]
    public void DefaultTestPathsCannotUseTheHabitualProfile()
    {
        var paths=new SynCore.Infrastructure.AppPaths(false);
        Assert.True(paths.IsIsolatedTestMode);
        Assert.StartsWith(@"C:\GameSyncHub_Test\Infrastructure\",paths.Root,StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(Path.GetDirectoryName(paths.Root)!,paths.GoogleCredentialsDirectory,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SharedHostProvidesAppWithoutStartingProductionServices()=>WpfTestHost.Run(() =>
    {
        var app=Assert.IsAssignableFrom<SynCore.App.App>(WpfTestHost.Application);
        var startup=app.GetType().GetMethod("OnStartup",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.DeclaredOnly);
        Assert.NotNull(startup);
        startup.Invoke(app,[null]); // Exercise the override: it must never reach production startup.
        Assert.False(app.CanNotifyUpdates);
        Assert.Null(typeof(SynCore.App.App).GetField("provider",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(app));
    });

    [Fact]
    public void AppResourcesMainWindowAndEveryMainSectionLoadOnSta()=>WpfTestHost.Run(() =>
    {
        var listener=new BindingErrorListener();
        PresentationTraceSources.DataBindingSource.Switch.Level=SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        try
        {
            var app=WpfTestHost.Application;
            foreach(var key in new[]{"SynCore.Brush.Background","SynCore.Brush.Surface","SynCore.Brush.TextPrimary","SynCore.Brush.Accent","SynCore.Button.Primary","SynCore.Card","SynCore.ScrollBar"})Assert.True(app.Resources.Contains(key),key);
            var viewModel=new MainViewModel(true);
            var window=new MainWindow(viewModel,true);
            window.Show();
            foreach(var page in new[]{"Home","Library","Profiles","Sync","Settings","Audit","Console","About","Import","Discovery"})
            {
                viewModel.NavigateCommand.Execute(page);
                window.Measure(new Size(1180,760));
                window.Arrange(new Rect(0,0,1180,760));
                window.UpdateLayout();
                Assert.Equal(page,viewModel.CurrentPage);
            }
            Assert.NotNull(window.FindName("GlobalLayoutFrame"));
            Assert.NotNull(window.FindName("GlobalHeader"));
            Assert.NotNull(window.FindName("MainContentHost"));
            Assert.Empty(listener.Messages);
            window.Close();
        }
        finally{PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);}
    });

    [Fact]
    public void WpfTestsReuseOneApplicationAndCleanWindowsBetweenRuns()
    {
        System.Windows.Application? first=null;
        WpfTestHost.Run(() =>
        {
            first=WpfTestHost.Application;
            new Window().Show();
        });
        WpfTestHost.Run(() =>
        {
            Assert.Same(first,WpfTestHost.Application);
            Assert.Same(WpfTestHost.Application.MainWindow,Assert.Single(WpfTestHost.Application.Windows.Cast<Window>()));
        });
    }

    [Fact]
    public void WpfTestsCreateApplicationOnlyInSharedHost()
    {
        var root=Path.GetDirectoryName(typeof(WpfStartupPhase35Tests).Assembly.Location)!;
        while(!Directory.Exists(Path.Combine(root,"tests")))root=Directory.GetParent(root)?.FullName??throw new DirectoryNotFoundException("No se encontró la raíz de Código.");
        var tests=Path.Combine(root,"tests","SynCore.Infrastructure.Tests");
        foreach(var file in Directory.EnumerateFiles(tests,"*.cs").Where(path=>!path.EndsWith("WpfTestHost.cs",StringComparison.OrdinalIgnoreCase)))
        {
            var source=File.ReadAllText(file);
            Assert.DoesNotMatch(@"new\s+(?:System\.Windows\.)?Application\s*[({]",source);
            Assert.DoesNotMatch(@"new\s+SynCore\.App\.App\s*[({]",source);
        }
    }

    private sealed class BindingErrorListener:TraceListener
    {
        public List<string> Messages{get;}=[];
        public override void Write(string? message){if(!string.IsNullOrWhiteSpace(message))Messages.Add(message);}
        public override void WriteLine(string? message)=>Write(message);
    }
}
