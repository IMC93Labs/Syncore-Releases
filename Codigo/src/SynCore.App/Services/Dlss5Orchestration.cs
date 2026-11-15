using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace SynCore.App.Services;

internal sealed class Dlss5Orchestration:IDlss5BackendCatalog
{
    private static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore","Dlss5");
    private static readonly HttpClient Http=new(){Timeout=TimeSpan.FromMinutes(3)};
    // Audit is not a compatibility promise: no complete, licensed consumer/runtime pair has passed review yet.
    // These catalogs can be updated without changing Control Center; never loaded from user/test preferences.
    internal static readonly Dlss5Orchestration Shared=new(new WindowsDlss5HardwareProbe(),new(Http,Path.Combine(Root,"Components")),
        new(Path.Combine(Root,"Preparations")),new WindowsDlss5SessionInspector(),[],new Dictionary<string,Dlss5Recipe>());
    private readonly IDlss5HardwareProbe hardware;private readonly Dlss5ComponentManager components;private readonly Dlss5PreparationManager preparations;
    private readonly IDlss5SessionInspector inspector;private readonly IReadOnlyList<Dlss5Compatibility> compatibility;private readonly IReadOnlyDictionary<string,Dlss5Recipe> recipes;
    private readonly SemaphoreSlim gate=new(1,1);
    internal Dlss5Orchestration(IDlss5HardwareProbe hardware,Dlss5ComponentManager components,Dlss5PreparationManager preparations,
        IDlss5SessionInspector inspector,IReadOnlyList<Dlss5Compatibility> compatibility,IReadOnlyDictionary<string,Dlss5Recipe> recipes)
    {this.hardware=hardware;this.components=components;this.preparations=preparations;this.inspector=inspector;this.compatibility=compatibility;this.recipes=recipes;}
    public IDlss5Backend? Find(Dlss5Session session,Dlss5Gpu gpu)
    {
        if(!Dlss5Capabilities.Supports(gpu))return null;
        var state=preparations.Read(session.Executable);if(state is null||!recipes.TryGetValue(state.RecipeId,out var recipe))return null;
        var route=new Dlss5RouteResolver(compatibility).Resolve(state.Game,gpu,new HashSet<Dlss5AdapterKind>{Dlss5AdapterKind.Feeder});
        return route?.RecipeId==recipe.Id?new FeederAdapter(preparations,recipe,inspector):null;
    }
    internal async Task<bool> PrepareForLaunchAsync(string? executable,string? arguments=null,CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(executable)||!File.Exists(executable)||!Path.GetExtension(executable).Equals(".exe",StringComparison.OrdinalIgnoreCase))return true;
        await gate.WaitAsync(ct).ConfigureAwait(false);bool changed=false;
        try
        {
            var reading=await hardware.ReadAsync(null,null,ct).ConfigureAwait(false);
            var gpu=reading.Adapters.FirstOrDefault(Dlss5Capabilities.Supports);if(gpu is null)return true; // No scans, downloads or game changes on RTX 40.
            if(Dlss5PreparationManager.HasProcess(executable))return true;
            preparations.RecoverInterrupted();var prior=preparations.Read(executable);
            if(prior is not null)
            {
                if(prior.Arguments==(arguments??"")&&recipes.TryGetValue(prior.RecipeId,out var oldRecipe)&&
                    new Dlss5RouteResolver(compatibility).Resolve(prior.Game,gpu,new HashSet<Dlss5AdapterKind>{Dlss5AdapterKind.Feeder}) is not null&&preparations.Reusable(executable,gpu,oldRecipe))
                {ArchiveLogs(executable);Audit("Reused",executable,prior);return true;}
                preparations.Restore(executable);
            }
            var game=await Task.Run(()=>Dlss5GameAnalyzer.Analyze(executable,arguments),ct).ConfigureAwait(false);
            var route=new Dlss5RouteResolver(compatibility).Resolve(game,gpu,new HashSet<Dlss5AdapterKind>{Dlss5AdapterKind.Feeder});
            if(route is null||!recipes.TryGetValue(route.RecipeId,out var recipe)){Audit("UnsupportedGame",executable,game);return true;}
            // First adapter only covers audited D3D11/D3D12 payloads. Vulkan requires a reviewed early-layer deployment.
            if(game.Api is not ("D3D11" or "D3D12")){Audit("UnsupportedDeployment",executable,game);return true;}
            var payload=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var component in recipe.Components)foreach(var file in await components.GetAsync(component,ct).ConfigureAwait(false))payload.Add(file.Key,file.Value);
            if(!payload.TryGetValue("nvngx_dlssnr.dll",out var runtime)||Dlss5GameAnalyzer.Hash(runtime)!=recipe.RuntimeHash||
               !payload.TryGetValue("renodx-dlss5.addon64",out var consumer)||Dlss5GameAnalyzer.Hash(consumer)!=recipe.ConsumerHash||
               !payload.ContainsKey("dlss5-feed.addon64")||!payload.ContainsKey("nvngx_dlss.dll")||!payload.ContainsKey("dxgi.dll"))throw new IOException("Cadena NR incompleta");
            changed=true;preparations.Prepare(game,gpu,recipe,payload,arguments);Audit("PreparedOff",executable,preparations.Read(executable));return true;
        }
        catch(Exception ex)
        {
            Audit("PreparationFailed",executable,ex.Message);
            try{if(changed||preparations.Read(executable) is not null)preparations.Restore(executable);return true;}
            catch(Exception recovery){Audit("RecoveryPending",executable,recovery.Message);return false;}
        }
        finally{gate.Release();}
    }
    internal Task RecoverAsync()=>Task.Run(()=>
    {
        preparations.RecoverInterrupted();foreach(var state in preparations.Pending())
        {if(Dlss5PreparationManager.HasProcess(state.Game.Executable))continue;preparations.RepairOwnIntent(state.Game.Executable);
         if(state.RestorePending)preparations.Restore(state.Game.Executable);else preparations.WriteMode(state.Game.Executable,false);}
    });
    private void ArchiveLogs(string executable)
    {
        var root=Path.GetDirectoryName(executable)!;var destination=Path.Combine(preparations.DirectoryFor(executable),"logs",Guid.NewGuid().ToString("N"));
        foreach(var file in Directory.EnumerateFiles(root).Where(f=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f),@"^(ReShade\.log\d*|dlss5-feed\.log)$")))
        {Directory.CreateDirectory(destination);File.Move(file,Path.Combine(destination,Path.GetFileName(file)));}
    }
    private static void Audit(string action,string executable,object? evidence)
    {
        try{var file=Path.Combine(Root,"orchestration.jsonl");Directory.CreateDirectory(Root);File.AppendAllText(file,JsonSerializer.Serialize(new{At=DateTimeOffset.UtcNow,action,executable,evidence})+Environment.NewLine);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
