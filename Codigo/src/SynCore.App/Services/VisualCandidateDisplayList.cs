using SynCore.Infrastructure;
using System.IO;

namespace SynCore.App.Services;

public sealed record VisualCandidateDisplayEntry(RankedVisualCandidate Ranked,string? AppliedPath,bool IsCurrent)
{
    public string? PreviewSource=>!string.IsNullOrWhiteSpace(AppliedPath)?AppliedPath:!string.IsNullOrWhiteSpace(Ranked.Candidate.ThumbnailUrl)?Ranked.Candidate.ThumbnailUrl:Ranked.Candidate.LocalPath;
}

public static class VisualCandidateDisplayList
{
    public static IReadOnlyList<VisualCandidateDisplayEntry> Build(
        VisualAssetLogicalType type,
        IEnumerable<RankedVisualCandidate> ranked,
        string? currentPath,
        AutomaticVisualAssetSelection? appliedSelection=null,
        RankedVisualCandidate? preferredAutomatic=null)
    {
        var valid=ranked.Where(value=>UnifiedVisualAssetScorer.Score(type,value.Candidate) is not null).Take(UnifiedVisualAssetScorer.CandidateLimit(type)).ToList();
        RankedVisualCandidate? current=preferredAutomatic;
        if(current is null&&appliedSelection is not null)current=valid.FirstOrDefault(value=>Matches(value.Candidate,appliedSelection));
        if(current is null&&!string.IsNullOrWhiteSpace(currentPath))current=valid.FirstOrDefault(value=>SamePath(value.Candidate.LocalPath,currentPath));
        if(current is null&&!string.IsNullOrWhiteSpace(currentPath))current=CreateCurrent(type,currentPath,appliedSelection);

        var result=new List<VisualCandidateDisplayEntry>(valid.Count+1);
        if(current is not null)result.Add(new(current,currentPath,true));
        foreach(var value in valid)
        {
            if(current is not null&&SameCandidate(value.Candidate,current.Candidate))continue;
            result.Add(new(value,null,false));
        }
        return result;
    }

    private static RankedVisualCandidate CreateCurrent(VisualAssetLogicalType type,string path,AutomaticVisualAssetSelection? selection)
    {
        var sourceType=selection is not null&&Enum.TryParse<VisualAssetLogicalType>(selection.SourceLogicalType,out var parsed)?parsed:type;
        var width=selection?.Width??0;var height=selection?.Height??0;var mime=selection?.MimeType;bool? alpha=null;
        try{if(File.Exists(path)&&SteamArtworkQuality.TryInspect(File.ReadAllBytes(path),out var info)){width=info.Width;height=info.Height;mime=info.MimeType;alpha=info.HasAlpha;}}catch(IOException){}
        var candidate=new UnifiedVisualCandidate(sourceType,selection?.Provider??"actual",selection?.ProviderAssetId,selection?.SourceLogicalType??"Selección actual",selection?.OriginalUrl,path,width,height,mime,alpha,selection?.ProviderScore??0,[],true);
        return new(candidate,selection?.InternalScore??0,selection?.Reason??"Asset actualmente aplicado");
    }

    private static bool Matches(UnifiedVisualCandidate candidate,AutomaticVisualAssetSelection selection)=>
        !string.IsNullOrWhiteSpace(selection.ProviderAssetId)&&candidate.Provider.Equals(selection.Provider,StringComparison.OrdinalIgnoreCase)&&candidate.ProviderAssetId==selection.ProviderAssetId||
        !string.IsNullOrWhiteSpace(selection.OriginalUrl)&&string.Equals(candidate.OriginalUrl,selection.OriginalUrl,StringComparison.OrdinalIgnoreCase)||
        SamePath(candidate.LocalPath,selection.AssetPath);

    private static bool SameCandidate(UnifiedVisualCandidate left,UnifiedVisualCandidate right)=>
        ReferenceEquals(left,right)||
        !string.IsNullOrWhiteSpace(left.ProviderAssetId)&&left.Provider.Equals(right.Provider,StringComparison.OrdinalIgnoreCase)&&left.ProviderAssetId==right.ProviderAssetId||
        !string.IsNullOrWhiteSpace(left.OriginalUrl)&&string.Equals(left.OriginalUrl,right.OriginalUrl,StringComparison.OrdinalIgnoreCase)||
        SamePath(left.LocalPath,right.LocalPath);

    private static bool SamePath(string? left,string? right)
    {
        if(string.IsNullOrWhiteSpace(left)||string.IsNullOrWhiteSpace(right))return false;
        try{return string.Equals(Path.GetFullPath(left),Path.GetFullPath(right),StringComparison.OrdinalIgnoreCase);}catch{return string.Equals(left,right,StringComparison.OrdinalIgnoreCase);}
    }
}
