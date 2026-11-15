using SynCore.Core;

namespace SynCore.App.Services;

// Keeps the UI flow for a single game's repair coherent. It deliberately does
// not decide anything about saves or Drive; the cloud engine remains the source
// of truth for that work.
internal sealed class SaveRepairOperationCoordinator
{
    private readonly object gate=new();
    private readonly Dictionary<Guid,Task<CloudEngineResult>> operations=[];
    private readonly HashSet<Guid> presentations=[];

    public bool HasActiveOperations{get{lock(gate)return operations.Values.Any(operation=>!operation.IsCompleted);}}

    public bool TryBeginPresentation(Guid gameId)
    {
        lock(gate)return presentations.Add(gameId);
    }

    public void EndPresentation(Guid gameId)
    {
        lock(gate)presentations.Remove(gameId);
    }

    public Task<CloudEngineResult> JoinOrStartAsync(Guid gameId,Func<Task<CloudEngineResult>> start)
    {
        lock(gate)
        {
            if(operations.TryGetValue(gameId,out var existing)&&!existing.IsCompleted)return existing;
            Task<CloudEngineResult> operation;
            try{operation=start();}
            catch(Exception ex){operation=Task.FromException<CloudEngineResult>(ex);}
            operations[gameId]=operation;
            _=operation.ContinueWith(completed=>
            {
                lock(gate)
                    if(operations.TryGetValue(gameId,out var current)&&ReferenceEquals(current,completed))operations.Remove(gameId);
            },TaskScheduler.Default);
            return operation;
        }
    }
}
