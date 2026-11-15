using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record CandidatePreloadResult(GameCandidate Candidate,GameMetadata? Metadata,CandidateDetailsLoadState State,Exception? Error=null);

public sealed class CandidateMetadataPreloader(GameMetadataAssistant assistant,int maxConcurrency=2,int maxCandidates=6)
{
    public IReadOnlyDictionary<string,Task<CandidatePreloadResult>> Start(IReadOnlyList<GameCandidate> candidates,Action<GameCandidate,CandidateDetailsLoadState,GameMetadata?> update,CancellationToken ct=default)
    {
        var gate=new SemaphoreSlim(Math.Clamp(maxConcurrency,1,4));var result=new Dictionary<string,Task<CandidatePreloadResult>>(StringComparer.OrdinalIgnoreCase);
        foreach(var candidate in candidates.Where(value=>value.IsRemoteCandidate).Take(Math.Clamp(maxCandidates,1,6)))
        {
            var key=Key(candidate);candidate.DetailsLoadState=CandidateDetailsLoadState.Loading;update(candidate,CandidateDetailsLoadState.Loading,null);result[key]=LoadAsync(candidate,gate,update,ct);
        }
        return result;
    }

    public static string Key(GameCandidate candidate)=>$"{candidate.ProviderId}|{candidate.ExternalId}";

    private async Task<CandidatePreloadResult> LoadAsync(GameCandidate candidate,SemaphoreSlim gate,Action<GameCandidate,CandidateDetailsLoadState,GameMetadata?> update,CancellationToken ct)
    {
        var entered=false;
        try
        {
            await gate.WaitAsync(ct);entered=true;var metadata=await assistant.GetDetailsAsync(candidate,ct);ct.ThrowIfCancellationRequested();candidate.DetailsLoadState=CandidateDetailsLoadState.Loaded;update(candidate,CandidateDetailsLoadState.Loaded,metadata);return new(candidate,metadata,CandidateDetailsLoadState.Loaded);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){candidate.DetailsLoadState=CandidateDetailsLoadState.NotStarted;return new(candidate,null,CandidateDetailsLoadState.NotStarted);}
        catch(Exception ex){candidate.DetailsLoadState=CandidateDetailsLoadState.Failed;update(candidate,CandidateDetailsLoadState.Failed,null);return new(candidate,null,CandidateDetailsLoadState.Failed,ex);}
        finally{if(entered)gate.Release();}
    }
}
