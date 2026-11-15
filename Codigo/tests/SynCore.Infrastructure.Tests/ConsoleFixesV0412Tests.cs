using System.Security.Cryptography;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleFixesV0412Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    

    [Fact] public void GearFocusCannotChangeItsInnerLayout()
    {
        var all=AppFile("ConsoleStyles.xaml");var start=all.IndexOf("x:Key=\"ConsoleIconButton\"",StringComparison.Ordinal);var end=all.IndexOf("x:Key=\"ConsoleCarouselList\"",start,StringComparison.Ordinal);var styles=all[start..end];
        Assert.Contains("BorderThickness=\"{DynamicResource ConsoleBorderFocus}\" Padding=\"9\"",styles);
        Assert.DoesNotContain("TargetName=\"Chrome\" Property=\"BorderThickness\"",styles);
        Assert.DoesNotContain("TargetName=\"IconHost\" Property=\"RenderTransform\"",styles);
    }

    [Fact] public void WindowsGenericApplicationIconIsRejected()
    {
        var path=Path.Combine(Path.GetTempPath(),"gsh-generic-"+Guid.NewGuid().ToString("N")+".ico");
        try
        {
            using(var stream=File.Create(path))System.Drawing.SystemIcons.Application.Save(stream);
            Assert.False(GameArtworkResolver.IsValid(path));
            Assert.Same(GameArtworkResolver.Resolve(null,null),GameArtworkResolver.Resolve(null,path));
        }
        finally{if(File.Exists(path))File.Delete(path);}
    }

    [Fact] public void ReplacementUxSoundsAreOriginalDistinctAndPooled()
    {
        var generator=File.ReadAllText(Path.Combine(Codigo,"scripts","generate-v0412-console-audio.ps1"));
        Assert.DoesNotContain("http",generator,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("PS5",generator,StringComparison.OrdinalIgnoreCase);
        var audio=Path.Combine(Codigo,"Assets","Console","Audio");
        var hashes=new[]{"navigation.wav","accept.wav","back.wav"}.Select(name=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audio,name))))).ToArray();
        Assert.Equal(3,hashes.Distinct().Count());
        var service=AppFile(Path.Combine("Services","ConsoleAmbientSound.cs"));
        Assert.Contains("MoveVoiceCount=5",service);Assert.Contains("ActionVoiceCount=2",service);Assert.Contains("sound==ConsoleUiSound.Move)return true",service);Assert.Contains("AudioCache\",\"v0.4.12",service);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
