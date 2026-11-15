using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;

namespace SynCore.App.Services;

internal enum MiniArcadeGame { Snake, DinoRun, Flappy, Breakout }

// Separate from saves, Cloud and controller settings. All disk work runs off the UI/launch path.
internal sealed class MiniArcadeState
{
    private static readonly ConcurrentDictionary<string,MiniArcadeState> Instances=new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate=new();
    private readonly string file;
    private Data data=new();
    private Task writer=Task.CompletedTask;
    private long revision;
    private bool writing;
    internal sealed class Data
    {
        public bool Enabled { get; set; }=true;
        public bool Sounds { get; set; }=true;
        public MiniArcadeGame LastGame { get; set; }
        public int[] Records { get; set; }=new int[4];
    }
    internal static MiniArcadeState For(string configDirectory)=>Instances.GetOrAdd(Path.GetFullPath(configDirectory),p=>new(Path.Combine(p,"mini-arcade.json")));
    internal static Task FlushAllAsync()=>Task.WhenAll(Instances.Values.Select(value=>value.FlushAsync()));
    internal MiniArcadeState(string file){this.file=file;Ready=Task.Run(Load);}
    internal Task Ready { get; }
    internal bool Enabled { get{lock(gate)return data.Enabled;} }
    internal bool Sounds { get{lock(gate)return data.Sounds;} }
    internal MiniArcadeGame LastGame { get{lock(gate)return data.LastGame;} }
    internal string? PersistenceError { get; private set; }
    internal int Record(MiniArcadeGame game){lock(gate)return data.Records[(int)game];}
    internal async Task SetEnabledAsync(bool value){await Ready.ConfigureAwait(false);lock(gate){data.Enabled=value;Save();}}
    internal async Task SetSoundsAsync(bool value){await Ready.ConfigureAwait(false);lock(gate){data.Sounds=value;Save();}}
    internal void Select(MiniArcadeGame game){lock(gate){if(data.LastGame==game)return;data.LastGame=game;Save();}}
    internal void ProtectRecord(MiniArcadeGame game,int score){lock(gate){if(score<=data.Records[(int)game])return;data.Records[(int)game]=score;Save();}}
    internal async Task FlushAsync(){await Ready.ConfigureAwait(false);Task pending;lock(gate)pending=writer;await pending.ConfigureAwait(false);}
    private void Load()
    {
        foreach(var path in new[]{file,file+".bak"})
        {
            try
            {
                if(!File.Exists(path))continue;
                var loaded=JsonSerializer.Deserialize<Data>(File.ReadAllText(path));
                if(loaded is null||loaded.Records is not{Length:4}||!Enum.IsDefined(loaded.LastGame))continue;
                for(var i=0;i<4;i++)loaded.Records[i]=Math.Max(0,loaded.Records[i]);
                lock(gate)data=loaded;
                return;
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException){PersistenceError="No se pudo leer el historial de Mini Arcade.";}
        }
    }
    // Called under gate; coalesces scores and never queues one disk task per animation frame.
    private void Save()
    {
        revision++;
        if(writing)return;
        writing=true;writer=Task.Run(WriteLoop);
    }
    private void WriteLoop()
    {
        while(true)
        {
            string json;long snapshot;
            lock(gate){snapshot=revision;json=JsonSerializer.Serialize(data);}
            var temporary=file+".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(temporary,json);
                if(File.Exists(file))File.Replace(temporary,file,file+".bak");else File.Move(temporary,file);
                PersistenceError=null;
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){PersistenceError="Récord en memoria: no se pudo guardar en disco.";}
            lock(gate){if(snapshot==revision){writing=false;return;}}
        }
    }
}
