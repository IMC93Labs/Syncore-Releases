using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PcTaskbarRestoreTests
{
    [Theory]
    [InlineData(true,false)] [InlineData(true,true)] [InlineData(false,false)]
    public void TaskbarAndCaptionMinimizeRestoreTheSameContent(bool tray,bool maximized)=>WpfTestHost.Run(async()=>
    {
        var root=Path.Combine(Path.GetTempPath(),"SynCore-PcRestore-"+Guid.NewGuid().ToString("N"));var paths=new AppPaths(true,root);
        var settings=new Settings();var background=new BackgroundPreferencesService(settings,new FakeAutoStartManager(paths));await background.InitializeAsync(Environment.ProcessPath!);await background.SaveAsync(background.Current with{MinimizeToTray=tray,ShowTrayNotice=false});
        var model=new MainViewModel(true){MinimizeToTray=tray};model.CurrentPage="Library";model.LibraryGames.Add(new(new Game{Name="Juego ficticio"},null));
        var factory=new Factory(settings,()=>new MainWindow(model,true));using var instances=new ApplicationInstanceCoordinator(paths);var shell=new ShellSessionStateCoordinator();var coordinator=new MainWindowCoordinator(factory,instances,background,new WindowPlacementService(settings),shell);var original=Application.Current.MainWindow;
        try
        {
            await coordinator.ShowOrActivateAsync();var main=coordinator.Current!;var expected=maximized?WindowState.Maximized:WindowState.Normal;
            for(var cycle=0;cycle<3;cycle++)foreach(var native in new[]{false,true})
            {
                main.WindowState=expected;main.UpdateLayout();
                if(native)
                {
                    object[] args=[IntPtr.Zero,0x0112,new IntPtr(0xF020),IntPtr.Zero,false];typeof(MainWindow).GetMethod("NativeWindowProc",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(main,args);Assert.Equal(true,args[4]);
                }
                else ((Button)main.FindName("MinimizeWindowButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await main.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                if(tray){Assert.False(main.IsVisible);Assert.Equal(expected,main.WindowState);Assert.Equal(ShellSessionState.ResidentHidden,shell.State);}
                else Assert.Equal(WindowState.Minimized,main.WindowState);
                // Explicit activation is the same path used by a second invocation / tray Open.
                await coordinator.ShowOrActivateAsync();main.UpdateLayout();Assert.Same(main,coordinator.Current);Assert.Equal(expected,main.WindowState);Assert.True(main.IsVisible);Assert.True(main.ShowInTaskbar);Assert.Equal(1,factory.Calls);
                Assert.Single(((ListBox)main.FindName("LibraryGridView")).Items);Assert.True(((Grid)main.FindName("MainContentHost")).ActualWidth>0);
                var frame=(FrameworkElement)main.Content;var image=new RenderTargetBitmap((int)frame.ActualWidth,(int)frame.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(frame);Assert.True(image.PixelWidth>0);
            }
        }
        finally{await coordinator.CloseUiAsync();Application.Current.MainWindow=original;if(Directory.Exists(root))Directory.Delete(root,true);}
    });
    private sealed class Factory(Settings settings,Func<MainWindow> create):IServiceProvider{public int Calls;public object? GetService(Type type){if(type==typeof(ISettingsRepository))return settings;if(type==typeof(MainWindow)){Calls++;return create();}return null;}}
    private sealed class Settings:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult<string?>(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
}
