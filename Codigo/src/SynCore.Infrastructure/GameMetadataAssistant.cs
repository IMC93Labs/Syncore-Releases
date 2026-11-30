using SynCore.Core;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SynCore.Infrastructure;

public sealed record GameCandidateSearchResult(IReadOnlyList<GameCandidate> Candidates,IReadOnlyList<string> Queries,int OnlineResultCount);

public sealed class GameMetadataAssistant(IEnumerable<IGameMetadataProvider> providers,SteamInstallationIdentityResolver? identityResolver=null,SteamIdentityCorrectionStore? correctionStore=null,SteamTitleAliasResolver? titleAliases=null,IWikidataGameIdentityResolver? wikidataResolver=null,Action<string>? diagnosticLog=null)
{
    private readonly IReadOnlyList<IGameMetadataProvider> providers=providers.ToArray();
    private readonly ConcurrentDictionary<string,GameMetadata> detailsCache=new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string,GameMetadata> identityFallbacks=new(StringComparer.OrdinalIgnoreCase);
    private readonly SteamTitleAliasResolver titleAliases=titleAliases??new();

    public IReadOnlyList<GameCandidate> BuildLocalCandidates(GameCandidate analysis)
    {
        var folder=Path.GetDirectoryName(analysis.ResolvedTarget??analysis.SourcePath);
        var values=GameNameNormalizer.Candidates(analysis.ProductName,analysis.FileDescription,analysis.SuggestedName,
            analysis.ResolvedTarget is null?null:Path.GetFileNameWithoutExtension(analysis.ResolvedTarget),
            folder is null?null:Path.GetFileName(folder),folder is null?null:Path.GetFileName(Path.GetDirectoryName(folder)));
        var result=values.Select((title,index)=>Copy(analysis,title,index==0?.95:Math.Max(.55,.88-index*.08))).ToList();
        result.Add(new GameCandidate{SuggestedName="No es ninguno",IsNone=true,MatchScore=0,DetectionSource="Manual"});return result;
    }

    public IReadOnlyList<string> BuildSearchQueries(GameCandidate analysis)
    {
        var result=new List<string>();void Add(string? value){if(!string.IsNullOrWhiteSpace(value)&&!result.Contains(value.Trim(),StringComparer.OrdinalIgnoreCase))result.Add(value.Trim());}
        var target=analysis.ResolvedTarget??analysis.SourcePath;var folder=string.IsNullOrWhiteSpace(target)?null:Path.GetDirectoryName(target);var folderName=folder is null?null:Path.GetFileName(folder);var executable=string.IsNullOrWhiteSpace(target)?analysis.SuggestedName:Path.GetFileNameWithoutExtension(target);
        Add(analysis.ProductName);Add(analysis.FileDescription);Add(folderName);Add(SplitWordBoundaries(executable));
        foreach(var value in new[]{analysis.ProductName,analysis.FileDescription,folderName,executable}){if(value is null)continue;var normalized=NormalizeSearchVariant(titleAliases.NormalizeSymbols(value));Add(normalized);foreach(var editionQuery in BuildEditionIdentityQueries(normalized))Add(editionQuery);foreach(var alias in titleAliases.Expand(value))Add(alias);}
        Add(analysis.SuggestedName);return result;
    }

