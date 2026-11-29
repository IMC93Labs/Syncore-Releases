using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PcRedesignTests
{
    private static readonly string Output=Path.Combine(FindCodigo(),"artifacts/pc-compact-complete-20261015/visual");
    [Theory]
    [InlineData(1920,1080)] [InlineData(2560,1440)] [InlineData(3840,2160)]
    [InlineData(1180,760)] [InlineData(760,600)]
    public void CardsRenderWithoutClippedActionsAtEachWindowSize(int width,int height)=>WpfTestHost.Run(()=>
    {
        Directory.CreateDirectory(Output);var model=new MainViewModel(true);model.CurrentPage="Library";
        for(var i=0;i<12;i++)
        {
            var cover=Path.Combine(Output,$"fiction-{i}.png");WriteCover(cover,i);
            var game=new Game{Name=i%3==0?"Juego ficticio con título largo · Edición especial":"Juego ficticio "+(i+1),CoverPath=cover,LastPlayedUtc=DateTimeOffset.UtcNow.AddDays(-i),TrackedPlayTime=TimeSpan.FromHours(i*3),ImportedPlayTime=TimeSpan.FromHours(i),IsFavorite=i%2==0};
            model.LibraryGames.Add(new(game,new GameInstallation{GameId=game.Id,IsInstalled=i%3!=2,LaunchPath=@"C:\Fiction\Game.exe"},hasSavePath:true,isDriveConnected:true));
        }
        var window=new MainWindow(model,true){Width=width,Height=height,Left=-10000,ShowActivated=false,ShowInTaskbar=false};window.Show();
        var surface=(FrameworkElement)window.Content;surface.Width=width;surface.Height=height;surface.Measure(new Size(width,height));surface.Arrange(new Rect(0,0,width,height));surface.UpdateLayout();
        var grid=(ListBox)window.FindName("LibraryGridView");grid.SelectedIndex=0;window.UpdateLayout();
        Assert.Equal(Visibility.Visible,grid.Visibility);Assert.Equal(Visibility.Collapsed,((ListBox)window.FindName("LibraryGameList")).Visibility);
        var card=Assert.IsType<ListBoxItem>(grid.ItemContainerGenerator.ContainerFromIndex(0));
        Assert.InRange(card.ActualWidth,156,grid.ActualWidth);
        var buttons=Descendants<Button>(card).ToArray();Assert.Equal(8,buttons.Length);
        foreach(var text in Descendants<TextBlock>(card).Where(t=>t.Text.StartsWith("Tiempo jugado:"))){var pos=text.TranslatePoint(new Point(),card);Assert.True(pos.Y+text.ActualHeight<=buttons.Where(b=>b.ToolTip?.ToString()=="Ver detalles e historial").Single().TranslatePoint(new Point(),card).Y);}
        foreach(var button in buttons){var p=button.TranslatePoint(new Point(),card);Assert.True(button.ActualWidth>20);Assert.InRange(p.X,0,card.ActualWidth);Assert.True(p.X+button.ActualWidth<=card.ActualWidth+1);Assert.True(p.Y+button.ActualHeight<=card.ActualHeight+1);Assert.NotNull(button.ToolTip);}
        var artwork=Descendants<Grid>(card).Single(value=>value.Name=="PcArtwork");Assert.NotNull(artwork.Clip);Assert.NotNull(Descendants<Image>(artwork).Single(i=>i.Name=="PcArtworkAmbient").Effect);Assert.Equal(Stretch.Uniform,Descendants<Image>(artwork).Single(i=>i.Name=="PcArtworkFull").Stretch);Assert.DoesNotContain(buttons,b=>b.Content?.ToString()=="\uE712");foreach(var button in buttons.Where(b=>b.Style==window.FindResource("Pc.IconButton")&&b.Name!="PcFavoriteBadge"))Assert.Equal(24,button.ActualHeight,0);
        var add=(Button)window.FindName("LibraryAddGameButton");Assert.Equal(new Thickness(0),add.Padding);
        var header=(FrameworkElement)window.FindName("LibrarySearchBox");Assert.True(header.TranslatePoint(new Point(),window).Y>=44);var top=(StackPanel)window.FindName("LibraryTopActions");Assert.Equal(Orientation.Horizontal,top.Orientation);Assert.DoesNotContain(Descendants<TextBlock>(top),t=>t.Text=="Biblioteca");Assert.Equal(220,((Border)window.FindName("SidebarPanel")).ActualWidth,0);
        // A second, unshown shell renders at the exact target size without the native monitor's bounds.
        var renderWindow=new MainWindow(model,true);var renderSurface=(FrameworkElement)renderWindow.Content;
        typeof(MainWindow).GetMethod("RefreshPcStorage",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(renderWindow,null);((ListBox)renderWindow.FindName("LibraryGridView")).SelectedIndex=0;renderSurface.Width=width;renderSurface.Height=height;renderSurface.Measure(new Size(width,height));renderSurface.Arrange(new Rect(0,0,width,height));renderSurface.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.DataBind);renderSurface.UpdateLayout();
        Assert.NotNull(((ListBox)renderWindow.FindName("LibraryGridView")).ItemContainerGenerator.ContainerFromIndex(0));
        var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);image.Render(renderSurface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using(var file=File.Create(Path.Combine(Output,$"pc-{width}x{height}.png")))encoder.Save(file);renderWindow.Close();
        window.Close();
    });

    [Fact] public void ViewAndScalePersistWithoutDiscardingExistingPreferences()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var model=new MainViewModel(true);var first=new MainWindow(model,true);first.Show();first.UpdateLayout();
        ((Button)first.FindName("LibraryViewToggleButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((Button)first.FindName("LibrarySizeUpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var width=first.LibraryListArtworkWidth;await first.SaveLibraryUiAsync(settings);first.Close();
        var second=new MainWindow(new MainViewModel(true),true);second.Show();await second.RestoreLibraryUiAsync(settings);second.UpdateLayout();
        Assert.Equal(Visibility.Visible,((ListBox)second.FindName("LibraryGameList")).Visibility);Assert.Equal(width,second.LibraryListArtworkWidth);
        Assert.Equal("Cambiar a cuadrícula",((Button)second.FindName("LibraryViewToggleButton")).ToolTip);second.Close();
    });

    [Fact] public void DesktopStatsAndFavoriteUseTheSameGameAndNotifyReadback()=>WpfTestHost.Run(()=>
    {
        var game=new Game{Name="Ficticio",TrackedPlayTime=TimeSpan.FromHours(3),ImportedPlayTime=TimeSpan.FromHours(2)};var item=new LibraryGameItem(game,null);
        Assert.Contains(MainViewModel.FormatDuration(TimeSpan.FromHours(5)),item.TotalPlayTimeText);Assert.False(item.IsInstalled);Assert.Equal("\uE734",item.FavoriteIcon);
        var changes=new List<string?>();item.PropertyChanged+=(_,e)=>changes.Add(e.PropertyName);game.IsFavorite=true;item.NotifyFavoriteChanged();Assert.Equal("\uE735",item.FavoriteIcon);Assert.Contains(nameof(item.FavoriteIcon),changes);Assert.Same(game,item.Game);
    });

    [Fact] public void SidebarSelectionUsesExistingFilterAndPageContracts()
    {
        var converter=new PcLibrarySelectionConverter();Assert.Equal(true,converter.Convert([true,"Todos"],typeof(bool),null!,System.Globalization.CultureInfo.InvariantCulture));Assert.Equal(false,converter.Convert([true,"Favoritos"],typeof(bool),null!,System.Globalization.CultureInfo.InvariantCulture));Assert.Equal(false,converter.Convert([false,"Todos"],typeof(bool),null!,System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact] public void DesktopThemeDoesNotReplaceConsoleResources()=>WpfTestHost.Run(()=>
    {
        var original=WpfTestHost.Application.FindResource("SynCore.Brush.Background");var window=new MainWindow(new MainViewModel(true),true);Assert.NotSame(original,window.FindResource("SynCore.Brush.Background"));Assert.Same(original,WpfTestHost.Application.FindResource("SynCore.Brush.Background"));window.Close();
    });

    [Fact] public void CompactScaleAndViewIconsMatchTheirActions()=>WpfTestHost.Run(()=>
    {
        var window=new MainWindow(new MainViewModel(true),true);window.Show();window.UpdateLayout();var minus=(Button)window.FindName("LibrarySizeDownButton");var plus=(Button)window.FindName("LibrarySizeUpButton");for(var i=0;i<10;i++)minus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.InRange(window.LibraryGridCardWidth,129,130);for(var i=0;i<13;i++)plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.InRange(window.LibraryGridCardWidth,235,240);var toggle=(Button)window.FindName("LibraryViewToggleButton");Assert.Equal("\uE8FD",toggle.Content);toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal("\uE80A",toggle.Content);Assert.Equal(Visibility.Visible,((ListBox)window.FindName("LibraryGameList")).Visibility);Assert.Null(window.FindName("AboutFooter"));Assert.Equal(Environment.MachineName,((TextBlock)window.FindName("PcStorageDrive")).Text);window.Close();
    });
    [Fact] public void CloudSummaryNeverClaimsUnverifiedSuccess()
    {
        Assert.Equal("Drive no conectado",MainWindow.PcCloudPresentation(false,false,false,[]).Text);Assert.Equal("Comprobación pendiente",MainWindow.PcCloudPresentation(true,false,false,[]).Text);Assert.Equal("Se necesita atención",MainWindow.PcCloudPresentation(true,false,true,[]).Text);
        GameCloudStatus State(string state)=>new(Guid.NewGuid(),"Ficticio","","","","",state,true,false,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive);
        Assert.Equal("Comprobación correcta",MainWindow.PcCloudPresentation(true,false,false,[State("Todo sincronizado")]).Text);Assert.Equal("Se necesita atención",MainWindow.PcCloudPresentation(true,false,false,[State("Todo sincronizado"),State("Reparación de nube pendiente")]).Text);
    }
    [Fact] public void CloudIndicatorOpensPerGameDetailsWithoutRunningSynchronization()=>WpfTestHost.Run(()=>
    {
        var vm=new MainViewModel(true);var window=new MainWindow(vm,true);
        var button=Assert.IsType<Button>(window.FindName("PcCloudDetailsButton"));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Equal("Sync",vm.CurrentPage);
        window.Close();
    });

    [Fact] public void CloudSummarySeparatesUninstalledAndPendingFromActualProblems()
    {
        GameCloudStatus State(string status)=>new(Guid.NewGuid(),"Juego ficticio","","","Nube resiliente activa","",status,true,false,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive);
        Assert.Equal("Sin incidencias detectadas",MainWindow.PcCloudPresentation(true,false,false,[State("Todo sincronizado"),State("Falta localizar el juego")]).Text);
        Assert.Equal("Sincronización pendiente",MainWindow.PcCloudPresentation(true,false,false,[State("Falta localizar el juego"),State("Sincronización pendiente")]).Text);
        Assert.Equal("Se necesita atención",MainWindow.PcCloudPresentation(true,false,false,[State("Falta localizar el juego"),State("Conflicto de partidas")]).Text);
        var problem=State("Revisión de partidas pendiente") with{StatusDetails="Verificación rechazada. Conserva ambas versiones."};
        var details=MainWindow.PcCloudDetails([problem]);Assert.Contains(problem.GameName,details);Assert.Contains(problem.Overall,details);Assert.Contains(problem.StatusDetails,details);
    }
    [Fact] public void PendingPackageVerificationIsNotAnErrorOrAClaimOfSync()
    {
        var pending=new GameCloudStatus(Guid.NewGuid(),"Ficticio","Instalación vinculada","Partida local protegida","Nube resiliente activa","Motor resiliente activo","Paquete pendiente de verificación",true,false,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive);
        Assert.Equal("Verificación pendiente",MainWindow.PcCloudPresentation(true,false,false,[pending]).Text);
        Assert.Equal("Se necesita atención",MainWindow.PcCloudPresentation(true,false,false,[pending with{Overall="Reparación de nube pendiente"}]).Text);
        Assert.Equal("Se necesita atención",MainWindow.PcCloudPresentation(true,false,false,[pending,pending with{Overall="Conflicto de partidas"}]).Text);
        Assert.Equal("Se necesita atención",MainWindow.PcCloudPresentation(true,false,true,[pending]).Text);
    }

    [Fact] public void ImportedUninstalledMetadataDoesNotRaiseAttentionOrClaimSync()
    {
        var metadata=new GameCloudStatus(Guid.NewGuid(),"Juego remoto","No instalado en este equipo","Sin partida local en este equipo","Paquete remoto pendiente de verificar","Se comprobará al vincular la instalación","Falta localizar el juego",false,true,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.LegacyUnknown);
        Assert.Equal("Pendiente de vincular",MainWindow.PcCloudPresentation(true,false,false,[metadata]).Text);
        Assert.Equal("Pendiente de vincular",MainWindow.PcCloudPresentation(true,false,false,[metadata with{Overall="Pendiente de vincular"}]).Text);
        Assert.Equal("Se necesita atención",MainWindow.PcCloudPresentation(true,false,false,[metadata with{Overall="Conflicto de partidas"}]).Text);
        Assert.Equal("Se necesita atención",MainWindow.PcCloudPresentation(true,false,false,[metadata with{Overall="Partidas protegidas · Recuperación manual pendiente"}]).Text);
        Assert.Equal("Se necesita atención",MainWindow.PcCloudPresentation(true,false,false,[metadata with{RemoteProtocol=RemoteProtocolVersion.LegacyGenerationV1}]).Text);
    }

    [Theory]
    [InlineData(1.0,true)] [InlineData(1.25,true)] [InlineData(1.5,true)] [InlineData(2.0,true)]
    [InlineData(1.0,false)]
    public void EveryCardSizeKeepsBadgesAndMetadataInside(double scale,bool favoriteState)=>WpfTestHost.Run(()=>
    {
        var model=new MainViewModel(true);model.CurrentPage="Library";
        model.LibraryGames.Add(new(new Game{Name="Juego ficticio",LastPlayedUtc=DateTimeOffset.UtcNow,TrackedPlayTime=TimeSpan.FromHours(12345),IsFavorite=favoriteState},new GameInstallation{IsInstalled=true,LaunchPath=@"C:\Fiction\Game.exe"}));
        var window=new MainWindow(model,true){ShowActivated=false,Left=-10000};window.Show();
        var surface=(FrameworkElement)window.Content;surface.LayoutTransform=new ScaleTransform(scale,scale);surface.Width=1180;surface.Height=760;
        var minus=(Button)window.FindName("LibrarySizeDownButton");var plus=(Button)window.FindName("LibrarySizeUpButton");for(var i=0;i<6;i++)minus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(var size=-3;size<=9;size++)
        {
            surface.Measure(new Size(1180*scale,760*scale));surface.Arrange(new Rect(0,0,1180*scale,760*scale));surface.UpdateLayout();
            var grid=(ListBox)window.FindName("LibraryGridView");var card=(ListBoxItem)grid.ItemContainerGenerator.ContainerFromIndex(0);
            var badge=Descendants<Border>(card).Single(x=>x.Name=="PcInstalledBadge");var favorite=Descendants<Button>(card).Single(x=>x.Name=="PcFavoriteBadge");var p=badge.TranslatePoint(new Point(),card);var f=favorite.TranslatePoint(new Point(),card);
            Assert.Equal(p.Y,f.Y,1);Assert.True(p.X+badge.ActualWidth<=f.X,$"Badge overlap at {size}");
            foreach(var text in Descendants<TextBlock>(card).Where(x=>x.Text.StartsWith("Última vez:")||x.Name=="PcPlayTimeValue"))
            {
                Assert.Equal(TextTrimming.None,text.TextTrimming);if(text.Name=="PcPlayTimeValue")Assert.Equal(TextWrapping.NoWrap,text.TextWrapping);text.Measure(new Size(text.ActualWidth,double.PositiveInfinity));Assert.True(text.DesiredSize.Height<=text.ActualHeight+1);Assert.True(text.TranslatePoint(new Point(),card).Y+text.ActualHeight<Descendants<Button>(card).Single(b=>b.Name=="PcGridPlay").TranslatePoint(new Point(),card).Y);
            }
            foreach(var button in Descendants<Button>(card)){var b=button.TranslatePoint(new Point(),card);Assert.True(b.X>=0&&b.X+button.ActualWidth<=card.ActualWidth+1);Assert.True(b.Y+button.ActualHeight<=card.ActualHeight+1);}
            if(size==-3)
            {
                Directory.CreateDirectory(Output);var snapshot=new RenderTargetBitmap((int)(1180*scale),(int)(760*scale),96,96,PixelFormats.Pbgra32);snapshot.Render(surface);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(snapshot));using var output=File.Create(Path.Combine(Output,$"minimum-{scale}-{favoriteState}.png"));png.Save(output);
            }
            if(size<9)plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Directory.CreateDirectory(Output);var image=new RenderTargetBitmap((int)(1180*scale),(int)(760*scale),96,96,PixelFormats.Pbgra32);image.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using(var file=File.Create(Path.Combine(Output,$"scale-{scale}.png")))encoder.Save(file);window.Close();
    });

    [Fact] public void MaximizedShellRespectsWorkAreaAndKeepsFooterVisible()=>WpfTestHost.Run(()=>
    {
        var window=new MainWindow(new MainViewModel(true),true){ShowActivated=false};window.Show();window.WindowState=WindowState.Maximized;window.UpdateLayout();
        var handle=new System.Windows.Interop.WindowInteropHelper(window).Handle;var screen=System.Windows.Forms.Screen.FromHandle(handle);var source=PresentationSource.FromVisual(window)!;var bounds=source.CompositionTarget!.TransformToDevice.Transform(new Point(window.ActualWidth,window.ActualHeight));
        Assert.InRange(bounds.X,screen.WorkingArea.Width-2,screen.WorkingArea.Width+2);Assert.InRange(bounds.Y,screen.WorkingArea.Height-2,screen.WorkingArea.Height+2);
        foreach(var name in new[]{"PcStorageText","PcCloudSummary","StatusFooter"}){var part=(FrameworkElement)window.FindName(name);Assert.True(part.TranslatePoint(new Point(),window).Y+part.ActualHeight<=window.ActualHeight);}Assert.Equal(146,((ComboBox)window.FindName("LibrarySortSelector")).Width);window.WindowState=WindowState.Normal;window.Close();
    });

    [Fact] public void ExtraCompactSizePersistsAndSortOptionsHaveEnoughSpace()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var first=new MainWindow(new MainViewModel(true),true);first.Show();first.UpdateLayout();for(var i=0;i<6;i++)((Button)first.FindName("LibrarySizeDownButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await first.SaveLibraryUiAsync(settings);first.Close();
        var second=new MainWindow(new MainViewModel(true),true);second.Show();await second.RestoreLibraryUiAsync(settings);await second.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);second.UpdateLayout();Assert.Equal(129,second.LibraryGridCardWidth);Assert.False(((Button)second.FindName("LibrarySizeDownButton")).IsEnabled);
        var sort=(ComboBox)second.FindName("LibrarySortSelector");sort.IsDropDownOpen=true;second.UpdateLayout();
        foreach(var item in sort.Items.Cast<ComboBoxItem>()){var label=new TextBlock{Text=item.Content.ToString(),FontFamily=sort.FontFamily,FontSize=sort.FontSize};label.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));Assert.True(label.DesiredSize.Width+50<sort.ActualWidth);}
        sort.IsDropDownOpen=false;second.Close();
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject value) where T:DependencyObject{for(var i=0;i<VisualTreeHelper.GetChildrenCount(value);i++){var child=VisualTreeHelper.GetChild(value,i);if(child is T found)yield return found;foreach(var nested in Descendants<T>(child))yield return nested;}}
    private static string FindCodigo(){var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!File.Exists(Path.Combine(root.FullName,"SynCore.sln")))root=root.Parent;return root?.FullName??throw new DirectoryNotFoundException();}
    private static void WriteCover(string path,int index)
    {
        var colors=new[]{Colors.SteelBlue,Colors.DarkOliveGreen,Colors.IndianRed,Colors.DarkOrange};var drawing=new DrawingVisual();using(var dc=drawing.RenderOpen()){dc.DrawRectangle(new LinearGradientBrush(colors[index%4],Color.FromRgb(5,14,23),45),null,new Rect(0,0,600,400));for(var n=0;n<7;n++)dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(45,170,240,200)),null,new Point(90*n,40*n),80,120);dc.DrawLine(new Pen(Brushes.LightGray,3),new Point(0,350),new Point(600,50));}var image=new RenderTargetBitmap(600,400,96,96,PixelFormats.Pbgra32);image.Render(drawing);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(path);png.Save(file);
    }
    private sealed class MemorySettings:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult<string?>(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
}
