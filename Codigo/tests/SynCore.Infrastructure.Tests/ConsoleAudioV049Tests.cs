using System.Security.Cryptography;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleAudioV049Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string Audio(string name)=>Path.Combine(Codigo,"Assets","Console","Audio",name);
    private static string Service=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","Services","ConsoleAmbientSound.cs"));

    [Fact] public void DefinitivePackContainsExactlySixEmbeddedPcmWavs()
    {
        var expected=new[]{"accept.wav","ambient-loop.wav","back.wav","error.wav","navigation.wav","notification.wav"};
        Assert.Equal(expected,Directory.GetFiles(Path.Combine(Codigo,"Assets","Console","Audio"),"*.wav").Select(Path.GetFileName).Order().ToArray());
        Assert.Contains(@"Assets\Console\Audio\*.wav",File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","SynCore.App.csproj")));
        foreach(var file in expected){var info=Read(file);Assert.Equal(1,info.Format);Assert.Equal(2,info.Channels);Assert.Equal(48000,info.Rate);Assert.Equal(16,info.Bits);}
    }

    [Fact] public void DurationsMatchThePremiumInteractionContract()
    {
        Assert.InRange(Read("navigation.wav").Seconds,.045,.110);Assert.InRange(Read("accept.wav").Seconds,.120,.300);
        Assert.InRange(Read("back.wav").Seconds,.100,.210);Assert.InRange(Read("ambient-loop.wav").Seconds,31.9,32.1);
        Assert.InRange(Read("error.wav").Seconds,.18,.27);Assert.InRange(Read("notification.wav").Seconds,.25,.37);
    }

    [Fact] public void EveryWaveHasHeadroomSignalAndDistinctContent()
    {
        var hashes=new HashSet<string>();
        foreach(var file in Directory.GetFiles(Path.Combine(Codigo,"Assets","Console","Audio"),"*.wav"))
        {
            var bytes=File.ReadAllBytes(file);var peak=0;for(var offset=44;offset+1<bytes.Length;offset+=2)peak=Math.Max(peak,Math.Abs(BitConverter.ToInt16(bytes,offset)));
            Assert.InRange(peak,300,30000);Assert.True(hashes.Add(Convert.ToHexString(SHA256.HashData(bytes))));
        }
    }

    [Fact] public void PoolingDebounceSingleAmbientAndFadesAreExplicit()
    {
        foreach(var token in new[]{"MoveVoiceCount=5","ActionVoiceCount=2","MoveHeadroom=.16f","ActionHeadroom=.76f","sound==ConsoleUiSound.Move)return true","ConsoleSoundPool","const string fallback=\"ambient-loop.wav\"","Instancia ambiental existente reutilizada","SetPausedForGameAsync","FadeAmbientAsync","SHA256.HashData","AudioCache\",\"v0.4.12"})Assert.Contains(token,Service);
        Assert.Contains("ConsoleUiSound.Move=>\"navigation.wav\"",Service);Assert.Contains("ConsoleUiSound.Accept=>\"accept.wav\"",Service);Assert.Contains("ConsoleUiSound.Back=>\"back.wav\"",Service);
    }

    [Fact] public void NewAndMissingPreferencesKeepSafeAudibleDefaults()
    {
        var value=new ConsolePreferences();Assert.True(value.AmbientMusic);Assert.Equal(25,value.MusicVolume);Assert.True(value.InterfaceSounds);Assert.Equal(65,value.InterfaceVolume);
    }

    private static WavInfo Read(string name)
    {
        using var stream=File.OpenRead(Audio(name));using var reader=new BinaryReader(stream);
        Assert.Equal("RIFF",new string(reader.ReadChars(4)));reader.ReadInt32();Assert.Equal("WAVE",new string(reader.ReadChars(4)));Assert.Equal("fmt ",new string(reader.ReadChars(4)));
        reader.ReadInt32();var format=reader.ReadInt16();var channels=reader.ReadInt16();var rate=reader.ReadInt32();reader.ReadInt32();reader.ReadInt16();var bits=reader.ReadInt16();
        Assert.Equal("data",new string(reader.ReadChars(4)));var data=reader.ReadInt32();return new(format,channels,rate,bits,data/(double)(rate*channels*(bits/8)));
    }
    private sealed record WavInfo(short Format,short Channels,int Rate,short Bits,double Seconds);
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
