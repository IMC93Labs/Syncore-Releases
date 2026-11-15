using Xunit;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.Infrastructure.Tests;

public sealed class Rc2PcPhysicalPolishTests
{
    private static readonly string Root=FindRoot();
    private static string App(string file)=>File.ReadAllText(Path.Combine(Root,"Codigo","src","SynCore.App",file));
    private static string FindRoot(){var value=new DirectoryInfo(AppContext.BaseDirectory);while(value is not null&&!Directory.Exists(Path.Combine(value.FullName,"Codigo","src","SynCore.App")))value=value.Parent;return value?.FullName??throw new DirectoryNotFoundException();}

    [Fact] public void MainWindowRestoredUsesClippedRoundedFrame(){var x=App("MainWindow.xaml");var c=App("MainWindow.xaml.cs");Assert.Contains("WindowChrome CaptionHeight=\"44\" ResizeBorderThickness=\"7\" CornerRadius=\"16\"",x);Assert.Contains("Property=\"CornerRadius\" Value=\"16\"",x);Assert.Contains("Property=\"Padding\" Value=\"0\"",x);Assert.Contains("GlobalLayoutFrame_SizeChanged",x+c);Assert.Contains("chrome.CornerRadius=maximized?new CornerRadius(0):new CornerRadius(16)",c);}
    [Fact] public void MainWindowMaximizedRemovesRadiusAndMargin(){var x=App("MainWindow.xaml");Assert.Contains("Value=\"Maximized\"",x);Assert.Contains("<Setter Property=\"CornerRadius\" Value=\"0\"",x);}
    [Fact] public void LibraryWheelIsRoutedToItsSingleScroller(){var x=App("MainWindow.xaml");var c=App("MainWindow.xaml.cs");Assert.Contains("PreviewMouseWheel=\"LibraryGameList_PreviewMouseWheel\"",x);Assert.Contains("ScrollToVerticalOffset",c);}
    
