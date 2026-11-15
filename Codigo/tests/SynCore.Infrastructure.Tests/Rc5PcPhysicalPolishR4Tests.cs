using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Rc5PcPhysicalPolishR4Tests
{
    private static readonly string Root=FindRoot();
    private static string Read(params string[] path)=>File.ReadAllText(Path.Combine(new[]{Root,"Codigo"}.Concat(path).ToArray()));
    private static string FindRoot(){var value=new DirectoryInfo(AppContext.BaseDirectory);while(value is not null&&!Directory.Exists(Path.Combine(value.FullName,"Codigo","src","SynCore.App")))value=value.Parent;return value?.FullName??throw new DirectoryNotFoundException();}

    [Fact] public void WindowBackingAndFrameMeetAtOuterPerimeter(){var x=Read("src","SynCore.App","MainWindow.xaml");Assert.Contains("Background=\"{DynamicResource SynCore.Brush.BorderStrong}\"",x);Assert.Contains("<Setter Property=\"Margin\" Value=\"0\"/>",x);Assert.Contains("x:Name=\"GlobalLayoutFrame\"",x);}
    [Fact] public void MaximizedChromeRemovesRadiusBorderAndGaps(){var x=Read("src","SynCore.App","MainWindow.xaml");foreach(var value in new[]{"CornerRadius\" Value=\"0","BorderThickness\" Value=\"0","Padding\" Value=\"0","Margin\" Value=\"0"})Assert.Contains(value,x);}
    [Fact] public void PrimaryButtonHasDefinitiveContrastContract(){var t=Read("src","SynCore.App","Themes","SynCore.Tokens.xaml");var c=Read("src","SynCore.App","Themes","SynCore.Controls.xaml");Assert.Contains("#FFFFFFFF",t);Assert.Contains("#FF131617",t);Assert.Contains("#FFB7F52A",t);Assert.Contains("TextFormattingMode=\"Display\"",c);Assert.Contains("TextOptions.TextRenderingMode=\"ClearType\"",c);Assert.DoesNotContain("LabelBackdrop",c);Assert.DoesNotContain("DropShadowEffect",c);Assert.DoesNotContain("TargetName=\"Label\" Property=\"TextElement.Foreground\" Value=\"{DynamicResource SynCore.Brush.TextPrimary}\"",c);}
    [Fact] public void GlobalButtonGapTokenCoversRequiredGroups(){var t=Read("src","SynCore.App","Themes","SynCore.Tokens.xaml");Assert.Contains("SynCore.ButtonGap.Left\">8,0,0,0",t);foreach(var file in new[]{"MainWindow.xaml","GameEditorWindow.xaml","ThemedDialogWindow.xaml"})Assert.Contains("SynCore.ButtonGap.Left",Read("src","SynCore.App",file));}
    [Fact] public void ShellUsesCompactFooterAndExpandedMainArea(){var x=Read("src","SynCore.App","MainWindow.xaml");Assert.Contains("<RowDefinition Height=\"48\"/>",x);Assert.Contains("Grid.Row=\"0\" Grid.RowSpan=\"2\"",x);Assert.Contains("x:Name=\"FooterVersion\" Grid.Column=\"2\"",x);Assert.DoesNotContain("x:Name=\"GlobalHeaderVersion\"",x);}
    [Fact] public void InstallerOffersManualLaunchAndUpdaterOptsOut(){var iss=Read("installer","SynCore.iss");var updater=Read("src","SynCore.App","Services","SetupUpdateTransaction.cs");Assert.DoesNotContain("[Run]",iss);Assert.Contains("RedirectionGuard=yes",iss);Assert.Contains("en.FinishedLabel=",iss);Assert.Contains("es.FinishedLabel=",iss);Assert.Contains("Windows Start menu",iss);Assert.Contains("menú Inicio de Windows",iss);Assert.Contains("Filename: \"{app}\\SynCore.exe\"",iss);Assert.Contains("/NOLAUNCH",iss+updater);}
    [Fact] public void PcShellRendersPagesAtThreeResolutions(){WpfTestHost.Run(()=>{var model=new MainViewModel(true);model.LibraryGames.Add(new LibraryGameItem(new Game{Id=Guid.NewGuid(),Name="Juego sintético"},null));var window=new MainWindow(model,true);window.Show();foreach(var page in new[]{"Library","Settings","About"})foreach(var size in new[]{new Size(1920,1080),new Size(2560,1440),new Size(3840,2160)}){model.NavigateCommand.Execute(page);window.Measure(size);window.Arrange(new Rect(size));window.UpdateLayout();var image=new RenderTargetBitmap((int)Math.Min(size.Width,1920),(int)Math.Min(size.Height,1080),96,96,PixelFormats.Pbgra32);image.Render(window);Assert.Equal(48,((Border)window.FindName("StatusFooter")).ActualHeight);}window.Close();});}
}
