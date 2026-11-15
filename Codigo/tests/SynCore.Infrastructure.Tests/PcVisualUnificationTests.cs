using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class PcVisualUnificationTests
{
    [Theory]
    [InlineData(0,7,"0h:07 min")] [InlineData(0,58,"0h:58 min")] [InlineData(1,19,"1h:19 min")] [InlineData(3,4,"3h:04 min")] [InlineData(125,8,"125h:08 min")]
    public void DesktopDurationKeepsAllHoursAndMinutes(int hours,int minutes,string expected)
    {
        var game=new Game{TrackedPlayTime=TimeSpan.FromHours(hours),ImportedPlayTime=TimeSpan.FromMinutes(minutes)};var item=new LibraryGameItem(game,null);
        Assert.Equal(expected,item.PcPlayTimeText);Assert.Equal(TimeSpan.FromHours(hours),game.TrackedPlayTime);Assert.Equal(TimeSpan.FromMinutes(minutes),game.ImportedPlayTime);
    }
    [Theory] [InlineData(1d)] [InlineData(1.25)] [InlineData(1.5)]
    public void ArtworkButtonsAreClientHitTargetsAcrossTheirEntireSurface(double scale)=>WpfTestHost.Run(()=>
    {
        var window=new AddGameWizardWindow(new Game{Name="Ficción"},new GameInstallation(),new Theme()){Left=40,Top=40,ShowActivated=false};
        PcDialogPresentation.Attach(window);window.Show();
        var surface=(FrameworkElement)window.Content;surface.LayoutTransform=new ScaleTransform(scale,scale);
        Assert.Same(window.FindResource("Pc.DialogPrimary"),((Button)window.FindName("NextButton")).Style);
        var viewer=(Grid)window.FindName("ArtworkViewer");viewer.Visibility=Visibility.Visible;window.UpdateLayout();
        Assert.True(WindowChrome.GetIsHitTestVisibleInChrome(viewer));
        var buttons=Descendants<Button>(viewer).ToArray();Assert.Equal(2,buttons.Length);
        foreach(var button in buttons)foreach(var fraction in new[]{0.15,0.5,0.85})
        {
            var local=new Point(button.ActualWidth/2,button.ActualHeight*fraction);var position=button.TranslatePoint(local,window);
            var hit=window.InputHitTest(position) as DependencyObject;while(hit is not null&&hit is not Button)hit=VisualTreeHelper.GetParent(hit);Assert.Same(button,hit);
            var screen=button.PointToScreen(local);Assert.Equal(1,NativeHit(window,screen));
        }
        // Reproduce the former non-client obstruction with only the old overlay flag.
        if(scale==1)
        {
            WindowChrome.SetIsHitTestVisibleInChrome(viewer,false);var button=buttons[0];var top=button.PointToScreen(new Point(button.ActualWidth/2,3));Assert.Equal(2,NativeHit(window,top));WindowChrome.SetIsHitTestVisibleInChrome(viewer,true);Assert.Equal(1,NativeHit(window,top));
        }
        Snapshot(window,$"viewer-{scale}");viewer.Visibility=Visibility.Collapsed;
        var page=typeof(AddGameWizardWindow).GetField("page",BindingFlags.Instance|BindingFlags.NonPublic)!;var update=typeof(AddGameWizardWindow).GetMethod("Update",BindingFlags.Instance|BindingFlags.NonPublic)!;
        for(var index=0;index<4;index++)
        {
            page.SetValue(window,index);update.Invoke(window,null);window.UpdateLayout();
            foreach(var name in new[]{"BackButton","NextButton"}){var button=(Button)window.FindName(name);var point=button.TranslatePoint(new Point(),window);Assert.True(point.Y+button.ActualHeight<=window.ActualHeight+1);}
            if(index==1){Assert.Same(window.FindResource("Pc.DialogTextBox"),((TextBox)window.FindName("NameBox")).Style);var next=(Button)window.FindName("NextButton");var label=Descendants<TextBlock>(next).Single();Assert.Equal(Color.FromRgb(7,16,8),((SolidColorBrush)label.Foreground).Color);}
            Snapshot(window,$"step-{index+2}-{scale}");
        }
        window.Close();
    });
    [Fact] public void DialogPaletteIsLocalAndAppliedOnlyToPcOwners()=>WpfTestHost.Run(()=>
    {
        var accent=Application.Current.FindResource("SynCore.Brush.Accent");var pc=new MainWindow(new MainViewModel(true),true);pc.Show();
        var child=new Window{Owner=pc,Content=new StackPanel(),ShowActivated=false};PcDialogPresentation.Apply(child);
        Assert.Equal(Color.FromRgb(187,250,24),((SolidColorBrush)child.FindResource("SynCore.Brush.Primary")).Color);Assert.Same(accent,Application.Current.FindResource("SynCore.Brush.Accent"));
        var count=child.Resources.MergedDictionaries.Count;PcDialogPresentation.Apply(child);Assert.Equal(count,child.Resources.MergedDictionaries.Count);
        var unrelated=new Window();PcDialogPresentation.Apply(unrelated);Assert.Empty(unrelated.Resources.MergedDictionaries);Assert.False(PcDialogPresentation.IsDesktopDialog(pc));unrelated.Close();child.Close();pc.Close();
    });
    [Theory] [InlineData(1d)] [InlineData(1.25)] [InlineData(1.5)]
    public void EditorAndFolderDialogsShareThePaletteWithoutChangingDraftData(double scale)=>WpfTestHost.Run(()=>
    {
        var game=new Game{Name="Juego de prueba",Description="Descripción ficticia",TrackedPlayTime=TimeSpan.FromHours(12)};
        var editor=new GameEditorWindow(game,new GameInstallation(),new Assets(),new Theme()){ShowActivated=false};PcDialogPresentation.Attach(editor);editor.Show();((FrameworkElement)editor.Content).LayoutTransform=new ScaleTransform(scale,scale);editor.UpdateLayout();
        Assert.IsType<LinearGradientBrush>(((Panel)editor.Content).Background);Assert.Equal("Juego de prueba",game.Name);Assert.Equal(TimeSpan.FromHours(12),game.TrackedPlayTime);
        for(var tab=0;tab<3;tab++){typeof(GameEditorWindow).GetMethod("ShowEditorTab",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(editor,[tab]);editor.UpdateLayout();Snapshot(editor,$"editor-{tab}-{scale}");}editor.Close();
        var paths=new KnownSavePathEditorWindow(game.Name,[new("%APPDATA%/Fiction","C:/Fiction")]){ShowActivated=false};paths.Show();((FrameworkElement)paths.Content).LayoutTransform=new ScaleTransform(scale,scale);paths.UpdateLayout();Assert.IsType<LinearGradientBrush>(((Border)paths.Content).Background);Snapshot(paths,$"folders-{scale}");paths.Close();
    });
    private sealed class Assets:ILibraryAssetService{public Task<string> CopyAsync(Guid gameId,string sourcePath,string kind,CancellationToken ct=default)=>throw new InvalidOperationException("No writes in layout tests");}
    private static long NativeHit(Window window,Point screen)=>SendMessage(new WindowInteropHelper(window).Handle,0x84,IntPtr.Zero,new IntPtr(((int)screen.Y&0xffff)<<16|((int)screen.X&0xffff))).ToInt64();
    [DllImport("user32.dll")]private static extern IntPtr SendMessage(IntPtr window,int message,IntPtr wParam,IntPtr lParam);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject{for(var n=0;n<VisualTreeHelper.GetChildrenCount(root);n++){var child=VisualTreeHelper.GetChild(root,n);if(child is T match)yield return match;foreach(var nested in Descendants<T>(child))yield return nested;}}
    private static void Snapshot(Window window,string name)
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!File.Exists(Path.Combine(root.FullName,"SynCore.sln")))root=root.Parent;var dir=Path.Combine(root!.FullName,"artifacts/pc-compact-complete-20261015/visual");Directory.CreateDirectory(dir);
        var surface=(FrameworkElement)window.Content;var image=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(surface);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(dir,name+".png"));png.Save(file);
    }
    private sealed class Theme:IWindowThemeService{public void Attach(Window window){}}
}
