using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleLibraryLayoutTests
{
    [Fact] public void ConsoleProviderActionsReuseTheDesktopCredentialViewModel()=>WpfTestHost.Run(async()=>
    {
        var steam=new ProviderCredentials("isolated-steam-key");var games=new ProviderCredentials("isolated-games-key");
        using var http=new HttpClient(new ProviderResponse());
        var shared=new SteamGridDbSettingsViewModel(steam,new SteamGridDbApiClient(http),games,new TheGamesDbApiClient(http));
        var view=new ScraperMultimediaSettingsView{DataContext=shared};view.Resources["ConsoleToggle"]=new ConsoleShellView().FindResource("ConsoleToggle");var host=new Window{Content=view,Width=1200,Height=900,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try
        {
            host.Show();await shared.InitializeAsync();view.UseConsolePresentation();view.UpdateLayout();
            var expander=(Expander)view.FindName("SteamGridDbExpander");expander.IsExpanded=true;view.UpdateLayout();
            var buttons=view.ConsoleNavigationControls.Cast<Button>().ToArray();Assert.Equal(new[]{"Editar clave","Validar conexión","Mostrar clave","Eliminar clave"},buttons.Select(button=>button.Content));
            Control? edited=null;view.ConsoleKeyEditRequested+=field=>edited=field;buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(view.FindName("SteamGridDbHiddenKey"),edited);Assert.Same(buttons[0],view.KeyReturnTarget(edited!));Assert.Equal("isolated-steam-key",((PasswordBox)edited!).Password);
            buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(50);Assert.Equal("Conectado",shared.Status);Assert.Equal("isolated-steam-key",await steam.LoadAsync());
            buttons[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.True(shared.IsKeyVisible);Assert.Equal("Ocultar clave",buttons[2].Content);Assert.True(((TextBox)view.FindName("SteamGridDbVisibleKey")).IsReadOnly);
            buttons[3].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(50);Assert.Null(await steam.LoadAsync());Assert.Equal("",shared.ApiKey);Assert.Equal("isolated-games-key",await games.LoadAsync());
            var reopened=new SteamGridDbSettingsViewModel(steam,new SteamGridDbApiClient(http),games,new TheGamesDbApiClient(http));await reopened.InitializeAsync();Assert.Equal("",reopened.ApiKey);Assert.Equal("isolated-games-key",reopened.TheGamesDbApiKey);
        }
        finally{host.Close();}
    });
    private sealed class ProviderCredentials(string? value):ISteamGridDbCredentialStore,ITheGamesDbCredentialStore
    {
        public Task<string?> LoadAsync(CancellationToken ct=default)=>Task.FromResult(value);
        public Task SaveAsync(string key,CancellationToken ct=default){value=key;return Task.CompletedTask;}
        public Task DeleteAsync(CancellationToken ct=default){value=null;return Task.CompletedTask;}
    }
    private sealed class ProviderResponse:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent("{\"success\":true,\"data\":[]}")});
    }
    [Fact] public async Task PreferencesReloadFromTheExistingSqliteStore()
    {
        var paths=new AppPaths(true,explicitDataRoot:Path.Combine(Output,"persistence-profile"));var database=new SqliteDatabase(paths);await database.InitializeAsync();
        var settings=new SettingsRepository(database);var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();
        shell.Preferences.InterfaceHorizontalOffset=17;shell.Preferences.CarouselVerticalOffset=-15;shell.Preferences.ConsoleTheme="Minimalista";shell.Preferences.ShowGameTitle=true;shell.Preferences.LibrarySort="Favoritos";shell.Preferences.CarouselPosition="Abajo";shell.Preferences.CarouselCoverSize=120;shell.Preferences.FocusedCoverSize=130;shell.Preferences.CarouselSpacing=0;shell.Preferences.MusicVolume=150;shell.Preferences.InterfaceVibration=false;
        await shell.SavePreferencesAsync();
        var reopenedDatabase=new SqliteDatabase(paths);var reopenedSettings=new SettingsRepository(reopenedDatabase);var restarted=new ConsoleShellService(reopenedSettings,new ConsolePreferencesService(reopenedSettings));await restarted.InitializeAsync();
        Assert.Equal(17,restarted.Preferences.InterfaceHorizontalOffset);Assert.Equal(-15,restarted.Preferences.CarouselVerticalOffset);Assert.Equal("Minimalista",restarted.Preferences.ConsoleTheme);Assert.True(restarted.Preferences.ShowGameTitle);Assert.True(File.Exists(paths.DatabasePath));Assert.Equal("Favoritos",restarted.Preferences.LibrarySort);Assert.Equal("Abajo",restarted.Preferences.CarouselPosition);
        Assert.Equal(120,restarted.Preferences.CarouselCoverSize);Assert.Equal(130,restarted.Preferences.FocusedCoverSize);Assert.Equal(0,restarted.Preferences.CarouselSpacing);Assert.Equal(150,restarted.Preferences.MusicVolume);Assert.False(restarted.Preferences.InterfaceVibration);
    }
    [Fact] public void AmbientLoopHasHeadroomAndNoBoundaryImpulse()
    {
        var path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../assets/Console/Audio/ambient-loop.wav"));var bytes=File.ReadAllBytes(path);
        Assert.Equal(48000,BitConverter.ToInt32(bytes,24));Assert.Equal(2,BitConverter.ToInt16(bytes,22));
        var peak=0;var largestStep=0;
        for(var offset=44;offset<bytes.Length;offset+=2)
        {
            var sample=BitConverter.ToInt16(bytes,offset);peak=Math.Max(peak,Math.Abs((int)sample));
            if(offset>=48)largestStep=Math.Max(largestStep,Math.Abs(sample-BitConverter.ToInt16(bytes,offset-4)));
        }
        Assert.InRange(peak,6000,21000);
        using var reader=new NAudio.Wave.AudioFileReader(path);reader.Volume=1.5f;var samples=new float[4096];Assert.True(reader.Read(samples,0,samples.Length)>0);Assert.All(samples,sample=>Assert.InRange(sample,-1f,1f));
        for(var channel=0;channel<2;channel++)Assert.InRange(Math.Abs(BitConverter.ToInt16(bytes,44+channel*2)-BitConverter.ToInt16(bytes,bytes.Length-4+channel*2)),0,largestStep);
    }
    [Fact] public void SortingKeepsSelectionAndPreferencesSurviveRecreation()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();Quiet(shell.Preferences);
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();
        using var model=Create(source,shell);
        var games=new[]{new Game{Name="Zulu"},new Game{Name="Alpha",LastPlayedUtc=new DateTimeOffset(2026,9,20,0,0,0,TimeSpan.Zero)},new Game{Name="Bravo",LastPlayedUtc=new DateTimeOffset(2026,9,29,0,0,0,TimeSpan.Zero)}};
        foreach(var game in games)source.LibraryGames.Add(new LibraryGameItem(game,new GameInstallation{IsInstalled=true}));
        await model.EnterAsync();
        model.Open(ConsoleView.Library);model.SetFocus(FocusedConsoleElement.GameCarousel);model.SelectedItem=model.CarouselItems.Single(item=>item.Game?.Game.Name=="Alpha");var selected=model.SelectedItem;
        Assert.Equal(new[]{"Bravo","Alpha","Zulu","Añadir juego"},model.CarouselItems.Select(item=>item.Name));
        var input=new ConsoleInputService();Assert.True(model.CycleLibrarySort(input.FromSimulatedGamepad("RB")));Assert.True(model.IsFavoritesEmpty);Assert.True(model.CycleLibrarySort(input.FromSimulatedGamepad("RB")));Assert.Equal(new[]{"Alpha","Bravo","Zulu","Añadir juego"},model.CarouselItems.Select(item=>item.Name));Assert.Same(selected,model.SelectedItem);
        Assert.True(model.CycleLibrarySort(ConsoleAction.NextPage));Assert.Equal("Nombre A–Z",shell.Preferences.LibrarySort);Assert.True(model.CycleLibrarySort(ConsoleAction.NextPage));Assert.Equal(new[]{"Zulu","Bravo","Alpha","Añadir juego"},model.CarouselItems.Select(item=>item.Name));Assert.Same(selected,model.SelectedItem);
        Assert.True(model.CycleLibrarySort(input.FromSimulatedGamepad("LB")));Assert.Same(selected,model.SelectedItem);Assert.True(model.CycleLibrarySort(input.FromSimulatedGamepad("RB")));
        model.Open(ConsoleView.Settings);Assert.False(model.CycleLibrarySort(ConsoleAction.PreviousPage));
        model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Display");
        Setting(model,"Separación entre carátulas").NumberValue=20;
        Setting(model,"Posición del carrusel").ChoiceValue="Abajo";
        await shell.SavePreferencesAsync();var restarted=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await restarted.InitializeAsync();
        Assert.Equal("Nombre Z–A",restarted.Preferences.LibrarySort);Assert.Equal(20,restarted.Preferences.CarouselSpacing);Assert.Equal("Abajo",restarted.Preferences.CarouselPosition);
        model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="AudioController");Assert.DoesNotContain(model.CurrentSettings,item=>item.Label=="Respuesta háptica");
        model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Controllers");Assert.Single(model.CurrentSettings,item=>item.Label=="Respuesta háptica");
    });

    [Fact] public void CarouselAndDetailsRemainSeparateAtTvSizesAndExtremes()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();Quiet(shell.Preferences);shell.Preferences.ReduceAnimations=true;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();using var model=Create(source,shell);
        foreach(var name in new[]{"Nombre muy largo de una aventura de prueba que ocupa varias líneas sin imagen disponible","Segundo juego","Tercer juego"})source.LibraryGames.Add(new LibraryGameItem(new Game{Name=name,Description=string.Concat(Enumerable.Repeat("Descripción larga de prueba. ",30))},new GameInstallation{IsInstalled=true}));
        await model.EnterAsync();
        model.Open(ConsoleView.Library);model.SetFocus(FocusedConsoleElement.GameCarousel);model.SelectedItem=model.CarouselItems[0];
        var view=new ConsoleShellView{DataContext=model};var window=new Window{Content=view,Width=1920,Height=1080,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try
        {
            window.Show();await Task.Delay(180);
            foreach(var position in new[]{"Arriba","Centro","Abajo"})foreach(var maximum in new[]{false,true})foreach(var spacing in new[]{0,20})foreach(var interfaceSize in maximum?new[]{"Normal","Grande","Pequeña"}:new[]{"Normal"})
            {
                model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Display");
                Setting(model,"Posición del carrusel").ChoiceValue=position;
                Setting(model,"Tamaño de carátulas").NumberValue=maximum?120:80;
                Setting(model,"Tamaño de carátula en foco").NumberValue=maximum?140:100;
                Setting(model,"Separación entre carátulas").NumberValue=spacing;
                model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Accessibility");
                model.CurrentSettings.Single(item=>item.Label=="Tamaño de interfaz").ChoiceValue=interfaceSize;
                await Task.Delay(80);
                foreach(var size in interfaceSize=="Normal"?new[]{new Size(1280,720),new Size(1920,1080),new Size(3840,2160)}:new[]{new Size(1920,1080)})
                {
                    view.Measure(size);view.Arrange(new Rect(size));view.UpdateLayout();await Task.Delay(30);view.UpdateLayout();
                    var design=(FrameworkElement)view.FindName("DesignSurface");var list=(ListBox)view.FindName("GameCarousel");
                    var selected=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(model.SelectedItem)!;
                    var card=Find<ConsoleGameCard>(selected)!;var artwork=card.TransformToAncestor(design).TransformBounds(new Rect(card.RenderSize));
                    var details=(ConsoleGameDetails)view.FindName("GameDetailsPanel");var info=(FrameworkElement)details.FindName("GameInformationBlock");
                    var infoBounds=info.TransformToAncestor(design).TransformBounds(new Rect(info.RenderSize));
                    Assert.True(artwork.Top>=138,$"{position}: cover top {artwork.Top}");Assert.True(artwork.Bottom<=998,$"{position}: cover bottom {artwork.Bottom}");
                    Assert.True(position=="Abajo"?infoBounds.Bottom+8<=artwork.Top:artwork.Bottom+8<=infoBounds.Top,$"{position}/{maximum}: cover={artwork}, info={infoBounds}");
                    if(position=="Centro")Assert.InRange((artwork.Top+artwork.Bottom)/2,539,541);
                    var adjacent=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(model.CarouselItems[1])!;var next=Find<ConsoleGameCard>(adjacent)!;
                    Assert.True(artwork.Right-.5<=next.TransformToAncestor(design).TransformBounds(new Rect(next.RenderSize)).Left);
                    var drawing=new DrawingVisual();using(var context=drawing.RenderOpen())context.DrawRectangle(new VisualBrush(design),null,new Rect(size));
                    var bitmap=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(drawing);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    Directory.CreateDirectory(Output);using var file=File.Create(Path.Combine(Output,$"{position}-{maximum}-{spacing}-{interfaceSize}-{size.Width}.png"));encoder.Save(file);
                }
            }
        }
        finally{window.Close();}
    });
    [Fact] public void BottomAndSideNavigationFollowTheVisibleLayout()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();Quiet(shell.Preferences);shell.Preferences.ReduceAnimations=true;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();using var model=Create(source,shell);
        for(var i=0;i<5;i++)source.LibraryGames.Add(new LibraryGameItem(new Game{Name="Juego "+i},new GameInstallation{IsInstalled=true}));await model.EnterAsync();model.Open(ConsoleView.Library);
        var view=new ConsoleShellView{DataContext=model};var window=new Window{Content=view,Width=1920,Height=1080,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try {
            window.Show();await Task.Delay(150);model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Display");
            Setting(model,"Posición del carrusel").ChoiceValue="Abajo";
            model.SetFocus(FocusedConsoleElement.TopSettings);
            foreach(var expected in new[]{FocusedConsoleElement.ActionPlay,FocusedConsoleElement.GameCarousel}){Assert.True(model.NavigateFocus(ConsoleAction.Down));view.ApplyFocus(model);await Task.Delay(20);Assert.Equal(expected,model.FocusedConsoleElement);Assert.True(expected==FocusedConsoleElement.GameCarousel?view.IsCarouselFocused:view.IsActionsFocused);}
            foreach(var expected in new[]{FocusedConsoleElement.ActionPlay,FocusedConsoleElement.TopCloud}){Assert.True(model.NavigateFocus(ConsoleAction.Up));view.ApplyFocus(model);await Task.Delay(20);Assert.Equal(model.IsCloudInteractive?expected:expected==FocusedConsoleElement.TopCloud?FocusedConsoleElement.TopControllers:expected,model.FocusedConsoleElement);}
            foreach(var side in new[]{"Izquierda","Derecha"})foreach(var scale in new[]{100,140})foreach(var spacing in new[]{0,20})foreach(var interfaceSize in new[]{"Normal","Grande"}) {
                model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Accessibility");model.CurrentSettings.Single(item=>item.Label=="Tamaño de interfaz").ChoiceValue=interfaceSize;model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Display");
                Setting(model,"Posición del carrusel").ChoiceValue=side;
                Setting(model,"Tamaño de carátulas").NumberValue=120;
                Setting(model,"Tamaño de carátula en foco").NumberValue=scale;
                Setting(model,"Separación entre carátulas").NumberValue=spacing;
                model.SetFocus(FocusedConsoleElement.GameCarousel);model.SelectedItem=model.CarouselItems[0];view.ApplyFocus(model);await Task.Delay(80);
                for(var i=0;i<11;i++){Assert.True(model.NavigateFocus(ConsoleAction.Down));view.ApplyFocus(model);view.UpdateLayout();await Task.Delay(20);Assert.Same(model.CarouselItems[(i+1)%model.CarouselItems.Count],model.SelectedItem);Assert.Same(model.SelectedItem,model.DisplayedItem);}
                for(var i=0;i<11;i++){Assert.True(model.NavigateFocus(ConsoleAction.Up));view.ApplyFocus(model);view.UpdateLayout();await Task.Delay(20);}Assert.Same(model.CarouselItems[0],model.SelectedItem);
                foreach(var size in interfaceSize=="Normal"?new[]{new Size(1280,720),new Size(1920,1080),new Size(3840,2160)}:new[]{new Size(1920,1080)}) {
                    view.Measure(size);view.Arrange(new Rect(size));view.UpdateLayout();await Task.Delay(30);
                    var design=(FrameworkElement)view.FindName("DesignSurface");var list=(ListBox)view.FindName("GameCarousel");var container=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(model.SelectedItem)!;var card=Find<ConsoleGameCard>(container)!;var rect=card.TransformToAncestor(design).TransformBounds(new Rect(card.RenderSize));
                    Assert.InRange(rect.Top,138,998);Assert.InRange(rect.Bottom,138,998);
                    var details=(ConsoleGameDetails)view.FindName("GameDetailsPanel");var info=(FrameworkElement)details.FindName("GameInformationBlock");var infoRect=info.TransformToAncestor(design).TransformBounds(new Rect(info.RenderSize));Assert.True(side=="Izquierda"?rect.Right<=infoRect.Left:infoRect.Right<=rect.Left);
                    var drawing=new DrawingVisual();using(var context=drawing.RenderOpen())context.DrawRectangle(new VisualBrush(design),null,new Rect(size));var bitmap=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(drawing);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));Directory.CreateDirectory(Output);using var file=File.Create(Path.Combine(Output,$"{side}-{scale}-{spacing}-{interfaceSize}-{size.Width}.png"));encoder.Save(file);
                }
            }
            model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="AudioController");Assert.DoesNotContain(model.CurrentSettings,item=>item.Label.StartsWith("Probar")||item.Label=="Restaurar sonido");Assert.Equal("CAMBIAR",model.CurrentSettings.Single(item=>item.Label=="Sonido personalizado").ActionText);
            var ambientPath=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../assets/Console/Audio/ambient-loop.wav"));Assert.True(await model.SetCustomAmbientSoundAsync(ambientPath));Assert.Equal("RESTAURAR",model.CurrentSettings.Single(item=>item.Label=="Sonido personalizado").ActionText);model.CurrentSettings.Single(item=>item.Label=="Sonido personalizado").ActionCommand!.Execute(null);for(var attempt=0;attempt<100&&model.CurrentSettings.Single(item=>item.Label=="Sonido personalizado").ActionText!="CAMBIAR";attempt++)await Task.Delay(20);Assert.Equal("CAMBIAR",model.CurrentSettings.Single(item=>item.Label=="Sonido personalizado").ActionText);
            model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Display");Assert.DoesNotContain(model.CurrentSettings,item=>item.Label is "Imagen personalizada" or "Restaurar imagen");foreach(var intensity in new[]{25,100}){Setting(model,"Intensidad del fondo").NumberValue=intensity;view.UpdateLayout();await Task.Delay(20);Assert.Equal(intensity/100d,((Image)view.FindName("AmbientMainArtwork")).Opacity,3);Assert.Equal(intensity/100d,((Image)view.FindName("FullscreenCoverArtwork")).Opacity,3);}
            shell.Preferences.ReduceAnimations=false;Setting(model,"Tamaño de carátulas").NumberValue=100;model.SetFocus(FocusedConsoleElement.GameCarousel);view.ApplyFocus(model);await Task.Delay(180);
            var starting=model.CarouselItems.IndexOf(model.SelectedItem!);for(var i=0;i<12;i++){model.NavigateFocus(ConsoleAction.Down);view.ApplyFocus(model);await Task.Delay(25);Assert.Same(model.CarouselItems[(starting+i+1)%model.CarouselItems.Count],model.SelectedItem);}await Task.Delay(250);view.UpdateLayout();
            var animatedList=(ListBox)view.FindName("GameCarousel");var animatedContainer=(ListBoxItem)animatedList.ItemContainerGenerator.ContainerFromItem(model.SelectedItem)!;var animatedCard=Find<ConsoleGameCard>(animatedContainer)!;var animatedBounds=animatedCard.TransformToAncestor(animatedList).TransformBounds(new Rect(animatedCard.RenderSize));Assert.InRange((animatedBounds.Top+animatedBounds.Bottom)/2,animatedList.ActualHeight/2-1,animatedList.ActualHeight/2+1);
        }finally{window.Close();}
    });
    [Fact] public void GameFocusAndIndependentNoticesStayCoherent()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();Quiet(shell.Preferences);shell.Preferences.ReduceAnimations=true;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);typeof(MainViewModel).GetProperty(nameof(MainViewModel.GoogleDriveStatus))!.SetValue(source,new GoogleDriveAccountStatus(GoogleDriveConnectionState.Connected,"Correcto"));source.LibraryGames.Clear();using var model=Create(source,shell);
        for(var i=0;i<3;i++)source.LibraryGames.Add(new LibraryGameItem(new Game{Name="Juego "+i},new GameInstallation{IsInstalled=true}));await model.EnterAsync();Assert.True(model.IsSyncToastVisible);Assert.Equal("Todo sincronizado",model.CloudStatus);
        var view=new ConsoleShellView{DataContext=model};var window=new Window{Content=view,Width=1920,Height=1080,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try {
            window.Show();await Task.Delay(120);model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Display");
            foreach(var position in new[]{"Arriba","Abajo","Izquierda","Derecha"})foreach(var spacing in new[]{0,20}){
                Setting(model,"Posición del carrusel").ChoiceValue=position;Setting(model,"Separación entre carátulas").NumberValue=spacing;Setting(model,"Tamaño de carátula en foco").NumberValue=140;
                double? width=null;
                foreach(var focus in new[]{FocusedConsoleElement.GameCarousel,FocusedConsoleElement.ActionPlay,FocusedConsoleElement.ActionMore,FocusedConsoleElement.GameCarousel}){
                    model.SetFocus(focus);view.ApplyFocus(model);await Task.Delay(30);view.UpdateLayout();var list=(ListBox)view.FindName("GameCarousel");var selected=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(model.SelectedItem)!;var card=Find<ConsoleGameCard>(selected)!;var bounds=card.TransformToAncestor(list).TransformBounds(new Rect(card.RenderSize));width??=bounds.Width;Assert.Equal(width.Value,bounds.Width,2);Assert.True(model.SelectedItem!.IsFocusedSelection);Assert.Equal(1.4,model.EffectiveFocusedCoverScale,3);if(position=="Abajo"&&spacing==0&&focus==FocusedConsoleElement.ActionMore)CaptureDesign(view,"focus-game-actions.png");
                }
                model.SetFocus(FocusedConsoleElement.TopSettings);view.ApplyFocus(model);await Task.Delay(30);view.UpdateLayout();Assert.All(model.CarouselItems,item=>Assert.False(item.IsFocusedSelection));Assert.Equal(1,model.EffectiveFocusedCoverScale);if(position=="Abajo"&&spacing==0)CaptureDesign(view,"focus-header-normal.png");
                if(position is "Arriba" or "Abajo") {var list=(ListBox)view.FindName("GameCarousel");var a=Find<ConsoleGameCard>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0))!;var b=Find<ConsoleGameCard>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1))!;var ra=a.TransformToAncestor(list).TransformBounds(new Rect(a.RenderSize));var rb=b.TransformToAncestor(list).TransformBounds(new Rect(b.RenderSize));Assert.Equal((double)spacing,rb.Left-ra.Right,2);}
            }
            model.SetFocus(FocusedConsoleElement.GameCarousel);view.ApplyFocus(model);model.CycleLibrarySort(ConsoleAction.NextPage);await Task.Delay(30);view.UpdateLayout();Assert.True(model.HasInputDeviceNotice);Assert.True(model.HasOrderNotice);
            var notice=(FrameworkElement)view.FindName("OrderNotice");var input=view.FindName("InputNotice") as FrameworkElement;Assert.NotNull(input);var design=(FrameworkElement)view.FindName("DesignSurface");var nr=notice.TransformToAncestor(design).TransformBounds(new Rect(notice.RenderSize));var ir=input!.TransformToAncestor(design).TransformBounds(new Rect(input.RenderSize));Assert.True(nr.Top>=ir.Bottom+8);model.ShowSyncToast();view.UpdateLayout();var topBar=(FrameworkElement)view.FindName("TopBar");var toast=(FrameworkElement)topBar.FindName("SyncStatusToast");Assert.True(toast.ActualHeight>20);CaptureDesign(view,"simultaneous-notices.png");
            await Task.Delay(4200);Assert.True(model.IsSyncToastVisible);await Task.Delay(3100);Assert.False(model.IsSyncToastVisible);
            source.CloudGames.Add(new GameCloudStatus(Guid.NewGuid(),"Juego","","","error de sincronización","","Error",false,false,false,false,null,null,default,default));Assert.True(model.IsSyncToastVisible);await Task.Delay(4200);Assert.True(model.IsSyncToastVisible);
            source.CloudGames.Clear();Assert.True(model.IsSyncToastVisible);Assert.Equal("Todo sincronizado",model.CloudStatus);await Task.Delay(4200);Assert.True(model.IsSyncToastVisible);await Task.Delay(3100);Assert.False(model.IsSyncToastVisible);
        }finally{window.Close();}
    });
    private static void CaptureDesign(ConsoleShellView view,string name)
    {
        view.UpdateLayout();var design=(FrameworkElement)view.FindName("DesignSurface");var bitmap=new RenderTargetBitmap(1920,1080,96,96,PixelFormats.Pbgra32);bitmap.Render(design);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));Directory.CreateDirectory(Output);using var file=File.Create(Path.Combine(Output,name));encoder.Save(file);
    }
    [Fact] public void FavoritesDetailsAndGreenCloudHaveReachableNavigation()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();Quiet(shell.Preferences);shell.Preferences.ReduceAnimations=true;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);typeof(MainViewModel).GetProperty(nameof(MainViewModel.GoogleDriveStatus))!.SetValue(source,new GoogleDriveAccountStatus(GoogleDriveConnectionState.Connected,"Correcto"));source.LibraryGames.Clear();using var model=Create(source,shell);
        var a=new Game{Name="Alpha",IsFavorite=true};var b=new Game{Name="Bravo"};source.LibraryGames.Add(new LibraryGameItem(a,new GameInstallation{IsInstalled=true}));source.LibraryGames.Add(new LibraryGameItem(b,new GameInstallation{IsInstalled=true}));await model.EnterAsync();model.Open(ConsoleView.Library);model.SetFocus(FocusedConsoleElement.GameCarousel);
        var view=new ConsoleShellView{DataContext=model};var window=new Window{Content=view,Width=1920,Height=1080,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try{
            window.Show();await Task.Delay(100);var top=(ConsoleTopBar)view.FindName("TopBar");var cloud=top.CloudButton;Assert.False(cloud.IsEnabled);Assert.False(cloud.Focusable);model.NavigateFocus(ConsoleAction.Up);Assert.NotEqual(FocusedConsoleElement.TopCloud,model.FocusedConsoleElement);
            source.CloudGames.Add(new GameCloudStatus(Guid.NewGuid(),"Alpha","","","Error","","Error",false,false,false,false,null,null,default,default));Assert.True(cloud.IsEnabled);model.SetFocus(FocusedConsoleElement.GameCarousel);model.NavigateFocus(ConsoleAction.Up);Assert.Equal(FocusedConsoleElement.ActionPlay,model.FocusedConsoleElement);model.NavigateFocus(ConsoleAction.Up);Assert.Equal(FocusedConsoleElement.TopCloud,model.FocusedConsoleElement);source.CloudGames.Clear();Assert.NotEqual(FocusedConsoleElement.TopCloud,model.FocusedConsoleElement);
            model.SetFocus(FocusedConsoleElement.GameCarousel);model.SelectedItem=model.CarouselItems.Single(item=>item.Game?.Game.Id==b.Id);Assert.True(model.CycleLibrarySort(ConsoleAction.NextPage));Assert.Equal("Favoritos",shell.Preferences.LibrarySort);Assert.Single(model.CarouselItems);Assert.True(model.SelectedItem!.IsFavorite);Assert.True(model.CycleLibrarySort(ConsoleAction.NextPage));Assert.Equal(b.Id,model.SelectedItem!.Game!.Game.Id);
            model.SelectedItem=model.CarouselItems.Single(item=>item.Game?.Game.Id==a.Id);model.ToggleGameActionsCommand.Execute(null);Assert.True(model.IsDetails);view.UpdateLayout();Assert.Equal(6,view.DetailsActionCount);Assert.Equal("Quitar de favoritos",model.FavoriteActionText);
            var nav=new ConsoleFullNavigation();nav.Reset(ConsoleView.Details);for(var i=0;i<view.DetailsActionCount;i++){Assert.Equal(i,nav.Index);nav.Move(ConsoleAction.Right,view.DetailsActionCount);}Assert.Equal(0,nav.Index);
            model.Open(ConsoleView.Library);model.SetFocus(FocusedConsoleElement.GameCarousel);model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="LibraryMultimedia");model.CurrentSettings.Single(item=>item.Label=="Orden de juegos").ChoiceValue="Favoritos";var favorite=source.LibraryGames.Single(item=>item.Game.Id==a.Id);model.UpdateFavoriteState(favorite,false);Assert.True(model.IsFavoritesEmpty);Assert.Empty(model.CarouselItems);model.UpdateFavoriteState(favorite,true);Assert.Single(model.CarouselItems);model.UpdateFavoriteState(favorite,false);Assert.Empty(model.CarouselItems);Assert.False(model.IsLibraryEmpty);model.CycleLibrarySort(ConsoleAction.NextPage);Assert.Equal(3,model.CarouselItems.Count);
            model.CopiesCommand.Execute(null);Assert.True(model.IsCopies);view.UpdateLayout();var header=(FrameworkElement)view.FindName("CopiesHeaderActions");Assert.NotNull(header);nav.Reset(ConsoleView.Copies);nav.Move(ConsoleAction.Up,2);nav.Move(ConsoleAction.Right,2);Assert.Equal(1,nav.Index);Assert.True(view.ActivateSecondary(nav,model));Assert.True(model.IsActivity);model.Back();Assert.True(model.IsCopies);
            model.Open(ConsoleView.QuickMenu);view.UpdateLayout();var menu=(FrameworkElement)view.FindName("QuickMenuPanel");Assert.NotNull(menu);CaptureDesign(view,"quick-menu-simplified.png");
        }finally{window.Close();}
    });
    [Fact] public void ActualWindowRoutesYMoreAndXWithoutChangingTheSelectedGame()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();Quiet(shell.Preferences);shell.Preferences.ReduceAnimations=true;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();source.LibraryGames.Add(new LibraryGameItem(new Game{Name="Juego con título largo para comprobar las acciones",IsFavorite=true},new GameInstallation{IsInstalled=true}));
        var paths=new AppPaths(true,explicitDataRoot:Path.Combine(Output,"input-profile"));
        var window=new ConsoleShellWindow(source,shell,new ConsoleNavigationService(),new ConsoleInputService(),new SimulatedGamepadInputProvider(),paths,_=>throw new InvalidOperationException("No lanzar juegos durante la prueba"),()=>{},()=>{},()=>{},new ConsoleMonitorBounds(-8000,0,-6080,1080),new ConsoleOverlayOwnershipCoordinator());
        var content=window.Content;window.Content=null;var host=new Window{Content=content,Width=1920,Height=1080,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try
        {
            host.Show();await Task.Delay(50);
            await window.ViewModel.EnterAsync();window.ViewModel.Open(ConsoleView.Library);window.ViewModel.SetFocus(FocusedConsoleElement.GameCarousel);
            var route=typeof(ConsoleShellWindow).GetMethod("HandleAction",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            route.Invoke(window,[ConsoleAction.Search]);Assert.True(window.ViewModel.IsSearch);route.Invoke(window,[ConsoleAction.Back]);Assert.True(window.ViewModel.IsLibrary);route.Invoke(window,[ConsoleAction.Details]);Assert.True(window.ViewModel.IsDetails);Assert.Equal(Visibility.Visible,((FrameworkElement)((ConsoleShellView)window.FindName("ShellView")).FindName("DetailsFavoriteIndicator")).Visibility);var selected=window.ViewModel.DisplayedGame!.Game.Id;
            var view=(ConsoleShellView)window.FindName("ShellView");
            foreach(var size in new[]{(1280,720),(1920,1080),(3840,2160)})
            {
                view.Measure(new Size(size.Item1,size.Item2));view.Arrange(new Rect(0,0,size.Item1,size.Item2));view.UpdateLayout();Assert.Equal(6,view.DetailsActionCount);
                var actions=(FrameworkElement)view.FindName("DetailsActions");var design=(FrameworkElement)view.FindName("DesignSurface");var bounds=actions.TransformToAncestor(design).TransformBounds(new Rect(actions.RenderSize));Assert.True(bounds.Bottom<=1080);CaptureDesign(view,$"game-details-{size.Item1}.png");
            }
            route.Invoke(window,[ConsoleAction.Back]);Assert.True(window.ViewModel.IsLibrary);window.ViewModel.SetFocus(FocusedConsoleElement.ActionMore);route.Invoke(window,[ConsoleAction.Accept]);Assert.True(window.ViewModel.IsDetails);Assert.Equal(selected,window.ViewModel.DisplayedGame!.Game.Id);
            route.Invoke(window,[ConsoleAction.Copies]);Assert.True(window.ViewModel.IsCopies);route.Invoke(window,[ConsoleAction.Back]);Assert.True(window.ViewModel.IsLibrary);
            foreach(var side in new[]{"Izquierda","Derecha"})
            {
                window.ViewModel.SelectedSettingsCategory=window.ViewModel.SettingsCategories.Single(category=>category.Key=="LibraryMultimedia");Setting(window.ViewModel,"Posición del carrusel").ChoiceValue=side;
                window.ViewModel.SetFocus(FocusedConsoleElement.TopSettings);route.Invoke(window,[ConsoleAction.Down]);Assert.Equal(FocusedConsoleElement.GameCarousel,window.ViewModel.FocusedConsoleElement);var game=window.ViewModel.SelectedItem;
                route.Invoke(window,[ConsoleAction.Down]);route.Invoke(window,[ConsoleAction.Up]);Assert.Same(game,window.ViewModel.SelectedItem);
                foreach(var expected in new[]{FocusedConsoleElement.ActionPlay,FocusedConsoleElement.ActionMore}){route.Invoke(window,[ConsoleAction.Right]);Assert.Equal(expected,window.ViewModel.FocusedConsoleElement);Assert.True(window.ViewModel.IsGameCardExpanded);Assert.Same(game,window.ViewModel.SelectedItem);}
                route.Invoke(window,[ConsoleAction.Left]);route.Invoke(window,[ConsoleAction.Left]);Assert.Equal(FocusedConsoleElement.GameCarousel,window.ViewModel.FocusedConsoleElement);
            }
            host.Activate();host.Focus();window.ViewModel.Open(ConsoleView.Settings);await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);var options=(ListBox)view.FindName("SettingsOptionsList");Assert.Equal(-1,options.SelectedIndex);Assert.False(options.IsKeyboardFocusWithin);route.Invoke(window,[ConsoleAction.Right]);await Task.Delay(40);Assert.Equal(0,options.SelectedIndex);Assert.True(options.IsKeyboardFocusWithin);route.Invoke(window,[ConsoleAction.Left]);await Task.Delay(40);Assert.Equal(-1,options.SelectedIndex);route.Invoke(window,[ConsoleAction.Back]);
            window.ViewModel.SelectedSettingsCategory=window.ViewModel.SettingsCategories.Single(category=>category.Key=="LibraryMultimedia");
            foreach(var position in new[]{"Arriba","Centro","Abajo","Izquierda","Derecha"})foreach(var size in new[]{80,120})foreach(var enabled in new[]{false,true})
            {
                Setting(window.ViewModel,"Posición del carrusel").ChoiceValue=position;Setting(window.ViewModel,"Tamaño de carátulas").NumberValue=size;Setting(window.ViewModel,"Mostrar título").BoolValue=enabled;view.UpdateLayout();await Task.Delay(10);
                var list=(ListBox)view.FindName("GameCarousel");var card=Find<ConsoleGameCard>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0))!;Assert.Equal(enabled?Visibility.Visible:Visibility.Collapsed,((FrameworkElement)card.FindName("CoverTitle")).Visibility);
                var reopened=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await reopened.InitializeAsync();Assert.Equal(enabled,reopened.Preferences.ShowGameTitle);
            }
            window.ViewModel.Open(ConsoleView.Library);window.ViewModel.SetFocus(FocusedConsoleElement.GameCarousel);route.Invoke(window,[ConsoleAction.Details]);
            var fake=System.Reflection.DispatchProxy.Create<ILibraryService,FavoriteWriteProbe>();var probe=(FavoriteWriteProbe)fake;typeof(MainViewModel).GetField("library",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(source,fake);
            var uiThread=Environment.CurrentManagedThreadId;var details=(ConsoleGameDetails)view.FindName("GameDetailsPanel");
            try
            {
                window.ViewModel.ToggleFavoriteCommand.Execute(null);Assert.False(window.ViewModel.IsDisplayedFavorite);Assert.Equal("Favorito",window.ViewModel.FavoriteActionText);view.UpdateLayout();Assert.Equal(Visibility.Collapsed,((FrameworkElement)details.FindName("FavoriteIndicator")).Visibility);
                Assert.NotEqual(uiThread,await probe.Started.Task.WaitAsync(TimeSpan.FromSeconds(3)));var heartbeat=false;await view.Dispatcher.InvokeAsync(()=>heartbeat=true);Assert.True(heartbeat);Assert.True(window.ViewModel.IsDetails);
            }finally{probe.Release.Set();}
            await Task.Delay(40);window.ViewModel.ToggleFavoriteCommand.Execute(null);Assert.True(window.ViewModel.IsDisplayedFavorite);view.UpdateLayout();Assert.Equal(Visibility.Visible,((FrameworkElement)details.FindName("FavoriteIndicator")).Visibility);await Task.Delay(40);Assert.Equal(new[]{false,true},probe.Values.ToArray());
            Assert.Equal(((FrameworkElement)details.FindName("MoreButton")).ActualHeight,((FrameworkElement)details.FindName("FavoriteIndicator")).ActualHeight);
            route.Invoke(window,[ConsoleAction.Menu]);Assert.True(window.ViewModel.IsQuickMenu);view.UpdateLayout();var menu=(DependencyObject)view.FindName("QuickMenuPanel");var labels=Descendants<Button>(menu).Select(button=>button.Content?.ToString()).ToArray();
            foreach(var removed in new[]{"BIBLIOTECA","JUEGOS RECIENTES","FAVORITOS","ACTIVIDAD DE SINCRONIZACIÓN","COPIAS Y CONFLICTOS","AJUSTES COMPLETOS"})Assert.DoesNotContain(removed,labels);
            Assert.DoesNotContain(Descendants<CheckBox>(menu),box=>box.Content?.ToString()=="Reducir animaciones");
            route.Invoke(window,[ConsoleAction.Back]);window.ViewModel.Open(ConsoleView.Library);
            Assert.Equal(new[]{"General","Display","LibraryMultimedia","Osd","AudioController","Controllers","Cloud","Accessibility","SystemAbout"},window.ViewModel.SettingsCategories.Select(item=>item.Key));
            foreach(var resolution in new[]{new Size(1920,1080),new Size(3840,2160)})
            {
                host.Width=resolution.Width;host.Height=resolution.Height;view.UpdateLayout();
                foreach(var returnFocus in new[]{FocusedConsoleElement.GameCarousel,FocusedConsoleElement.ActionPlay,FocusedConsoleElement.ActionMore})
                {
                    window.ViewModel.SetFocus(returnFocus);route.Invoke(window,[ConsoleAction.Menu]);await Task.Delay(180);view.UpdateLayout();Assert.Equal(10,view.QuickMenuActionCount);
                    var visited=new List<System.Windows.IInputElement?>();var scroll=(ScrollViewer)view.FindName("QuickMenuScroller");
                    for(var i=0;i<view.QuickMenuActionCount;i++)
                    {
                        await Task.Delay(180);view.UpdateLayout();var focused=System.Windows.Input.Keyboard.FocusedElement;Assert.NotNull(focused);visited.Add(focused);
                        var control=Assert.IsAssignableFrom<FrameworkElement>(focused);var bounds=control.TransformToAncestor(scroll).TransformBounds(new Rect(control.RenderSize));Assert.True(bounds.Top>=-1&&bounds.Bottom<=scroll.ActualHeight+1,$"Quick menu control clipped: {bounds}, viewport {scroll.ActualHeight}");
                        if(i<view.QuickMenuActionCount-1)route.Invoke(window,[ConsoleAction.Down]);
                    }
                    Assert.Equal(view.QuickMenuActionCount,visited.Distinct().Count());
                    for(var i=visited.Count-2;i>=0;i--){route.Invoke(window,[ConsoleAction.Up]);await Task.Delay(180);Assert.Same(visited[i],System.Windows.Input.Keyboard.FocusedElement);}
                    CaptureDesign(view,$"quick-menu-console-{resolution.Width}.png");route.Invoke(window,[ConsoleAction.Back]);Assert.True(window.ViewModel.IsLibrary);Assert.Equal(returnFocus,window.ViewModel.FocusedConsoleElement);
                }
            }
            window.ViewModel.Open(ConsoleView.Settings);await Task.Delay(40);
            window.ViewModel.SelectedSettingsCategory=window.ViewModel.SettingsCategories.Single(category=>category.Key=="Display");
            Assert.Equal(new[]{"Tema","Mostrar reloj","Formato de 24 horas"},window.ViewModel.CurrentSettings.Select(item=>item.Label));
            window.ViewModel.SelectedSettingsCategory=window.ViewModel.SettingsCategories.Single(category=>category.Key=="LibraryMultimedia");
            Assert.Equal("BIBLIOTECA Y PRESENTACIÓN",window.ViewModel.SelectedSettingsCategory.Title);
            Assert.Equal(new[]{"BIBLIOTECA","PRESENTACIÓN"},window.ViewModel.CurrentSettings.Where(item=>item.HasSectionHeading).Select(item=>item.SectionHeading));
            Assert.Equal(12,window.ViewModel.CurrentSettings.Count);
            window.ViewModel.SelectedSettingsCategory=window.ViewModel.SettingsCategories.Single(category=>category.Key=="Accessibility");
            Assert.DoesNotContain(window.ViewModel.CurrentSettings,item=>item.Label=="Posición del carrusel");
            window.ViewModel.SelectedSettingsCategory=window.ViewModel.SettingsCategories.Single(category=>category.Key=="Cloud");
            view.ConsoleScraperSettings.DataContext=new ScraperFixture();view.UpdateLayout();await Task.Delay(40);
            var scraperNavigation=(ConsoleFullNavigation)typeof(ConsoleShellWindow).GetField("secondaryNavigation",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
            window.ViewModel.SetControllerPresentationForValidation(true);
            scraperNavigation.Restore(ConsoleNavigationSurface.SettingsActions,0);view.ApplySecondaryFocus(scraperNavigation,window.ViewModel);
            route.Invoke(window,[ConsoleAction.Down]);Assert.Equal("Steam",((TextBlock)((StackPanel)((Grid)((Button)System.Windows.Input.Keyboard.FocusedElement).Content).Children[0]).Children[0]).Text);
            route.Invoke(window,[ConsoleAction.Down]);Assert.Same(view.ConsoleScraperSettings.FindName("TheGamesDbExpander"),System.Windows.Input.Keyboard.FocusedElement);
            route.Invoke(window,[ConsoleAction.Accept]);view.UpdateLayout();
            var edit=(Button)System.Windows.Input.Keyboard.FocusedElement;Assert.Equal("Editar clave",edit.Content);
            var password=(PasswordBox)view.ConsoleScraperSettings.FindName("TheGamesDbHiddenKey");
            route.Invoke(window,[ConsoleAction.Accept]);var editor=(ConsoleGameEditorOverlay)window.FindName("ConsoleEditor");await Task.Delay(30);Assert.True(editor.IsKeyboardOpen);
            ((TextBox)editor.FindName("KeyboardText")).Text="isolated-key";route.Invoke(window,[ConsoleAction.Back]);await Task.Delay(30);
            Assert.Same(edit,System.Windows.Input.Keyboard.FocusedElement);Assert.NotEqual("isolated-key",password.Password);
            route.Invoke(window,[ConsoleAction.Accept]);await Task.Delay(30);var keys=(ListBox)editor.FindName("KeyboardKeys");keys.SelectedIndex=keys.Items.Count-2;editor.HandleAction(ConsoleAction.Accept);await Task.Delay(30);Assert.Same(edit,System.Windows.Input.Keyboard.FocusedElement);
            var scraperScroll=(ScrollViewer)view.FindName("ConsoleScrapersPanel");
            Assert.Equal(new[]{"General","Display","LibraryMultimedia","Osd","AudioController","Controllers","Cloud","Accessibility","SystemAbout"},window.ViewModel.SettingsCategories.Select(item=>item.Key));
            foreach(var resolution in new[]{new Size(1920,1080),new Size(3840,2160)})
            {
                view.Measure(resolution);view.Arrange(new Rect(resolution));view.UpdateLayout();
                foreach(var provider in new[]{"TheGamesDbExpander","SteamGridDbExpander"})
                {
                    view.CloseScraperProvider();scraperNavigation.Restore(ConsoleNavigationSurface.SettingsActions,provider=="TheGamesDbExpander"?2:3);view.ApplySecondaryFocus(scraperNavigation,window.ViewModel);route.Invoke(window,[ConsoleAction.Accept]);view.UpdateLayout();
                    Assert.Single(new[]{"TheGamesDbExpander","SteamGridDbExpander"}.Select(name=>(Expander)view.ConsoleScraperSettings.FindName(name)),value=>value.IsExpanded);
                    foreach(var expected in new[]{"Editar clave","Validar conexión","Mostrar clave","Eliminar clave"})
                    {
                        await Task.Delay(180);view.UpdateLayout();var button=(Button)System.Windows.Input.Keyboard.FocusedElement;Assert.Equal(expected,button.Content);
                        var top=button.TranslatePoint(new Point(),scraperScroll).Y;Assert.InRange(top,0,scraperScroll.ViewportHeight-button.ActualHeight+1);
                        if(expected!="Eliminar clave")route.Invoke(window,[ConsoleAction.Down]);
                    }
                    CaptureDesign(view,$"scrapers-expanded-{provider}-{resolution.Width}.png");
                    for(var repeat=0;repeat<8;repeat++){route.Invoke(window,[ConsoleAction.Up]);route.Invoke(window,[ConsoleAction.Down]);}
                    await Task.Delay(180);view.UpdateLayout();Assert.Equal("Eliminar clave",((Button)System.Windows.Input.Keyboard.FocusedElement).Content);
                    route.Invoke(window,[ConsoleAction.Back]);await Task.Delay(40);Assert.Equal(ConsoleNavigationSurface.SettingsTabs,scraperNavigation.Surface);Assert.False(((Expander)view.ConsoleScraperSettings.FindName(provider)).IsExpanded);
                    for(var actionIndex=0;actionIndex<4;actionIndex++){scraperNavigation.Restore(ConsoleNavigationSurface.SettingsActions,provider=="TheGamesDbExpander"?2:3);view.ApplySecondaryFocus(scraperNavigation,window.ViewModel);route.Invoke(window,[ConsoleAction.Accept]);for(var step=0;step<actionIndex;step++)route.Invoke(window,[ConsoleAction.Down]);route.Invoke(window,[ConsoleAction.Back]);await Task.Delay(40);Assert.Equal(ConsoleNavigationSurface.SettingsTabs,scraperNavigation.Surface);Assert.True(((ListBox)view.FindName("SettingsCategoryList")).IsKeyboardFocusWithin);}
                }
                CaptureDesign(view,$"scrapers-vertical-{resolution.Width}.png");
            }
            Assert.Equal(new[]{"General","Display","LibraryMultimedia","Osd","AudioController","Controllers","Cloud","Accessibility","SystemAbout"},window.ViewModel.SettingsCategories.Select(item=>item.Key));
            foreach(var resolution in new[]{new Size(1920,1080),new Size(3840,2160)})
            {
                view.Measure(resolution);view.Arrange(new Rect(resolution));view.UpdateLayout();
                Assert.DoesNotContain(Descendants<ScrollViewer>((DependencyObject)scraperScroll.Content),scroll=>scroll.IsVisible&&scroll.ScrollableHeight>0);
                scraperNavigation.Restore(ConsoleNavigationSurface.SettingsOptions,0);view.ApplySecondaryFocus(scraperNavigation,window.ViewModel);await Task.Delay(200);
                for(var step=0;step<7;step++)
                {
                    view.UpdateLayout();var focused=(FrameworkElement)System.Windows.Input.Keyboard.FocusedElement;var top=focused.TranslatePoint(new Point(),scraperScroll).Y;
                    Assert.InRange(top,0,scraperScroll.ViewportHeight-focused.ActualHeight+1);
                    if(step<6){route.Invoke(window,[ConsoleAction.Down]);await Task.Delay(200);}
                }
                for(var step=0;step<6;step++){route.Invoke(window,[ConsoleAction.Up]);await Task.Delay(200);view.UpdateLayout();var focused=(FrameworkElement)System.Windows.Input.Keyboard.FocusedElement;var top=focused.TranslatePoint(new Point(),scraperScroll).Y;Assert.InRange(top,0,scraperScroll.ViewportHeight-focused.ActualHeight+1);}
                Assert.Equal(ConsoleNavigationSurface.SettingsOptions,scraperNavigation.Surface);Assert.Equal(0,scraperNavigation.Index);
                route.Invoke(window,[ConsoleAction.Up]);await Task.Delay(40);Assert.Equal(0,scraperScroll.VerticalOffset);CaptureDesign(view,$"cloud-single-scroll-{resolution.Width}.png");
            }
            foreach(var category in window.ViewModel.SettingsCategories)
            {
                window.ViewModel.SelectedSettingsCategory=category;scraperNavigation.Restore(ConsoleNavigationSurface.SettingsOptions,0);view.ApplySecondaryFocus(scraperNavigation,window.ViewModel);await Task.Delay(40);
                route.Invoke(window,[ConsoleAction.Back]);await Task.Delay(40);Assert.True(window.ViewModel.IsSettings);Assert.Equal(ConsoleNavigationSurface.SettingsTabs,scraperNavigation.Surface);Assert.True(((ListBox)view.FindName("SettingsCategoryList")).IsKeyboardFocusWithin);Assert.Same(category,window.ViewModel.SelectedSettingsCategory);
            }
            route.Invoke(window,[ConsoleAction.Back]);Assert.True(window.ViewModel.IsLibrary);
            var cursor=(ConsoleCursorVisibilityController)typeof(ConsoleShellWindow).GetField("cursorVisibility",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;cursor.RegisterControllerInput();typeof(ConsoleShellWindow).GetMethod("ApplyCursorVisibility",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(window,null);Assert.True(window.ForceCursor);Assert.Same(System.Windows.Input.Cursors.None,window.Cursor);cursor.RegisterPointerAction();typeof(ConsoleShellWindow).GetMethod("ApplyCursorVisibility",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(window,null);Assert.Same(System.Windows.Input.Cursors.Arrow,window.Cursor);
            window.ViewModel.SelectedSettingsCategory=window.ViewModel.SettingsCategories.Single(category=>category.Key=="Accessibility");foreach(var offset in new[]{-20,20,0}){window.ViewModel.CurrentSettings.Single(item=>item.Label=="Ajuste horizontal").NumberValue=offset;view.UpdateLayout();Assert.Equal(offset,((TranslateTransform)((FrameworkElement)view.FindName("DesignSurface")).RenderTransform).X);var restarted=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await restarted.InitializeAsync();Assert.Equal(offset,restarted.Preferences.InterfaceHorizontalOffset);}
        }
        finally{host.Close();typeof(ConsoleShellWindow).GetField("closingForDesktop",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(window,true);window.Close();}
    });
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T found)yield return found;foreach(var nested in Descendants<T>(child))yield return nested;}
    }
    public class FavoriteWriteProbe:System.Reflection.DispatchProxy
    {
        public TaskCompletionSource<int> Started {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release {get;}=new(false);
        public System.Collections.Concurrent.ConcurrentQueue<bool> Values {get;}=new();
        protected override object? Invoke(System.Reflection.MethodInfo? method,object?[]? args)
        {
            if(method?.Name!=nameof(ILibraryService.SetFavoriteAsync))throw new InvalidOperationException("Favorito no debe recargar la biblioteca");
            Values.Enqueue((bool)args![1]!);Started.TrySetResult(Environment.CurrentManagedThreadId);if(!Release.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException();return Task.CompletedTask;
        }
    }
    private static string Output=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/console-library-layout-validation"));
    [Fact] public void ConsoleAppearanceInputsPowerAndProvidersUseRealSharedControls()=>WpfTestHost.Run(async()=>
    {
        Directory.CreateDirectory(Output);var logoPath=Path.Combine(Output,"logo-test.png");var drawing=new DrawingVisual();using(var context=drawing.RenderOpen()){context.DrawRectangle(Brushes.White,null,new Rect(0,0,240,50));context.DrawRectangle(Brushes.LimeGreen,null,new Rect(120,0,120,50));}var logo=new RenderTargetBitmap(240,50,96,96,PixelFormats.Pbgra32);logo.Render(drawing);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(logo));using(var file=File.Create(logoPath))png.Save(file);
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();Quiet(shell.Preferences);shell.Preferences.UseGameLogo=false;shell.Preferences.ReduceAnimations=true;
        var source=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(source,false);source.LibraryGames.Clear();var game=new Game{Name="Juego instalado",LogoPath=logoPath,IsFavorite=true,BackgroundPath=logoPath};source.LibraryGames.Add(new LibraryGameItem(game,new GameInstallation{IsInstalled=true}));source.LibraryGames.Add(new LibraryGameItem(new Game{Name="Sin logo"},new GameInstallation{IsInstalled=true}));
        var power=new MutablePower();using var model=new ConsoleShellViewModel(source,shell,new ConsoleNavigationService(),new SimulatedGamepadInputProvider(),new AppPaths(true,explicitDataRoot:Path.Combine(Output,"appearance-profile")),power);await model.EnterAsync();model.Open(ConsoleView.Library);model.SelectedItem=model.CarouselItems.Single(item=>item.Game?.Game.Id==game.Id);model.SetFocus(FocusedConsoleElement.ActionMore);
        var view=new ConsoleShellView{DataContext=model};var window=new Window{Content=view,Width=1920,Height=1080,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try
        {
            window.Show();view.ConsoleScraperSettings.DataContext=new ScraperFixture();await Task.Delay(120);Assert.False(model.HasDisplayedLogo);model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Display");Setting(model,"Usar logo del juego").BoolValue=true;await Task.Delay(150);Assert.True(model.HasDisplayedLogo);Assert.False(model.ShowIdentityFallbackTitle);Setting(model,"Usar logo del juego").BoolValue=false;Assert.False(model.HasDisplayedLogo);Assert.True(model.ShowIdentityFallbackTitle);Setting(model,"Usar logo del juego").BoolValue=true;model.SelectedItem=model.CarouselItems.Single(item=>item.Game is not null&&item.Game.Game.Id!=game.Id);await Task.Delay(150);Assert.False(model.HasDisplayedLogo);Assert.True(model.ShowIdentityFallbackTitle);model.SelectedItem=model.CarouselItems.Single(item=>item.Game?.Game.Id==game.Id);await Task.Delay(100);
            Assert.DoesNotContain(model.CurrentSettings,item=>item.Label=="Restaurar tema predeterminado"||item.Label=="Posición del carrusel"||item.Label=="Ajuste vertical");model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Accessibility");Assert.DoesNotContain(model.CurrentSettings,item=>item.Label=="Posición del carrusel");Assert.Contains(model.CurrentSettings,item=>item.Label=="Ajuste vertical");
            foreach(var category in new[]{"Controllers","AudioController"}){model.SelectedSettingsCategory=model.SettingsCategories.Single(item=>item.Key==category);Assert.DoesNotContain(model.CurrentSettings,item=>item.Label=="Avanzado");}
            model.SelectedSettingsCategory=model.SettingsCategories.Single(item=>item.Key=="Controllers");var haptic=model.CurrentSettings.Single(item=>item.Label=="Intensidad háptica");Assert.Equal(200,haptic.Maximum);haptic.NumberValue=200;await shell.SavePreferencesAsync();var restarted=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await restarted.InitializeAsync();Assert.Equal(200,restarted.Preferences.VibrationIntensity);Assert.True(restarted.Preferences.UseGameLogo);
            Assert.Equal(ConsoleAction.Search,ConsoleInputBindings.FromSimulatedButton("VIEW"));Assert.Equal(ConsoleAction.Search,ConsoleInputBindings.FromSimulatedButton("SELECT"));Assert.Equal(ConsoleAction.Details,ConsoleInputBindings.FromSimulatedButton("Y"));Assert.Equal("VIEW",ConsoleInputBindings.ControllerGlyph(ConsoleAction.Search,ConsoleControllerFamily.XboxXInput));Assert.Equal("Buscar",model.SearchLegendText);
            var top=(ConsoleTopBar)view.FindName("TopBar");foreach(var percent in new[]{9,10,100})foreach(var network in new[]{"Wi-Fi","Ethernet"})
            {
                power.Value=new(SystemBatteryState.PluggedInNotCharging,percent);model.Tick();typeof(ConsoleShellViewModel).GetProperty(nameof(model.NetworkStatus))!.SetValue(model,network);view.UpdateLayout();Assert.True(model.HasBattery);Assert.Equal($"{percent}%",model.BatteryStatus);Assert.True(model.BatteryPowerConnected);var battery=(FrameworkElement)top.FindName("BatteryIndicator");var connection=(FrameworkElement)top.FindName("NetworkIndicator");var grid=(FrameworkElement)top.FindName("ConnectionIndicators");var b=battery.TranslatePoint(new Point(battery.ActualWidth/2,0),grid);var stack=(FrameworkElement)VisualTreeHelper.GetParent(connection);var n=stack.TranslatePoint(new Point(stack.ActualWidth/2,0),grid);Assert.InRange(Math.Abs(b.X-n.X),0,1);
            }
            power.Value=WindowsSystemPowerStatusProvider.FromNative(1,128,255);model.Tick();Assert.False(model.HasBattery);Assert.Null(model.BatteryPercent);Assert.True(model.HasMainsPower);power.Value=new(SystemBatteryState.Unknown,null);model.Tick();Assert.False(model.HasBattery);Assert.False(model.HasMainsPower);
            model.SelectedSettingsCategory=model.SettingsCategories.Single(category=>category.Key=="Display");Assert.DoesNotContain(model.CurrentSettings,item=>item.Label.Contains("desenfoque",StringComparison.OrdinalIgnoreCase));            Assert.DoesNotContain(model.CurrentSettings,item=>item.Label=="Avanzado");window.DataContext=model;model.Open(ConsoleView.Settings);view.UpdateLayout();await Task.Delay(30);var settingsRows=(ListBox)view.FindName("SettingsOptionsList");var hoverRow=(ListBoxItem)settingsRows.ItemContainerGenerator.ContainerFromIndex(0);var mouseKey=(DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;hoverRow.SetValue(mouseKey,true);model.SetControllerPresentationForValidation(true);await Task.Delay(20);var hoverChrome=(Border)hoverRow.Template.FindName("Chrome",hoverRow);Assert.NotEqual(((SolidColorBrush)hoverChrome.FindResource("ConsoleVisualSelectedBrush")).Color,((SolidColorBrush)hoverChrome.Background).Color);model.UseKeyboard();await Task.Delay(20);Assert.Equal(((SolidColorBrush)hoverChrome.FindResource("ConsoleVisualSelectedBrush")).Color,((SolidColorBrush)hoverChrome.Background).Color);model.SetControllerPresentationForValidation(true);await Task.Delay(20);Assert.NotEqual(((SolidColorBrush)hoverChrome.FindResource("ConsoleVisualSelectedBrush")).Color,((SolidColorBrush)hoverChrome.Background).Color);hoverRow.Focus();await Task.Delay(20);Assert.Equal(((SolidColorBrush)hoverChrome.FindResource("ConsoleVisualSelectedBrush")).Color,((SolidColorBrush)hoverChrome.Background).Color);hoverRow.SetValue(mouseKey,false);
            foreach(var theme in new[]{"Predeterminado","Minimalista","Cristal","Alto contraste"})foreach(var size in new[]{new Size(1920,1080),new Size(3840,2160)})
            {
                model.SelectedSettingsCategory=model.SettingsCategories.Single(item=>item.Key=="Display");model.CurrentSettings.Single(item=>item.Label=="Tema").ChoiceValue=theme;ConsoleThemeService.Apply(view.Resources,theme);ConsoleThemeService.ApplyToConsoleDialog(((ScraperMultimediaSettingsView)view.FindName("ConsoleScraperSettings")).Resources,theme);model.Open(ConsoleView.Settings);model.SelectedSettingsCategory=model.SettingsCategories.Single(item=>item.Key=="Cloud");view.Measure(size);view.Arrange(new Rect(size));view.UpdateLayout();var scraper=(FrameworkElement)view.FindName("ConsoleScraperSettings");Assert.True(scraper.ActualWidth>900);Assert.True(view.SettingsActionCount>=3);CaptureDesign(view,$"theme-providers-{theme}-{size.Width}.png");var navigation=new ConsoleFullNavigation();navigation.Restore(ConsoleNavigationSurface.SettingsActions,1);view.ApplySecondaryFocus(navigation,model);await Task.Delay(15);Assert.True(view.HandleScraperAction(ConsoleAction.Accept,navigation));view.UpdateLayout();
            }
        }
        finally{window.Close();}
    });
    private sealed class MutablePower:ISystemPowerStatusProvider{public SystemPowerStatus Value {get;set;}=new(SystemBatteryState.Charging,50);public SystemPowerStatus Read()=>Value;}
    private sealed class ScraperFixture
    {
        public string Status {get;set;}="No configurado";public string TheGamesDbStatus {get;set;}="No configurado";public string ApiKey {get;set;}="";public string TheGamesDbApiKey {get;set;}="";public bool SyncCredentialsWithDrive {get;set;}public string SyncCredentialsExplanation=>"Las mismas claves y configuración del modo PC.";
    }
    private static ConsoleSettingItem Setting(ConsoleShellViewModel model,string label)
    {
        var current=model.CurrentSettings.FirstOrDefault(item=>item.Label==label);if(current is not null)return current;var category=model.SelectedSettingsCategory;model.SelectedSettingsCategory=model.SettingsCategories.Single(item=>item.Key==(label is "Posición del carrusel" or "Tamaño de carátulas" or "Tamaño de carátula en foco" or "Separación entre carátulas" or "Mostrar título" or "Usar logo del juego" or "Intensidad del fondo"?"LibraryMultimedia":"Accessibility"));var setting=model.CurrentSettings.Single(item=>item.Label==label);model.SelectedSettingsCategory=category;return setting;
    }
    private static ConsoleShellViewModel Create(MainViewModel source,ConsoleShellService shell)=>new(source,shell,new ConsoleNavigationService(),new SimulatedGamepadInputProvider(),new AppPaths(true,explicitDataRoot:Path.Combine(Output,"isolated-profile")));
    private static void Quiet(ConsolePreferences preferences){preferences.AmbientMusic=false;preferences.InterfaceSounds=false;preferences.InterfaceVibration=false;}
    private static T? Find<T>(DependencyObject root) where T:DependencyObject{for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T found)return found;var nested=Find<T>(child);if(nested is not null)return nested;}return null;}
    private sealed class MemorySettings:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
}
