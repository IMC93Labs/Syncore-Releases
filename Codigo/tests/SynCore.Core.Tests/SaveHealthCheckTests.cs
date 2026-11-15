using SynCore.Core;
using Xunit;

namespace SynCore.Core.Tests;

public sealed class SaveHealthCheckTests
{
    private static readonly Guid GameId=Guid.NewGuid();private static readonly Guid DeviceId=Guid.NewGuid();

    [Fact] public async Task CorrectJunctionIsGreen()
    {
        var service=Service(SavePathEntryKind.ReparsePoint,true,true);
        var result=await service.CheckAsync(Request(Profile()));
        Assert.Equal(SaveHealthState.ProtectionCorrect,result.State);
    }

    [Fact] public async Task MissingJunctionWithValidCacheIsYellow()
    {
        var result=await Service(SavePathEntryKind.Missing,true).CheckAsync(Request(Profile()));
        Assert.Equal(SaveHealthState.Repairable,result.State);
    }

    [Fact] public async Task MissingSaveCacheIsRed()
    {
        var result=await Service(SavePathEntryKind.Missing,false).CheckAsync(Request(Profile()));
        Assert.Equal(SaveHealthState.RequiresAttention,result.State);
    }

    [Fact] public async Task MissingSaveCacheWithRemoteCurrentAndNoLocalSaveIsRecoverable()
    {
        var request=Request(Profile()) with{IsDriveAvailable=true,RemoteRecovery=new(true,"commit-current","package-current","package-previous")};
        var result=await Service(SavePathEntryKind.Missing,false).CheckAsync(request);
        Assert.Equal(SaveHealthState.Repairable,result.State);Assert.Equal(SaveHealthRepairKind.RemoteCurrentRecovery,result.RepairKind);Assert.Equal("🟡 Se puede recuperar",result.DisplayText);
    }

    [Fact] public async Task UnknownLocalSaveAndRemoteCurrentRequiresAttentionWithoutDateDecision()
    {
        var request=Request(Profile()) with{IsDriveAvailable=true,RemoteRecovery=new(true,"commit-current","package-current")};
        var result=await Service(SavePathEntryKind.Directory,false).CheckAsync(request);
        Assert.Equal(SaveHealthState.RequiresAttention,result.State);Assert.Equal(SaveHealthRepairKind.UnknownLocalConflict,result.RepairKind);Assert.Contains("sin elegir por fecha",result.Message);
    }

    [Fact] public async Task UnexpectedRealFolderIsRed()
    {
        var result=await Service(SavePathEntryKind.Directory,true).CheckAsync(Request(Profile()));
        Assert.Equal(SaveHealthState.RequiresAttention,result.State);
        Assert.Contains("carpeta real inesperada",result.Message);
    }

    [Fact] public async Task MissingSavePathIsWhiteAndDoesNotInspectFileSystem()
    {
        var probe=new FakeFileSystem(SavePathEntryKind.Inaccessible,false);var junction=new FakeJunction(false);var service=new SaveHealthCheckService(junction,probe);
        var result=await service.CheckAsync(Request(null));
        Assert.Equal(SaveHealthState.Unprotected,result.State);Assert.Equal(0,probe.Calls);Assert.Equal(0,junction.InspectCalls);
    }

    private static SaveHealthCheckService Service(SavePathEntryKind kind,bool cacheExists,bool junctionValid=false)=>new(new FakeJunction(junctionValid),new FakeFileSystem(kind,cacheExists));
    private static SaveHealthCheckRequest Request(SaveProfile? profile)=>new(GameId,DeviceId,profile,null,false);
    private static SaveProfile Profile()=>new(){GameId=GameId,DeviceId=DeviceId,NormalizedPath=@"C:\Games\Fixture\Saves",LocalCachePath=@"C:\GameSyncHub\SaveCache\Fixture",JunctionTarget=@"C:\GameSyncHub\SaveCache\Fixture"};

    private sealed class FakeFileSystem(SavePathEntryKind kind,bool cacheExists,string? reparseTarget=null):ISaveHealthFileSystem
    {
        public int Calls{get;private set;}public bool DirectoryExists(string path){Calls++;return cacheExists;}public SavePathEntryKind GetEntryKind(string path){Calls++;return kind;}public string? GetReparseTarget(string path){Calls++;return reparseTarget;}
    }

    private sealed class FakeJunction(bool valid):IJunctionService
    {
        public int InspectCalls{get;private set;}
        public Task<JunctionResult> InspectAsync(string path,string? expectedTarget=null,CancellationToken ct=default){InspectCalls++;return Task.FromResult(new JunctionResult(valid,valid?JunctionErrorCode.None:JunctionErrorCode.Tampered,valid?"Junction verificado.":"Destino incorrecto.",path,expectedTarget,valid?0xA0000003u:null,valid,Guid.Empty,[]));}
        public Task<OperationResult> AnalyzeAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();public Task<OperationResult> CreateAsync(string source,string target,CancellationToken ct=default)=>throw new NotSupportedException();public Task<OperationResult> ValidateAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();public Task<OperationResult> RepairAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();public Task<OperationResult> RemoveAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();public Task<OperationResult> RollbackAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();public Task<JunctionResult> PrepareAsync(JunctionPreparationRequest request,CancellationToken ct=default)=>throw new NotSupportedException();public Task<JunctionResult> VerifyAsync(Guid operationId,CancellationToken ct=default)=>throw new NotSupportedException();public Task<JunctionResult> CleanupRedundantBackupAsync(Guid operationId,CancellationToken ct=default)=>throw new NotSupportedException();public Task<JunctionResult> UnlinkKeepingProgressAsync(Guid operationId,CancellationToken ct=default)=>throw new NotSupportedException();public Task<JunctionResult> UnlinkLegacyManagedAsync(Guid gameId,Guid saveProfileId,string sourcePath,string targetPath,CancellationToken ct=default)=>throw new NotSupportedException();public Task<JunctionResult> ReprotectAfterUnlinkAsync(Guid operationId,CancellationToken ct=default)=>throw new NotSupportedException();public Task<JunctionResult> RestorePreviousStateAsync(Guid operationId,CancellationToken ct=default)=>throw new NotSupportedException();public Task<IReadOnlyList<JunctionResult>> RecoverIncompleteAsync(CancellationToken ct=default)=>throw new NotSupportedException();public Task<JunctionResult> CheckLaunchSafetyAsync(Guid gameId,CancellationToken ct=default)=>throw new NotSupportedException();public Task<IReadOnlyList<JunctionResult>> CreatePostSessionSnapshotsAsync(Guid gameId,CancellationToken ct=default)=>throw new NotSupportedException();
    }
}
