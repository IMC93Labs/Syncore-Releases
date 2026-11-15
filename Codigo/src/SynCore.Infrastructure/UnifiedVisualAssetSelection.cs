using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public enum VisualAssetLogicalType { Cover,FullscreenBackground,Hero,Logo,Icon }
public sealed record UnifiedVisualCandidate(VisualAssetLogicalType LogicalType,string Provider,string? ProviderAssetId,string SourceKind,string? OriginalUrl,string? LocalPath,int Width,int Height,string? MimeType,bool? HasAlpha,double ProviderScore,IReadOnlyList<string> Tags,bool IsOriginal=true,string? ThumbnailUrl=null)
{
    public double AspectRatio=>Height>0?(double)Width/Height:0;
}
public sealed record RankedVisualCandidate(UnifiedVisualCandidate Candidate,double InternalScore,string Reason);
public sealed record AutomaticVisualAssetSelection(string LogicalType,string SourceLogicalType,string Provider,string? ProviderAssetId,string? OriginalUrl,string AssetPath,int Width,int Height,double AspectRatio,string MimeType,string Format,string Sha256,double? ProviderScore,double InternalScore,string Reason,DateTimeOffset SelectedUtc);
public sealed record UnifiedVisualSelectionResult(IReadOnlyDictionary<VisualAssetLogicalType,AutomaticVisualAssetSelection> Selected,IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> Rankings);

public static class UnifiedVisualAssetScorer
{
    public const int MaximumRankedCandidates=24;
    public static int CandidateLimit(VisualAssetLogicalType type)=>type==VisualAssetLogicalType.FullscreenBackground?72:MaximumRankedCandidates;
    private static readonly string[] IncompatibleTags=["nsfw","humor","epilepsy"];

    public static IReadOnlyList<RankedVisualCandidate> Rank(VisualAssetLogicalType target,IEnumerable<UnifiedVisualCandidate> candidates)=>candidates
        .Select(candidate=>Score(target,candidate)).Where(value=>value is not null).Cast<RankedVisualCandidate>()
        .OrderByDescending(value=>value.InternalScore).ThenBy(value=>value.Candidate.Provider,StringComparer.Ordinal).ThenBy(value=>value.Candidate.ProviderAssetId,StringComparer.Ordinal).ToArray();

    public static RankedVisualCandidate? Score(VisualAssetLogicalType target,UnifiedVisualCandidate candidate)
    {
        if(candidate.Width<=0||candidate.Height<=0||candidate.Tags.Any(tag=>IncompatibleTags.Any(blocked=>tag.Contains(blocked,StringComparison.OrdinalIgnoreCase))))return null;
        var ratio=candidate.AspectRatio;double relevance,adequacy,resolution,provider=Math.Clamp(candidate.ProviderScore,0,1)*15;string detail;
        switch(target)
        {
            case VisualAssetLogicalType.FullscreenBackground:
                if(candidate.LogicalType is not (VisualAssetLogicalType.FullscreenBackground or VisualAssetLogicalType.Hero))return null;
                relevance=BackgroundRelevance(candidate);provider=Math.Clamp(candidate.ProviderScore,0,1)*20;adequacy=RatioScore(ratio,16d/9d)*15;resolution=ResolutionScore(candidate.Width,candidate.Height)*10;detail=$"{candidate.SourceKind}; ratio={ratio:0.###}; {candidate.Width}x{candidate.Height}";
                if(!candidate.IsOriginal)resolution-=3;break;
            case VisualAssetLogicalType.Cover:
                if(candidate.LogicalType!=VisualAssetLogicalType.Cover||ratio is<.52 or>.82||candidate.Width<200||candidate.Height<300)return null;
                var style=CoverStyle(candidate);relevance=CoverRelevance(candidate,style);adequacy=RatioScore(ratio,2d/3d)*25;resolution=ResolutionScore(candidate.Width,candidate.Height)*20;detail=$"provider={candidate.Provider}; style={style}; providerScore={candidate.ProviderScore:0.###}; vertical; ratio={ratio:0.###}; {candidate.Width}x{candidate.Height}";break;
            case VisualAssetLogicalType.Logo:
                if(candidate.LogicalType!=VisualAssetLogicalType.Logo||ratio<1)return null;
                relevance=40;adequacy=(candidate.HasAlpha==true?25:candidate.MimeType?.Equals("image/png",StringComparison.OrdinalIgnoreCase)==true?19:10);resolution=ResolutionScore(candidate.Width,candidate.Height)*20;detail=$"logo; alpha={(candidate.HasAlpha?.ToString()??"desconocido")}; {candidate.Width}x{candidate.Height}";break;
            case VisualAssetLogicalType.Icon:
                if(candidate.LogicalType!=VisualAssetLogicalType.Icon||ratio is<.8 or>1.25||candidate.Width<32||candidate.Height<32)return null;
                relevance=candidate.Provider.Equals("executable",StringComparison.OrdinalIgnoreCase)?70:candidate.Provider.Equals("steamgriddb",StringComparison.OrdinalIgnoreCase)?40:36;adequacy=RatioScore(ratio,1)*25;resolution=ResolutionScore(candidate.Width,candidate.Height)*20;detail=$"icono cuadrado; {candidate.Width}x{candidate.Height}";break;
            default:return null;
        }
        var score=Math.Max(0,relevance+adequacy+resolution+provider);return new(candidate,Math.Round(score,4,MidpointRounding.AwayFromZero),$"tipo={relevance:0.#}; adecuación={adequacy:0.#}; calidad={resolution:0.#}; proveedor={provider:0.#}; {detail}");
    }

