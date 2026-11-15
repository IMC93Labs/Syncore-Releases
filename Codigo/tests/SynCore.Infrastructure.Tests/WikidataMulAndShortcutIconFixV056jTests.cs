using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Text;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class WikidataMulAndShortcutIconFixV056jTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056j-"+Guid.NewGuid().ToString("N"));

    [Fact] public async Task DirectResolverReadsMultilingualWikidataLabelAndAppId()
    {
        var handler=new WikiHandler(includeMulLabel:true);var resolver=Resolver(handler,"mul");var identity=Assert.Single(await resolver.ResolveDirectAsync("Grand Theft Auto V",null,null));Assert.Equal("Q17452",identity.EntityId);Assert.Equal("271590",identity.AppId);Assert.Equal("Grand Theft Auto V",identity.Title);Assert.Contains(handler.Urls,value=>value.Contains("languages=es%7Cen%7Cmul",StringComparison.OrdinalIgnoreCase));Assert.DoesNotContain(handler.Urls,value=>value.Contains("wbsearchentities",StringComparison.OrdinalIgnoreCase));
    }

    [Fact] public async Task DirectTitleIsSafeFallbackWhenWikidataOmitsAllLocalizedLabels()
    {
        var identity=Assert.Single(await Resolver(new WikiHandler(includeMulLabel:false),"fallback").ResolveDirectAsync("Grand Theft Auto V",null,null));Assert.Equal("271590",identity.AppId);Assert.Equal("Grand Theft Auto V",identity.Title);
    }

    [Fact] public async Task ShortcutIconLocationWinsOverResolvedLauncherIcon()
    {
        var launcher=File("GTA V.lnk");var play=File("PlayGTAV.exe");var gta=File("GTA5.exe");var preferred=File("gta5-icon.ico");var generic=File("play-icon.ico");var paths=new AppPaths(false,Path.Combine(root,"profile"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var executables=new IconExecutables(gta,preferred,generic);var resolution=new LaunchTargetResolution(true,launcher,play,null,root,gta+",0",false,[]);var discovery=new GameDiscoveryService(executables,new Shortcut(),new GameRepository(db),new GameInstallationRepository(db),new AuditTrailService(paths,db),paths,launchTargets:new LaunchResolver(resolution));var candidate=await discovery.InspectManualAsync(launcher);Assert.Equal(launcher,candidate.LaunchPath);Assert.Equal(play,candidate.ResolvedExecutablePath);Assert.Equal(preferred,candidate.IconPath);Assert.Contains(gta,executables.WithIconExtraction);Assert.DoesNotContain(play,executables.WithIconExtraction);
    }

    private WikidataGameIdentityResolver Resolver(HttpMessageHandler handler,string profile)=>new(new HttpClient(handler),new AppPaths(false,Path.Combine(root,profile)),TimeSpan.FromSeconds(1),TimeSpan.Zero,1,(_,_)=>Task.CompletedTask);
    private string File(string name){Directory.CreateDirectory(root);var path=Path.Combine(root,name);System.IO.File.WriteAllBytes(path,[]);return Path.GetFullPath(path);}
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class WikiHandler(bool includeMulLabel):HttpMessageHandler
    {
        public List<string> Urls{get;}=[];protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Urls.Add(request.RequestUri!.AbsoluteUri);var label=includeMulLabel?"\"labels\":{\"mul\":{\"value\":\"Grand Theft Auto V\"}},":"\"labels\":{},";var json="{\"entities\":{\"Q17452\":{"+label+"\"aliases\":{},\"claims\":{\"P31\":[{\"mainsnak\":{\"datavalue\":{\"value\":{\"id\":\"Q7889\"}}}}],\"P1733\":[{\"mainsnak\":{\"datavalue\":{\"value\":\"271590\"}}}]}}}}";return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")});}
    }
    private sealed class Shortcut:IShortcutInspectionService{public Task<ShortcutInspectionResult> InspectAsync(string path,CancellationToken ct=default)=>Task.FromResult(new ShortcutInspectionResult(true,path,Path.ChangeExtension(path,".bat"),null,Path.GetDirectoryName(path),null,null,LaunchTargetKind.Script,false,[]));}
    private sealed class LaunchResolver(LaunchTargetResolution value):ILaunchTargetResolver{public Task<LaunchTargetResolution> ResolveAsync(string launchPath,CancellationToken ct=default)=>Task.FromResult(value);}
    private sealed class IconExecutables(string gta,string preferred,string generic):IExecutableInspectionService
    {
        public List<string> WithIconExtraction{get;}=[];public Task<ExecutableInspectionResult> InspectAsync(string path,Guid? gameId=null,CancellationToken ct=default){path=Path.GetFullPath(path);if(gameId.HasValue)WithIconExtraction.Add(path);var icon=gameId.HasValue?(path.Equals(gta,StringComparison.OrdinalIgnoreCase)?preferred:generic):null;return Task.FromResult(new ExecutableInspectionResult(true,path,Path.GetFileNameWithoutExtension(path),"Grand Theft Auto V","Grand Theft Auto V","Rockstar Games","1",Path.GetDirectoryName(path),Path.GetFileNameWithoutExtension(path),icon,false,false,[]));}
    }
}
