using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Rc4PcPhysicalPolishR3Tests
{
    [Fact] public void ImportFooterUsesCompletedGamesAndHidesBarAtCompletion()
    {
        WpfTestHost.Run(()=>
        {
            var main=new MainWindow(new MainViewModel(true),true);main.Show();
            var show=typeof(MainWindow).GetMethod("ShowImportFooter",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var hide=typeof(MainWindow).GetMethod("HideImportFooter",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var bar=Assert.IsType<ProgressBar>(main.FindName("OldSaveImportFooterBar"));
            show.Invoke(main,new object[]{"Preparando",0,0});Assert.True(bar.IsIndeterminate);
            show.Invoke(main,new object[]{"1/3",1,3});Assert.False(bar.IsIndeterminate);Assert.Equal(1,bar.Value);Assert.Equal(3,bar.Maximum);Assert.Equal(Visibility.Visible,bar.Visibility);
            hide.Invoke(main,new object?[]{null});Assert.Equal(Visibility.Collapsed,bar.Visibility);
            main.Close();
        });
    }
    private static readonly string Root=FindRoot();
    private static string App(string file)=>File.ReadAllText(Path.Combine(Root,"Codigo","src","SynCore.App",file));
    private static string FindRoot(){var value=new DirectoryInfo(AppContext.BaseDirectory);while(value is not null&&!Directory.Exists(Path.Combine(value.FullName,"Codigo","src","SynCore.App")))value=value.Parent;return value?.FullName??throw new DirectoryNotFoundException();}

    [Fact] public void CanonicalFrameOwnsBorderRadiusAndInset(){var x=App("MainWindow.xaml");var c=App("MainWindow.xaml.cs");Assert.Contains("x:Name=\"GlobalLayoutFrame\"",x);Assert.Contains("Property=\"BorderThickness\" Value=\"2\"",x);Assert.Contains("Property=\"Padding\" Value=\"0\"",x);Assert.Contains("Property=\"CornerRadius\" Value=\"16\"",x);Assert.Contains("GlobalLayoutFrame_SizeChanged",x+c);}
    [Fact] public void MaximizedFrameHasNoRadiusBorderOrInset(){var x=App("MainWindow.xaml");Assert.Contains("<Setter Property=\"CornerRadius\" Value=\"0\"",x);Assert.Contains("<Setter Property=\"BorderThickness\" Value=\"0\"",x);Assert.Contains("<Setter Property=\"Padding\" Value=\"0\"",x);}
    [Fact] public void PrimaryButtonUsesReadableWhiteText(){var t=App(Path.Combine("Themes","SynCore.Tokens.xaml"));var c=App(Path.Combine("Themes","SynCore.Controls.xaml"));Assert.Contains("#FFFFFFFF",t);Assert.Contains("#FF131617",t);Assert.Contains("#FFB7F52A",t);Assert.Contains("x:Name=\"Label\"",c);Assert.Contains("TextElement.Foreground=\"{DynamicResource SynCore.Brush.AccentForeground}\"",c);Assert.Contains("TextOptions.TextRenderingMode=\"ClearType\"",c);Assert.DoesNotContain("LabelBackdrop",c);Assert.DoesNotContain("DropShadowEffect",c);}
    [Fact] public void PrimaryStatesRetainAccentPalette(){var c=App(Path.Combine("Themes","SynCore.Controls.xaml"));foreach(var state in new[]{"SynCore.Brush.PrimaryHover","SynCore.Brush.PrimaryPressed","SynCore.Brush.Focus"})Assert.Contains(state,c);Assert.DoesNotContain("TargetName=\"Label\" Property=\"TextElement.Foreground\" Value=\"{DynamicResource SynCore.Brush.TextPrimary}\"",c);}
    [Fact] public void LibraryTopActionsUseOneRowAndRetainAllCommands(){var x=App("MainWindow.xaml");Assert.Contains("x:Name=\"LibraryTopActions\"",x);Assert.Contains("<StackPanel x:Name=\"LibraryTopActions\"",x);foreach(var name in new[]{"LibrarySaveHealthButton","LibraryConsoleButton","LibraryAddGameButton"})Assert.Contains($"x:Name=\"{name}\"",x);Assert.Contains("Command=\"{Binding CheckSaveHealthCommand}\"",x);Assert.Contains("ToolTip=\"Añadir juego\"",x);Assert.Contains("CommandParameter=\"Console\"",x);Assert.Contains("x:Name=\"SettingsImportOldSavesButton\" Grid.Column=\"1\" Content=\"Importar partidas\"",x);Assert.Contains("x:Name=\"SettingsConsoleButton\" Grid.Column=\"2\" Content=\"Consola\"",x);Assert.Contains("x:Key=\"SynCore.CompactHeaderSecondary\"",x);Assert.Contains("x:Key=\"SynCore.CompactHeaderPrimary\"",x);Assert.DoesNotContain("Elige un juego y pulsa Jugar",x);}
    [Fact] public void OldSaveImportUsesThemedPreviewFooterAndPerGameRetry(){var x=App("MainWindow.xaml");var ui=App("OldSaveImportUi.cs");Assert.Contains("x:Name=\"OldSaveImportFooterProgress\"",x);Assert.Contains("Click=\"RetryOldSaveImport_Click\"",x);Assert.Contains("SynCore.Card.Elevated",ui);Assert.Contains("SynCore.Input.TextBox",ui);Assert.Contains("SynCore.Input.ComboBox",ui);Assert.Contains("window.DialogResult=true",ui);Assert.Contains("RunOldSaveImportBatchAsync",ui);Assert.Contains("Task.Run(()=>oldSaveImport!.ImportAsync",ui);Assert.Contains("ThemedDialogWindow.ShowOldSaveSource(this)",ui);Assert.DoesNotContain("oldSaveImport.ListAsync()",ui);Assert.DoesNotContain("Reintentar pendientes",ui);}
    [Fact] public void SettingsImportActionsWrapAtMinimumWindowWidth(){WpfTestHost.Run(()=>{var model=new MainViewModel(true);var main=new MainWindow(model,true){Width=760,Height=600};main.Show();model.NavigateCommand.Execute("Settings");main.UpdateLayout();var import=Assert.IsType<Button>(main.FindName("SettingsImportOldSavesButton"));var console=Assert.IsType<Button>(main.FindName("SettingsConsoleButton"));var footer=Assert.IsType<TextBlock>(main.FindName("OldSaveImportFooterProgress"));Assert.True(import.ActualWidth>=150);Assert.Equal(1,Grid.GetRow(import));Assert.Equal(Grid.GetRow(import),Grid.GetRow(console));Assert.Equal(Visibility.Collapsed,footer.Visibility);main.Width=1180;main.UpdateLayout();Assert.Equal(0,Grid.GetRow(import));main.Close();});}

    [Fact] public void DetailsUsesOneCanonicalSurface(){var x=App("ThemedDialogWindow.xaml");Assert.Equal(1,x.Split("x:Name=\"DialogSurface\"",StringSplitOptions.None).Length-1);Assert.DoesNotContain("<Grid Background=\"{DynamicResource SynCore.Brush.Background}\"><Border",x);Assert.DoesNotContain("BrandPurple",x);}
    [Fact] public void DetailsCloseUsesAccentAndCustomChrome(){var x=App("ThemedDialogWindow.xaml");var c=App(Path.Combine("Themes","SynCore.Controls.xaml"));Assert.Contains("x:Name=\"CloseButton\"",x);Assert.Contains("SynCore.Dialog.CloseButton",x+c);Assert.Contains("SynCore.Brush.AccentPressed",c);Assert.Contains("SynCore.Brush.Focus",c);Assert.Contains("WindowStyle=\"None\"",x);}
    [Fact] public void RequiredPcSurfacesRenderAtThreeResolutionsAndFourDpis(){WpfTestHost.Run(()=>{var model=new MainViewModel(true);model.LibraryGames.Add(new LibraryGameItem(new Game{Id=Guid.NewGuid(),Name="Juego de prueba"},null));var main=new MainWindow(model,true);main.Show();var frame=Assert.IsType<Border>(main.FindName("GlobalLayoutFrame"));foreach(var size in new[]{new Size(1920,1080),new Size(2560,1440),new Size(3840,2160)})foreach(var dpi in new[]{96d,120d,144d,192d}){main.WindowState=WindowState.Normal;main.Measure(size);main.Arrange(new Rect(size));main.UpdateLayout();Assert.Equal(new CornerRadius(16),frame.CornerRadius);Assert.Equal(new Thickness(2),frame.BorderThickness);Assert.Equal(new Thickness(0),frame.Padding);var bitmap=new RenderTargetBitmap((int)Math.Min(size.Width,1920),(int)Math.Min(size.Height,1080),dpi,dpi,PixelFormats.Pbgra32);bitmap.Render(main);}main.WindowState=WindowState.Maximized;main.UpdateLayout();Assert.Equal(new CornerRadius(0),frame.CornerRadius);Assert.Equal(new Thickness(0),frame.BorderThickness);var dialog=CreateDialog(new StubTheme());dialog.Owner=main;dialog.Show();dialog.UpdateLayout();var dialogBitmap=new RenderTargetBitmap(520,620,96,96,PixelFormats.Pbgra32);dialogBitmap.Render(dialog);Assert.NotNull(dialog.FindName("DialogSurface"));dialog.Close();main.Close();});}
    private static ThemedDialogWindow CreateDialog(IWindowThemeService theme)=>(ThemedDialogWindow)typeof(ThemedDialogWindow).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single().Invoke(["Juego Â· Detalles","Estado e informaciÃ³n",false,theme,"Aceptar","Cancelar",true,false,false]);
    private sealed class StubTheme:IWindowThemeService{public void Attach(Window window){} }
}