    private static double BackgroundRelevance(UnifiedVisualCandidate value)
    {
        var source=value.SourceKind.Replace("-","_",StringComparison.Ordinal).ToLowerInvariant();
        if(source.Contains("fanart",StringComparison.Ordinal))return 55;
        if(source.Contains("library_hero",StringComparison.Ordinal))return 53;
        if(source.Contains("official",StringComparison.Ordinal)||source.Contains("artwork",StringComparison.Ordinal))return 49;
        if(source.Contains("page_background",StringComparison.Ordinal)||source.Contains("page_bg",StringComparison.Ordinal))return 24;
        if(source.Contains("screenshot",StringComparison.Ordinal))return 14;
        if(source.Contains("header",StringComparison.Ordinal))return 6;
        if(source.Contains("fallback",StringComparison.Ordinal))return 4;
        if(value.LogicalType==VisualAssetLogicalType.Hero)return value.Provider.Equals("steamgriddb",StringComparison.OrdinalIgnoreCase)?40:value.Provider.Equals("steam",StringComparison.OrdinalIgnoreCase)?46:38;
        return 36;
    }
    private static double CoverRelevance(UnifiedVisualCandidate value,string style)
    {
        if(value.Provider.Equals("steam",StringComparison.OrdinalIgnoreCase))return 70;
        if(value.Provider.Equals("thegamesdb",StringComparison.OrdinalIgnoreCase))return 62;
        if(!value.Provider.Equals("steamgriddb",StringComparison.OrdinalIgnoreCase))return 42;
        if(style.Contains("material",StringComparison.Ordinal)||style.Contains("blurred",StringComparison.Ordinal)||style.Contains("no_logo",StringComparison.Ordinal)||style.Contains("no-logo",StringComparison.Ordinal))return 28;
        if(style.Contains("alternate",StringComparison.Ordinal)||style.Contains("white_logo",StringComparison.Ordinal)||style.Contains("white-logo",StringComparison.Ordinal))return 66;
        return 45;
    }
    private static string CoverStyle(UnifiedVisualCandidate value)
    {
        var styles=value.Tags.Select(tag=>tag.StartsWith("style:",StringComparison.OrdinalIgnoreCase)?tag[6..]:tag).Where(tag=>tag.Contains("alternate",StringComparison.OrdinalIgnoreCase)||tag.Contains("material",StringComparison.OrdinalIgnoreCase)||tag.Contains("blurred",StringComparison.OrdinalIgnoreCase)||tag.Contains("no_logo",StringComparison.OrdinalIgnoreCase)||tag.Contains("no-logo",StringComparison.OrdinalIgnoreCase)||tag.Contains("white_logo",StringComparison.OrdinalIgnoreCase)||tag.Contains("white-logo",StringComparison.OrdinalIgnoreCase)).Select(tag=>tag.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray();return styles.Length==0?"standard":string.Join(',',styles);
    }
    private static double RatioScore(double value,double ideal)=>Math.Clamp(1-Math.Abs(value-ideal)/ideal,0,1);
    private static double ResolutionScore(int width,int height)
    {
        var pixels=(double)width*height;if(pixels>=3840d*2160)return 1;if(pixels>=2560d*1440)return .86;if(pixels>=1920d*1080)return .72;if(pixels>=1280d*720)return .48;return Math.Clamp(pixels/(1280d*720)*.48,0,.48);
    }
}

public sealed class AutomaticVisualSelectionCatalog(AppPaths paths)
{
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>> rankings=new();
    private string DirectoryPath=>Path.Combine(paths.MetadataCacheDirectory,"VisualSelections");
    public async Task SaveAsync(Guid gameId,AutomaticVisualAssetSelection selection,CancellationToken ct=default)
    {
        Directory.CreateDirectory(DirectoryPath);var path=Path.Combine(DirectoryPath,$"{gameId:N}-{selection.LogicalType.ToLowerInvariant()}.json");var temporary=path+".tmp-"+Guid.NewGuid().ToString("N");await File.WriteAllBytesAsync(temporary,JsonSerializer.SerializeToUtf8Bytes(selection,JsonOptions),ct);File.Move(temporary,path,true);
    }
    public async Task<AutomaticVisualAssetSelection?> TryReadAsync(Guid gameId,VisualAssetLogicalType type,CancellationToken ct=default)
    {
        var path=Path.Combine(DirectoryPath,$"{gameId:N}-{type.ToString().ToLowerInvariant()}.json");if(!File.Exists(path))return null;try{return JsonSerializer.Deserialize<AutomaticVisualAssetSelection>(await File.ReadAllBytesAsync(path,ct));}catch(JsonException){return null;}
    }
    public AutomaticVisualAssetSelection? TryRead(Guid gameId,VisualAssetLogicalType type)
    {
        var path=Path.Combine(DirectoryPath,$"{gameId:N}-{type.ToString().ToLowerInvariant()}.json");if(!File.Exists(path))return null;try{return JsonSerializer.Deserialize<AutomaticVisualAssetSelection>(File.ReadAllBytes(path));}catch(JsonException){return null;}catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
    }
    private string RankingPath(Guid gameId)=>Path.Combine(DirectoryPath,$"{gameId:N}-rankings.json");
    public void SetRankings(Guid gameId,IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> value)
    {
        var top=value.Where(item=>item.Key is VisualAssetLogicalType.Cover or VisualAssetLogicalType.FullscreenBackground or VisualAssetLogicalType.Logo or VisualAssetLogicalType.Icon).ToDictionary(item=>item.Key,item=>(IReadOnlyList<RankedVisualCandidate>)item.Value.Take(UnifiedVisualAssetScorer.CandidateLimit(item.Key)).ToArray());rankings[gameId]=top;
        try{Directory.CreateDirectory(DirectoryPath);var path=RankingPath(gameId);var temporary=path+".tmp-"+Guid.NewGuid().ToString("N");File.WriteAllBytes(temporary,JsonSerializer.SerializeToUtf8Bytes(top,JsonOptions));File.Move(temporary,path,true);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    public IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> GetRankings(Guid gameId)
    {
        if(rankings.TryGetValue(gameId,out var value))return value;var path=RankingPath(gameId);if(!File.Exists(path))return new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>();try{value=JsonSerializer.Deserialize<Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>>(File.ReadAllBytes(path))??new();rankings[gameId]=value;return value;}catch(JsonException){return new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>();}catch(IOException){return new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>();}
    }
    public void Cleanup(Guid gameId)
    {
        rankings.TryRemove(gameId,out _);if(!Directory.Exists(DirectoryPath))return;foreach(var path in Directory.EnumerateFiles(DirectoryPath,$"{gameId:N}-*.json",SearchOption.TopDirectoryOnly))try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}

public interface IUnifiedVisualAssetSelector
{
    Task<UnifiedVisualSelectionResult> SelectAndApplyAsync(Game game,GameMetadata? steam,SteamGridDbCandidateSet? steamGridDb,TheGamesDbCandidateSet? theGamesDb,string? executableIcon,CancellationToken ct=default);
    IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> GetRankings(Guid gameId);
    AutomaticVisualAssetSelection? GetAppliedSelection(Guid gameId,VisualAssetLogicalType type);
    Task<AutomaticVisualAssetSelection?> PrepareCandidateAsync(Guid gameId,VisualAssetLogicalType target,RankedVisualCandidate candidate,CancellationToken ct=default);
    Task ApplyPreparedManualAsync(Game game,VisualAssetLogicalType target,AutomaticVisualAssetSelection selection,CancellationToken ct=default);
    Task<bool> RestoreAutomaticAsync(Game game,VisualAssetLogicalType target,CancellationToken ct=default);
    void CleanupUncommitted(Guid gameId);
}

public sealed class UnifiedVisualAssetSelector(HttpClient http,AppPaths paths,AutomaticVisualSelectionCatalog catalog,ILogger<UnifiedVisualAssetSelector> logger,IGameRepository? games=null):IUnifiedVisualAssetSelector
{
    private readonly string assetsDirectory=Path.Combine(paths.LibraryAssetsDirectory,"SelectedVisuals");
    public async Task<UnifiedVisualSelectionResult> SelectAndApplyAsync(Game game,GameMetadata? steam,SteamGridDbCandidateSet? steamGridDb,TheGamesDbCandidateSet? theGamesDb,string? executableIcon,CancellationToken ct=default)
    {
        var candidates=BuildCandidates(steam,steamGridDb,theGamesDb);var selected=new Dictionary<VisualAssetLogicalType,AutomaticVisualAssetSelection>();var rankings=new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>();
        foreach(var target in new[]{VisualAssetLogicalType.Cover,VisualAssetLogicalType.FullscreenBackground,VisualAssetLogicalType.Logo,VisualAssetLogicalType.Icon})
        {
            var ranked=UnifiedVisualAssetScorer.Rank(target,candidates).Take(UnifiedVisualAssetScorer.CandidateLimit(target)).ToArray();rankings[target]=ranked;
            if(IsManual(game,target)||target==VisualAssetLogicalType.Icon&&ranked.Length==0&&!string.IsNullOrWhiteSpace(executableIcon)&&File.Exists(executableIcon))continue;
            AutomaticVisualAssetSelection? winner=null;
            foreach(var value in ranked){winner=await MaterializeAsync(game.Id,target,value,ct);if(winner is not null)break;}
            if(winner is null)continue;Apply(game,target,winner.AssetPath,winner.SourceLogicalType);await catalog.SaveAsync(game.Id,winner,ct);if(target==VisualAssetLogicalType.Logo)await PersistAutomaticLogoAsync(game,winner,false,ct);selected[target]=winner;var selectedRank=ranked.First(value=>value.Candidate.Provider==winner.Provider&&value.Candidate.ProviderAssetId==winner.ProviderAssetId);logger.LogInformation("{Type} selected: {Provider}/{Source} {Width}x{Height} score={Score:0.##}; {Reason}",target,winner.Provider,selectedRank.Candidate.SourceKind,winner.Width,winner.Height,winner.InternalScore,selectedRank.Reason);
            foreach(var rejected in ranked.Where(value=>value.Candidate.Provider!=winner.Provider||value.Candidate.ProviderAssetId!=winner.ProviderAssetId).Take(3))logger.LogDebug("{Type} candidate discarded: {Provider}/{Source} {Width}x{Height} score={Score:0.##}; {Reason}",target,rejected.Candidate.Provider,rejected.Candidate.SourceKind,rejected.Candidate.Width,rejected.Candidate.Height,rejected.InternalScore,rejected.Reason);
        }
        catalog.SetRankings(game.Id,rankings);
        return new(selected,rankings);
    }

    public IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> GetRankings(Guid gameId)=>catalog.GetRankings(gameId);
    public AutomaticVisualAssetSelection? GetAppliedSelection(Guid gameId,VisualAssetLogicalType type)=>catalog.TryRead(gameId,type);
    public Task<AutomaticVisualAssetSelection?> PrepareCandidateAsync(Guid gameId,VisualAssetLogicalType target,RankedVisualCandidate candidate,CancellationToken ct=default)=>MaterializeAsync(gameId,target,candidate,ct);
    public Task ApplyPreparedManualAsync(Game game,VisualAssetLogicalType target,AutomaticVisualAssetSelection selection,CancellationToken ct=default){ct.ThrowIfCancellationRequested();Apply(game,target,selection.AssetPath,selection.SourceLogicalType);game.UserEditedMetadataFields.Add(Field(target));return Task.CompletedTask;}
    public async Task<bool> RestoreAutomaticAsync(Game game,VisualAssetLogicalType target,CancellationToken ct=default)
    {
        game.UserEditedMetadataFields.Remove(Field(target));if(!catalog.GetRankings(game.Id).TryGetValue(target,out var values))return false;foreach(var value in UnifiedVisualAssetScorer.Rank(target,values.Select(item=>item.Candidate))){var selection=await MaterializeAsync(game.Id,target,value,ct);if(selection is null)continue;Apply(game,target,selection.AssetPath,selection.SourceLogicalType);await catalog.SaveAsync(game.Id,selection,ct);if(target==VisualAssetLogicalType.Logo)await PersistAutomaticLogoAsync(game,selection,true,ct);return true;}return false;
    }
    public void CleanupUncommitted(Guid gameId)
    {
        catalog.Cleanup(gameId);if(!Directory.Exists(assetsDirectory))return;foreach(var path in Directory.EnumerateFiles(assetsDirectory,$"{gameId:N}-*",SearchOption.TopDirectoryOnly))try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
    }

    private IReadOnlyList<UnifiedVisualCandidate> BuildCandidates(GameMetadata? steam,SteamGridDbCandidateSet? steamGridDb,TheGamesDbCandidateSet? theGamesDb)
    {
        var values=new List<UnifiedVisualCandidate>();if(steam is not null){AddSteam(values,VisualAssetLogicalType.Cover,steam.CoverPath,steam.CoverSourceUrl,"cover");AddSteam(values,VisualAssetLogicalType.Hero,steam.BackgroundPath,steam.BackgroundSourceUrl,SteamBackgroundSource(steam.BackgroundSourceUrl));AddSteam(values,VisualAssetLogicalType.Logo,steam.LogoPath,null,"logo");AddSteam(values,VisualAssetLogicalType.Icon,steam.IconPath,null,"icon");}
        if(steamGridDb is not null)values.AddRange(steamGridDb.Assets.Select(value=>new UnifiedVisualCandidate(value.Type switch{SteamGridDbAssetType.Grid=>VisualAssetLogicalType.Cover,SteamGridDbAssetType.Hero=>VisualAssetLogicalType.Hero,SteamGridDbAssetType.Logo=>VisualAssetLogicalType.Logo,_=>VisualAssetLogicalType.Icon},"steamgriddb",value.AssetId.ToString(CultureInfo.InvariantCulture),value.Type.ToString(),value.OriginalUrl,null,value.Width,value.Height,value.MimeType,value.MimeType?.Equals("image/png",StringComparison.OrdinalIgnoreCase)==true?null:false,NormalizeProviderScore(value.Score),value.Tags,true,value.ThumbnailUrl)));
        if(theGamesDb is not null)values.AddRange(theGamesDb.Assets.Select(value=>new UnifiedVisualCandidate(value.Type switch{TheGamesDbAssetType.FullscreenBackground=>VisualAssetLogicalType.FullscreenBackground,TheGamesDbAssetType.Cover=>VisualAssetLogicalType.Cover,_=>VisualAssetLogicalType.Logo},"thegamesdb",value.AssetId>0?value.AssetId.ToString(CultureInfo.InvariantCulture):null,value.SourceType,value.OriginalUrl,null,value.Width,value.Height,value.MimeType,value.MimeType?.Equals("image/png",StringComparison.OrdinalIgnoreCase)==true?null:false,0,[],true,value.ThumbnailUrl)));
        return values;
    }
    private static void AddSteam(ICollection<UnifiedVisualCandidate> values,VisualAssetLogicalType type,string? path,string? url,string source)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return;try{var bytes=File.ReadAllBytes(path);if(!SteamArtworkQuality.TryInspect(bytes,out var info))return;values.Add(new(type,"steam",null,source,url,path,info.Width,info.Height,info.MimeType,info.HasAlpha,0,[],true));}catch(IOException){}
    }
    private static string SteamBackgroundSource(string? url)
    {
        if(string.IsNullOrWhiteSpace(url))return "steam_legacy_background";
        if(url.Contains("library_hero",StringComparison.OrdinalIgnoreCase))return "library_hero";
        if(url.Contains("page_bg",StringComparison.OrdinalIgnoreCase)||url.Contains("background",StringComparison.OrdinalIgnoreCase))return "page_background";
        if(url.Contains("/ss_",StringComparison.OrdinalIgnoreCase)||url.Contains("screenshot",StringComparison.OrdinalIgnoreCase))return "screenshot";
        if(url.Contains("header",StringComparison.OrdinalIgnoreCase))return "header";
        return "official_artwork";
    }
    private async Task<AutomaticVisualAssetSelection?> MaterializeAsync(Guid gameId,VisualAssetLogicalType target,RankedVisualCandidate ranked,CancellationToken ct)
    {
        var candidate=ranked.Candidate;byte[] bytes;
        try
        {
            if(!string.IsNullOrWhiteSpace(candidate.LocalPath)&&File.Exists(candidate.LocalPath))bytes=await File.ReadAllBytesAsync(candidate.LocalPath,ct);
            else
            {
                if(string.IsNullOrWhiteSpace(candidate.OriginalUrl)||!Uri.TryCreate(candidate.OriginalUrl,UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps)return null;using var response=await http.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,ct);if(!response.IsSuccessStatusCode||response.Content.Headers.ContentLength is>25_000_000)return null;bytes=await response.Content.ReadAsByteArrayAsync(ct);
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception ex) when(ex is HttpRequestException or IOException or UnauthorizedAccessException){return null;}
        if(!SteamArtworkQuality.TryInspect(bytes,out var info))return null;var verified=candidate with{Width=info.Width,Height=info.Height,MimeType=info.MimeType,HasAlpha=info.HasAlpha};var verifiedScore=UnifiedVisualAssetScorer.Score(target,verified);if(verifiedScore is null)return null;
        string path;if(!string.IsNullOrWhiteSpace(candidate.LocalPath)&&File.Exists(candidate.LocalPath))path=candidate.LocalPath;else{Directory.CreateDirectory(assetsDirectory);path=Path.Combine(assetsDirectory,$"{gameId:N}-{target.ToString().ToLowerInvariant()}-{info.Sha256[..16]}{info.Extension}");if(!File.Exists(path)){var temporary=path+".tmp-"+Guid.NewGuid().ToString("N");await File.WriteAllBytesAsync(temporary,bytes,ct);File.Move(temporary,path,true);}}
        return new(target.ToString(),candidate.LogicalType.ToString(),candidate.Provider,candidate.ProviderAssetId,candidate.OriginalUrl,path,info.Width,info.Height,info.AspectRatio,info.MimeType,info.Format,info.Sha256,candidate.ProviderScore>0?candidate.ProviderScore:null,verifiedScore.InternalScore,verifiedScore.Reason,DateTimeOffset.UtcNow);
    }
    private async Task PersistAutomaticLogoAsync(Game game,AutomaticVisualAssetSelection selection,bool removeManualOverride,CancellationToken ct)
    {
        if(games is null)return;var persisted=await games.GetAsync(game.Id,ct);if(persisted is null)return;
        if(persisted.UserEditedMetadataFields.Contains(nameof(Game.LogoPath))&&!removeManualOverride){game.LogoPath=persisted.LogoPath;game.UserEditedMetadataFields.Add(nameof(Game.LogoPath));return;}
        if(!File.Exists(selection.AssetPath))throw new FileNotFoundException("El Logo automático materializado no existe.",selection.AssetPath);
        persisted.LogoPath=selection.AssetPath;persisted.UserEditedMetadataFields.Remove(nameof(Game.LogoPath));await games.UpsertAsync(persisted,ct);game.LogoPath=selection.AssetPath;game.UserEditedMetadataFields.Remove(nameof(Game.LogoPath));logger.LogInformation("Logo automático persistido: {Provider}/{AssetId} -> {Path}",selection.Provider,selection.ProviderAssetId,selection.AssetPath);
    }
    private static string Field(VisualAssetLogicalType target)=>target switch{VisualAssetLogicalType.Cover=>nameof(Game.CoverPath),VisualAssetLogicalType.FullscreenBackground=>nameof(Game.BackgroundPath),VisualAssetLogicalType.Logo=>nameof(Game.LogoPath),_=>nameof(Game.IconPath)};
    private static bool IsManual(Game game,VisualAssetLogicalType target)=>game.UserEditedMetadataFields.Contains(Field(target));
    private static void Apply(Game game,VisualAssetLogicalType target,string path,string sourceLogicalType){switch(target){case VisualAssetLogicalType.Cover:game.CoverPath=path;break;case VisualAssetLogicalType.FullscreenBackground:game.BackgroundPath=path;game.FullscreenBackgroundPath=sourceLogicalType==VisualAssetLogicalType.FullscreenBackground.ToString()?path:null;break;case VisualAssetLogicalType.Logo:game.LogoPath=path;break;case VisualAssetLogicalType.Icon:game.IconPath=path;break;}}
    private static double NormalizeProviderScore(double value)=>value<=0?0:Math.Clamp(value/10d,0,1);
}