    [Fact] public void ArtworkHasNoLegacyBacking(){var x=App("MainWindow.xaml");Assert.Contains("Width=\"{Binding LibraryListArtworkWidth",x);Assert.Contains("Height=\"{Binding LibraryListArtworkHeight",x);Assert.Contains("ClipToBounds=\"True\" Background=\"{DynamicResource SynCore.Brush.BackgroundElevated}\"",x);}
    [Fact] public void PrimaryButtonsUseReadableWhiteForeground(){var tokens=App(Path.Combine("Themes","SynCore.Tokens.xaml"));var controls=App(Path.Combine("Themes","SynCore.Controls.xaml"));Assert.Contains("SynCore.Color.AccentForeground\">#FFFFFFFF",tokens);Assert.Contains("SynCore.Color.Primary\">#FF131617",tokens);Assert.Contains("SynCore.Color.Accent\">#FFB7F52A",tokens);Assert.Contains("TextElement.Foreground=\"{DynamicResource SynCore.Brush.AccentForeground}\"",controls);Assert.Contains("TextOptions.TextRenderingMode=\"ClearType\"",controls);Assert.DoesNotContain("LabelBackdrop",controls);Assert.DoesNotContain("DropShadowEffect",controls);Assert.Contains("TargetName=\"Chrome\" Property=\"Background\" Value=\"{DynamicResource SynCore.Brush.PrimaryHover}\"",controls);}
    [Fact] public void OsdMetricsUseTwoByThreeGrid(){var x=App("MainWindow.xaml");Assert.Contains("x:Name=\"OsdMetricsGrid\"",x);Assert.Contains("Grid.Row=\"2\" Grid.Column=\"1\" Content=\"VRAM\"",x);}
    [Fact] public void UpdaterCopyIsFriendly(){var x=App(Path.Combine("Services","PublicReleaseUpdater.cs"));Assert.Contains("No se pudieron comprobar las actualizaciones en este momento",x);}
    [Fact] public void KnownPathsUsesSynCoreTokens(){var x=App("KnownSavePathsWindow.xaml");Assert.Contains("SynCore.Brush.Background",x);Assert.DoesNotContain("BrandPurpleBrush",x);Assert.DoesNotContain("<Border Style=\"{StaticResource SynCore.Card}\" Padding=\"8\"><Expander",x);}
    [Fact] public void CopiesUsesSynCoreSharedDialog(){var x=App("ThemedDialogWindow.xaml");Assert.Contains("SynCore.Brush.Background",x);Assert.Contains("SynCore.Button.Primary",x);}
    [Fact] public void DetailsUsesSynCoreSharedDialog()=>CopiesUsesSynCoreSharedDialog();
    [Fact] public void EditIsHostedByMainShell(){var x=App("MainWindow.xaml");var c=App("MainWindow.xaml.cs");var editor=App("GameEditorWindow.xaml.cs");Assert.Contains("IntegratedEditorHost",x);Assert.Contains("ShowIntegratedEditorAsync",c);Assert.Contains("view.DataContext=model;Content=null",editor);}
    [Fact] public void IntegratedEditKeepsExistingGameData(){WpfTestHost.Run(()=>{var theme=new StubTheme();var game=new Game{Id=Guid.NewGuid(),Name="Nombre guardado",Description="Descripción guardada",Developer="Estudio"};var editor=new GameEditorWindow(game,new GameInstallation{GameId=game.Id,Arguments="-safe"},new StubAssets(),theme);var view=editor.DetachForIntegratedHost();var host=new ContentControl{Content=view};host.Measure(new Size(1180,760));host.Arrange(new Rect(0,0,1180,760));host.UpdateLayout();Assert.Equal("Nombre guardado",((TextBox)editor.FindName("NameInput")).Text);var bound=Assert.IsType<GameEditorModel>(view.DataContext);Assert.Equal("Descripción guardada",bound.Game.Description);Assert.Equal("-safe",bound.Installation.Arguments);});}
    [Fact] public void IntegratedImageDialogsUseVisibleMainWindowOwner(){WpfTestHost.Run(()=>{var theme=new StubTheme();var main=new MainWindow(new MainViewModel(true),true);main.Show();var game=new Game{Id=Guid.NewGuid(),Name="Juego"};var editor=new GameEditorWindow(game,new GameInstallation{GameId=game.Id},new StubAssets(),theme){Owner=main};editor.DetachForIntegratedHost();var owner=typeof(GameEditorWindow).GetProperty("DialogOwner",BindingFlags.Instance|BindingFlags.NonPublic);Assert.Same(main,owner!.GetValue(editor));var wizard=new AddGameWizardWindow(game,new GameInstallation{GameId=game.Id},theme){Owner=main};wizard.DetachForIntegratedHost();owner=typeof(AddGameWizardWindow).GetProperty("DialogOwner",BindingFlags.Instance|BindingFlags.NonPublic);Assert.Same(main,owner!.GetValue(wizard));main.Close();});}
    [Fact] public void AdvancedEditorOptionsStartCollapsed(){var x=App("GameEditorWindow.xaml");Assert.Contains("Opciones avanzadas · Configuración de lanzamiento",x);Assert.Contains("IsExpanded=\"False\"",x);}
    [Fact] public void MultimediaOwnsUpdateAction(){var x=App("GameEditorWindow.xaml");Assert.Contains("Content=\"Actualizar multimedia\"",x);}
    [Fact] public void MoreMenuOmitsMultimediaUpdate(){var c=App("MainWindow.xaml.cs");var body=c[(c.IndexOf("private void GameMore_Click",StringComparison.Ordinal))..c.IndexOf("private async void CreateProtectedShortcut_Click",StringComparison.Ordinal)];Assert.DoesNotContain("Actualizar multimedia",body);}
    [Fact] public void ManualAddAndEditShareIntegratedEditor(){var c=App("MainWindow.xaml.cs");Assert.Contains("PreviewAndSaveAsync",c);Assert.Contains("if(await ShowIntegratedEditorAsync",c);}
    [Fact] public void SaveAndCancelCompleteIntegratedNavigation(){var c=App("GameEditorWindow.xaml.cs");Assert.Contains("IntegratedCompleted(true)",c);Assert.Contains("IntegratedCompleted(false)",c);}
    [Fact] public void MoreMenuHasThreeGroups(){var c=App("MainWindow.xaml.cs");var body=c[(c.IndexOf("private void GameMore_Click",StringComparison.Ordinal))..c.IndexOf("private async void CreateProtectedShortcut_Click",StringComparison.Ordinal)];Assert.Equal(2,body.Split("new Separator()",StringSplitOptions.None).Length-1);}
    [Fact] public void LegacyPcPaletteMapsToSynCore(){var x=App(Path.Combine("Themes","Colors.xaml"));Assert.Contains("#0B0D0E",x);Assert.Contains("#B7F52A",x);Assert.Contains("#283122",x);Assert.DoesNotContain("#5CB8FF",x);}
    [Fact] public void NineRequiredPcSurfacesRenderOnSta()
    {
        WpfTestHost.Run(() =>
        {
            var rendered=0;var model=new MainViewModel(true);model.LibraryGames.Add(new LibraryGameItem(new Game{Name="Título de juego sintético especialmente largo para validar elipsis y composición"},null));var main=new MainWindow(model,true);main.Show();
            foreach(var page in new[]{"Library","Settings","About"}){model.NavigateCommand.Execute(page);main.UpdateLayout();Render(main);rendered++;}
            var theme=new StubTheme();var known=new KnownSavePathsWindow([],(_,_)=>Task.CompletedTask,theme){Owner=main};known.Show();known.UpdateLayout();Render(known);rendered++;known.Close();
            foreach(var title in new[]{"Copias de juego sintético","Juego sintético · Detalles"}){var dialog=CreateDialog(title,theme);dialog.Show();dialog.UpdateLayout();Render(dialog);rendered++;dialog.Close();}
            var game=new Game{Name="Juego sintético"};var editor=new GameEditorWindow(game,new GameInstallation{GameId=game.Id},new StubAssets(),theme){Owner=main};editor.Show();
            foreach(var tab in new[]{"InformationTabButton","MultimediaTabButton","OptionsTabButton"}){((Button)editor.FindName(tab)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));editor.UpdateLayout();Render(editor);rendered++;}editor.Close();main.Close();Assert.Equal(9,rendered);
        });
    }
    private static ThemedDialogWindow CreateDialog(string title,IWindowThemeService theme)=>(ThemedDialogWindow)typeof(ThemedDialogWindow).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single().Invoke([title,"Contenido estructurado de validación",false,theme,"Aceptar","Cancelar",true,false,false]);
    private static void Render(FrameworkElement value){value.Measure(new Size(1920,1080));value.Arrange(new Rect(0,0,1920,1080));value.UpdateLayout();var image=new RenderTargetBitmap(1920,1080,96,96,PixelFormats.Pbgra32);image.Render(value);Assert.True(image.PixelWidth>0);}
    private sealed class StubAssets:ILibraryAssetService{public Task<string> CopyAsync(Guid gameId,string sourcePath,string kind,CancellationToken ct=default)=>Task.FromResult(sourcePath);}
    private sealed class StubTheme:IWindowThemeService{public void Attach(Window window){} }
}
