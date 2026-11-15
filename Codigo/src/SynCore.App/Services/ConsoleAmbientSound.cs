using System.IO;
using System.Security.Cryptography;
using System.Windows;
using SynCore.Infrastructure;
using NAudio.Wave;

namespace SynCore.App.Services;

public enum ConsoleUiSound { Move, Accept, Back, Menu, Error, Notification }

internal sealed class ConsoleUiSoundGate(Func<DateTimeOffset>? now=null)
{
    private static readonly TimeSpan ActionCooldown=TimeSpan.FromMilliseconds(120);
    private readonly Func<DateTimeOffset> clock=now??(()=>DateTimeOffset.UtcNow);
    private readonly Dictionary<ConsoleUiSound,DateTimeOffset> last=[];
    private readonly object sync=new();
    public bool TryEnter(ConsoleUiSound sound)
    {
        if(sound==ConsoleUiSound.Move)return true;
        var current=clock();var cooldown=ActionCooldown;
        lock(sync){if(last.TryGetValue(sound,out var previous)&&current-previous<cooldown)return false;last[sound]=current;return true;}
    }
}

public sealed class ConsoleAudioService : IDisposable
{
    private const int MoveVoiceCount=5;
    private const int ActionVoiceCount=2;
    private const float MoveHeadroom=.16f;
    private const float BackHeadroom=.66f;
    private const float ActionHeadroom=.76f;
    private const float SuccessHeadroom=.84f;
    private const float ErrorHeadroom=.92f;
    private readonly Dictionary<ConsoleUiSound,ConsoleSoundPool> uiPools=[];
    private readonly ConsoleUiSoundGate soundGate=new();
    private readonly SemaphoreSlim fadeGate=new(1,1);
    private readonly string cacheDirectory;
    private readonly string diagnosticPath;
    private ConsolePreferences preferences=new();
    private WaveOutEvent? ambientOutput;
    private AudioFileReader? ambientReader;
    private LoopWaveStream? ambientLoop;
    private string? loadedAmbientName;
    private bool gameMuted,disposed;

    public ConsoleAudioService(AppPaths paths)
    {
        cacheDirectory=Path.GetFullPath(Path.Combine(paths.Root,"AudioCache","v0.4.12"));
        diagnosticPath=Path.Combine(paths.LogsDirectory,"console-audio.log");
        PreloadUiSounds();
    }

    public string AudioStatus { get; private set; }="Preparando audio";
    public string OutputDevice=>"Dispositivo predeterminado de Windows (WaveOut)";
    public string? LastError { get; private set; }
    public bool IsAmbientPlaying=>ambientOutput?.PlaybackState==PlaybackState.Playing&&!gameMuted;
    public bool UsingCustomAmbient=>loadedAmbientName is not null&&!string.Equals(loadedAmbientName,"ambient-loop.wav",StringComparison.OrdinalIgnoreCase);
    public int LoadedUiSounds=>uiPools.Count;
    internal int VoicesPerUiSound=>ActionVoiceCount;

    internal static float AmbientLevel(int volume,bool custom)=>Math.Clamp(volume/100f*(custom?1f:1.2f),0,1.5f);
    private float AmbientVolume=>AmbientLevel(preferences.MusicVolume,UsingCustomAmbient);
    public void Apply(ConsolePreferences value)=>preferences=value;

    public async Task EnterAsync(ConsolePreferences value)
    {
        Apply(value);
        if(!preferences.AmbientMusic){AudioStatus="Música desactivada por el usuario";return;}
        if(!EnsureAmbient())return;
        if(IsAmbientPlaying){ambientReader!.Volume=AmbientVolume;AudioStatus="Audio disponible";WriteDiagnostic("Instancia ambiental existente reutilizada; sin duplicación.");return;}
        ambientReader!.Volume=0;ambientOutput!.Play();await FadeAmbientAsync(AmbientVolume,TimeSpan.FromMilliseconds(650));
        AudioStatus="Audio disponible";WriteDiagnostic($"Reproducción ambiental iniciada. pista={loadedAmbientName}; volumen={preferences.MusicVolume}%; estado={ambientOutput.PlaybackState}.");
    }

