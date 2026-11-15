using System.Security.Cryptography;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsolePolishV0416Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string Read(string file)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",file));

            

    

    [Fact] public void PreviousNavigationTimbreIsRestoredWithDistortionProtection()
    {
        var service=Read(Path.Combine("Services","ConsoleAmbientSound.cs"));
        foreach(var token in new[]{"MoveHeadroom=.16f","ActionHeadroom=.76f","sound==ConsoleUiSound.Move)return true","PlaybackState==PlaybackState.Playing","if(voice==0)return false"})Assert.Contains(token,service);
        var path=Path.Combine(Codigo,"Assets","Console","Audio","navigation.wav");
        Assert.Equal("2AF497913D295684A30B40E93FADE0E9F1BAB44363D97EFDB39248B975FD15ED",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
