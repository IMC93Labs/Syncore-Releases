using SynCore.Core;

namespace SynCore.Infrastructure;

/// <summary>Store search that survives typos and the decorations stores add to titles.</summary>
public static class SimilarTitleSearch
{
    // The store's main search returns nothing for a misspelt name; its suggestion search corrects it. It is only
    // consulted when no main result carries the typed title, and it never replaces results already found.
    public static async Task<IReadOnlyList<GameCandidate>> CompleteAsync(IGameMetadataProvider provider,string query,
        IReadOnlyList<GameCandidate> primary,CancellationToken ct=default)
    {
        if(provider is not IFallbackGameMetadataSearchProvider fallback||primary.Any(value=>SameWords(value.SuggestedName,query)))return primary;
        IReadOnlyList<GameCandidate> similar;
        try{similar=await fallback.SearchFallbackAsync(query,ct).ConfigureAwait(false);}
        // A failing extra search must not hide what the main search did find.
        catch(Exception ex) when(primary.Count>0&&ex is not OperationCanceledException){return primary;}
        return primary.Concat(similar).DistinctBy(value=>value.ExternalId??value.SuggestedName).ToArray();
    }

    // Stores decorate titles with emoji or trademark signs that nobody types. The words and numbers must still match
    // exactly, so a demo or an add-on is never taken for the game; two different matches are treated as ambiguous.
    public static GameCandidate? FindSameTitle(IEnumerable<GameCandidate> candidates,string name)
    {
        var values=candidates.ToArray();
        var exact=values.FirstOrDefault(value=>string.Equals(value.SuggestedName,name,StringComparison.OrdinalIgnoreCase));
        if(exact is not null)return exact;
        var same=values.Where(value=>SameWords(value.SuggestedName,name)).DistinctBy(value=>value.ExternalId).Take(2).ToArray();
        return same.Length==1?same[0]:null;
    }

    private static bool SameWords(string? first,string? second)
    {
        var key=TitleKey(first);return key.Length>0&&key==TitleKey(second);
    }
    private static string TitleKey(string? title)=>new((title??"").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}