    public Task<GameCandidateSearchResult> SearchWithStatusAsync(string query,CancellationToken ct=default)=>SearchWithContextAsync(query,null,ct);
    public Task<GameCandidateSearchResult> SearchForAnalysisAsync(GameCandidate analysis,CancellationToken ct=default)=>SearchForAnalysisAsync(analysis,null,ct);
    public async Task<GameCandidateSearchResult> SearchForAnalysisAsync(GameCandidate analysis,IProgress<GameCandidateSearchResult>? partialResults,CancellationToken ct=default)
    {
        var elapsed=Stopwatch.StartNew();var queries=BuildSearchQueries(analysis);var manual=queries.LastOrDefault()??analysis.SuggestedName;var initialCanonical=InitialCanonicalTitle(analysis,queries.FirstOrDefault()??manual);Log("Query",queries.FirstOrDefault()??manual);GameCandidate? direct=null;
        var remembered=correctionStore is null?null:await correctionStore.FindAsync(analysis,ct);var resolved=remembered is null&&identityResolver is not null?await identityResolver.ResolveAsync(analysis,ct):null;var appId=remembered??resolved?.AppId;
        if(appId is not null)direct=await TryDirectCandidateAsync(appId,remembered is not null?"Corrección local recordada":resolved!.Origin,analysis,ct);
        if(direct is not null&&remembered is null&&!DirectRepresentsEditionOfBase(direct,analysis)){var final=new GameCandidateSearchResult([direct,CreateManualCandidate(analysis,manual)],queries,1);Log("CanonicalTitle",initialCanonical);Log("SteamCandidates","");LogDirectWikidataSkipped("AppID local inequívoco");LogWikidataSkipped("AppID local inequívoco sin indicios de otras ediciones");LogCandidateStage("CandidatesBeforeFilter",final.Candidates);LogCandidateStage("CandidatesAfterFilter",final.Candidates);LogCandidateStage("FinalCandidates",final.Candidates);Log("ElapsedMs",elapsed.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));return final;}
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);budget.CancelAfter(TimeSpan.FromSeconds(4));var directQueries=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var directTask=StartDirectIdentityAsync(initialCanonical,analysis,directQueries,budget.Token);
        GameCandidateSearchResult search;Exception? searchFailure=null;try{search=await SearchAcrossAsync(queries,manual,analysis,ct);}catch(OperationCanceledException){throw;}catch(Exception ex) when(wikidataResolver is not null||direct is not null){searchFailure=ex;search=new([CreateManualCandidate(analysis,manual)],queries,0);}
        partialResults?.Report(search);LogCandidateStage("SteamCandidates",search.Candidates);var canonical=CanonicalTitle(search,analysis,initialCanonical);Log("CanonicalTitle",canonical);var decision=WikidataDecision(search,[analysis.ProductName,analysis.FileDescription,canonical],NeedsIdentityResolution(search,analysis));var identities=await ResolveIdentityCandidatesAsync(search,canonical,queries,analysis,decision,directTask,directQueries,budget,ct);LogCandidateStage("CandidatesBeforeFilter",identities.Concat(search.Candidates));var combined=MergeResolved(search,identities,appId);if(appId is not null)Log("StoredPreference",$"AppID {appId}");if(direct is not null)combined=MergeResolved(combined,[direct],appId);LogCandidateStage("CandidatesAfterFilter",combined.Candidates);LogCandidateStage("FinalCandidates",combined.Candidates);Log("ElapsedMs",elapsed.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));if(combined.OnlineResultCount>0)return combined;if(searchFailure is not null)throw searchFailure;return combined;
    }

    public Task<GameCandidateSearchResult> SearchWithContextAsync(string query,GameCandidate? analysis,CancellationToken ct=default)=>SearchWithContextAsync(query,analysis,null,ct);
    public async Task<GameCandidateSearchResult> SearchWithContextAsync(string query,GameCandidate? analysis,IProgress<GameCandidateSearchResult>? partialResults,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);var elapsed=Stopwatch.StartNew();var value=query.Trim();var initialCanonical=InitialCanonicalTitle(analysis,value);Log("Query",value);
        if(SteamInstallationIdentityResolver.ParseAppIdInput(value) is { } appId&&await TryDirectCandidateAsync(appId,"AppID introducido manualmente",analysis,ct) is { } direct){var final=new GameCandidateSearchResult([direct,analysis is null?new GameCandidate{SuggestedName=value,DetectionSource="Nombre manual",MatchScore=.2,Confidence=CandidateConfidence.Low,IsManualConfiguration=true}:CreateManualCandidate(analysis,value)],[value],1);Log("CanonicalTitle",initialCanonical);Log("SteamCandidates","");LogDirectWikidataSkipped("AppID introducido directamente");LogWikidataSkipped("AppID introducido y validado directamente");LogCandidateStage("CandidatesBeforeFilter",final.Candidates);LogCandidateStage("CandidatesAfterFilter",final.Candidates);LogCandidateStage("FinalCandidates",final.Candidates);Log("ElapsedMs",elapsed.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));return final;}
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);budget.CancelAfter(TimeSpan.FromSeconds(4));var directQueries=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var directTask=StartDirectIdentityAsync(initialCanonical,analysis,directQueries,budget.Token);
        GameCandidateSearchResult search;Exception? searchFailure=null;try{search=await SearchAcrossAsync([value],value,analysis,ct);}catch(OperationCanceledException){throw;}catch(Exception ex) when(wikidataResolver is not null){searchFailure=ex;search=new([analysis is null?new GameCandidate{SuggestedName=value,DetectionSource="Nombre manual",MatchScore=.2,Confidence=CandidateConfidence.Low,IsManualConfiguration=true}:CreateManualCandidate(analysis,value)],[value],0);}
        partialResults?.Report(search);LogCandidateStage("SteamCandidates",search.Candidates);var canonical=CanonicalTitle(search,analysis,initialCanonical);Log("CanonicalTitle",canonical);var decision=WikidataDecision(search,new[]{canonical,value,analysis?.ProductName,analysis?.FileDescription},NeedsManualIdentityResolution(search,value));var identities=await ResolveIdentityCandidatesAsync(search,canonical,BuildEditionIdentityQueries(value,analysis),analysis,decision,directTask,directQueries,budget,ct);LogCandidateStage("CandidatesBeforeFilter",identities.Concat(search.Candidates));var combined=MergeResolved(search,identities,null);LogCandidateStage("CandidatesAfterFilter",combined.Candidates);LogCandidateStage("FinalCandidates",combined.Candidates);Log("ElapsedMs",elapsed.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture));if(combined.OnlineResultCount>0)return combined;if(searchFailure is not null)throw searchFailure;return combined;
    }

    private async Task<IReadOnlyList<GameCandidate>> ResolveIdentityCandidatesAsync(GameCandidateSearchResult search,string canonical,IReadOnlyList<string> slowQueries,GameCandidate? analysis,(bool Started,string Reason) decision,Task<IReadOnlyList<WikidataGameIdentity>>? directTask,ISet<string> directQueries,CancellationTokenSource budget,CancellationToken ct)
    {
        var canonicalTask=!budget.IsCancellationRequested?StartDirectIdentityAsync(canonical,analysis,directQueries,budget.Token):null;var directStarted=directTask is not null||canonicalTask is not null;Log("DirectWikidataStarted",directStarted?"True":"False;Reason=resolver no disponible o título insuficiente");IReadOnlyList<WikidataGameIdentity> directIdentities=[];
        if(canonicalTask is not null){directIdentities=await AwaitIdentityAsync(canonicalTask,search,budget,ct);if(directIdentities.Count>0&&directTask is not null)_=ObserveIdentityTaskAsync(directTask);}if(directIdentities.Count==0&&directTask is not null)directIdentities=await AwaitIdentityAsync(directTask,search,budget,ct);
        Log("DirectWikidataEntity",directIdentities.FirstOrDefault()?.EntityId??"");IReadOnlyList<WikidataGameIdentity> slowIdentities=[];
        if(directIdentities.Count==0&&decision.Started&&!budget.IsCancellationRequested)
        {
            Log("WikidataStarted",$"True;Reason={decision.Reason}");try{slowIdentities=await wikidataResolver!.ResolveAllAsync(slowQueries,analysis?.CompanyName,analysis?.ReleaseYear,budget.Token);}catch(OperationCanceledException) when(!ct.IsCancellationRequested){}catch(MetadataProviderException) when(HasValidRemote(search)){}
        }
        else Log("WikidataStarted",$"False;Reason={(directIdentities.Count>0?"resolución directa completada":decision.Reason)}");
        var identities=directIdentities.Concat(slowIdentities).GroupBy(value=>value.AppId,StringComparer.OrdinalIgnoreCase).Select(value=>value.OrderByDescending(item=>item.Score).First()).ToArray();Log("WikidataEntity",identities.FirstOrDefault()?.EntityId??"");Log("BaseAppIds",identities.FirstOrDefault()?.AppId??"");Log("RelatedEditionAppIds",string.Join(',',identities.Skip(1).Select(value=>value.AppId)));var candidates=new List<GameCandidate>();foreach(var identity in identities)if(await TryWikidataCandidateAsync(identity,analysis,ct) is { } candidate)candidates.Add(candidate);return candidates;
    }
    private async Task<IReadOnlyList<WikidataGameIdentity>> AwaitIdentityAsync(Task<IReadOnlyList<WikidataGameIdentity>> task,GameCandidateSearchResult search,CancellationTokenSource budget,CancellationToken ct)
    {
        try{return await task;}catch(OperationCanceledException) when(!ct.IsCancellationRequested&&budget.IsCancellationRequested){return [];}catch(MetadataProviderException) when(HasValidRemote(search)){return [];}
    }
    private static async Task ObserveIdentityTaskAsync(Task<IReadOnlyList<WikidataGameIdentity>> task){try{await task;}catch{}}
    private Task<IReadOnlyList<WikidataGameIdentity>>? StartDirectIdentityAsync(string title,GameCandidate? analysis,ISet<string> queries,CancellationToken ct)
    {
        if(wikidataResolver is null||NormalizeSearchText(title).Split(' ',StringSplitOptions.RemoveEmptyEntries).Length<2||!queries.Add(NormalizeSearchText(title)))return null;return wikidataResolver.ResolveDirectAsync(title,analysis?.CompanyName,analysis?.ReleaseYear,ct);
    }
    private string InitialCanonicalTitle(GameCandidate? analysis,string fallback)=>new[]{analysis?.ProductName,analysis?.FileDescription}.FirstOrDefault(value=>!string.IsNullOrWhiteSpace(value))?.Trim()??fallback.Trim();
    private string CanonicalTitle(GameCandidateSearchResult search,GameCandidate? analysis,string fallback)
    {
        var local=new[]{analysis?.ProductName,analysis?.FileDescription}.FirstOrDefault(value=>!string.IsNullOrWhiteSpace(value));if(local is not null)return StripEditionSuffix(local);var steamBase=search.Candidates.Where(value=>value.IsRemoteCandidate&&value.MatchScore>=.55).OrderByDescending(value=>value.MatchScore).Select(value=>StripEditionSuffix(value.SuggestedName)).FirstOrDefault(value=>NormalizeSearchText(value).Split(' ',StringSplitOptions.RemoveEmptyEntries).Length>=2);if(steamBase is not null)return steamBase;return titleAliases.Expand(fallback).FirstOrDefault()??StripEditionSuffix(fallback);
    }
    private void LogDirectWikidataSkipped(string reason){Log("DirectWikidataStarted",$"False;Reason={reason}");Log("DirectWikidataEntity","");}

    public async Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>(await SearchWithStatusAsync(query,ct)).Candidates;

    private async Task<GameCandidateSearchResult> SearchAcrossAsync(IReadOnlyList<string> queries,string manualName,GameCandidate? analysis,CancellationToken ct)
    {
        var found=new Dictionary<string,GameCandidate>(StringComparer.OrdinalIgnoreCase);Exception? firstFailure=null;var completed=providers.Count==0;
        for(var queryIndex=0;queryIndex<queries.Count;queryIndex++)
        {
            foreach(var provider in providers)
            {
                IReadOnlyList<GameCandidate> values;
                try{values=await provider.SearchAsync(queries[queryIndex],ct);completed=true;values=await SimilarTitleSearch.CompleteAsync(provider,queries[queryIndex],values,ct);}
                catch(OperationCanceledException){throw;}
                catch(Exception ex){firstFailure??=ex;continue;}
                foreach(var candidate in values.Where(value=>!value.IsNone))
                {
                    candidate.MatchScore=Rank(candidate,analysis,queries,queryIndex);var key=!string.IsNullOrWhiteSpace(candidate.ProviderId)&&!string.IsNullOrWhiteSpace(candidate.ExternalId)?$"{candidate.ProviderId}|{candidate.ExternalId}":NormalizeSearchText(candidate.SuggestedName);
                    if(!found.TryGetValue(key,out var previous)||candidate.MatchScore>previous.MatchScore)found[key]=candidate;
                }
            }
        }
        if(!completed&&firstFailure is not null)throw firstFailure;
        var online=found.Values.OrderByDescending(value=>value.MatchScore).ThenBy(value=>value.SuggestedName,StringComparer.CurrentCultureIgnoreCase).Take(6).ToList();var onlineCount=online.Count;
        online.Add(analysis is null?new GameCandidate{SuggestedName=manualName,DetectionSource="Nombre manual",MatchScore=.2,Confidence=CandidateConfidence.Low,IsManualConfiguration=true}:CreateManualCandidate(analysis,manualName));
        return new(online,queries,onlineCount);
    }

    public Task RememberIdentityAsync(GameCandidate analysis,GameCandidate selected,CancellationToken ct=default)=>correctionStore is not null&&selected.IsRemoteCandidate&&selected.ProviderId!.Contains("steam",StringComparison.OrdinalIgnoreCase)?correctionStore.RememberAsync(analysis,selected.ExternalId!,ct):Task.CompletedTask;
    private async Task<GameCandidate?> TryDirectCandidateAsync(string appId,string origin,GameCandidate? analysis,CancellationToken ct)
    {
        var provider=providers.FirstOrDefault(value=>value.ProviderId.Contains("steam",StringComparison.OrdinalIgnoreCase));if(provider is null)return null;var candidate=new GameCandidate{SuggestedName=analysis?.SuggestedName??$"Steam AppID {appId}",SourcePath=analysis?.SourcePath??"",ResolvedTarget=analysis?.ResolvedTarget,LaunchPath=analysis?.LaunchPath,ResolvedExecutablePath=analysis?.ResolvedExecutablePath,Kind=analysis?.Kind??LaunchTargetKind.Manual,WorkingDirectory=analysis?.WorkingDirectory,IconPath=analysis?.IconPath,ProviderId=provider.ProviderId,ExternalId=appId,DetectionSource=origin,Confidence=CandidateConfidence.High,MatchScore=.999};
        try{var metadata=await GetDetailsAsync(candidate,ct);if(metadata is null||metadata.ExternalId!=appId||string.IsNullOrWhiteSpace(metadata.OfficialTitle))return null;candidate.SuggestedName=metadata.OfficialTitle;candidate.ReleaseYear=metadata.Year;candidate.Developer=metadata.Developer;candidate.Publisher=metadata.Publisher;candidate.Description=metadata.Description;candidate.DescriptionLanguage=metadata.DescriptionLanguage;candidate.CoverPath=metadata.CoverPath;candidate.BackgroundPath=metadata.BackgroundPath;candidate.LogoPath=metadata.LogoPath;return candidate;}catch(MetadataProviderException){return null;}
    }
    private Task<GameCandidate?> TryWikidataCandidateAsync(WikidataGameIdentity identity,GameCandidate? analysis,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var provider=providers.FirstOrDefault(value=>value.ProviderId.Contains("steam",StringComparison.OrdinalIgnoreCase));if(provider is null||SteamInstallationIdentityResolver.ValidAppId(identity.AppId) is null)return Task.FromResult<GameCandidate?>(null);var source=identity.EntityUrl;var metadata=new GameMetadata{OfficialTitle=identity.Title,AlternativeTitles=identity.Aliases,ProviderId=provider.ProviderId,ExternalId=identity.AppId,ReleaseDate=identity.ReleaseDate,Developer=identity.Developer,Publisher=identity.Publisher,Description=identity.Description,Platforms=identity.Platforms,DescriptionSourceUrl=identity.DescriptionSourceUrl,DescriptionLanguage=string.IsNullOrWhiteSpace(identity.Description)?null:"es",TitleSourceUrl=source,DeveloperSourceUrl=source,PublisherSourceUrl=source,ReleaseDateSourceUrl=source,PlatformsSourceUrl=source};identityFallbacks[$"{provider.ProviderId}|{identity.AppId}"]=metadata;return Task.FromResult<GameCandidate?>(new GameCandidate{SuggestedName=identity.Title,SourcePath=analysis?.SourcePath??"",ResolvedTarget=analysis?.ResolvedTarget,LaunchPath=analysis?.LaunchPath,ResolvedExecutablePath=analysis?.ResolvedExecutablePath,Kind=analysis?.Kind??LaunchTargetKind.Manual,WorkingDirectory=analysis?.WorkingDirectory,IconPath=analysis?.IconPath,ProviderId=provider.ProviderId,ExternalId=identity.AppId,DetectionSource="Identificado mediante Wikidata · Steam AppID",Confidence=CandidateConfidence.High,MatchScore=.999,ReleaseYear=metadata.Year,Developer=metadata.Developer,Publisher=metadata.Publisher,Platforms=metadata.Platforms.ToList(),Description=metadata.Description,DescriptionLanguage=metadata.DescriptionLanguage});
    }
    private static bool HasValidRemote(GameCandidateSearchResult search)=>search.Candidates.Any(candidate=>candidate.IsRemoteCandidate&&candidate.MatchScore>=.5);
    private static bool NeedsManualIdentityResolution(GameCandidateSearchResult search,string query)=>!search.Candidates.Where(candidate=>candidate.IsRemoteCandidate).Any(candidate=>candidate.MatchScore>=.8&&TitleSimilarity(candidate.SuggestedName,query)>=.8);
    private static bool NeedsIdentityResolution(GameCandidateSearchResult search,GameCandidate analysis)
    {
        var remote=search.Candidates.Where(candidate=>candidate.IsRemoteCandidate).ToArray();if(remote.Length==0)return true;
        var strongLocalTitles=new[]{analysis.ProductName,analysis.FileDescription}.Where(value=>!string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(strongLocalTitles.Length==0)return !HasValidRemote(search);
        return !remote.Any(candidate=>candidate.MatchScore>=.8&&strongLocalTitles.Max(title=>TitleSimilarity(candidate.SuggestedName,title!))>=.8);
    }
    private async Task<IReadOnlyList<GameCandidate>> ResolveWikidataCandidatesAsync(IReadOnlyList<string> queries,GameCandidate? analysis,CancellationToken ct)
    {
        var identities=await wikidataResolver!.ResolveAllAsync(queries,analysis?.CompanyName,analysis?.ReleaseYear,ct);Log("WikidataEntity",identities.FirstOrDefault()?.EntityId??"");Log("BaseAppIds",identities.FirstOrDefault()?.AppId??"");Log("RelatedEditionAppIds",string.Join(',',identities.Skip(1).Select(value=>value.AppId)));var candidates=new List<GameCandidate>();foreach(var identity in identities)if(await TryWikidataCandidateAsync(identity,analysis,ct) is { } candidate)candidates.Add(candidate);return candidates;
    }
    private (bool Started,string Reason) WikidataDecision(GameCandidateSearchResult search,IEnumerable<string?> strongTitles,bool requiredForIdentity)
    {
        if(wikidataResolver is null)return(false,"resolver no disponible");if(requiredForIdentity)return(true,"Steam no aportó una identidad inequívoca");var titles=strongTitles.Where(value=>!string.IsNullOrWhiteSpace(value)).Select(value=>value!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();if(titles.Any(title=>HasEditionVariant(search,title)))return(true,"Steam devolvió una variante de edición del título base");string NormalizeIdentity(string value)=>NormalizeSearchText(titleAliases.NormalizeSymbols(value));var exact=search.Candidates.Where(value=>value.IsRemoteCandidate&&value.MatchScore>=.8).Any(candidate=>titles.Any(title=>NormalizeIdentity(candidate.SuggestedName).Equals(NormalizeIdentity(title),StringComparison.OrdinalIgnoreCase)));if(exact)return(false,"Steam devolvió una coincidencia exacta e inequívoca");if(titles.Any(title=>NormalizeSearchText(title).Split(' ',StringSplitOptions.RemoveEmptyEntries).Length>=2))return(true,"título base fuerte sin coincidencia Steam exacta");return(false,"consulta insuficiente y candidato Steam inequívoco");
    }
    private static bool HasEditionVariant(GameCandidateSearchResult search,string? baseTitle){if(string.IsNullOrWhiteSpace(baseTitle))return false;var normalizedBase=NormalizeSearchText(StripEditionSuffix(baseTitle));return search.Candidates.Any(candidate=>candidate.IsRemoteCandidate&&!StripEditionSuffix(candidate.SuggestedName).Equals(candidate.SuggestedName,StringComparison.OrdinalIgnoreCase)&&NormalizeSearchText(StripEditionSuffix(candidate.SuggestedName)).Equals(normalizedBase,StringComparison.OrdinalIgnoreCase));}
    private static bool DirectRepresentsEditionOfBase(GameCandidate direct,GameCandidate analysis){var stripped=StripEditionSuffix(direct.SuggestedName);if(stripped.Equals(direct.SuggestedName,StringComparison.OrdinalIgnoreCase))return false;var baseTitle=NormalizeSearchText(stripped);return new[]{analysis.ProductName,analysis.FileDescription,analysis.SuggestedName}.Where(value=>!string.IsNullOrWhiteSpace(value)).Any(value=>NormalizeSearchText(value).Equals(baseTitle,StringComparison.OrdinalIgnoreCase));}
    private GameCandidateSearchResult MergeResolved(GameCandidateSearchResult search,IEnumerable<GameCandidate> resolved,string? preferredAppId)
    {
        var manual=search.Candidates.First(candidate=>candidate.IsManualConfiguration);var all=resolved.Concat(search.Candidates.Where(candidate=>candidate.IsRemoteCandidate));var remote=all.GroupBy(candidate=>$"{candidate.ProviderId}|{candidate.ExternalId}",StringComparer.OrdinalIgnoreCase).Select(group=>group.OrderByDescending(candidate=>candidate.MatchScore).First()).OrderByDescending(candidate=>candidate.ExternalId==preferredAppId).ThenByDescending(candidate=>candidate.MatchScore).ThenBy(candidate=>candidate.SuggestedName,StringComparer.CurrentCultureIgnoreCase).Take(6).ToArray();return new(remote.Append(manual).ToArray(),search.Queries,remote.Length);
    }
    private GameCandidateSearchResult MergeResolved(GameCandidateSearchResult search,GameCandidate resolved)=>MergeResolved(search,[resolved],null);
    public void LogFinalCandidates(IEnumerable<GameCandidate> candidates){LogCandidateStage("CandidatesAfterFilter",candidates);LogCandidateStage("FinalCandidates",candidates);}
    private void LogWikidataSkipped(string reason){Log("WikidataStarted",$"False;Reason={reason}");LogEmptyWikidata();}
    private void LogEmptyWikidata(){Log("WikidataEntity","");Log("BaseAppIds","");Log("RelatedEditionAppIds","");}
    private void LogCandidateStage(string stage,IEnumerable<GameCandidate> candidates)=>Log(stage,string.Join(',',candidates.Where(value=>value.IsRemoteCandidate).Select(value=>$"{value.ExternalId}:{value.SuggestedName}")));
    private void Log(string key,string value)=>diagnosticLog?.Invoke($"{key}={value}");
    private static bool TitlesCorrespond(string left,string right){var first=NormalizeSearchText(left).Replace("\u0394","DELTA",StringComparison.OrdinalIgnoreCase);var second=NormalizeSearchText(right).Replace("\u0394","DELTA",StringComparison.OrdinalIgnoreCase);return first.Equals(second,StringComparison.OrdinalIgnoreCase)||first.Contains(second,StringComparison.OrdinalIgnoreCase)||second.Contains(first,StringComparison.OrdinalIgnoreCase);}

    public Task<GameMetadata?> GetDetailsAsync(GameCandidate candidate,CancellationToken ct=default)=>GetDetailsAsync(candidate,null,ct);
    public async Task<GameMetadata?> GetDetailsAsync(GameCandidate candidate,IProgress<MetadataLookupProgress>? progress,CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(candidate.ProviderId)||string.IsNullOrWhiteSpace(candidate.ExternalId))return null;var key=$"{candidate.ProviderId}|{candidate.ExternalId}";if(detailsCache.TryGetValue(key,out var cached))return cached;return await LoadWithIdentityFallbackAsync(candidate,key,progress,ct);
    }
    public async Task<GameMetadata?> RefreshDetailsAsync(GameCandidate candidate,IProgress<MetadataLookupProgress>? progress=null,CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(candidate.ProviderId)||string.IsNullOrWhiteSpace(candidate.ExternalId))return null;var key=$"{candidate.ProviderId}|{candidate.ExternalId}";var provider=providers.FirstOrDefault(value=>value.ProviderId.Equals(candidate.ProviderId,StringComparison.OrdinalIgnoreCase));
        if(provider is not IRefreshableGameMetadataProvider refreshable)return await LoadWithIdentityFallbackAsync(candidate,key,progress,ct);
        try
        {
            var details=await refreshable.RefreshDetailsAsync(candidate.ExternalId!,progress,ct);if(details is null)return identityFallbacks.GetValueOrDefault(key);if(identityFallbacks.TryGetValue(key,out var identity)){if(!string.IsNullOrWhiteSpace(details.OfficialTitle)&&!identity.AlternativeTitles.Append(identity.OfficialTitle).Where(value=>!string.IsNullOrWhiteSpace(value)).Any(value=>TitlesCorrespond(value!,details.OfficialTitle!)))return identity;details=MergeDetails(details,identity);}detailsCache[key]=details;return details;
        }
        catch(OperationCanceledException){throw;}
        catch when(identityFallbacks.TryGetValue(key,out _)){return identityFallbacks[key];}
    }
    private async Task<GameMetadata?> LoadWithIdentityFallbackAsync(GameCandidate candidate,string key,IProgress<MetadataLookupProgress>? progress,CancellationToken ct)
    {
        try
        {
            var provider=providers.FirstOrDefault(value=>value.ProviderId.Equals(candidate.ProviderId,StringComparison.OrdinalIgnoreCase));if(provider is null)return identityFallbacks.GetValueOrDefault(key);var details=provider is IProgressiveGameMetadataProvider progressive?await progressive.GetDetailsAsync(candidate.ExternalId!,progress,ct):await provider.GetDetailsAsync(candidate.ExternalId!,ct);if(details is null)return identityFallbacks.GetValueOrDefault(key);var providerConfirmedIdentity=!string.IsNullOrWhiteSpace(details.OfficialTitle);if(identityFallbacks.TryGetValue(key,out var identity)){if(providerConfirmedIdentity&&!identity.AlternativeTitles.Append(identity.OfficialTitle).Where(value=>!string.IsNullOrWhiteSpace(value)).Any(value=>TitlesCorrespond(value!,details.OfficialTitle!)))return identity;details=MergeDetails(details,identity);}if(providerConfirmedIdentity)detailsCache[key]=details;return details;
        }
        catch(OperationCanceledException){throw;}
        catch when(identityFallbacks.TryGetValue(key,out _)){return identityFallbacks[key];}
    }
    private static GameMetadata MergeDetails(GameMetadata preferred,GameMetadata fallback)=>new(){OfficialTitle=preferred.OfficialTitle??fallback.OfficialTitle,IsAdditionalContent=preferred.IsAdditionalContent||fallback.IsAdditionalContent,AlternativeTitles=preferred.AlternativeTitles.Count>0?preferred.AlternativeTitles:fallback.AlternativeTitles,ProviderId=preferred.ProviderId??fallback.ProviderId,ExternalId=preferred.ExternalId??fallback.ExternalId,ReleaseDate=preferred.ReleaseDate??fallback.ReleaseDate,Developer=preferred.Developer??fallback.Developer,Publisher=preferred.Publisher??fallback.Publisher,Genres=preferred.Genres.Count>0?preferred.Genres:fallback.Genres,Description=preferred.Description??fallback.Description,Platforms=preferred.Platforms.Count>0?preferred.Platforms:fallback.Platforms,CoverPath=preferred.CoverPath??fallback.CoverPath,CoverSourceUrl=preferred.CoverSourceUrl??fallback.CoverSourceUrl,BackgroundPath=preferred.BackgroundPath??fallback.BackgroundPath,BackgroundSourceUrl=preferred.BackgroundSourceUrl??fallback.BackgroundSourceUrl,DescriptionSourceUrl=preferred.DescriptionSourceUrl??fallback.DescriptionSourceUrl,DescriptionLanguage=preferred.DescriptionLanguage??fallback.DescriptionLanguage,TitleSourceUrl=preferred.TitleSourceUrl??fallback.TitleSourceUrl,DeveloperSourceUrl=preferred.DeveloperSourceUrl??fallback.DeveloperSourceUrl,PublisherSourceUrl=preferred.PublisherSourceUrl??fallback.PublisherSourceUrl,ReleaseDateSourceUrl=preferred.ReleaseDateSourceUrl??fallback.ReleaseDateSourceUrl,PlatformsSourceUrl=preferred.PlatformsSourceUrl??fallback.PlatformsSourceUrl,LogoPath=preferred.LogoPath??fallback.LogoPath,IconPath=preferred.IconPath??fallback.IconPath,UpdatedUtc=preferred.UpdatedUtc};

    public static string NormalizeSearchText(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return "";var source=Path.GetFileNameWithoutExtension(value.Trim());var builder=new StringBuilder(source.Length+8);UnicodeCategory previous=UnicodeCategory.OtherNotAssigned;
        foreach(var ch in source.Normalize(NormalizationForm.FormC))
        {
            var category=char.GetUnicodeCategory(ch);var usable=char.IsLetterOrDigit(ch);if(usable&&builder.Length>0&&((category==UnicodeCategory.DecimalDigitNumber&&previous is not UnicodeCategory.DecimalDigitNumber)||(previous==UnicodeCategory.DecimalDigitNumber&&category is not UnicodeCategory.DecimalDigitNumber)))builder.Append(' ');builder.Append(usable?ch:' ');previous=usable?category:UnicodeCategory.OtherNotAssigned;
        }
        return string.Join(' ',builder.ToString().Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
    }
    public static string NormalizeSearchVariant(string? value)=>string.Join(' ',NormalizeSearchText(SplitWordBoundaries(value)).Split(' ',StringSplitOptions.RemoveEmptyEntries).Where(word=>!SearchNoise.Contains(word)));
    public static IReadOnlyList<string> BuildEditionIdentityQueries(string query,GameCandidate? analysis=null)
    {
        var result=new List<string>();void Add(string? value){if(!string.IsNullOrWhiteSpace(value)&&!result.Contains(value.Trim(),StringComparer.OrdinalIgnoreCase))result.Add(value.Trim());}Add(query);var baseTitle=StripEditionSuffix(query);if(!baseTitle.Equals(query.Trim(),StringComparison.OrdinalIgnoreCase))Add(baseTitle);
        if(IsEditionOnly(query)&&analysis is not null)foreach(var title in new[]{analysis.ProductName,analysis.FileDescription,analysis.SuggestedName}.Where(value=>!string.IsNullOrWhiteSpace(value))){Add(title);Add(StripEditionSuffix(title!));}
        return result;
    }
    private static string StripEditionSuffix(string value){var normalized=string.Join(' ',value.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries));return EditionSuffix.Replace(normalized,"").Trim(' ','-','–','—',':','·');}
    private static bool IsEditionOnly(string value)=>EditionOnly.IsMatch(value.Trim());
    private static string? SplitWordBoundaries(string? value)=>string.IsNullOrWhiteSpace(value)?value:System.Text.RegularExpressions.Regex.Replace(value,"(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[A-Za-z])(?=[0-9])|(?<=[0-9])(?=[A-Za-z])"," ");
    private static double Rank(GameCandidate candidate,GameCandidate? analysis,IReadOnlyList<string> queries,int queryIndex)
    {
        var similarity=queries.Max(query=>TitleSimilarity(candidate.SuggestedName,query));var score=.5*candidate.MatchScore+.4*similarity+Math.Max(0,.1-queryIndex*.015);
        if(analysis is not null&&CompanyMatches(analysis.CompanyName,candidate.Developer??candidate.Publisher))score+=.08;if(candidate.ReleaseYear.HasValue)score+=.01;if(candidate.Platforms.Contains("Windows",StringComparer.OrdinalIgnoreCase))score+=.02;return Math.Clamp(score,0,.99);
    }
    private static double TitleSimilarity(string left,string right)
    {
        var first=NormalizeSearchText(left).Replace("Δ","DELTA",StringComparison.OrdinalIgnoreCase).Replace("∆","DELTA",StringComparison.OrdinalIgnoreCase).ToUpperInvariant();var second=NormalizeSearchText(right).Replace("Δ","DELTA",StringComparison.OrdinalIgnoreCase).Replace("∆","DELTA",StringComparison.OrdinalIgnoreCase).ToUpperInvariant();if(first==second)return 1;if(first.Contains(second,StringComparison.Ordinal)||second.Contains(first,StringComparison.Ordinal))return .9;var a=first.Split(' ',StringSplitOptions.RemoveEmptyEntries).ToHashSet();var b=second.Split(' ',StringSplitOptions.RemoveEmptyEntries).ToHashSet();return a.Count==0||b.Count==0?0:(double)a.Intersect(b).Count()/a.Union(b).Count();
    }
    private static bool CompanyMatches(string? expected,string? actual)
    {
        if(string.IsNullOrWhiteSpace(expected)||string.IsNullOrWhiteSpace(actual))return false;var ignored=new HashSet<string>(["INC","LTD","LLC","CORP","ENTERTAINMENT"],StringComparer.OrdinalIgnoreCase);var a=NormalizeSearchText(expected).Split(' ').Where(value=>value.Length>2&&!ignored.Contains(value)).ToHashSet(StringComparer.OrdinalIgnoreCase);var b=NormalizeSearchText(actual).Split(' ').Where(value=>value.Length>2&&!ignored.Contains(value)).ToHashSet(StringComparer.OrdinalIgnoreCase);return a.Overlaps(b);
    }
    private static readonly HashSet<string> SearchNoise=new(["GAME","WIN64","WIN32","SHIPPING","LAUNCHER","CLIENT","SERVER"],StringComparer.OrdinalIgnoreCase);
    private static readonly Regex EditionSuffix=new(@"(?:\s*[-–—:·]?\s*)(?:LEGACY|ENHANCED|REMASTERED|STANDARD(?:\s+EDITION)?|DEFINITIVE(?:\s+EDITION)?|COMPLETE(?:\s+EDITION)?|GOTY|GAME\s+OF\s+THE\s+YEAR|ORIGINAL|CLASSIC)\s*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Compiled);
    private static readonly Regex EditionOnly=new(@"^(?:LEGACY|ENHANCED|REMASTERED|STANDARD(?:\s+EDITION)?|DEFINITIVE(?:\s+EDITION)?|COMPLETE(?:\s+EDITION)?|GOTY|GAME\s+OF\s+THE\s+YEAR|ORIGINAL|CLASSIC)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Compiled);
    public GameCandidate CreateManualCandidate(GameCandidate source,string? title=null){var result=Copy(source,string.IsNullOrWhiteSpace(title)?source.SuggestedName:title.Trim(),.2);result.IsManualConfiguration=true;result.DetectionSource="Nombre manual";return result;}
    private static GameCandidate Copy(GameCandidate source,string title,double score)=>new(){SuggestedName=title,SourcePath=source.SourcePath,ResolvedTarget=source.ResolvedTarget,LaunchPath=source.LaunchPath,ResolvedExecutablePath=source.ResolvedExecutablePath,Kind=source.Kind,Arguments=source.Arguments,WorkingDirectory=source.WorkingDirectory,MainProcessName=source.MainProcessName,IconPath=source.IconPath,DetectionSource="Análisis local",Confidence=score>=.8?CandidateConfidence.High:CandidateConfidence.Medium,MatchScore=score,Developer=source.CompanyName,ProductName=source.ProductName,FileDescription=source.FileDescription,CompanyName=source.CompanyName,ProductVersion=source.ProductVersion};
}