    public async Task<bool> TestMusicAsync()
    {
        if(disposed||!EnsureAmbient())return false;
        gameMuted=false;ambientLoop!.Position=0;ambientOutput!.Play();await FadeAmbientAsync(AmbientVolume,TimeSpan.FromMilliseconds(180));
        AudioStatus="Audio disponible";WriteDiagnostic($"Prueba de música iniciada. pista={loadedAmbientName}; estado={ambientOutput.PlaybackState}.");return true;
    }

    public async Task SetPausedForGameAsync(bool paused)
    {
        gameMuted=paused&&preferences.MuteWhenLaunching;if(ambientOutput is null||ambientReader is null)return;
        if(gameMuted){await FadeAmbientAsync(0,TimeSpan.FromMilliseconds(280));ambientOutput.Pause();WriteDiagnostic("Transición de juego: fade-out completado; estado=Paused.");}
        else if(preferences.AmbientMusic){ambientOutput.Play();await FadeAmbientAsync(AmbientVolume,TimeSpan.FromMilliseconds(500));WriteDiagnostic($"Transición de juego: fade-in completado; estado={ambientOutput.PlaybackState}.");}
    }

    public async Task RefreshAmbientAsync()
    {
        if(!preferences.AmbientMusic)
        {
            if(ambientOutput is not null){await FadeAmbientAsync(0,TimeSpan.FromMilliseconds(180));ambientOutput.Pause();}
            AudioStatus="Música desactivada por el usuario";return;
        }
        if(!EnsureAmbient())return;
        if(!gameMuted){var wasPlaying=ambientOutput!.PlaybackState==PlaybackState.Playing;if(!wasPlaying)ambientOutput.Play();if(wasPlaying)ambientReader!.Volume=AmbientVolume;else await FadeAmbientAsync(AmbientVolume,TimeSpan.FromMilliseconds(160));AudioStatus="Audio disponible";}
    }

    public async Task ExitAsync()
    {
        if(ambientOutput is null||ambientReader is null)return;await FadeAmbientAsync(0,TimeSpan.FromMilliseconds(180));ambientOutput.Pause();AudioStatus="Audio en pausa";
    }

    public static Task<bool> ValidateAmbientFileAsync(string? path,CancellationToken ct=default)=>Task.Run(()=>
    {
        ct.ThrowIfCancellationRequested();if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return false;
        try{using var reader=new AudioFileReader(Path.GetFullPath(path));return reader.Length>0&&reader.TotalTime>TimeSpan.Zero&&reader.WaveFormat.SampleRate>0&&reader.WaveFormat.Channels>0;}catch{return false;}
    },ct);

    public bool PlayUi(ConsoleUiSound sound)
    {
        if(disposed||!preferences.InterfaceSounds||preferences.InterfaceVolume<=0)return false;
        if(sound==ConsoleUiSound.Move&&uiPools.Any(value=>value.Key!=ConsoleUiSound.Move&&value.Value.IsPlaying))return false;
        if(!soundGate.TryEnter(sound))return false;
        if(!uiPools.TryGetValue(sound,out var pool)){AudioStatus="Audio no disponible";return false;}
        try
        {
            if(sound!=ConsoleUiSound.Move)foreach(var value in uiPools.Values)value.Stop();
            var headroom=Headroom(sound);
            var voice=pool.Play(preferences.InterfaceVolume/100f*headroom);if(voice==0)return false;AudioStatus="Audio disponible";
            if(sound!=ConsoleUiSound.Move)WriteDiagnostic($"{sound} reproducido. voz={voice}/{pool.VoiceCount}; volumen={preferences.InterfaceVolume}%; margen={headroom:P0}; estado=Playing.");return true;
        }
        catch(Exception ex){LastError=ex.Message;AudioStatus="Audio no disponible";WriteDiagnostic($"ERROR {sound}: {ex}");return false;}
    }

    internal async Task FadeAmbientAsync(float target,TimeSpan duration)
    {
        if(disposed||ambientReader is null)return;target=Math.Clamp(target,0,1.5f);await fadeGate.WaitAsync();
        try
        {
            var start=ambientReader.Volume;var steps=Math.Max(1,(int)(duration.TotalMilliseconds/30));
            for(var i=1;i<=steps&&!disposed;i++){ambientReader.Volume=start+(target-start)*i/steps;await Task.Delay(30);}
        }
        finally{fadeGate.Release();}
    }

