using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GoogleDriveManualRecoveryT3RealTests
{
    [Fact]
    public async Task ManualRecovery_T3_orphan_scan_read_only_real()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_MANUAL_RECOVERY_T3_SCAN")!="1")return;
        var (api,credential,_,_)=await ContextAsync();var items=(await api.ListAsync(credential.RootFolderId!,new Dictionary<string,string>())).Where(IsProbe).Select(value=>new{value.Id,value.Name,Properties=value.AppProperties}).ToArray();var output=Environment.GetEnvironmentVariable("SYNCORE_MANUAL_RECOVERY_T3_SCAN_JSON")??throw new InvalidOperationException("Missing scan output path");Directory.CreateDirectory(Path.GetDirectoryName(output)!);await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{Count=items.Length,Resources=items}));Console.WriteLine($"T3_ORPHAN_COUNT={items.Length}");
    }

    [Fact]
    public async Task ManualRecovery_T3_multi_pc_interruption_real()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_MANUAL_RECOVERY_T3_REAL")!="1")return;
        var (api,credential,client,paths)=await ContextAsync();var probe=Guid.NewGuid();var game=Guid.NewGuid();var set=Guid.NewGuid();GoogleDriveItem? root=null;var temp=Path.Combine(Path.GetTempPath(),"SynCore-T3-real-"+probe.ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            var marker=Marker(probe,game,set,client.InstallationId);root=await api.CreateFolderAsync(credential.RootFolderId!,"SYNCORE-MANUAL-RECOVERY-T3-PROBE-"+probe.ToString("N"),marker);var localCredentials=new MemoryCredentialStore();await localCredentials.SaveCredentialAsync(new(){ClientId=credential.ClientId,RefreshToken=credential.RefreshToken,AccountId=credential.AccountId,RootFolderId=root.Id,Scopes=credential.Scopes.ToList()});var a=new GoogleDriveImmutableCloudStore(api,localCredentials,new SavePackageCodec(),new AppPaths(false,Path.Combine(temp,"A")));var n=Save(temp,"N","N");var n1=Save(temp,"N1","N+1");var n2=Save(temp,"N2","N+2");var s0=Snapshot(game,set,n,"pkg-n",null,"commit-n");await a.PublishManualRecoveryAsync(s0);
            var s1=Snapshot(game,set,n1,"pkg-n1","pkg-n","commit-n1");var pending=Assert.IsType<ManualRecoveryPreparation>(await a.PrepareManualRecoveryAsync(s1));Console.WriteLine("T3_A_INTERRUPTED_AFTER_PREPARE=PASS");
            var b=new GoogleDriveImmutableCloudStore(api,localCredentials,new SavePackageCodec(),new AppPaths(false,Path.Combine(temp,"B")));Assert.False(await b.IsManualRecoveryCurrentAsync(game,"pkg-n1","pkg-n",s1.PortablePath));await b.PromoteManualRecoveryAsync(s1,pending);Assert.True(await b.IsManualRecoveryCurrentAsync(game,"pkg-n1","pkg-n",s1.PortablePath));Console.WriteLine("T3_PC_B_RESTORE_N1=PASS");
            var s2=Snapshot(game,set,n2,"pkg-n2","pkg-n1","commit-n2");await b.PublishManualRecoveryAsync(s2);Assert.True(await b.IsManualRecoveryCurrentAsync(game,"pkg-n2","pkg-n1",s2.PortablePath));Console.WriteLine("T3_PC_B_ADVANCE_N2=PASS");
            var c=new GoogleDriveImmutableCloudStore(api,localCredentials,new SavePackageCodec(),new AppPaths(false,Path.Combine(temp,"C")));await Assert.ThrowsAnyAsync<Exception>(()=>c.PromoteManualRecoveryAsync(s1,pending));Assert.True(await c.IsManualRecoveryCurrentAsync(game,"pkg-n2","pkg-n1",s2.PortablePath));await c.PublishManualRecoveryAsync(s2);Console.WriteLine("T3_CONTEXT_C_RECONCILED=PASS");Console.WriteLine("T3_IDEMPOTENT=PASS");
        }
        finally
        {
            if(root is not null){await DeleteProbeAsync(api,root.Id,probe);Assert.Null(await api.GetAsync(root.Id));Console.WriteLine("T3_CLEANUP_ZERO=PASS");}if(Directory.Exists(temp))Directory.Delete(temp,true);
        }
    }

    private static async Task<(IGoogleDriveApi Api,GoogleCredentialRecord Credential,GoogleOAuthClientConfiguration Client,AppPaths Paths)> ContextAsync(){var paths=new AppPaths(false);var persisted=new GoogleCredentialStore(paths);var credential=await persisted.LoadCredentialAsync()??throw new InvalidOperationException("credentials missing");var client=await persisted.LoadClientConfigurationAsync()??throw new InvalidOperationException("client configuration missing");var http=new HttpClient{Timeout=TimeSpan.FromSeconds(60)};var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(persisted,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official)),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));return(api,credential,client,paths);}
    private static Dictionary<string,string> Marker(Guid probe,Guid game,Guid set,Guid installation)=>new(){{"DeferredChaos","true"},{"ProbeId",probe.ToString("N")},{"GameId",game.ToString("N")},{"SaveSetId",set.ToString("N")},{"gshType","manual-recovery-t3-probe"},{"gshInstallation",installation.ToString("N")}};
    private static bool IsProbe(GoogleDriveItem item)=>item.Name.StartsWith("SYNCORE-MANUAL-RECOVERY-T3-PROBE-",StringComparison.Ordinal)&&item.AppProperties.GetValueOrDefault("DeferredChaos")=="true"&&!string.IsNullOrWhiteSpace(item.AppProperties.GetValueOrDefault("ProbeId"));
    private static ManualRecoverySnapshot Snapshot(Guid game,Guid set,string source,string current,string? previous,string commit)=>new(game,set,"Synthetic T3",source,null,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"README",current,previous,null,@"%APPDATA%\Save",source,commit,current);
    private static string Save(string root,string name,string value){var path=Path.Combine(root,name);Directory.CreateDirectory(path);File.WriteAllText(Path.Combine(path,"slot.sav"),value);return path;}
    private static async Task DeleteProbeAsync(IGoogleDriveApi api,string id,Guid probe){var item=await api.GetAsync(id);if(item is null)return;if(item.AppProperties.GetValueOrDefault("DeferredChaos")!="true"||item.AppProperties.GetValueOrDefault("ProbeId")!=probe.ToString("N"))throw new InvalidOperationException("cleanup barrier");foreach(var child in await api.ListAsync(id,new Dictionary<string,string>()))await DeleteTreeAsync(api,child.Id);await api.DeleteAsync(id);}
    private static async Task DeleteTreeAsync(IGoogleDriveApi api,string id){var item=await api.GetAsync(id);if(item is null)return;if(item.MimeType=="application/vnd.google-apps.folder")foreach(var child in await api.ListAsync(id,new Dictionary<string,string>()))await DeleteTreeAsync(api,child.Id);await api.DeleteAsync(id);}
}
