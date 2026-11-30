using SynCore.Core;

namespace SynCore.Infrastructure;

public static class CandidateQualityFilter
{
    public static IReadOnlyList<GameCandidate> Finalize(IReadOnlyList<GameCandidate> candidates)
    {
        var remote=candidates.Where(candidate=>candidate.IsRemoteCandidate&&(candidate.MatchScore>=.999||candidate.DetailsLoadState!=CandidateDetailsLoadState.Loaded||!string.IsNullOrWhiteSpace(candidate.CoverPath)||!string.IsNullOrWhiteSpace(candidate.BackgroundPath)))
            .OrderBy(candidate=>candidate.IsAdditionalContent).ThenByDescending(candidate=>candidate.MatchScore).ThenByDescending(candidate=>candidate.DescriptionLanguage=="es").ThenBy(candidate=>candidate.SuggestedName,StringComparer.CurrentCultureIgnoreCase);
        var manual=candidates.FirstOrDefault(candidate=>candidate.IsManualConfiguration);
        return manual is null?remote.ToArray():remote.Append(manual).ToArray();
    }
}
