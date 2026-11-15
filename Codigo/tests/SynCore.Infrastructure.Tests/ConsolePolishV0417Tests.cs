using System.Security.Cryptography;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsolePolishV0417Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string Read(string file)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",file));

    

    [Fact] public void CurrentTimbreUsesLowerGainAndMoreStableBuffers()
    {
        var service=Read(Path.Combine("Services","ConsoleAmbientSound.cs"));
        foreach(var token in new[]{"MoveHeadroom=.16f","ActionHeadroom=.76f","sound==ConsoleUiSound.Move)return true","PlaybackState==PlaybackState.Playing","DesiredLatency=70,NumberOfBuffers=3"})Assert.Contains(token,service);
        var audio=Path.Combine(Codigo,"Assets","Console","Audio");
        Assert.Equal("2AF497913D295684A30B40E93FADE0E9F1BAB44363D97EFDB39248B975FD15ED",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audio,"navigation.wav")))));
        Assert.Equal("E663546CB06AA732E5411CD469E76FC7E8F666816ABA489CB9C2038D28755D11",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audio,"accept.wav")))));
        Assert.Equal("258B897B5B32D62453654E653D8E92EDAA6ACAF41D2FD368826428AFFE9DC3CE",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(audio,"back.wav")))));
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
