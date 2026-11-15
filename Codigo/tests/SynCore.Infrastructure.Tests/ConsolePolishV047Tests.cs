using System.Text.Json;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsolePolishV047Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact] public void PremiumAudioUsesOriginalNovaAndFourVoicePools()
    {
        var nova=Path.Combine(Codigo,"Assets","Console","Audio","ambient-loop.wav");
        using var stream=File.OpenRead(nova);using var reader=new BinaryReader(stream);
        Assert.Equal("RIFF",new string(reader.ReadChars(4)));Assert.True(stream.Length>1_000_000);
        var service=AppFile(Path.Combine("Services","ConsoleAmbientSound.cs"));
        Assert.Contains("MoveVoiceCount=5",service);Assert.Contains("ActionVoiceCount=2",service);Assert.Contains("sound==ConsoleUiSound.Move)return true",service);
        Assert.Contains("ConsoleUiSound.Accept=>\"accept.wav\"",service);Assert.Contains("ConsoleUiSound.Back=>\"back.wav\"",service);
    }

    [Fact] public async Task AudioPreferencesMigrateToNovaAndPreserveExplicitAurora()
    {
        var settings=new MemorySettings();settings.Put(ConsolePreferencesService.Key,"{\"schemaVersion\":5,\"musicTrack\":\"Aurora\"}");
        Assert.Equal("Nova",(await new ConsolePreferencesService(settings).LoadAsync()).MusicTrack);
        settings.Put(ConsolePreferencesService.Key,JsonSerializer.Serialize(new ConsolePreferences{SchemaVersion=6,MusicTrack="Aurora"}));
        Assert.Equal("Aurora",(await new ConsolePreferencesService(settings).LoadAsync()).MusicTrack);
    }

    [Fact] public void MissingAndCorruptArtworkFallBackWithoutThrowing()
    {
        var corrupt=Path.Combine(Path.GetTempPath(),"gsh-cover-"+Guid.NewGuid().ToString("N")+".png");
        try
        {
            File.WriteAllText(corrupt,"not an image");
            Assert.Equal(LibraryImageResolver.DefaultCover,LibraryImageResolver.Resolve(Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".png"),corrupt));
        }
        finally{File.Delete(corrupt);}
    }

    

        private sealed class MemorySettings:SynCore.Core.ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public void Put(string key,string value)=>values[key]=value;
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
