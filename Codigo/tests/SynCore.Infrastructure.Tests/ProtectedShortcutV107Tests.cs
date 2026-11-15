using Xunit;
using System.Drawing;
using System.Drawing.Imaging;
using SynCore.Infrastructure;
#pragma warning disable CA1416

namespace SynCore.Infrastructure.Tests;

public sealed class ProtectedShortcutV107Tests
{
    [Fact]
    public void ShortcutRoutesOnlyThroughStableGameIdPreflight()
    {
        var shortcut=Read("src","SynCore.Infrastructure","ProtectedShortcutService.cs");
        Assert.Contains("--launch-game {game.Id:D}",shortcut);Assert.Contains("TargetPath=executable",shortcut);Assert.DoesNotContain("game.ExecutablePath",shortcut);
    }

    [Fact]
    public void ExistingInstanceHandlesProtectedLaunchThroughSameCoordinator()
    {
        var agent=Read("src","SynCore.Infrastructure","CloudAgentHost.cs");var app=Read("src","SynCore.App","App.xaml.cs");
        Assert.Contains("\"Launch\" when message.GameId.HasValue",agent);Assert.Contains("launches.LaunchAsync(message.GameId.Value",agent);Assert.Contains("--launch-game",app);
    }

    [Fact]
    public void SelectedPngIsConvertedToAWindowsShortcutIcon()
    {
        var directory=Path.Combine(Path.GetTempPath(),"syncore-shortcut-icon-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);try{var source=Path.Combine(directory,"selected.png");using(var bitmap=new Bitmap(512,512,PixelFormat.Format32bppArgb)){using var graphics=Graphics.FromImage(bitmap);graphics.Clear(Color.DarkGreen);bitmap.Save(source,ImageFormat.Png);}var result=ProtectedShortcutService.ResolveShortcutIcon(source,"fallback.exe");Assert.EndsWith(".shortcut.ico",result,StringComparison.OrdinalIgnoreCase);Assert.True(File.Exists(result));var bytes=File.ReadAllBytes(result);Assert.Equal(new byte[]{0,0,1,0,1,0},bytes[..6]);}finally{try{Directory.Delete(directory,true);}catch{}}
    }

    private static string Read(params string[] parts)
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;
        return File.ReadAllText(Path.Combine([directory?.FullName??throw new DirectoryNotFoundException(),..parts]));
    }
}
