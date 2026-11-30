using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FinalAuditRenderTests
{
    [Theory]
    [InlineData(960,640,1d)]
    [InlineData(960,640,1.25d)]
    [InlineData(960,640,1.5d)]
    [InlineData(1440,900,1d)]
    [InlineData(1440,900,1.25d)]
    [InlineData(1440,900,1.5d)]
    public void CommonSurfacesHaveInspectableScaledFramesAndBoundedShellActions(int width,int height,double scale)=>WpfTestHost.Run(async()=>
    {
        var root=Path.Combine(Path.GetTempPath(),"SynCore-FinalAudit-Render-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(true,root);var settings=new MemorySettings();
        var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();
        shell.Preferences.AmbientMusic=false;shell.Preferences.InterfaceSounds=false;shell.Preferences.InterfaceVibration=false;
        shell.Preferences.ShowStartupAnimation=false;shell.Preferences.ReduceAnimations=true;shell.Preferences.DynamicGameBackground=false;shell.Preferences.LibrarySort="Todos los juegos";
        var model=new MainViewModel(true,validationPaths:paths,validationConsoleShell:shell);
        Set(model,nameof(MainViewModel.IsLibraryLoading),false);
        Set(model,nameof(MainViewModel.GoogleDriveStatus),new GoogleDriveAccountStatus(GoogleDriveConnectionState.Connected,
            "Conexión sintética verificada; las partidas y variantes se conservan.",EmailAddress:"cuenta-de-prueba-con-un-nombre-largo@example.test"));
        Populate(model);
        var seededItems=model.LibraryGames.ToArray();var seededCloud=model.CloudGames.ToArray();
        ConfigureMemoryServices(model,paths,settings,seededItems);
        await model.EnsureInitialRefreshAsync();Assert.Null(model.LibraryLoadError);
        model.LibraryGames.Clear();foreach(var item in seededItems)model.LibraryGames.Add(item);
        model.CloudGames.Clear();foreach(var status in seededCloud)model.CloudGames.Add(status);
        var window=new MainWindow(model,true){Width=width,Height=height,Left=-10000,Top=-10000,ShowActivated=false,ShowInTaskbar=false};
        ((FrameworkElement)window.Content).LayoutTransform=new ScaleTransform(scale,scale);
        var frames=new List<(string Name,BitmapSource Image)>();var geometry=new List<object>();var failures=new List<string>();
        Window? consoleWindow=null;
        var console=new ConsoleShellViewModel(model,shell,new ConsoleNavigationService(),new SimulatedGamepadInputProvider(),paths,
            new SimulatedSystemPowerStatusProvider(new SystemPowerStatus(false,null,false)));
        try
        {
            window.Show();
            model.CurrentPage="Library";await Ready(window);
            CheckActions(window,geometry,failures,"Library","LibraryConsoleButton","LibraryAddGameButton","LibraryViewToggleButton");
            Assert.Equal(8,((ListBox)window.FindName("LibraryGridView")).Items.Count);
            frames.Add(("LIBRARY",Capture(window)));

            model.CurrentPage="Sync";await Ready(window);
            var cloudScroll=(ScrollViewer)window.FindName("SyncContentScroll");
            Assert.True(cloudScroll.ViewportWidth>0&&cloudScroll.ViewportHeight>0);
            var list=(ItemsControl)window.FindName("SyncGameList");Assert.Equal(8,list.Items.Count);
            var firstCard=Descendants<Border>(list).First(value=>value.Name=="CloudIssueCard");
            foreach(var action in Descendants<Button>(firstCard).Where(value=>value.IsVisible))CheckWithin(action,firstCard,"Cloud first row",geometry,failures);
            geometry.Add(new{Page="Cloud",ViewportWidth=cloudScroll.ViewportWidth,ViewportHeight=cloudScroll.ViewportHeight,cloudScroll.ScrollableHeight,Rows=list.Items.Count});
            frames.Add(("CLOUD",Capture(window)));

            model.CurrentPage="Settings";await Ready(window);
            ((FrameworkElement)window.FindName("GoogleDriveSettingsCard")).BringIntoView();await Ready(window);
            CheckActions(window,geometry,failures,"Settings","SettingsConsoleButton","SettingsAddGameButton");
            var card=(FrameworkElement)window.FindName("GoogleDriveSettingsCard");
            foreach(var name in new[]{"DisconnectDriveButton","OpenDriveButton","GoogleDriveMoreButton"})
                CheckWithin((FrameworkElement)window.FindName(name),card,"Settings Drive card",geometry,failures);
            frames.Add(("SETTINGS / GOOGLE DRIVE",Capture(window)));

            await console.RefreshLibraryAsync(false);console.SelectedItem=console.CarouselItems.First(value=>value.Game?.Game.Id==model.LibraryGames[0].Game.Id);console.SetFocus(FocusedConsoleElement.GameCarousel);
            var view=new ConsoleShellView{DataContext=console,LayoutTransform=new ScaleTransform(scale,scale)};
            consoleWindow=new Window{Content=view,Width=width,Height=height,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
                ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,Background=Brushes.Black};
            consoleWindow.Show();await Ready(consoleWindow);view.ApplyFocus(console);await Ready(consoleWindow);
            Assert.Equal(8,console.CarouselItems.Count(item=>!item.IsAdd));Assert.True(console.CarouselItems.Last().IsAdd);
            foreach(var name in new[]{"TopBar","GameDetailsPanel"})
                CheckWithin((FrameworkElement)view.FindName(name),view,"Console "+name,geometry,failures);
            frames.Add(("CONSOLE / STANDALONE VIEW",Capture(consoleWindow)));

            var output=Environment.GetEnvironmentVariable("SYNCORE_FINAL_LAYOUT_OUTPUT");
            if(!string.IsNullOrWhiteSpace(output))
            {
                Directory.CreateDirectory(output);var key=$"layout-{width}-{height}-{scale.ToString("0.##",CultureInfo.InvariantCulture)}";
                WriteMontage(Path.Combine(output,key+".png"),frames,width,height);
                File.WriteAllText(Path.Combine(output,key+".json"),JsonSerializer.Serialize(new{Width=width,Height=height,Scale=scale,
                    Panels=new[]{"Library (top left)","Cloud (top right)","Settings (bottom left)","Console (bottom right)"},
                    Geometry=geometry,Failures=failures},new JsonSerializerOptions{WriteIndented=true}));
            }
            Assert.True(failures.Count==0,string.Join(Environment.NewLine,failures));
        }
        finally
        {
            consoleWindow?.Close();window.Close();console.Dispose();
            if(Directory.Exists(root))Directory.Delete(root,true);
        }
    });

    private static void Populate(MainViewModel model)
    {
        model.LibraryGames.Clear();model.CloudGames.Clear();
        var states=new[]{"Conflicto de partidas","Paquete pendiente de verificación","Sin conexión · Sincronización pendiente",
            "Protección local necesita revisión","Todo sincronizado","Sincronización pendiente","Falta localizar el juego","Juego en ejecución"};
        for(var index=0;index<states.Length;index++)
        {
            var name=index==0?"Una aventura con un nombre extraordinariamente largo: edición definitiva y contenido adicional de prueba":$"Juego sintético {index+1}: aventuras y partidas guardadas";
            var game=new Game{Name=name,Description=string.Concat(Enumerable.Repeat("Descripción sintética extensa para revisar el ajuste del texto. ",12)),IsFavorite=index%2==0};
            var installation=new GameInstallation{GameId=game.Id,IsInstalled=index!=6,ExecutablePath=index!=6?@"C:\Ejemplos de auditoría\Ruta larga con espacios\Juego sintético\game.exe":null};
            model.LibraryGames.Add(new(game,installation,hasSavePath:true,isDriveConnected:true));
            model.CloudGames.Add(new(game.Id,name,"Instalación de prueba","Partida local protegida","Nube resiliente activa","Motor de prueba",states[index],index!=6,index==6,false,false,
                @"C:\Partidas sintéticas\Una carpeta con un nombre considerablemente largo\Perfil del jugador\slot.sav",null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive)
            {StatusDetails="Detalle sintético extenso: no se ha conectado ningún servicio ni modificado partidas. Las versiones locales y remotas se conservarían para elegir una recuperación segura. "+new string('x',180)});
        }
    }

    private static async Task Ready(Window window){await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);window.UpdateLayout();}
    private static void Set(object target,string property,object value)=>target.GetType().GetProperty(property)!.SetValue(target,value);
    private static void CheckActions(Window window,List<object> geometry,List<string> failures,string page,params string[] names)
    {
        foreach(var name in names)
        {
            var element=(FrameworkElement)window.FindName(name);
            var scroll=Ancestors(element).OfType<ScrollViewer>().FirstOrDefault(value=>value.ScrollableWidth>0&&value.HorizontalScrollBarVisibility!=ScrollBarVisibility.Disabled);
            if(scroll is not null)
            {
                scroll.ScrollToRightEnd();window.UpdateLayout();element.BringIntoView();window.UpdateLayout();
                var viewport=scroll.Template.FindName("PART_ScrollContentPresenter",scroll) as FrameworkElement??scroll;
                CheckWithin(element,viewport,page+" reachable "+name,geometry,failures);
                geometry.Add(new{Control=name,scroll.HorizontalOffset,scroll.ScrollableWidth,ReachableByHorizontalScroll=true});
                scroll.ScrollToLeftEnd();window.UpdateLayout();
            }
            else CheckWithin(element,window,page+" "+name,geometry,failures);
        }
        foreach(var name in new[]{"MinimizeWindowButton","MaximizeRestoreWindowButton","CloseWindowButton"})
            CheckWithin((FrameworkElement)window.FindName(name),window,page+" "+name,geometry,failures);
    }
    private static void CheckWithin(FrameworkElement element,FrameworkElement viewport,string label,List<object> geometry,List<string> failures)
    {
        var bounds=element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
        var bounded=element.IsVisible&&bounds.Width>0&&bounds.Height>0&&bounds.Left>=-1&&bounds.Top>=-1&&bounds.Right<=viewport.ActualWidth+1&&bounds.Bottom<=viewport.ActualHeight+1;
        geometry.Add(new{Control=label,element.IsVisible,X=bounds.X,Y=bounds.Y,Width=bounds.Width,Height=bounds.Height,ViewportWidth=viewport.ActualWidth,ViewportHeight=viewport.ActualHeight,Bounded=bounded});
        if(!bounded)failures.Add(label+" exceeds its visible container: "+bounds.ToString(CultureInfo.InvariantCulture));
    }
    private static BitmapSource Capture(Window window)
    {
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);
        bitmap.Render(window);bitmap.Freeze();return bitmap;
    }
    private static void WriteMontage(string path,IReadOnlyList<(string Name,BitmapSource Image)> frames,int width,int height)
    {
        const int labelHeight=26;var visual=new DrawingVisual();
        using(var drawing=visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.Black,null,new Rect(0,0,width*2,(height+labelHeight)*2));
            for(var index=0;index<frames.Count;index++)
            {
                var x=index%2*width;var y=index/2*(height+labelHeight);
                drawing.DrawText(new FormattedText(frames[index].Name,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),15,Brushes.White,1),new Point(x+8,y+3));
                drawing.DrawImage(frames[index].Image,new Rect(x,y+labelHeight,width,height));
            }
        }
        var image=new RenderTargetBitmap(width*2,(height+labelHeight)*2,96,96,PixelFormats.Pbgra32);image.Render(visual);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var stream=File.Create(path);encoder.Save(stream);
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root)where T:DependencyObject
    {
        for(var index=0;index<VisualTreeHelper.GetChildrenCount(root);index++)
        {
            var child=VisualTreeHelper.GetChild(root,index);if(child is T value)yield return value;
            foreach(var nested in Descendants<T>(child))yield return nested;
        }
    }
    private static IEnumerable<DependencyObject> Ancestors(DependencyObject value)
    {
        for(var parent=VisualTreeHelper.GetParent(value);parent is not null;parent=VisualTreeHelper.GetParent(parent))yield return parent;
    }
    private static void ConfigureMemoryServices(MainViewModel model,AppPaths paths,MemorySettings settings,IReadOnlyList<LibraryGameItem> items)
    {
        void Field(string name,object value)=>typeof(MainViewModel).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(model,value);
        var games=new MemoryGames(items.Select(value=>value.Game).ToArray());
        foreach(var item in items)if(item.Installation is not null)item.Installation.DeviceId=paths.CurrentDeviceId;
        var local=items.Where(value=>value.Installation is not null).Select(value=>value.Installation!).ToArray();
        var installations=Stub<IGameInstallationRepository>((method,_)=>method.Name=="GetAllAsync"?Task.FromResult<IReadOnlyList<GameInstallation>>(local):null);
        var profiles=Stub<ISaveProfileRepository>();var cloud=Stub<ICloudStateRepository>();
        Field("games",games);Field("installations",installations);Field("profiles",profiles);Field("cloudState",cloud);
        Field("settings",settings);Field("sessions",Stub<IGameSessionRepository>());Field("launcher",Stub<IGameLauncherService>());
        Field("categoryRepository",Stub<ICategoryRepository>());
        Field("audit",Stub<IAuditTrailService>((method,_)=>method.Name=="VerifyAsync"?Task.FromResult((true,"Auditoría sintética",0L)):null));
        Field("library",Stub<ILibraryService>((method,_)=>method.Name=="get_CurrentDeviceId"?paths.CurrentDeviceId:null));
        Field("remoteLibrary",Stub<IRemoteLibraryService>((method,_)=>method.Name=="SynchronizeAsync"?Task.FromResult(new RemoteCatalogResult(true,"Biblioteca sintética preparada")):null));
        var drive=model.GoogleDriveStatus;
        Field("googleDrive",Stub<IGoogleDriveAccountService>((method,_)=>method.Name=="GetStatusAsync"?Task.FromResult(drive):null));
        Field("cloudStatus",new GameCloudStatusService(games,installations,profiles,cloud,paths));
    }
    private sealed class MemoryGames(IReadOnlyList<Game> values):IGameRepository
    {
        public Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult(values);
        public Task<IReadOnlyList<Game>> QueryAsync(GameQuery query,CancellationToken ct=default)=>Task.FromResult(values);
        public Task<Game?> GetAsync(Guid id,CancellationToken ct=default)=>Task.FromResult(values.FirstOrDefault(value=>value.Id==id));
        public Task<int> CountAsync(CancellationToken ct=default)=>Task.FromResult(values.Count);
        public Task UpsertAsync(Game game,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task DeleteRecordAsync(Guid id,CancellationToken ct=default)=>throw new NotSupportedException();
    }
    private static T Stub<T>(Func<MethodInfo,object?[]?,object?>? invoke=null)where T:class
    {
        var result=DispatchProxy.Create<T,EmptyProxy>();((EmptyProxy)(object)result).Handler=invoke;return result;
    }
    public class EmptyProxy:DispatchProxy
    {
        internal Func<MethodInfo,object?[]?,object?>? Handler;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            var supplied=Handler?.Invoke(method!,args);if(supplied is not null)return supplied;
            var type=method!.ReturnType;if(type==typeof(void))return null;if(type==typeof(Task))return Task.CompletedTask;
            if(type.IsGenericType&&type.GetGenericTypeDefinition()==typeof(Task<>))
            {
                var valueType=type.GenericTypeArguments[0];object? value=valueType.IsValueType?Activator.CreateInstance(valueType):null;
                if(valueType.IsGenericType&&valueType.GetGenericTypeDefinition()==typeof(IReadOnlyList<>))value=Array.CreateInstance(valueType.GenericTypeArguments[0],0);
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(valueType).Invoke(null,[value]);
            }
            return type.IsValueType?Activator.CreateInstance(type):null;
        }
    }
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
}