    private bool EnsureAmbient()
    {
        const string fallback="ambient-loop.wav";var custom=preferences.CustomAmbientAudioPath;var desired=!string.IsNullOrWhiteSpace(custom)&&File.Exists(custom)?Path.GetFullPath(custom):fallback;
        if(ambientOutput is not null&&string.Equals(loadedAmbientName,desired,StringComparison.OrdinalIgnoreCase))return true;
        ResetAmbient();var path=desired==fallback?Extract(fallback):desired;
        if(path is null||!PrepareAmbient(path,desired)){if(desired==fallback){AudioStatus="Audio no disponible";return false;}path=Extract(fallback);if(path is null||!PrepareAmbient(path,fallback)){AudioStatus="Audio no disponible";return false;}AudioStatus="El sonido personalizado no está disponible; se usa el predeterminado";}
        return true;
    }

    private bool PrepareAmbient(string path,string identity)
    {
        try
        {
            ambientReader=new AudioFileReader(path);ambientReader.Volume=0;ambientLoop=new LoopWaveStream(ambientReader);
            ambientOutput=new WaveOutEvent{DesiredLatency=90,NumberOfBuffers=3};ambientOutput.PlaybackStopped+=AmbientPlaybackStopped;ambientOutput.Init(ambientLoop);
            loadedAmbientName=identity;AudioStatus="Audio disponible";
            WriteDiagnostic($"Música preparada. recurso={Path.GetFileName(identity)}; duración={ambientReader.TotalTime}; salida={OutputDevice}; estado={ambientOutput.PlaybackState}.");return true;
        }
        catch(Exception ex){LastError=ex.Message;AudioStatus="Audio no disponible";WriteDiagnostic($"ERROR música {Path.GetFileName(identity)}: {ex.Message}");ResetAmbient();return false;}
    }

    private void AmbientPlaybackStopped(object? sender,StoppedEventArgs e)
    {
        if(e.Exception is null||disposed)return;LastError=e.Exception.Message;AudioStatus="Audio no disponible";WriteDiagnostic($"ERROR salida ambiental: {e.Exception}");
    }

    private void PreloadUiSounds()
    {
        foreach(var sound in Enum.GetValues<ConsoleUiSound>())
        {
            var path=Extract(FileName(sound));if(path is null)continue;
            var voiceCount=sound==ConsoleUiSound.Move?MoveVoiceCount:ActionVoiceCount;
            try{uiPools[sound]=new ConsoleSoundPool(path,voiceCount);WriteDiagnostic($"{sound} precargado. pool={voiceCount}; backend=WaveOut.");}
            catch(Exception ex){LastError=ex.Message;WriteDiagnostic($"ERROR precarga {sound}: {ex}");}
        }
    }

