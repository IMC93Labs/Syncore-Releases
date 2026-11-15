using System.Windows;
using System.Windows.Controls;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeviceConfigurationWizardTests
{
    [Fact] public void MinimizeToTrayUsesTheSameClosePathAsTheWorkingXButton()
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"VERSION")))root=root.Parent;
        var source=File.ReadAllText(Path.Combine(root!.FullName,"src","SynCore.App","MainWindow.xaml.cs"));
        Assert.Contains("if(ViewModel.MinimizeToTray)Close();else WindowState=WindowState.Minimized",source);
    }
    [Fact] public void MainWindowPreservesItsRenderedClipAcrossRepeatedMinimizeRestoreCycles()
    {
        WpfTestHost.Run(() =>
        {
            var window=new MainWindow(new MainViewModel(true),true);
            var frame=Assert.IsType<Border>(window.FindName("GlobalLayoutFrame"));
            var original=new RectangleGeometry(new Rect(0,0,800,500));frame.Clip=original;
            var update=typeof(MainWindow).GetMethod("UpdateGlobalLayoutClip",BindingFlags.Instance|BindingFlags.NonPublic)!;
            for(var cycle=0;cycle<10;cycle++)
            {
                window.WindowState=WindowState.Minimized;update.Invoke(window,null);
                Assert.Same(original,frame.Clip);
                window.WindowState=WindowState.Normal;
            }
            window.Close();
        });
    }
    [Fact] public void ConfirmationUsesTheSameSubtleThemedFrame()
    {
        WpfTestHost.Run(() =>
        {
            var constructor=typeof(ThemedDialogWindow).GetConstructor(BindingFlags.Instance|BindingFlags.NonPublic,null,
                [typeof(string),typeof(string),typeof(bool),typeof(IWindowThemeService),typeof(string),typeof(string),typeof(bool),typeof(bool),typeof(bool)],null)!;
            var dialog=(ThemedDialogWindow)constructor.Invoke(["Confirmar partida","Prueba",true,new StubTheme(),"Confirmar","Cancelar",true,false,false]);
            var frame=Assert.IsType<Border>(dialog.Content);
            Assert.Equal(new Thickness(1),frame.BorderThickness);
            Assert.NotNull(frame.BorderBrush);
            Assert.Equal(WindowStyle.None,dialog.WindowStyle);
            dialog.Close();
        });
    }

    [Fact] public void LibraryFooterContainsThinIndeterminateRecoveryProgress()
    {
        WpfTestHost.Run(() =>
        {
            var window=new MainWindow(new MainViewModel(true),true);
            var bar=Assert.IsType<ProgressBar>(window.FindName("RecoveryFooterBar"));
            Assert.Equal(3,bar.Height);
            Assert.True(bar.IsIndeterminate);
            window.Close();
        });
    }
    [Fact] public void NewGameStillOpensCandidateMode()
    {
        WpfTestHost.Run(() =>
        {
            var game=new Game{Name="Alta sintética"};
            var wizard=new AddGameWizardWindow(game,new GameInstallation{GameId=game.Id},new StubTheme());
            Assert.Equal(game.Id,wizard.Game.Id);
            Assert.Equal(WindowStyle.None,wizard.WindowStyle);
            Assert.Equal(Visibility.Visible,((FrameworkElement)wizard.FindName("CandidatePage")).Visibility);
            Assert.Equal(Visibility.Visible,((FrameworkElement)wizard.FindName("CandidatePage")).Visibility);
            wizard.Close();
        });
    }

    [Fact] public void RecoveredGameRequiresNewLocalPathsAndKeepsIdentity()
    {
        WpfTestHost.Run(() =>
        {
            var game=new Game{Name="Recuperado"};var saveSetId=Guid.NewGuid();
            var remote=new RemoteGameCatalogEntry{GameId=game.Id,Name=game.Name,LastKnownExecutablePathHint=@"Z:\OldPC\Game.exe",LastKnownSavePathHint=@"Z:\OldPC\Saves",SaveSets=[new(){SaveSetId=saveSetId}]};
            var item=new LibraryGameItem(game,null,remoteGame:remote);
            var wizard=new AddGameWizardWindow(new MainViewModel(true),item,new StubTheme());
            Assert.Equal(game.Id,wizard.Game.Id);
            Assert.Equal(1100,wizard.Width);Assert.Equal(760,wizard.Height);Assert.Equal(WindowStyle.None,wizard.WindowStyle);
            Assert.Equal(saveSetId,item.RemoteGame!.SaveSets.Single().SaveSetId);
            Assert.Equal(game.Name,((TextBox)wizard.FindName("SearchBox")).Text);
            Assert.Equal("",((TextBox)wizard.FindName("SavePathBox")).Text);
            Assert.Equal(Visibility.Visible,((FrameworkElement)wizard.FindName("DeviceSaveSuggestion")).Visibility);
            Assert.Equal("Buscar",((Button)wizard.FindName("SearchButton")).Content);
            Assert.Equal(@"Z:\OldPC\Saves",((TextBox)wizard.FindName("DeviceSaveSuggestionText")).Text);
            Assert.False(((Button)wizard.FindName("NextButton")).IsEnabled);
            Assert.Equal(Visibility.Visible,((FrameworkElement)wizard.FindName("CandidatePage")).Visibility);
            Assert.Equal(Visibility.Collapsed,((FrameworkElement)wizard.FindName("DeviceChoicePanel")).Visibility);
            var selected=Path.Combine(Path.GetTempPath(),"syncore-device-ui-"+Guid.NewGuid().ToString("N")+".exe");
            try
            {
                File.WriteAllText(selected,"synthetic executable");
                var candidate=new GameCandidate{SuggestedName=game.Name,SourcePath=selected,ResolvedExecutablePath=selected};
                var configured=new AddGameWizardWindow(new MainViewModel(true),item,new StubTheme(),game,candidate,selected,[],null,null,null,null);
                configured.Show();configured.UpdateLayout();
                var next=(Button)configured.FindName("NextButton");
                Assert.Equal(game.Name,((TextBox)configured.FindName("SearchBox")).Text);
                Assert.Equal("Buscar",((Button)configured.FindName("SearchButton")).Content);
                Assert.Equal("Paso 2 de 5 · Candidatos · Elige tus iconos y multimedia",((TextBlock)configured.FindName("StepText")).Text);
                Assert.True(next.IsEnabled);
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Visible,((FrameworkElement)configured.FindName("PreviewPage")).Visibility);
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Visible,((FrameworkElement)configured.FindName("SavePage")).Visibility);
                Assert.False(next.IsEnabled);
                ((TextBox)configured.FindName("SavePathBox")).Text=Path.Combine(Path.GetTempPath(),"syncore-device-saves-"+Guid.NewGuid().ToString("N"));
                Assert.True(next.IsEnabled);
                configured.Close();
            }
            finally{File.Delete(selected);}
            wizard.Close();
        });
    }

    [Fact] public void BothEntryModesOpenTheSameFourPagesAndControlsWithExistingMetadata()
    {
        WpfTestHost.Run(() =>
        {
            var imagePath=Path.Combine(Path.GetTempPath(),"syncore-wizard-image-"+Guid.NewGuid().ToString("N")+".png");
            var bitmap=new RenderTargetBitmap(2,2,96,96,PixelFormats.Pbgra32);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var output=File.Create(imagePath))encoder.Save(output);
            try
            {
                var existing=new Game{Name="Ficha remota",Developer="Estudio",Description="Descripción existente",
                    IconPath=imagePath,CoverPath=imagePath,BackgroundPath=imagePath};
                var remote=new RemoteGameCatalogEntry{GameId=existing.Id,Name=existing.Name,LastKnownSavePathPortable=@"%PUBLIC%\Documents\Synthetic\Saves"};
                var added=new AddGameWizardWindow(new Game{Name="Juego nuevo"},new GameInstallation(),new StubTheme());
                var configured=new AddGameWizardWindow(new MainViewModel(true),new LibraryGameItem(existing,null,remoteGame:remote),new StubTheme());
                added.Show();configured.Show();added.UpdateLayout();configured.UpdateLayout();
                Assert.Equal(added.Width,configured.Width);Assert.Equal(added.Height,configured.Height);
                Assert.Equal(added.WindowStyle,configured.WindowStyle);
                Assert.Equal(existing.Name,((TextBox)configured.FindName("NameBox")).Text);
                Assert.Equal(existing.Developer,((TextBox)configured.FindName("DeveloperBox")).Text);
                Assert.NotNull(((Image)configured.FindName("PreviewIcon")).Source);
                Assert.NotNull(((Image)configured.FindName("PreviewCover")).Source);
                Assert.NotNull(((Image)configured.FindName("PreviewBackground")).Source);
                var changes=typeof(AddGameWizardWindow).GetMethod("DeviceMetadataChanges",BindingFlags.Instance|BindingFlags.NonPublic)!;
                Assert.Empty((Dictionary<string,string?>)changes.Invoke(configured,null)!);
                ((TextBox)configured.FindName("NameBox")).Text="Nombre elegido";
                typeof(AddGameWizardWindow).GetMethod("ApplyPreview",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(configured,null);
                var edited=(Dictionary<string,string?>)changes.Invoke(configured,null)!;
                Assert.Equal("Nombre elegido",edited[nameof(Game.Name)]);
                Assert.DoesNotContain(nameof(Game.CoverPath),edited.Keys);
                var page=typeof(AddGameWizardWindow).GetField("page",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var update=typeof(AddGameWizardWindow).GetMethod("Update",BindingFlags.Instance|BindingFlags.NonPublic)!;
                var names=new[]{"CandidatePage","PreviewPage","SavePage","ReviewPage"};
                var stepLabels=new[]{"Candidatos · Elige tus iconos y multimedia","Ficha enriquecida","Partidas","Confirmación"};
                for(var step=0;step<names.Length;step++)
                {
                    page.SetValue(added,step);page.SetValue(configured,step);update.Invoke(added,null);update.Invoke(configured,null);
                    added.UpdateLayout();configured.UpdateLayout();
                    var expected=$"Paso {step+2} de 5 · {stepLabels[step]}";
                    Assert.Equal(expected,((TextBlock)added.FindName("StepText")).Text);
                    Assert.Equal(expected,((TextBlock)configured.FindName("StepText")).Text);
                    foreach(var name in names)
                        Assert.Equal(((FrameworkElement)added.FindName(name)).Visibility,((FrameworkElement)configured.FindName(name)).Visibility);
                    Assert.Equal(added.FindName("NextButton")!.GetType(),configured.FindName("NextButton")!.GetType());
                    Assert.True(((Button)configured.FindName("NextButton")).ActualHeight>0);
                    if(step>0)Assert.True(((Button)configured.FindName("BackButton")).ActualHeight>0);
                    var footerTop=((Button)configured.FindName("NextButton")).TranslatePoint(new Point(),configured).Y;
                    var pageBottom=((FrameworkElement)configured.FindName(names[step])).TranslatePoint(
                        new Point(0,((FrameworkElement)configured.FindName(names[step])).ActualHeight),configured).Y;
                    Assert.True(pageBottom<=footerTop+2,$"El paso {step+1} invade el pie de navegación.");
                }
                foreach(var scale in new[]{1.25,1.5})
                {
                    ((FrameworkElement)configured.Content).LayoutTransform=new ScaleTransform(scale,scale);
                    configured.UpdateLayout();
                    Assert.True(((Button)configured.FindName("NextButton")).IsVisible);
                }
                Assert.Equal(existing.Id,configured.Game.Id);
                added.Close();configured.Close();
            }
            finally{try{File.Delete(imagePath);}catch(IOException){/* WPF's bound candidate thumbnail can retain a read handle until dispatcher shutdown. */}}
        });
    }

    [Fact] public void BothEntryModesUseTheRealCandidateSearchAndPreviewPage()
    {
        WpfTestHost.Run(async () =>
        {
            var executable=Path.Combine(Path.GetTempPath(),"syncore-shared-wizard-"+Guid.NewGuid().ToString("N")+".exe");
            File.WriteAllText(executable,"synthetic executable");
            try
            {
                var provider=new CandidateFixtureProvider();
                var existing=new Game{Name="Synthetic Studio Game",Description="Descripción remota"};
                var originalId=existing.Id;
                var remote=new RemoteGameCatalogEntry{GameId=originalId,Name=existing.Name,SaveSets=[new(){SaveSetId=Guid.NewGuid()}]};
                var analysis=new GameCandidate{SuggestedName=existing.Name,SourcePath=executable,ResolvedExecutablePath=executable};
                var added=new AddGameWizardWindow(new Game{Name=existing.Name},new GameInstallation{ExecutablePath=executable},analysis,[provider],new StubTheme());
                var configured=new AddGameWizardWindow(new MainViewModel(true),new LibraryGameItem(existing,null,remoteGame:remote),new StubTheme(),existing,analysis,executable,[provider],null,null,null,null);
                added.Show();configured.Show();
                async Task WaitForResults(AddGameWizardWindow wizard)
                {
                    var limit=DateTime.UtcNow.AddSeconds(5);
                    while(DateTime.UtcNow<limit)
                    {
                        if(((ListBox)wizard.FindName("CandidateList")).Items.Cast<GameCandidate>().Any(candidate=>candidate.IsRemoteCandidate))return;
                        await Task.Delay(25);
                    }
                    Assert.Fail("La página de Candidatos no presentó la búsqueda online sintética.");
                }
                await WaitForResults(added);await WaitForResults(configured);
                foreach(var wizard in new[]{added,configured})
                {
                    Assert.Equal("Paso 2 de 5 · Candidatos · Elige tus iconos y multimedia",((TextBlock)wizard.FindName("StepText")).Text);
                    Assert.True(((FrameworkElement)wizard.FindName("CandidatePage")).IsVisible);
                    Assert.NotNull(wizard.FindName("SearchBox"));Assert.NotNull(wizard.FindName("SearchButton"));
                    Assert.NotNull(wizard.FindName("CandidateCoverMedia"));Assert.NotNull(wizard.FindName("CandidateBackgroundMedia"));
                    Assert.NotNull(wizard.FindName("LocalIconMedia"));
                    var result=((ListBox)wizard.FindName("CandidateList")).Items.Cast<GameCandidate>().First(candidate=>candidate.IsRemoteCandidate);
                    ((ListBox)wizard.FindName("CandidateList")).SelectedItem=result;
                    var limit=DateTime.UtcNow.AddSeconds(5);
                    while(DateTime.UtcNow<limit&&!((Button)wizard.FindName("NextButton")).IsEnabled)await Task.Delay(25);
                    Assert.True(((Button)wizard.FindName("NextButton")).IsEnabled);
                    var preview=typeof(AddGameWizardWindow).GetField("selectedPreview",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(wizard);
                    Assert.NotNull(preview);
                    Assert.Equal("fixture-cover.png",((GameCandidatePreview)preview!).Metadata?.CoverPath);
                    Assert.Equal("fixture-background.png",((GameCandidatePreview)preview).Metadata?.BackgroundPath);
                }
                Assert.Equal(originalId,configured.Game.Id);
                Assert.Equal("Descripción remota",configured.Game.Description);
                Assert.NotEmpty(provider.Searches);
                Assert.Contains(provider.Searches,query=>query.Contains(existing.Name,StringComparison.OrdinalIgnoreCase));
                added.Close();configured.Close();
            }
            finally{File.Delete(executable);}
        });
    }

    [Fact] public void RecoveredGameCandidateSearchLoadsLocalAndOnlineArtworkWithoutClosing()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-candidates-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var local=Path.Combine(root,"cover.jpg");
            var executable=Path.Combine(root,"Synthetic.exe");File.WriteAllText(executable,"synthetic executable");
            using(var bitmap=new System.Drawing.Bitmap(16,16))
            {
                using(var graphics=System.Drawing.Graphics.FromImage(bitmap))graphics.Clear(System.Drawing.Color.Green);
                bitmap.Save(local,System.Drawing.Imaging.ImageFormat.Jpeg);
            }
            using var server=new SyntheticImageServer(File.ReadAllBytes(local));
            foreach(var imagePath in new[]{local,server.ImageUrl})
            {
                WpfTestHost.Run(async () =>
                {
                    var provider=new CandidateFixtureProvider(imagePath,imagePath,imagePath);
                    var existing=new Game{Name="Synthetic Studio Game",CoverPath=local,BackgroundPath=local};
                    var remote=new RemoteGameCatalogEntry{GameId=existing.Id,Name=existing.Name};
                    var analysis=new GameCandidate{SuggestedName=existing.Name,SourcePath=executable,ResolvedExecutablePath=executable};
                    var wizard=new AddGameWizardWindow(new MainViewModel(true),new LibraryGameItem(existing,null,remoteGame:remote),
                        new StubTheme(),existing,analysis,executable,[provider],null,null,null,null);
                    wizard.Show();
                    var list=(ListBox)wizard.FindName("CandidateList");
                    var until=DateTime.UtcNow.AddSeconds(15);
                    while(DateTime.UtcNow<until&&(!((Button)wizard.FindName("SearchButton")).IsEnabled||
                        !list.Items.Cast<GameCandidate>().Any(value=>value.IsRemoteCandidate)))await Task.Delay(25);
                    var candidate=Assert.Single(list.Items.Cast<GameCandidate>(),value=>value.IsRemoteCandidate);
                    list.SelectedItem=candidate;
                    while(DateTime.UtcNow<until&&!((Button)wizard.FindName("NextButton")).IsEnabled)await Task.Delay(25);
                    await Task.Delay(250);
                    Assert.True(wizard.IsVisible);
                    Assert.True(((Button)wizard.FindName("NextButton")).IsEnabled);
                    Assert.NotNull(((Image)wizard.FindName("CandidateCover")).Source);
                    Assert.NotNull(((Image)wizard.FindName("CandidateBackground")).Source);
                    wizard.Close();
                });
            }
            Assert.True(server.RequestCount>0);
        }
        finally{try{Directory.Delete(root,true);}catch(IOException){}}
    }


    private sealed class CandidateFixtureProvider(string? cover=null,string? background=null,string? thumbnail=null):IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";
        public List<string> Searches { get; }=[];
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)
        {
            Searches.Add(query);
            return Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName="Synthetic Studio Game",ProviderId=ProviderId,ExternalId="synthetic-1",MatchScore=.99,ThumbnailPath=thumbnail}]);
        }
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(new()
        {OfficialTitle="Synthetic Studio Game",ProviderId=ProviderId,ExternalId=externalId,
            CoverPath=cover??"fixture-cover.png",BackgroundPath=background??"fixture-background.png",Description="Descripción online"});
    }

    private sealed class SyntheticImageServer:IDisposable
    {
        private readonly TcpListener listener=new(IPAddress.Loopback,0);
        private readonly CancellationTokenSource stop=new();
        private readonly Task serving;
        private readonly byte[] image;
        private int requests;
        public string ImageUrl { get; }
        public int RequestCount=>Volatile.Read(ref requests);
        public SyntheticImageServer(byte[] image)
        {
            this.image=image;listener.Start();ImageUrl=$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/cover.jpg";
            serving=Task.Run(ServeAsync);
        }
        private async Task ServeAsync()
        {
            while(!stop.IsCancellationRequested)
            {
                TcpClient client;
                try{client=await listener.AcceptTcpClientAsync(stop.Token);}catch(OperationCanceledException){break;}
                Interlocked.Increment(ref requests);
                _=Task.Run(async()=>
                {
                    using(client)
                    {
                        var stream=client.GetStream();
                        var header=Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: image/jpeg\r\nContent-Length: {image.Length}\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(header,stop.Token);await stream.WriteAsync(image,stop.Token);
                    }
                },stop.Token);
            }
        }
        public void Dispose(){stop.Cancel();listener.Stop();try{serving.Wait(TimeSpan.FromSeconds(2));}catch(AggregateException){}stop.Dispose();}
    }

    [Fact] public void KnownHistoricalSavePathIsOnlyALabeledSuggestion()
    {
        WpfTestHost.Run(() =>
        {
            var game=new Game{Name="Juego sintético"};
            var remote=new RemoteGameCatalogEntry{GameId=game.Id,Name=game.Name,KnownSavePaths=[new(){PortablePath=@"%APPDATA%\Anterior\Saves"}]};
            var wizard=new AddGameWizardWindow(new MainViewModel(true),new LibraryGameItem(game,null,remoteGame:remote),new StubTheme());
            Assert.Equal("",((TextBox)wizard.FindName("SavePathBox")).Text);
            Assert.Equal(Visibility.Collapsed,((FrameworkElement)wizard.FindName("DeviceSaveSuggestion")).Visibility);
            Assert.Contains(@"%APPDATA%\Anterior\Saves",((TextBox)wizard.FindName("DeviceHistoricalPaths")).Text);
            wizard.Close();
        });
    }

    [Fact] public void ConfirmedPortableSavePathIsResolvedButNotSelected()
    {
        WpfTestHost.Run(() =>
        {
            var game=new Game{Name="Juego sintético"};
            var remote=new RemoteGameCatalogEntry{GameId=game.Id,Name=game.Name,LastKnownSavePathHint=@"C:\Users\Public\Documents\Studio\Game",LastKnownSavePathPortable=@"%PUBLIC%\Documents\Studio\Game"};
            var wizard=new AddGameWizardWindow(new MainViewModel(true),new LibraryGameItem(game,null,remoteGame:remote),new StubTheme());
            Assert.Equal("",((TextBox)wizard.FindName("SavePathBox")).Text);
            Assert.Equal(PortableSavePath.Expand(remote.LastKnownSavePathPortable),((TextBox)wizard.FindName("DeviceSaveSuggestionText")).Text);
            Assert.Contains(remote.LastKnownSavePathPortable,((TextBox)wizard.FindName("DeviceSavePortableText")).Text);
            Assert.Contains(remote.LastKnownSavePathHint,((TextBox)wizard.FindName("DeviceSaveOriginalText")).Text);
            wizard.Close();
        });
    }

    [Fact] public void DisplayedPathsAreSelectableReadOnlyAndDeviceStepsStayCompact()
    {
        WpfTestHost.Run(() =>
        {
            var game=new Game{Name="Juego sintético"};
            var remote=new RemoteGameCatalogEntry{GameId=game.Id,Name=game.Name,LastKnownSavePathPortable=@"%PUBLIC%\Documents\Studio\Game"};
            var wizard=new AddGameWizardWindow(new MainViewModel(true),new LibraryGameItem(game,null,remoteGame:remote),new StubTheme());
            foreach(var name in new[]{"DeviceSavePortableText","DeviceSaveOriginalText","DeviceSaveSuggestionText","DeviceHistoricalPaths","DeviceActivePath","DeviceInspectionStatus","DeviceResultText","ReviewText"})
            {
                var box=Assert.IsType<TextBox>(wizard.FindName(name));
                Assert.True(box.IsReadOnly,name);
                Assert.True(box.Focusable,name);
            }
            Assert.Equal(760,wizard.Height);
            wizard.Close();
        });
    }

    [Fact] public void DeviceStepsUseReadableCopyableTextAndKeepOrdinaryPageVisible()
    {
        WpfTestHost.Run(() =>
        {
            var game=new Game{Name="Juego de prueba con nombre largo"};
            var remote=new RemoteGameCatalogEntry{GameId=game.Id,Name=game.Name,
                LastKnownSavePathPortable=@"%PUBLIC%\Documents\Steam\RUNE\SyntheticStudio\SyntheticGame\Profiles\Default\SavedGames\2163330",
                LastKnownSavePathHint=@"C:\Users\Public\Documents\Steam\RUNE\SyntheticStudio\SyntheticGame\Profiles\Default\SavedGames\2163330",
                KnownSavePaths=[new(){PortablePath=@"%APPDATA%\Goldberg SteamEmu Saves\2163330"}]};
            var wizard=new AddGameWizardWindow(new MainViewModel(true),new LibraryGameItem(game,null,remoteGame:remote),new StubTheme());
            wizard.Show();wizard.UpdateLayout();
            var frame=Assert.IsType<Border>(wizard.Content);
            Assert.Equal(new Thickness(1),frame.BorderThickness);
            Assert.NotNull(frame.BorderBrush);
            var method=typeof(AddGameWizardWindow).GetMethod("UpdateDevicePage",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var field=typeof(AddGameWizardWindow).GetField("page",BindingFlags.Instance|BindingFlags.NonPublic)!;
            ((TextBox)wizard.FindName("DeviceSaveAvailability")).Text="Necesita reparar el enlace anterior; la copia de Drive está verificada.";
            foreach(var step in new[]{0,1,2,3})
            {
                field.SetValue(wizard,step);method.Invoke(wizard,null);wizard.UpdateLayout();
                Assert.True(((Button)wizard.FindName("NextButton")).ActualHeight>0);
                CaptureWizardIfRequested(wizard,$"step-{step+1}");
            }
            field.SetValue(wizard,2);method.Invoke(wizard,null);wizard.UpdateLayout();
            var page=Assert.IsType<ScrollViewer>(wizard.FindName("SavePage"));
            Assert.True(page.ExtentHeight<=page.ViewportHeight+2,$"Paso 2: {page.ExtentHeight} > {page.ViewportHeight}");
            Assert.Equal(Visibility.Visible,((Expander)wizard.FindName("DeviceHistoricalSection")).Visibility);
            Assert.False(((Expander)wizard.FindName("DeviceHistoricalSection")).IsExpanded);
            Assert.Equal(Visibility.Visible,((FrameworkElement)wizard.FindName("SavePageTitle")).Visibility);
            foreach(var name in new[]{"DeviceSavePortableText","DeviceSaveSuggestionText","DeviceSaveAvailability","DeviceInspectionStatus","DeviceActivePath","DeviceDecisionText","DeviceResultText"})
            {
                var box=Assert.IsType<TextBox>(wizard.FindName(name));
                Assert.True(box.IsReadOnly,name);
                Assert.True(((SolidColorBrush)box.Foreground).Color.R>100,name);
                Assert.NotNull(box.SelectionBrush);
            }
            wizard.Height=380;wizard.UpdateLayout();
            Assert.True(page.ViewportHeight>0);
            Assert.True(((Button)wizard.FindName("NextButton")).IsVisible);
            foreach(var scale in new[]{1.25,1.5})
            {
                ((FrameworkElement)wizard.Content).LayoutTransform=new ScaleTransform(scale,scale);
                wizard.UpdateLayout();
                Assert.True(page.ViewportHeight>0);
                Assert.True(((Button)wizard.FindName("NextButton")).IsVisible);
            }
            ((FrameworkElement)wizard.Content).LayoutTransform=Transform.Identity;
            field.SetValue(wizard,3);method.Invoke(wizard,null);
            ((TextBlock)wizard.FindName("DeviceMainExplanation")).Text="Hemos verificado la copia de Google Drive y reconocido la ubicación anterior de este juego. Podemos restaurar sus partidas y reparar la carpeta de guardado.";
            ((TextBlock)wizard.FindName("DevicePreservationExplanation")).Text="Conservaremos el enlace anterior. La restauración necesita tu confirmación.";
            ((FrameworkElement)wizard.FindName("DevicePreservationExplanation")).Visibility=Visibility.Visible;
            ((FrameworkElement)wizard.FindName("DeviceTechnicalDetails")).Visibility=Visibility.Visible;
            ((TextBox)wizard.FindName("DeviceInspectionStatus")).Text="Enlace anterior reconocido; Current verificado íntegramente.";
            ((TextBox)wizard.FindName("DeviceActivePath")).Text=@"C:\Users\Public\Documents\Steam\RUNE\SyntheticStudio\SyntheticGame\Profiles\Default\SavedGames\2163330";
            ((TextBox)wizard.FindName("DeviceDecisionText")).Text="Se restaurará la copia verificada y se conservará el enlace anterior.";
            wizard.UpdateLayout();
            Assert.False(((Expander)wizard.FindName("DeviceTechnicalDetails")).IsExpanded);
            Assert.True(((Button)wizard.FindName("NextButton")).IsVisible);
            var reviewPage=Assert.IsType<ScrollViewer>(wizard.FindName("ReviewPage"));
            Assert.True(reviewPage.ExtentHeight<=reviewPage.ViewportHeight+2,$"Paso 3: {reviewPage.ExtentHeight} > {reviewPage.ViewportHeight}");
            CaptureWizardIfRequested(wizard,"step-3-repair");
            wizard.Height=380;
            ((FrameworkElement)wizard.Content).LayoutTransform=new ScaleTransform(1.5,1.5);
            wizard.UpdateLayout();
            CaptureWizardIfRequested(wizard,"step-3-repair-scaled");
            wizard.Close();
        });
    }

    private static void CaptureWizardIfRequested(Window window,string name)
    {
        var directory=Environment.GetEnvironmentVariable("SYNCORE_WIZARD_CAPTURE_DIR");
        if(string.IsNullOrWhiteSpace(directory))return;
        Directory.CreateDirectory(directory);
        var image=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(window);
        using var stream=File.Create(Path.Combine(directory,name+".png"));
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));encoder.Save(stream);
    }

    [Fact] public void PreviousConfigurationWindowRemainsAvailable()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/SynCore.App"));
        Assert.True(File.Exists(Path.Combine(root,"ConfigureThisDeviceWindow.xaml")));
        Assert.Contains("ConfigureThisDeviceAsync",File.ReadAllText(Path.Combine(root,"AddGameWizardWindow.DeviceConfiguration.cs")));
    }

    [Fact] public void DecisionStepShowsProgressAndExplicitChoices()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../src/SynCore.App"));
        var xaml=File.ReadAllText(Path.Combine(root,"AddGameWizardWindow.xaml"));
        var code=File.ReadAllText(Path.Combine(root,"AddGameWizardWindow.DeviceConfiguration.cs"));
        Assert.Contains("DeviceInspectionProgress",xaml);
        Assert.Contains("Comprobando las partidas de este equipo y Google Drive",code);
        Assert.Contains("Usar Google Drive y conservar la partida local",xaml);
        Assert.Contains("Drive quedará activo; se verificará una copia local independiente",xaml);
        Assert.Contains("Confirmar configuración",code);
    }

    private sealed class StubTheme:IWindowThemeService{public void Attach(Window window){}}
}
