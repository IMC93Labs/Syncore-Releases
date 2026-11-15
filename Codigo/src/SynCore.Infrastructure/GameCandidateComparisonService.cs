using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record GameCandidatePreview(GameCandidate Candidate,GameMetadata? Metadata)
{
    public bool IsIncomplete=>Metadata is null||string.IsNullOrWhiteSpace(Metadata.CoverPath)||string.IsNullOrWhiteSpace(Metadata.BackgroundPath)||string.IsNullOrWhiteSpace(Metadata.Description);
}

public sealed class GameCandidateComparisonService(GameMetadataAssistant assistant):IDisposable
{
    private readonly object gate=new();
    private CancellationTokenSource? active;
    private long revision;

    public Task<GameCandidatePreview?> SelectAsync(GameCandidate candidate,CancellationToken ct=default)=>SelectAsync(candidate,null,ct);

    public Task<GameCandidatePreview?> SelectAsync(GameCandidate candidate,IProgress<MetadataLookupProgress>? progress,CancellationToken ct=default)=>LoadAsync(candidate,progress,false,ct);
    public Task<GameCandidatePreview?> RetryAsync(GameCandidate candidate,IProgress<MetadataLookupProgress>? progress=null,CancellationToken ct=default)=>LoadAsync(candidate,progress,true,ct);

    private async Task<GameCandidatePreview?> LoadAsync(GameCandidate candidate,IProgress<MetadataLookupProgress>? progress,bool refresh,CancellationToken ct)
    {
        CancellationTokenSource current;long currentRevision;
        lock(gate){active?.Cancel();active?.Dispose();active=CancellationTokenSource.CreateLinkedTokenSource(ct);current=active;currentRevision=++revision;}
        try
        {
            var metadata=refresh?await assistant.RefreshDetailsAsync(candidate,progress,current.Token):await assistant.GetDetailsAsync(candidate,progress,current.Token);
            lock(gate){if(currentRevision!=revision||current.IsCancellationRequested)return null;}
            return new GameCandidatePreview(candidate,metadata);
        }
        catch(OperationCanceledException) when(current.IsCancellationRequested){return null;}
    }

    public void Cancel(){lock(gate){revision++;active?.Cancel();active?.Dispose();active=null;}}
    public void Dispose()=>Cancel();
}