    private string? Extract(string name)
    {
        try
        {
            Directory.CreateDirectory(cacheDirectory);var target=Path.Combine(cacheDirectory,name);
            using var memory=new MemoryStream();
            if(name=="menu.wav")GenerateMenuSound(memory);
            else
            {
                var resource=Application.GetResourceStream(new Uri($"/SynCore;component/Assets/Console/Audio/{name}",UriKind.Relative));
                if(resource is null){WriteDiagnostic($"ERROR recurso ausente: {name}.");return null;}resource.Stream.CopyTo(memory);
            }
            var bytes=memory.ToArray();var hash=Convert.ToHexString(SHA256.HashData(bytes));
            var valid=File.Exists(target)&&new FileInfo(target).Length==bytes.Length&&Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target)))==hash;
            if(!valid)File.WriteAllBytes(target,bytes);
            WriteDiagnostic($"Recurso localizado: {name}; cache={(valid?"reutilizada":"extraída")}; tamaño={bytes.Length}; sha256={hash}.");return Path.GetFullPath(target);
        }
        catch(Exception ex){LastError=ex.Message;AudioStatus="Audio no disponible";WriteDiagnostic($"ERROR extracción {name}: {ex}");return null;}
    }

    private static void GenerateMenuSound(Stream target)
    {
        const int rate=48000,channels=2,bits=16;const double seconds=.145;var samples=(int)(rate*seconds);using var writer=new BinaryWriter(target,System.Text.Encoding.UTF8,true);var dataSize=samples*channels*(bits/8);
        writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+dataSize);writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);writer.Write((short)1);writer.Write((short)channels);writer.Write(rate);writer.Write(rate*channels*(bits/8));writer.Write((short)(channels*(bits/8)));writer.Write((short)bits);writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));writer.Write(dataSize);
        for(var index=0;index<samples;index++){var position=index/(double)rate;var progress=index/(double)Math.Max(1,samples-1);var envelope=Math.Pow(Math.Sin(Math.PI*progress),1.7);var frequency=510+210*progress;var sample=(short)(Math.Sin(2*Math.PI*frequency*position)*envelope*5200);writer.Write(sample);writer.Write(sample);}
    }

    private void ResetAmbient()
    {
        if(ambientOutput is not null){ambientOutput.PlaybackStopped-=AmbientPlaybackStopped;ambientOutput.Stop();ambientOutput.Dispose();}
        ambientLoop?.Dispose();ambientReader?.Dispose();ambientOutput=null;ambientLoop=null;ambientReader=null;loadedAmbientName=null;
    }

    private void WriteDiagnostic(string message)
    {
        try{Directory.CreateDirectory(Path.GetDirectoryName(diagnosticPath)!);File.AppendAllText(diagnosticPath,$"{DateTimeOffset.Now:O} | {message}{Environment.NewLine}");}catch{}
    }

    public void Dispose()
    {
        disposed=true;ResetAmbient();foreach(var pool in uiPools.Values)pool.Dispose();uiPools.Clear();fadeGate.Dispose();
    }

    internal static float Headroom(ConsoleUiSound sound)=>sound switch{ConsoleUiSound.Move=>MoveHeadroom,ConsoleUiSound.Back=>BackHeadroom,ConsoleUiSound.Notification=>SuccessHeadroom,ConsoleUiSound.Error=>ErrorHeadroom,ConsoleUiSound.Menu=>ActionHeadroom*.92f,_=>ActionHeadroom};
    private static string FileName(ConsoleUiSound sound)=>sound switch{ConsoleUiSound.Move=>"navigation.wav",ConsoleUiSound.Accept=>"accept.wav",ConsoleUiSound.Menu=>"menu.wav",ConsoleUiSound.Back=>"back.wav",ConsoleUiSound.Error=>"error.wav",_=>"notification.wav"};
    private sealed class ConsoleSoundPool : IDisposable
    {
        private readonly Voice[] voices;private int next=-1;
        public bool IsPlaying=>voices.Any(voice=>voice.IsPlaying);
        public int VoiceCount=>voices.Length;
        public ConsoleSoundPool(string path,int count)
        {
            voices=Enumerable.Range(0,count).Select(_=>new Voice(path)).ToArray();
        }
        public int Play(float volume)
        {
            for(var attempt=0;attempt<voices.Length;attempt++)
            {
                var index=Interlocked.Increment(ref next)&int.MaxValue;var voice=voices[index%voices.Length];
                if(voice.TryPlay(volume))return index%voices.Length+1;
            }
            return 0;
        }
        public void Stop(){foreach(var voice in voices)voice.Stop();}
        public void Dispose(){foreach(var voice in voices)voice.Dispose();}
        private sealed class Voice : IDisposable
        {
            private readonly AudioFileReader reader;private readonly WaveOutEvent output;
            public bool IsPlaying=>output.PlaybackState==PlaybackState.Playing;
            public Voice(string path){reader=new AudioFileReader(path);output=new WaveOutEvent{DesiredLatency=70,NumberOfBuffers=3};output.Init(reader);}
            public bool TryPlay(float volume)
            {
                if(output.PlaybackState==PlaybackState.Playing)return false;
                reader.Volume=Math.Clamp(volume,0,1);reader.Position=0;output.Play();return true;
            }
            public void Stop(){if(output.PlaybackState!=PlaybackState.Stopped)output.Stop();reader.Position=0;}
            public void Dispose(){output.Stop();output.Dispose();reader.Dispose();}
        }
    }

    private sealed class LoopWaveStream(WaveStream source) : WaveStream
    {
        public override WaveFormat WaveFormat=>source.WaveFormat;
        public override long Length=>source.Length;
        public override long Position{get=>source.Position;set=>source.Position=value;}
        public override int Read(byte[] buffer,int offset,int count)
        {
            var total=0;
            while(total<count)
            {
                var read=source.Read(buffer,offset+total,count-total);
                if(read==0){if(source.Length==0)break;source.Position=0;continue;}
                total+=read;
            }
            return total;
        }
    }
}
